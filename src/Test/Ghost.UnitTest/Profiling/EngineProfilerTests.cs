using Ghost.Core;
#if GHOST_ENABLE_PROFILING
using Ghost.Core.Profiling;
using Ghost.Profiler.Core;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
#endif
using Misaki.HighPerformance.Jobs;

namespace Ghost.UnitTest.Profiling;

[TestClass]
[DoNotParallelize]
public sealed class EngineProfilerTests
{
    private struct SampleJob : IJob
    {
        public int iterations;

        public void Execute(ref readonly JobExecutionContext ctx)
        {
            using var _ = EngineProfiler.Scope("SampleJob.Work");
            var acc = 0;
            for (var i = 0; i < iterations; i++)
            {
                acc += i;
            }
        }
    }

#if GHOST_ENABLE_PROFILING
    [TestMethod]
    public void FileCapture_NestedScopesAndJobProfiler_RoundTripsAndBuildsCallTree()
    {
        var tracePath = Path.Combine(Path.GetTempPath(), $"ghost_prof_{Guid.NewGuid():N}.gprof");
        try
        {
            var startRes = EngineProfiler.StartFileCapture(tracePath);
            Assert.IsTrue(startRes.IsSuccess, startRes.Message);

            var desc = new JobSchedulerDesc
            {
                ThreadCount = 2,
                ThreadPriority = ThreadPriority.Normal,
                DependencyChainCapacity = 128,
                Profiler = EngineJobProfiler.Instance,
            };

            using (var scheduler = new JobScheduler(in desc))
            {
                EngineProfiler.BeginFrame(1);
                using (EngineProfiler.Scope("FrameRoot"))
                {
                    using (EngineProfiler.Scope("ChildA"))
                    {
                        Thread.Sleep(2);
                    }

                    using (EngineProfiler.Scope("ChildA"))
                    {
                        Thread.Sleep(1);
                    }

                    var job = new SampleJob { iterations = 5000 };
                    var handle = scheduler.Schedule(in job);
                    scheduler.Wait(handle);
                }
                EngineProfiler.EndFrame();
            }

            Assert.IsTrue(EngineProfiler.WaitForQueueDrain(3000));
            EngineProfiler.StopCapture();

            var session = new ProfilerTraceSession();
            var loadRes = session.LoadFromFile(tracePath);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
            Assert.HasCount(1, session.Frames);
            Assert.IsGreaterThanOrEqualTo(1, session.Tracks.Count);

            var frame = session.Frames[0];
            var rawTree = CallTreeBuilder.BuildForFrame(session, frame, CallTreeMode.Raw);
            Assert.IsNotEmpty(rawTree);

            var mergedTree = CallTreeBuilder.BuildForFrame(session, frame, CallTreeMode.Merged);
            var mainTrack = mergedTree.FirstOrDefault(t => t.Children.Any(c => c.Name == "FrameRoot"));
            Assert.IsNotNull(mainTrack);

            var frameRoot = mainTrack.Children.First(c => c.Name == "FrameRoot");
            var childA = frameRoot.Children.First(c => c.Name == "ChildA");
            Assert.AreEqual(2, childA.Calls);
            Assert.IsGreaterThan(0.0, childA.TotalMs);
            Assert.IsLessThanOrEqualTo(frameRoot.TotalMs + 0.05, childA.TotalMs);
            Assert.IsGreaterThanOrEqualTo(0.0, frameRoot.SelfMs);

            var workerJobScopes = session.Tracks.SelectMany(t => t.Scopes).Where(s => s.Name == "SampleJob.Work").ToList();
            Assert.HasCount(1, workerJobScopes);

            var subtree = CallTreeBuilder.BuildForSubtree(session, mainTrack.TrackIndex, frameRoot.ScopeId, CallTreeMode.Raw);
            Assert.HasCount(1, subtree);
            Assert.AreEqual("FrameRoot", subtree[0].Name);
            Assert.AreEqual(2, subtree[0].Children.Count(c => c.Name == "ChildA"));

            var savedCopy = Path.Combine(Path.GetTempPath(), $"ghost_prof_copy_{Guid.NewGuid():N}.gprof");
            try
            {
                Assert.IsTrue(session.SaveToFile(savedCopy).IsSuccess);
                var reloaded = new ProfilerTraceSession();
                Assert.IsTrue(reloaded.LoadFromFile(savedCopy).IsSuccess);
                Assert.HasCount(1, reloaded.Frames);
            }
            finally
            {
                if (File.Exists(savedCopy))
                {
                    File.Delete(savedCopy);
                }
            }
        }
        finally
        {
            EngineProfiler.StopCapture();
            if (File.Exists(tracePath))
            {
                File.Delete(tracePath);
            }
        }
    }

    [TestMethod]
    public void PipeStreaming_ConnectsAndStreamsFramesToProfilerConnectionService()
    {
        var pipeName = $"GhostEngine.Profiler.Test.{Guid.NewGuid():N}";
        var session = new ProfilerTraceSession();
        using var server = new ProfilerConnectionService(session);
        var frameReceived = new ManualResetEventSlim(false);
        server.SessionUpdated += () =>
        {
            if (session.Frames.Count >= 2)
            {
                frameReceived.Set();
            }
        };

        try
        {
            server.StartListening(pipeName);
            Assert.IsTrue(EngineProfiler.StartPipeStreaming(pipeName).IsSuccess);

            for (ulong f = 10; f < 13; f++)
            {
                EngineProfiler.BeginFrame(f);
                using (EngineProfiler.Scope("PipeTick"))
                {
                    Thread.Sleep(2);
                }
                EngineProfiler.EndFrame();
                Thread.Sleep(25);
            }

            Assert.IsTrue(frameReceived.Wait(5000), "Expected profiler pipe server to receive streamed frames.");
            Assert.IsGreaterThanOrEqualTo(2, session.Frames.Count);
        }
        finally
        {
            EngineProfiler.StopCapture();
            server.Stop();
        }
    }

    [TestMethod]
    public void FileCapture_TracksNativeAndPersistentAllocationsSeparately()
    {
        var tracePath = Path.Combine(Path.GetTempPath(), $"ghost_prof_native_{Guid.NewGuid():N}.gprof");
        var savedCopy = Path.Combine(Path.GetTempPath(), $"ghost_prof_native_copy_{Guid.NewGuid():N}.gprof");
        try
        {
            Assert.IsTrue(EngineProfiler.StartFileCapture(tracePath).IsSuccess);

            EngineProfiler.BeginFrame(20);
            using (EngineProfiler.Scope("NativeAllocRoot"))
            {
                using (EngineProfiler.Scope("PersistentScope"))
                {
                    using var persistentArray = new UnsafeArray<byte>(256, AllocationHandle.Persistent);
                }

                using (EngineProfiler.Scope("TempScope"))
                {
                    using var tempArray = new UnsafeArray<byte>(512, AllocationHandle.Temp);
                }

                using (EngineProfiler.Scope("TempJobScope"))
                {
                    using var tempJobArray = new UnsafeArray<byte>(384, AllocationHandle.TempJob);
                }
            }
            EngineProfiler.EndFrame();

            Assert.IsTrue(EngineProfiler.WaitForQueueDrain(3000));
            EngineProfiler.StopCapture();

            var session = new ProfilerTraceSession();
            Assert.IsTrue(session.LoadFromFile(tracePath).IsSuccess);
            Assert.HasCount(1, session.Frames);

            var tree = CallTreeBuilder.BuildForFrame(session, session.Frames[0], CallTreeMode.Raw);
            var root = tree.SelectMany(t => t.Children).First(n => n.Name == "NativeAllocRoot");
            var persistentNode = root.Children.First(n => n.Name == "PersistentScope");
            var tempNode = root.Children.First(n => n.Name == "TempScope");
            var tempJobNode = root.Children.First(n => n.Name == "TempJobScope");

            Assert.IsGreaterThanOrEqualTo(256L, persistentNode.NativeAllocBytes);
            Assert.IsGreaterThanOrEqualTo(256L, persistentNode.PersistentNativeAllocBytes);

            Assert.IsGreaterThanOrEqualTo(512L, tempNode.NativeAllocBytes);
            Assert.AreEqual(0L, tempNode.PersistentNativeAllocBytes);

            Assert.IsGreaterThanOrEqualTo(384L, tempJobNode.NativeAllocBytes);
            Assert.AreEqual(0L, tempJobNode.PersistentNativeAllocBytes);

            Assert.IsTrue(session.SaveToFile(savedCopy).IsSuccess);
            var reloaded = new ProfilerTraceSession();
            Assert.IsTrue(reloaded.LoadFromFile(savedCopy).IsSuccess);

            var reloadedScopes = reloaded.Tracks.SelectMany(t => t.Scopes).ToList();
            var reloadedPersistent = reloadedScopes.First(s => s.Name == "PersistentScope");
            Assert.AreEqual(persistentNode.NativeAllocBytes, reloadedPersistent.NativeAllocBytes);
            Assert.AreEqual(persistentNode.PersistentNativeAllocBytes, reloadedPersistent.PersistentNativeAllocBytes);
        }
        finally
        {
            EngineProfiler.StopCapture();
            if (File.Exists(tracePath))
            {
                File.Delete(tracePath);
            }
            if (File.Exists(savedCopy))
            {
                File.Delete(savedCopy);
            }
        }
    }

    [TestMethod]
    public void FileCapture_GpuScopes_RecordAndSortGpuTracks()
    {
        var tracePath = Path.Combine(Path.GetTempPath(), $"ghost_prof_gpu_{Guid.NewGuid():N}.gprof");
        try
        {
            Assert.IsTrue(EngineProfiler.StartFileCapture(tracePath).IsSuccess);

            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            EngineProfiler.BeginFrame(100);
            using (EngineProfiler.Scope("FrameWork"))
            {
                Thread.Sleep(2);
            }

            var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            var gpuSamples = new GpuScopeSample[]
            {
                new GpuScopeSample { Name = "GPU.Frame", StartTick = t0, EndTick = t1, Depth = 0 },
                new GpuScopeSample { Name = "ClearShadowAtlas", StartTick = t0, EndTick = t0 + (t1 - t0) / 2, Depth = 1 },
                new GpuScopeSample { Name = "DeferredLighting", StartTick = t0 + (t1 - t0) / 2, EndTick = t1, Depth = 1 },
            };
            EngineProfiler.RecordGpuScopes(-100, "GPU Graphics", 100UL, gpuSamples);
            EngineProfiler.EndFrame();

            Assert.IsTrue(EngineProfiler.WaitForQueueDrain(3000));
            EngineProfiler.StopCapture();

            var session = new ProfilerTraceSession();
            Assert.IsTrue(session.LoadFromFile(tracePath).IsSuccess);

            var gpuTrack = session.Tracks.FirstOrDefault(t => t.Name == "GPU Graphics");
            Assert.IsNotNull(gpuTrack);
            Assert.HasCount(3, gpuTrack.Scopes);
            Assert.IsTrue(gpuTrack.Scopes.All(s => s.Flags.HasFlag(ProfilerScopeFlags.GpuExecution)));
            Assert.IsTrue(gpuTrack.Scopes.All(s => s.FrameIndex == 100UL));

            var tree = CallTreeBuilder.BuildForFrame(session, session.Frames[0], CallTreeMode.Raw);
            var gpuNode = tree.FirstOrDefault(n => n.Name == "GPU Graphics");
            Assert.IsNotNull(gpuNode);
            Assert.IsTrue(gpuNode.Children.Any(c => c.Name == "GPU.Frame"));
            var gpuFrame = gpuNode.Children.First(c => c.Name == "GPU.Frame");
            Assert.HasCount(2, gpuFrame.Children);
        }
        finally
        {
            EngineProfiler.StopCapture();
            if (File.Exists(tracePath))
            {
                File.Delete(tracePath);
            }
        }
    }

    [TestMethod]
    public void FileCapture_BuildForFrame_FiltersByLogicalFrameIndex()
    {
        var tracePath = Path.Combine(Path.GetTempPath(), $"ghost_prof_frameidx_{Guid.NewGuid():N}.gprof");
        try
        {
            Assert.IsTrue(EngineProfiler.StartFileCapture(tracePath).IsSuccess);

            EngineProfiler.BeginFrame(100);
            using (EngineProfiler.Scope("MainWork100"))
            {
                Thread.Sleep(2);
            }
            EngineProfiler.EndFrame();

            var t100End = System.Diagnostics.Stopwatch.GetTimestamp();

            EngineProfiler.BeginFrame(101);
            using (EngineProfiler.Scope("MainWork101"))
            {
                Thread.Sleep(2);
            }
            // Simulate pipelined render thread work for frame 100 executing during main thread frame 101.
            var renderThreadDone = new ManualResetEventSlim(false);
            var renderThread = new Thread(() =>
            {
                Thread.CurrentThread.Name = "Graphics Render Thread";
                EngineProfiler.SetThreadLogicalFrame(100);
                using (EngineProfiler.Scope("RenderThread.Frame"))
                {
                    using (EngineProfiler.Scope("RenderWork100"))
                    {
                        Thread.Sleep(1);
                    }
                }
                EngineProfiler.SetThreadLogicalFrame(101);
                using (EngineProfiler.Scope("RenderThread.Frame"))
                {
                    using (EngineProfiler.Scope("RenderWork101"))
                    {
                        Thread.Sleep(1);
                    }
                }
                EngineProfiler.ClearThreadLogicalFrame();
                renderThreadDone.Set();
            });
            renderThread.Start();
            renderThreadDone.Wait();
            EngineProfiler.EndFrame();

            var t101End = System.Diagnostics.Stopwatch.GetTimestamp();
            EngineProfiler.BeginFrame(102);
            var gpu100Samples = new GpuScopeSample[]
            {
                new GpuScopeSample { Name = "GPU.Frame", StartTick = t100End + 100, EndTick = t101End + 200, Depth = 0 },
                new GpuScopeSample { Name = "DrawFrame100", StartTick = t100End + 100, EndTick = t101End + 200, Depth = 1 },
            };
            EngineProfiler.RecordGpuScopes(-100, "GPU Graphics", 100UL, gpu100Samples);

            var gpu101Samples = new GpuScopeSample[]
            {
                new GpuScopeSample { Name = "GPU.Frame", StartTick = t101End + 300, EndTick = t101End + 600, Depth = 0 },
                new GpuScopeSample { Name = "DrawFrame101", StartTick = t101End + 300, EndTick = t101End + 600, Depth = 1 },
            };
            EngineProfiler.RecordGpuScopes(-100, "GPU Graphics", 101UL, gpu101Samples);
            EngineProfiler.EndFrame();

            Assert.IsTrue(EngineProfiler.WaitForQueueDrain(3000));
            EngineProfiler.StopCapture();

            var session = new ProfilerTraceSession();
            Assert.IsTrue(session.LoadFromFile(tracePath).IsSuccess);
            Assert.HasCount(3, session.Frames);

            var tree100 = CallTreeBuilder.BuildForFrame(session, session.Frames[0], CallTreeMode.Raw);
            var render100 = tree100.FirstOrDefault(n => n.Name == "Graphics Render Thread");
            Assert.IsNotNull(render100);
            Assert.HasCount(1, render100.Children);
            Assert.AreEqual("RenderWork100", render100.Children[0].Children[0].Name);

            var gpu100 = tree100.FirstOrDefault(n => n.Name == "GPU Graphics");
            Assert.IsNotNull(gpu100);
            Assert.HasCount(1, gpu100.Children);
            Assert.AreEqual("DrawFrame100", gpu100.Children[0].Children[0].Name);

            var tree101 = CallTreeBuilder.BuildForFrame(session, session.Frames[1], CallTreeMode.Raw);
            var render101 = tree101.FirstOrDefault(n => n.Name == "Graphics Render Thread");
            Assert.IsNotNull(render101);
            Assert.HasCount(1, render101.Children);
            Assert.AreEqual("RenderWork101", render101.Children[0].Children[0].Name);

            var gpu101 = tree101.FirstOrDefault(n => n.Name == "GPU Graphics");
            Assert.IsNotNull(gpu101);
            Assert.HasCount(1, gpu101.Children);
            Assert.AreEqual("DrawFrame101", gpu101.Children[0].Children[0].Name);
        }
        finally
        {
            EngineProfiler.StopCapture();
            if (File.Exists(tracePath))
            {
                File.Delete(tracePath);
            }
        }
    }

    [TestMethod]
    public void PipeStreaming_BidirectionalRenderGraphRequest_DeliversRegistryAndSnapshot()
    {
        var pipeName = $"GhostEngine.Profiler.RGTest.{Guid.NewGuid():N}";
        var session = new ProfilerTraceSession();
        using var server = new ProfilerConnectionService(session);
        var registryReady = new ManualResetEventSlim(false);
        var snapshotReceived = new ManualResetEventSlim(false);

        server.RenderGraphRegistryUpdated += () =>
        {
            lock (session.SyncLock)
            {
                if (session.ActiveRenderGraphs.Any(g => g.Id == 777 && g.Name == "TestViewGraph"))
                {
                    registryReady.Set();
                }
            }
        };
        server.RenderGraphCaptured += _ => snapshotReceived.Set();

        try
        {
            server.StartListening(pipeName);
            EngineProfiler.RegisterRenderGraph(777, "TestViewGraph");
            Assert.IsTrue(EngineProfiler.StartPipeStreaming(pipeName).IsSuccess);

            Assert.IsTrue(registryReady.Wait(5000), "Expected RenderGraph registry packet over pipe.");
            Assert.IsTrue(server.RequestRenderGraphCapture(777).IsSuccess);

            var deadline = Environment.TickCount64 + 3000;
            var consumed = false;
            while (Environment.TickCount64 < deadline)
            {
                if (EngineProfiler.TryConsumeRenderGraphCapture(777))
                {
                    consumed = true;
                    break;
                }
                Thread.Sleep(10);
            }

            Assert.IsTrue(consumed, "Expected EngineProfiler to receive RequestRenderGraphCapture command.");

            EngineProfiler.SubmitRenderGraphSnapshot(new RenderGraphSnapshot
            {
                GraphId = 777,
                GraphName = "TestViewGraph",
                FrameIndex = 42,
                ViewportWidth = 1280,
                ViewportHeight = 720,
                TotalHeapSize = 4096,
                SizeWithoutAliasing = 8192,
                Passes = new[]
                {
                    new RenderGraphPassSnapshot { Index = 0, NativePassIndex = -1, Name = "DepthPass", Kind = RGPassKind.Raster, ResourceReads = Array.Empty<int>(), ResourceWrites = Array.Empty<int>(), ResourceCreates = Array.Empty<int>() }
                },
            });

            Assert.IsTrue(snapshotReceived.Wait(5000), "Expected RenderGraphSnapshot to arrive on ProfilerConnectionService.");
            Assert.HasCount(1, session.RenderGraphSnapshots);
            Assert.AreEqual("TestViewGraph", session.RenderGraphSnapshots[0].GraphName);
            Assert.AreEqual(42UL, session.RenderGraphSnapshots[0].FrameIndex);
        }
        finally
        {
            EngineProfiler.UnregisterRenderGraph(777);
            EngineProfiler.StopCapture();
            server.Stop();
        }
    }

    [TestMethod]
    public void SaveToFile_SelectiveGprofSections_WritesOnlySelectedData()
    {
        var allPath = Path.Combine(Path.GetTempPath(), $"ghost_all_{Guid.NewGuid():N}.gprof");
        var rgOnlyPath = Path.Combine(Path.GetTempPath(), $"ghost_rg_{Guid.NewGuid():N}.gprof");
        var tlOnlyPath = Path.Combine(Path.GetTempPath(), $"ghost_tl_{Guid.NewGuid():N}.gprof");
        try
        {
            var session = new ProfilerTraceSession();
            session.Reset(System.Diagnostics.Stopwatch.Frequency, 1234, "UnitTestProc");

            Assert.IsTrue(EngineProfiler.StartFileCapture(allPath).IsSuccess);
            EngineProfiler.BeginFrame(5);
            using (EngineProfiler.Scope("SampleTimelineWork"))
            {
                Thread.Sleep(2);
            }
            EngineProfiler.EndFrame();
            EngineProfiler.SubmitRenderGraphSnapshot(new RenderGraphSnapshot
            {
                GraphId = 1,
                GraphName = "View 0",
                FrameIndex = 5,
                ViewportWidth = 1920,
                ViewportHeight = 1080,
                TotalHeapSize = 1024 * 1024,
                SizeWithoutAliasing = 2048 * 1024,
            });
            Assert.IsTrue(EngineProfiler.WaitForQueueDrain(3000));
            EngineProfiler.StopCapture();

            Assert.IsTrue(session.LoadFromFile(allPath).IsSuccess);
            Assert.HasCount(1, session.Frames);
            Assert.HasCount(1, session.RenderGraphSnapshots);

            Assert.IsTrue(session.SaveToFile(rgOnlyPath, GprofExportSections.RenderGraph).IsSuccess);
            Assert.IsTrue(session.SaveToFile(tlOnlyPath, GprofExportSections.Timeline).IsSuccess);

            var rgLoaded = new ProfilerTraceSession();
            Assert.IsTrue(rgLoaded.LoadFromFile(rgOnlyPath).IsSuccess);
            Assert.HasCount(0, rgLoaded.Frames);
            Assert.HasCount(0, rgLoaded.Tracks);
            Assert.HasCount(1, rgLoaded.RenderGraphSnapshots);

            var tlLoaded = new ProfilerTraceSession();
            Assert.IsTrue(tlLoaded.LoadFromFile(tlOnlyPath).IsSuccess);
            Assert.HasCount(1, tlLoaded.Frames);
            Assert.HasCount(0, tlLoaded.RenderGraphSnapshots);

            Assert.IsLessThan(new FileInfo(allPath).Length, new FileInfo(rgOnlyPath).Length);
        }
        finally
        {
            EngineProfiler.StopCapture();
            if (File.Exists(allPath)) File.Delete(allPath);
            if (File.Exists(rgOnlyPath)) File.Delete(rgOnlyPath);
            if (File.Exists(tlOnlyPath)) File.Delete(tlOnlyPath);
        }
    }
#endif
}

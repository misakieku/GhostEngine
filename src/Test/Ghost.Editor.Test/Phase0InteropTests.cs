using Ghost.Core;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Systems;
using Ghost.Entities;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class Phase0InteropTests
{
    [DllImport("kernel32", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [TestMethod]
    public void D3D12SharedTextureAndFence_CreateExportAndCleanupCleanly()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041, 0))
        {
            return;
        }

        ulong detectedLuid;
        using (var probeEngine = D3D12GraphicsEngineFactory.Create(new GraphicsEngineDesc(), enableDebugLayer: true))
        {
            detectedLuid = probeEngine.Device.AdapterLuid;
            Assert.AreNotEqual(0UL, detectedLuid, "Expected non-zero DXGI adapter LUID.");
        }

        using var engine = D3D12GraphicsEngineFactory.Create(new GraphicsEngineDesc { PreferredAdapterLuid = detectedLuid }, enableDebugLayer: true);
        Assert.AreEqual(detectedLuid, engine.Device.AdapterLuid, "PreferredAdapterLuid should select the matching D3D12 adapter.");

        nint textureNtHandle = 0;
        nint fenceNtHandle = 0;
        IFence? sharedFence = null;
        var sharedTex = Handle<GPUTexture>.Invalid;

        try
        {
            var texDesc = new TextureDesc
            {
                Width = 256,
                Height = 256,
                Slice = 1,
                MipLevels = 1,
                Dimension = TextureDimension.Texture2D,
                Format = TextureFormat.B8G8R8A8_UNorm,
                Usage = TextureUsage.RenderTarget | TextureUsage.ShaderResource,
            };

            sharedTex = engine.ResourceAllocator.CreateSharedTexture(in texDesc, out textureNtHandle, "TestSharedViewport");
            Assert.IsTrue(sharedTex.IsValid, "Shared texture handle should be valid.");
            Assert.AreNotEqual(0, textureNtHandle, "Shared texture NT handle should be non-zero.");

            sharedFence = engine.CreateSharedFence(0, out fenceNtHandle);
            Assert.IsTrue(sharedFence.IsShared, "Shared fence should report IsShared = true.");
            Assert.AreNotEqual(0, fenceNtHandle, "Shared fence NT handle should be non-zero.");

            engine.Device.GraphicsQueue.Signal(sharedFence, 1);
            sharedFence.WaitForValue(1);
            Assert.AreEqual(1UL, sharedFence.CompletedValue);
        }
        finally
        {
            if (textureNtHandle != 0)
            {
                Assert.IsTrue(CloseHandle(textureNtHandle), "Closing shared texture NT handle failed.");
            }

            if (fenceNtHandle != 0)
            {
                Assert.IsTrue(CloseHandle(fenceNtHandle), "Closing shared fence NT handle failed.");
            }

            if (sharedTex.IsValid)
            {
                engine.ResourceDatabase.ReleaseResource(sharedTex.AsResource());
            }

            sharedFence?.Dispose();
        }
    }

    [TestMethod]
    public void EditorCameraController_UpdatesFromDecoupledViewportInputState()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 1024 });
        using var world = World.Create(scheduler, 64);

        var inputState = new EditorViewportInputState
        {
            IsHovered = true,
            IsFocused = true,
            InputFrame = new ViewportInputFrame
            {
                IsRightDown = true,
                MoveForward = true,
                PointerDelta = new Vector2(10.0f, -5.0f),
                MouseWheel = 1.0f,
            },
        };

        var controller = new EditorCameraControllerSystem(inputState);
        ISystem system = controller;
        var initApi = new SystemAPI { World = world };
        system.Initialize(in initApi);

        var initialCam = world.EntityManager.GetOrCreateSingleton(EditorCamera.Default);
        var time = new TimeData { FrameIndex = 1, DeltaTime = 0.016f, ElapsedTime = 0.016f };
        var updateApi = new SystemUpdateAPI { Time = time, World = world };
        system.Update(in updateApi);

        var updatedCam = world.EntityManager.GetSingleton<EditorCamera>();
        Assert.IsTrue(inputState.IsNavigating);
        Assert.AreNotEqual(initialCam.yaw, updatedCam.yaw);
        Assert.AreNotEqual(initialCam.pitch, updatedCam.pitch);
        Assert.IsGreaterThan(initialCam.moveSpeed, updatedCam.moveSpeed);
        Assert.IsGreaterThan(0.001f, math.length(updatedCam.position - initialCam.position));

        system.Cleanup(in initApi);
    }
}

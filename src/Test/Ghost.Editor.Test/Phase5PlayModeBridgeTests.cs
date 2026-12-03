using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Engine.PlayMode;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class Phase5PlayModeBridgeTests
{
    [TestMethod]
    public async Task PlayModePipeCodec_RoundTripsAllMessageTypes()
    {
        using var ms = new MemoryStream();

        await PlayModePipeCodec.WriteReadyAsync(ms, 4242);
        await PlayModePipeCodec.WriteLogAsync(ms, LogLevel.Warning, "hello warning", "at Foo.Bar()");
        await PlayModePipeCodec.WriteLogAsync(ms, LogLevel.Info, "no stack", null);
        await PlayModePipeCodec.WriteStopAsync(ms);
        var assetGuid = Guid.NewGuid();
        await PlayModePipeCodec.WriteAssetReimportedAsync(ms, assetGuid);
        await PlayModePipeCodec.WriteExitingAsync(ms, 7);

        ms.Position = 0;

        var m1 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m1);
        Assert.AreEqual(PlayModeMessageType.Ready, m1.Value.Type);
        Assert.AreEqual(4242, m1.Value.ProcessId);

        var m2 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m2);
        Assert.AreEqual(PlayModeMessageType.Log, m2.Value.Type);
        Assert.AreEqual(LogLevel.Warning, m2.Value.LogLevel);
        Assert.AreEqual("hello warning", m2.Value.Text);
        Assert.AreEqual("at Foo.Bar()", m2.Value.StackTrace);

        var m3 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m3);
        Assert.AreEqual(PlayModeMessageType.Log, m3.Value.Type);
        Assert.AreEqual(LogLevel.Info, m3.Value.LogLevel);
        Assert.AreEqual("no stack", m3.Value.Text);
        Assert.IsNull(m3.Value.StackTrace);

        var m4 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m4);
        Assert.AreEqual(PlayModeMessageType.Stop, m4.Value.Type);

        var m5 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m5);
        Assert.AreEqual(PlayModeMessageType.AssetReimported, m5.Value.Type);
        Assert.AreEqual(assetGuid, m5.Value.AssetGuid);

        var m6 = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNotNull(m6);
        Assert.AreEqual(PlayModeMessageType.Exiting, m6.Value.Type);
        Assert.AreEqual(7, m6.Value.ExitCode);

        var eof = await PlayModePipeCodec.TryReadMessageAsync(ms);
        Assert.IsNull(eof);
    }

#if DEBUG || GHOST_EDITOR
    [TestMethod]
    public void EditorPlayBridge_ParseCommandLineArgs_ParsesPipeName()
    {
        var args = new[] { "Test.exe", "--editor-pipe", "GhostStudio.Play.123" };
        EditorPlayBridge.ParseCommandLineArgs(args, out var pipeName);

        Assert.AreEqual("GhostStudio.Play.123", pipeName);
    }

    [TestMethod]
    public async Task EditorPlayBridge_StreamsLogsAndHandlesStopOverRealNamedPipe()
    {
        var pipeName = "GhostStudio.Test." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var stopSignaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reimportedGuid = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expectedGuid = Guid.NewGuid();

        var acceptTask = server.WaitForConnectionAsync();
        using var bridge = EditorPlayBridge.TryConnect(
            pipeName,
            onStopRequested: () => stopSignaled.TrySetResult(),
            onAssetReimported: g => reimportedGuid.TrySetResult(g),
            connectTimeoutMs: 2000);

        Assert.IsNotNull(bridge, "EditorPlayBridge should connect to live NamedPipeServerStream.");
        await acceptTask.WaitAsync(TimeSpan.FromSeconds(2));

        var marker = $"PlayBridgeMarker_{Guid.NewGuid():N}";
        Logger.Warning(marker);

        var receivedReady = false;
        var receivedLog = false;
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!receivedReady || !receivedLog)
        {
            var msg = await PlayModePipeCodec.TryReadMessageAsync(server, readCts.Token);
            Assert.IsNotNull(msg, "Pipe closed before receiving Ready and Log messages.");
            if (msg.Value.Type == PlayModeMessageType.Ready)
            {
                Assert.AreEqual(Environment.ProcessId, msg.Value.ProcessId);
                receivedReady = true;
            }
            else if (msg.Value.Type == PlayModeMessageType.Log && msg.Value.Text == marker)
            {
                Assert.AreEqual(LogLevel.Warning, msg.Value.LogLevel);
                receivedLog = true;
            }
        }

        await PlayModePipeCodec.WriteAssetReimportedAsync(server, expectedGuid);
        var gotGuid = await reimportedGuid.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(expectedGuid, gotGuid);

        await PlayModePipeCodec.WriteStopAsync(server);
        await stopSignaled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
#endif

    [TestMethod]
    public async Task PlayModeService_StopWhenIdle_RemainsStopped()
    {
        using var service = new PlayModeService();
        await service.StopPlayAsync();
        Assert.AreEqual(PlayModeState.Stopped, service.State);
        Assert.IsFalse(service.IsActive);
    }
}

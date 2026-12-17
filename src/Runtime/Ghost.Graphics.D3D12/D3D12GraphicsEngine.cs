using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using System.Runtime.CompilerServices;

namespace Ghost.Graphics.D3D12;

public static class D3D12GraphicsEngineFactory
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IGraphicsEngine Create(GraphicsEngineDesc desc, bool enableDebugLayer = false)
    {
        return new D3D12GraphicsEngine(desc, enableDebugLayer);
    }
}

internal sealed class D3D12GraphicsEngine : IGraphicsEngine
{
    private readonly struct CommandBufferReturnEntry
    {
        public readonly ICommandBuffer commandBuffer;
        public readonly ulong returnFrame;

        public CommandBufferReturnEntry(ICommandBuffer commandBuffer, ulong returnFrame)
        {
            this.commandBuffer = commandBuffer;
            this.returnFrame = returnFrame;
        }
    }

    private readonly GraphicsEngineDesc _desc;

    private readonly D3D12DebugLayer? _debugLayer;
    private readonly D3D12RenderDevice _device;
    private readonly D3D12DescriptorAllocator _descriptorAllocator;
    private readonly D3D12ResourceDatabase _resourceDatabase;
    private readonly D3D12PipelineLibrary _pipelineLibrary;
    private readonly D3D12ResourceAllocator _resourceAllocator;

    private readonly Stack<ICommandBuffer>[] _commandBufferPool;
    private readonly Queue<CommandBufferReturnEntry> _commandBufferReturnQueue;

    private ulong _cpuFrame;
    private bool _disposed;

    public IRenderDevice Device => _device;
    public IPipelineLibrary PipelineLibrary => _pipelineLibrary;
    public IResourceDatabase ResourceDatabase => _resourceDatabase;
    public IResourceAllocator ResourceAllocator => _resourceAllocator;

    public D3D12GraphicsEngine(GraphicsEngineDesc desc, bool enableDebugLayer = false)
    {
        _desc = desc;

        _debugLayer = enableDebugLayer ? new D3D12DebugLayer() : null;
        _device = new D3D12RenderDevice(desc.PreferredAdapterLuid);
        _descriptorAllocator = new D3D12DescriptorAllocator(_device);

        _resourceDatabase = new D3D12ResourceDatabase(_device, _descriptorAllocator);
        _device.BindResourceDatabase(_resourceDatabase);
        _pipelineLibrary = new D3D12PipelineLibrary(_device, desc.PipelineLibraryPath);
        _resourceAllocator = new D3D12ResourceAllocator(_device, _descriptorAllocator, _resourceDatabase, _pipelineLibrary);

        _commandBufferPool = new Stack<ICommandBuffer>[3];
        _commandBufferReturnQueue = new Queue<CommandBufferReturnEntry>(4);

        _debugLayer?.ConfigureDeviceFilters(_device);
        for (var i = 0; i < 3; i++)
        {
            _commandBufferPool[i] = new Stack<ICommandBuffer>(4);
        }
    }

    public ICommandAllocator CreateCommandAllocator(CommandBufferType type = CommandBufferType.Graphics)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12CommandAllocator(_device, type);
    }

    public ICommandBuffer CreateCommandBuffer(CommandBufferType type = CommandBufferType.Graphics)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12CommandBuffer(_device, _pipelineLibrary, _resourceDatabase, _resourceAllocator, _descriptorAllocator, type);
    }

    public ICommandBuffer GetPooledCommandBuffer(CommandBufferType type = CommandBufferType.Graphics)
    {
        Logger.DebugAssert(!_disposed);

        if (_commandBufferPool[(int)type].TryPop(out var cmd))
        {
            return cmd;
        }

        return CreateCommandBuffer(type);
    }

    public void ReturnPooledCommandBuffer(ICommandBuffer commandBuffer)
    {
        Logger.DebugAssert(!_disposed);
        if (commandBuffer.State.IsRecording)
        {
            commandBuffer.Dispose();
            return;
        }

        _commandBufferReturnQueue.Enqueue(new CommandBufferReturnEntry(commandBuffer, _cpuFrame));
    }

    public ISwapChain CreateSwapChain(SwapChainDesc desc, uint frameBufferCount)
    {
        Logger.DebugAssert(!_disposed);
        return new DXGISwapChain(_resourceDatabase, _descriptorAllocator, _device, desc, frameBufferCount);
    }

    public IFence CreateFence(ulong initialValue = 0)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12Fence(_device, initialValue);
    }

    public IFence CreateSharedFence(ulong initialValue, out nint sharedNtHandle)
    {
        Logger.DebugAssert(!_disposed);
        var fence = new D3D12Fence(_device, initialValue, shared: true);
        try
        {
            sharedNtHandle = fence.ExportSharedHandle(_device);
            return fence;
        }
        catch
        {
            fence.Dispose();
            throw;
        }
    }

    public IGpuQueryHeap CreateTimestampQueryHeap(uint count)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12TimestampQueryHeap(_device, count);
    }

    public ICommandSignature CreateCommandSignature(scoped in CommandSignatureDesc desc, Key128<PipelineState> pipelineKey)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12CommandSignature(_device, _pipelineLibrary, in desc, pipelineKey);
    }

    public unsafe IWorkGraphProgram CreateWorkGraphProgram(ReadOnlySpan<byte> bytecode, string programName)
    {
        Logger.DebugAssert(!_disposed);
        return new D3D12WorkGraphProgram(_device, _resourceDatabase, _resourceAllocator, _pipelineLibrary.DefaultRootSignature, bytecode, programName);
    }

    public void BeginFrame(ulong cpuFrame)
    {
        Logger.DebugAssert(!_disposed);

        _cpuFrame = cpuFrame;
        _resourceDatabase.BeginFrame(cpuFrame);
        _pipelineLibrary.BeginFrame(cpuFrame);
    }

    public void EndFrame(ulong gpuFrame)
    {
        Logger.DebugAssert(!_disposed);

        _resourceDatabase.EndFrame(gpuFrame);
        _pipelineLibrary.EndFrame(gpuFrame);

        while (_commandBufferReturnQueue.TryPeek(out var entry) && entry.returnFrame < gpuFrame)
        {
            _commandBufferPool[(int)entry.commandBuffer.Type].Push(entry.commandBuffer);
            _commandBufferReturnQueue.Dequeue();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        while (_commandBufferReturnQueue.TryDequeue(out var entry))
        {
            entry.commandBuffer.Dispose();
        }

        foreach (var stack in _commandBufferPool)
        {
            foreach (var cmd in stack)
            {
                cmd.Dispose();
            }
        }

        _resourceDatabase.ReleaseAllResourcesImmediately();

        _resourceAllocator.Dispose();
        _pipelineLibrary.Dispose();
        _resourceDatabase.Dispose();

        _descriptorAllocator.Dispose();
        _device.Dispose();
        _debugLayer?.Dispose();

        _disposed = true;
    }
}

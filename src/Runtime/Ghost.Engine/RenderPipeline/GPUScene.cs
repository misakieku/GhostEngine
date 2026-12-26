using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe class GPUScene : IDisposable
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct InstanceData
    {
        public float4x4 localToWorld;
        public uint meshBuffer;
        public uint materialPaletteIndex;  // index into PaletteOffsetBuffer (from MaterialPaletteStore)
        public uint pickingEntityId;
        public uint renderingLayerMask;
        public uint shadowCastingMode;
        public uint skinInstanceIndex;     // 0xFFFFFFFF = static mesh, else index into SkinInstanceBuffer
        public uint instanceFlags;
        public uint _pad;
    }

    internal struct ActiveIndexPatch
    {
        public uint denseIndex;
        public uint sparseId;
    }

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly Lock _lock = new();

    private Handle<GPUBuffer> _sceneBuffer;
    private Handle<GPUBuffer> _activeIndicesBuffer;
    private readonly InstanceChunkManager _instanceChunkManager;

    private uint _sparseCount;
    private uint _sparseCapacity;
    private uint _liveCount;
    private uint _denseCapacity;

    private UnsafeList<uint> _freeIndices;
    private UnsafeList<uint> _sparseToDense;
    private UnsafeList<uint> _denseToSparse;
    private UnsafeList<uint> _dirtyDenseIndices;
    private UnsafeList<byte> _dirtyDenseMarks;

    private bool _disposed;

    public Handle<GPUBuffer> SceneBuffer => _sceneBuffer;
    public Handle<GPUBuffer> ActiveIndicesBuffer => _activeIndicesBuffer;
    public Handle<GPUBuffer> InstanceChunksBuffer => _instanceChunkManager.ChunksBuffer;
    public Handle<GPUBuffer> ChunkInstanceIndicesBuffer => _instanceChunkManager.ChunkInstanceIndicesBuffer;
    public uint InstanceCount => Volatile.Read(ref _liveCount);
    public uint SparseCount => Volatile.Read(ref _sparseCount);
    public uint InstanceChunkCount => _instanceChunkManager.ChunkCount;

    public uint SceneBufferSrvIndex => _resourceDatabase.GetBindlessIndex(_sceneBuffer.AsResource());
    public uint ActiveIndicesBufferSrvIndex => _resourceDatabase.GetBindlessIndex(_activeIndicesBuffer.AsResource());
    public uint InstanceChunksBufferSrvIndex => _instanceChunkManager.ChunksBufferSrvIndex;
    public uint ChunkInstanceIndicesBufferSrvIndex => _instanceChunkManager.ChunkInstanceIndicesBufferSrvIndex;

    internal GPUScene(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint initialCount)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;

        var capacity = Math.Max(initialCount, 64u);

        var sceneDesc = new BufferDesc
        {
            Size = capacity * (ulong)sizeof(InstanceData),
            Stride = (uint)sizeof(InstanceData),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };

        _sceneBuffer = _resourceAllocator.CreateBuffer(in sceneDesc, "SceneBuffer");
        Logger.DebugAssert(_sceneBuffer.IsValid, "Failed to create GPUScene buffer.");

        var activeIndicesDesc = new BufferDesc
        {
            Size = capacity * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };

        _activeIndicesBuffer = _resourceAllocator.CreateBuffer(in activeIndicesDesc, "ActiveInstanceIndicesBuffer");
        Logger.DebugAssert(_activeIndicesBuffer.IsValid, "Failed to create GPUScene active indices buffer.");

        _sparseCapacity = capacity;
        _denseCapacity = capacity;

        _freeIndices = new UnsafeList<uint>(64, AllocationHandle.Persistent);
        _sparseToDense = new UnsafeList<uint>((int)capacity, AllocationHandle.Persistent);
        _denseToSparse = new UnsafeList<uint>((int)capacity, AllocationHandle.Persistent);
        _dirtyDenseIndices = new UnsafeList<uint>(64, AllocationHandle.Persistent);
        _dirtyDenseMarks = new UnsafeList<byte>((int)capacity, AllocationHandle.Persistent);

        _instanceChunkManager = new InstanceChunkManager(resourceAllocator, resourceDatabase, capacity);
    }

    ~GPUScene()
    {
        Dispose();
    }

    public void ResizeIfNeeded(ICommandBuffer cmd, uint requiredSparseCount = uint.MaxValue, uint requiredLiveCount = uint.MaxValue)
    {
        uint neededSparse;
        uint neededDense;
        lock (_lock)
        {
            neededSparse = requiredSparseCount != uint.MaxValue ? Math.Max(requiredSparseCount, _sparseCount) : _sparseCount;
            neededDense = requiredLiveCount != uint.MaxValue ? Math.Max(requiredLiveCount, _liveCount) : _liveCount;
        }

        if (neededSparse > _sparseCapacity)
        {
            var newSparseCapacity = Math.Max(_sparseCapacity * 2, neededSparse);
            var newSceneDesc = new BufferDesc
            {
                Size = newSparseCapacity * (ulong)sizeof(InstanceData),
                Stride = (uint)sizeof(InstanceData),
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
                HeapType = HeapType.Default,
            };

            var newSceneBuffer = _resourceAllocator.CreateBuffer(in newSceneDesc, "SceneBuffer_Resized");
            Logger.DebugAssert(newSceneBuffer.IsValid);

            if (_sparseCapacity > 0)
            {
                cmd.CopyBuffer(newSceneBuffer, _sceneBuffer, 0, 0, _sparseCapacity * (ulong)sizeof(InstanceData));
            }

            _resourceDatabase.ReleaseResource(_sceneBuffer.AsResource());
            _sceneBuffer = newSceneBuffer;
            _sparseCapacity = newSparseCapacity;
        }

        if (neededDense > _denseCapacity)
        {
            var newDenseCapacity = Math.Max(_denseCapacity * 2, neededDense);
            var newActiveDesc = new BufferDesc
            {
                Size = newDenseCapacity * sizeof(uint),
                Stride = sizeof(uint),
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource,
                HeapType = HeapType.Default,
            };

            var newActiveBuffer = _resourceAllocator.CreateBuffer(in newActiveDesc, "ActiveInstanceIndicesBuffer_Resized");
            Logger.DebugAssert(newActiveBuffer.IsValid);

            if (_denseCapacity > 0)
            {
                cmd.CopyBuffer(newActiveBuffer, _activeIndicesBuffer, 0, 0, _denseCapacity * sizeof(uint));
            }

            _resourceDatabase.ReleaseResource(_activeIndicesBuffer.AsResource());
            _activeIndicesBuffer = newActiveBuffer;
            _denseCapacity = newDenseCapacity;
        }
    }

    public uint AddInstance()
    {
        lock (_lock)
        {
            uint sparseId;
            if (_freeIndices.Count > 0)
            {
                var lastFree = _freeIndices.Count - 1;
                sparseId = _freeIndices[lastFree];
                _freeIndices.UnsafeSetCount(lastFree);
            }
            else
            {
                sparseId = _sparseCount++;
            }

            EnsureSparseCapacity((int)sparseId + 1);

            var denseIdx = _liveCount++;
            EnsureDenseCapacity((int)denseIdx + 1);

            _denseToSparse[(int)denseIdx] = sparseId;
            _sparseToDense[(int)sparseId] = denseIdx;
            MarkDenseDirty(denseIdx);

            return sparseId;
        }
    }

    public bool RemoveInstance(uint sparseId)
    {
        lock (_lock)
        {
            if (sparseId >= _sparseCount || (int)sparseId >= _sparseToDense.Count)
            {
                return false;
            }

            var denseIdx = _sparseToDense[(int)sparseId];
            if (denseIdx == uint.MaxValue)
            {
                return false;
            }

            var lastDenseIdx = --_liveCount;
            if (denseIdx != lastDenseIdx)
            {
                var lastSparseId = _denseToSparse[(int)lastDenseIdx];
                _denseToSparse[(int)denseIdx] = lastSparseId;
                _sparseToDense[(int)lastSparseId] = denseIdx;
                MarkDenseDirty(denseIdx);
            }

            _sparseToDense[(int)sparseId] = uint.MaxValue;
            _freeIndices.Add(sparseId);
            return true;
        }
    }

    internal void UpsertInstanceBounds(uint sparseId, in float4x4 localToWorld, in float3 localBoundsMin, in float3 localBoundsMax, uint renderingLayerMask, uint shadowCastingMode)
    {
        _instanceChunkManager.UpsertInstance(sparseId, in localToWorld, in localBoundsMin, in localBoundsMax, renderingLayerMask, shadowCastingMode);
    }

    internal void RemoveInstanceFromChunks(uint sparseId)
    {
        _instanceChunkManager.RemoveInstance(sparseId);
    }

    internal void FlushInstanceChunks(ICommandBuffer cmd, ResourceManager resourceManager)
    {
        _instanceChunkManager.FlushDirtyChunks(cmd, resourceManager);
    }

    internal void FlushActiveIndexPatches(ref UnsafeList<ActiveIndexPatch> outPatches, out uint liveCount, out uint sparseCount)
    {
        lock (_lock)
        {
            liveCount = _liveCount;
            sparseCount = _sparseCount;

            for (var i = 0; i < _dirtyDenseIndices.Count; i++)
            {
                var denseIdx = _dirtyDenseIndices[i];
                _dirtyDenseMarks[(int)denseIdx] = 0;

                if (denseIdx < _liveCount)
                {
                    outPatches.Add(new ActiveIndexPatch
                    {
                        denseIndex = denseIdx,
                        sparseId = _denseToSparse[(int)denseIdx]
                    });
                }
            }

            _dirtyDenseIndices.Clear();
        }
    }

    private void EnsureSparseCapacity(int requiredCount)
    {
        if (requiredCount > _sparseToDense.Capacity)
        {
            _sparseToDense.Resize(Math.Max(requiredCount, _sparseToDense.Capacity * 2));
        }

        if (requiredCount > _sparseToDense.Count)
        {
            var oldCount = _sparseToDense.Count;
            _sparseToDense.UnsafeSetCount(requiredCount);
            _sparseToDense.AsSpan().Slice(oldCount, requiredCount - oldCount).Fill(uint.MaxValue);
        }
    }

    private void EnsureDenseCapacity(int requiredCount)
    {
        if (requiredCount > _denseToSparse.Capacity)
        {
            _denseToSparse.Resize(Math.Max(requiredCount, _denseToSparse.Capacity * 2));
        }

        if (requiredCount > _denseToSparse.Count)
        {
            _denseToSparse.UnsafeSetCount(requiredCount);
        }

        if (requiredCount > _dirtyDenseMarks.Capacity)
        {
            _dirtyDenseMarks.Resize(Math.Max(requiredCount, _dirtyDenseMarks.Capacity * 2));
        }

        if (requiredCount > _dirtyDenseMarks.Count)
        {
            var oldCount = _dirtyDenseMarks.Count;
            _dirtyDenseMarks.UnsafeSetCount(requiredCount);
            _dirtyDenseMarks.AsSpan().Slice(oldCount, requiredCount - oldCount).Clear();
        }
    }

    private void MarkDenseDirty(uint denseIdx)
    {
        if (_dirtyDenseMarks[(int)denseIdx] == 0)
        {
            _dirtyDenseMarks[(int)denseIdx] = 1;
            _dirtyDenseIndices.Add(denseIdx);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _resourceDatabase.ReleaseResource(_sceneBuffer.AsResource());
        _resourceDatabase.ReleaseResource(_activeIndicesBuffer.AsResource());

        _freeIndices.Dispose();
        _sparseToDense.Dispose();
        _denseToSparse.Dispose();
        _dirtyDenseIndices.Dispose();
        _dirtyDenseMarks.Dispose();
        _instanceChunkManager.Dispose();

        _disposed = true;
        GC.SuppressFinalize(this);
    }
}

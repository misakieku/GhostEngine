using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Engine.Components;
using Ghost.Entities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Animation;

internal readonly struct WorldEntityKey : IEquatable<WorldEntityKey>
{
    public readonly int worldId;
    public readonly Entity entity;

    public WorldEntityKey(int worldId, Entity entity)
    {
        this.worldId = worldId;
        this.entity = entity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(WorldEntityKey other) => worldId == other.worldId && entity == other.entity;

    public override bool Equals(object? obj) => obj is WorldEntityKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(worldId, entity);
}

/// <summary>
/// Unmanaged per-entity runtime state owned by <see cref="AnimationService"/>:
/// inertialization history, cached model-space bone matrices, action overlay slots, and typed parameter store.
/// </summary>
internal unsafe struct AnimatorRuntimeSlot : IDisposable
{
    public InertializationBuffer inertialization;
    public UnsafeArray<float3x4> modelMatrices;
    public UnsafeHashMap<ulong, float4> parameters;
    public UnsafeList<SpringBoneState> springBones;
    public ProceduralIKRuntimeState ikState;
    public UnsafeArray<ActionSlotState> actionSlots;
    public int actionSlotCount;

    public Handle<IAnimController> controller;
    public Handle<IAnimPostProcessor> postProcessor;
    public Handle<AnimationClip> lastClip;
    public float prevClipTime;
    public float3 rootDeltaPosition;
    public quaternion rootDeltaRotation;
    public float accumulatedSkippedDt;
    public int worldId;
    public int boneCount;
    public byte hasModelMatrices;
    public byte hasRootMotion;
    public byte hasLastClipTime;

    public void Initialize(int ownerWorldId, int initialBoneCount, int maxActionSlots)
    {
        worldId = ownerWorldId;
        parameters = new UnsafeHashMap<ulong, float4>(16, AllocationHandle.Persistent);
        actionSlotCount = Math.Max((int)AnimSlotLayer.Count, maxActionSlots);
        actionSlots = new UnsafeArray<ActionSlotState>(actionSlotCount, AllocationHandle.Persistent, AllocationOption.Clear);
        rootDeltaPosition = float3.zero;
        rootDeltaRotation = quaternion.identity;
        EnsureBoneCapacity(initialBoneCount);
    }

    public void EnsureBoneCapacity(int count)
    {
        if (count <= 0 || (boneCount == count && modelMatrices.IsCreated && inertialization.IsCreated))
        {
            return;
        }

        if (modelMatrices.IsCreated)
        {
            modelMatrices.Dispose();
        }
        modelMatrices = new UnsafeArray<float3x4>(count, AllocationHandle.Persistent, AllocationOption.Clear);
        inertialization.Allocate(count, AllocationHandle.Persistent);
        boneCount = count;
        hasModelMatrices = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ActionSlotState* GetActionSlotPtr(AnimatorRuntimeSlot* slot, byte layerIndex)
    {
        if (!slot->actionSlots.IsCreated || layerIndex >= (uint)slot->actionSlotCount)
        {
            return null;
        }
        return (ActionSlotState*)slot->actionSlots.GetUnsafePtr() + layerIndex;
    }

    public void SetParam<T>(AnimParam<T> param, T value) where T : unmanaged
    {
        if (!parameters.IsCreated)
        {
            parameters = new UnsafeHashMap<ulong, float4>(16, AllocationHandle.Persistent);
        }

        parameters[param.Id] = PackParam(value);
    }

    public readonly T GetParam<T>(AnimParam<T> param, T defaultValue = default) where T : unmanaged
    {
        if (!parameters.IsCreated || !parameters.TryGetValue(param.Id, out var packed))
        {
            return defaultValue;
        }
        return UnpackParam<T>(packed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float4 PackParam<T>(T value) where T : unmanaged
    {
#if GHOST_SAFETY_CHECKS
        Logger.DebugAssert(sizeof(T) <= sizeof(float4), $"AnimParam<{typeof(T).Name}> exceeds maximum unmanaged size of {sizeof(float4)} bytes.");
#endif
        if (sizeof(T) > sizeof(float4))
        {
            throw new ArgumentException($"AnimParam<{typeof(T).Name}> size ({sizeof(T)} bytes) exceeds maximum supported parameter size ({sizeof(float4)} bytes).");
        }
        var packed = float4.zero;
        Unsafe.CopyBlockUnaligned(&packed, &value, (uint)sizeof(T));
        return packed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T UnpackParam<T>(float4 packed) where T : unmanaged
    {
#if GHOST_SAFETY_CHECKS
        Logger.DebugAssert(sizeof(T) <= sizeof(float4), $"AnimParam<{typeof(T).Name}> exceeds maximum unmanaged size of {sizeof(float4)} bytes.");
#endif
        T value = default;
        var size = Math.Min(sizeof(T), sizeof(float4));
        Unsafe.CopyBlockUnaligned(&value, &packed, (uint)size);
        return value;
    }

    public void Dispose()
    {
        inertialization.Dispose();
        if (modelMatrices.IsCreated)
        {
            modelMatrices.Dispose();
        }
        if (parameters.IsCreated)
        {
            parameters.Dispose();
        }
        if (springBones.IsCreated)
        {
            springBones.Dispose();
        }
        if (actionSlots.IsCreated)
        {
            actionSlots.Dispose();
        }
        actionSlotCount = 0;
        boneCount = 0;
        hasModelMatrices = 0;
    }
}

/// <summary>
/// Engine-wide animation service managing per-world entity runtime poses, inertialized clip switching,
/// action slots, shared 1D/2D blend spaces, bone masks, code-first controllers, sockets, and per-world double-buffered notifies.
/// Owned and disposed by whoever constructs it (typically <see cref="EngineCore"/>).
/// </summary>
public sealed unsafe class AnimationService : IDisposable
{
    private enum PendingCommandKind : byte
    {
        SetParam,
        PlayAction,
        StopAction,
        RequestInertialization,
        SetController,
        SetPostProcessor,
        ClearSpringBones,
        ReleaseBoneMask,
        ReleaseBlendSpace1D,
        ReleaseBlendSpace2D,
        UnregisterController,
        UnregisterPostProcessor,
    }

    private struct PendingAnimCommand
    {
        public PendingCommandKind kind;
        public byte layerIndex;
        public AnimActionFlags actionFlags;
        public int worldId;
        public Entity entity;
        public ulong paramId;
        public float4 paramValue;
        public int handleId;
        public int handleGen;
        public int auxHandleId;
        public int auxHandleGen;
        public float float0;
        public float float1;
        public float float2;
        public int int0;
    }

    private struct ControllerEntry
    {
        public IAnimController? instance;
        public int generation;
        public bool inUse;
    }

    private struct PostProcessorEntry
    {
        public IAnimPostProcessor? instance;
        public int generation;
        public bool inUse;
    }

    private readonly AnimationAssetStore _assets;
    private readonly AnimationConfig _config;
    private readonly int _workerCount;

    private UnsafeSlotMap<AnimatorRuntimeSlot> _runtimeSlots;
    private UnsafeHashMap<WorldEntityKey, Handle<AnimatorRuntimeSlot>> _entityToSlot;
    private readonly Dictionary<int, AnimationNotifyCollector> _worldNotifies = new(4);

    private UnsafeSlotMap<BoneMask> _boneMasks;
    private UnsafeSlotMap<BlendSpace1D> _blendSpaces1D;
    private UnsafeSlotMap<BlendSpace2D> _blendSpaces2D;
    private readonly List<ControllerEntry> _controllers = new(16);
    private readonly Stack<int> _freeControllerIds = new();
    private readonly List<PostProcessorEntry> _postProcessors = new(16);
    private readonly Stack<int> _freePostProcessorIds = new();
    private UnsafeList<PendingAnimCommand> _pendingCommands;

    private readonly Lock _slotLock = new();
    private readonly Lock _resourceLock = new();
    private readonly Lock _notifyLock = new();
    private readonly Lock _commandLock = new();
    private int _isEvaluating;
    private bool _disposed;

    public AnimationConfig Config => _config;
    internal AnimationAssetStore Assets => _assets;

    public AnimationService(AnimationAssetStore assets, in AnimationConfig config, int workerCount = 0)
    {
        _assets = assets;
        _config = config;
        _workerCount = workerCount > 0 ? workerCount : Math.Max(1, Environment.ProcessorCount);

        var cap = Math.Max(16, config.initialInstanceCapacity);
        _runtimeSlots = new UnsafeSlotMap<AnimatorRuntimeSlot>(cap, AllocationHandle.Persistent);
        _entityToSlot = new UnsafeHashMap<WorldEntityKey, Handle<AnimatorRuntimeSlot>>(cap, AllocationHandle.Persistent);
        _boneMasks = new UnsafeSlotMap<BoneMask>(16, AllocationHandle.Persistent);
        _blendSpaces1D = new UnsafeSlotMap<BlendSpace1D>(16, AllocationHandle.Persistent);
        _blendSpaces2D = new UnsafeSlotMap<BlendSpace2D>(16, AllocationHandle.Persistent);
        _pendingCommands = new UnsafeList<PendingAnimCommand>(32, AllocationHandle.Persistent);
    }

    private bool IsEvaluatingNow
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _isEvaluating) != 0;
    }

    internal void BeginEvaluation()
    {
        FlushPendingCommands();
        Interlocked.Increment(ref _isEvaluating);
    }

    internal void EndEvaluation()
    {
        if (Interlocked.Decrement(ref _isEvaluating) == 0)
        {
            FlushPendingCommands();
        }
    }

    internal void FlushPendingCommands()
    {
        if (_disposed)
        {
            return;
        }

        var count = 0;
        lock (_commandLock)
        {
            count = _pendingCommands.Count;
            if (count == 0)
            {
                return;
            }
        }

        using var scope = AllocationManager.CreateStackScope();
        using var localCopy = new UnsafeArray<PendingAnimCommand>(count, scope.AllocationHandle);
        var actualCount = 0;
        lock (_commandLock)
        {
            actualCount = Math.Min(count, _pendingCommands.Count);
            if (actualCount > 0)
            {
                _pendingCommands.AsSpan().Slice(0, actualCount).CopyTo(localCopy.AsSpan());
                if (actualCount == _pendingCommands.Count)
                {
                    _pendingCommands.Clear();
                }
                else
                {
                    var remaining = _pendingCommands.Count - actualCount;
                    _pendingCommands.AsSpan().Slice(actualCount, remaining).CopyTo(_pendingCommands.AsSpan());
                    _pendingCommands.UnsafeSetCount(remaining);
                }
            }
        }

        for (var i = 0; i < actualCount; i++)
        {
            ref readonly var cmd = ref localCopy[i];
            switch (cmd.kind)
            {
                case PendingCommandKind.SetParam:
                    ApplySetParamRaw(cmd.worldId, cmd.entity, cmd.paramId, cmd.paramValue);
                    break;
                case PendingCommandKind.PlayAction:
                    ApplyPlayAction(cmd.worldId, cmd.entity, new Handle<AnimationClip>(cmd.handleId, cmd.handleGen), cmd.layerIndex, cmd.float0, cmd.float1, cmd.int0, new Handle<BoneMask>(cmd.auxHandleId, cmd.auxHandleGen), cmd.float2, cmd.actionFlags);
                    break;
                case PendingCommandKind.StopAction:
                    ApplyStopAction(cmd.worldId, cmd.entity, cmd.layerIndex, cmd.float0);
                    break;
                case PendingCommandKind.RequestInertialization:
                    ApplyRequestInertialization(cmd.worldId, cmd.entity, cmd.float0);
                    break;
                case PendingCommandKind.SetController:
                    ApplySetController(cmd.worldId, cmd.entity, new Handle<IAnimController>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.SetPostProcessor:
                    ApplySetPostProcessor(cmd.worldId, cmd.entity, new Handle<IAnimPostProcessor>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.ClearSpringBones:
                    ApplyClearSpringBones(cmd.worldId, cmd.entity);
                    break;
                case PendingCommandKind.ReleaseBoneMask:
                    ApplyReleaseBoneMask(new Handle<BoneMask>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.ReleaseBlendSpace1D:
                    ApplyReleaseBlendSpace1D(new Handle<BlendSpace1D>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.ReleaseBlendSpace2D:
                    ApplyReleaseBlendSpace2D(new Handle<BlendSpace2D>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.UnregisterController:
                    ApplyUnregisterController(new Handle<IAnimController>(cmd.handleId, cmd.handleGen));
                    break;
                case PendingCommandKind.UnregisterPostProcessor:
                    ApplyUnregisterPostProcessor(new Handle<IAnimPostProcessor>(cmd.handleId, cmd.handleGen));
                    break;
            }
        }
    }

    private void EnqueueCommand(in PendingAnimCommand cmd)
    {
        lock (_commandLock)
        {
            if (!_disposed && _pendingCommands.IsCreated)
            {
                _pendingCommands.Add(cmd);
            }
        }
    }

    /// <summary>
    /// Returns the front-buffered <see cref="AnimationNotifyEvent"/> records emitted during the latest evaluation of <paramref name="world"/>.
    /// </summary>
    public ReadOnlySpan<AnimationNotifyEvent> GetNotifyEvents(World world)
    {
        lock (_notifyLock)
        {
            return _worldNotifies.TryGetValue(world.ID.Value, out var collector)
                ? collector.Events
                : ReadOnlySpan<AnimationNotifyEvent>.Empty;
        }
    }

    /// <summary>
    /// Registers a reusable <see cref="BoneMask"/> owned by this service and clears the caller's struct to prevent double-dispose.
    /// </summary>
    public Handle<BoneMask> RegisterBoneMask(ref BoneMask mask)
    {
        lock (_resourceLock)
        {
            var id = _boneMasks.Add(mask, out var gen);
            mask = default;
            return new Handle<BoneMask>(id, gen);
        }
    }

    public Handle<BoneMask> CreateBoneMaskFromBranch(Handle<Skeleton> skeletonHandle, string branchRootBoneName, float weight = 1.0f)
    {
        var skelRef = _assets.GetSkeletonReference(skeletonHandle);
        if (skelRef.IsFailure || !skelRef.Value.IsCreated)
        {
            return Handle<BoneMask>.Invalid;
        }

        var mask = BoneMask.FromBranch(in skelRef.Value, branchRootBoneName, weight);
        return RegisterBoneMask(ref mask);
    }

    public void ReleaseBoneMask(Handle<BoneMask> handle)
    {
        if (_disposed || handle.IsInvalid)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.ReleaseBoneMask, handleId = handle.ID, handleGen = handle.Generation });
            return;
        }

        ApplyReleaseBoneMask(handle);
    }

    private void ApplyReleaseBoneMask(Handle<BoneMask> handle)
    {
        lock (_resourceLock)
        {
            if (_boneMasks.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public RefResult<BoneMask, Error> GetBoneMaskReference(Handle<BoneMask> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var mask = ref _boneMasks.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        return exists ? RefResult<BoneMask, Error>.Success(ref mask) : Error.NotFound;
    }

    /// <summary>
    /// Creates and registers a 1D phase-synchronized blend space.
    /// </summary>
    public Handle<BlendSpace1D> CreateBlendSpace1D(ReadOnlySpan<BlendSpaceSample1D> samples)
    {
        var bs = BlendSpace1D.Create(samples);
        if (!bs.IsCreated)
        {
            return Handle<BlendSpace1D>.Invalid;
        }

        lock (_resourceLock)
        {
            var id = _blendSpaces1D.Add(bs, out var gen);
            return new Handle<BlendSpace1D>(id, gen);
        }
    }

    public void ReleaseBlendSpace1D(Handle<BlendSpace1D> handle)
    {
        if (_disposed || handle.IsInvalid)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.ReleaseBlendSpace1D, handleId = handle.ID, handleGen = handle.Generation });
            return;
        }

        ApplyReleaseBlendSpace1D(handle);
    }

    private void ApplyReleaseBlendSpace1D(Handle<BlendSpace1D> handle)
    {
        lock (_resourceLock)
        {
            if (_blendSpaces1D.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public RefResult<BlendSpace1D, Error> GetBlendSpace1DReference(Handle<BlendSpace1D> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var bs = ref _blendSpaces1D.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        return exists ? RefResult<BlendSpace1D, Error>.Success(ref bs) : Error.NotFound;
    }

    /// <summary>
    /// Creates and registers a 2D Delaunay-triangulated phase-synchronized blend space.
    /// </summary>
    public Handle<BlendSpace2D> CreateBlendSpace2D(ReadOnlySpan<BlendSpaceSample2D> samples)
    {
        var bs = BlendSpace2D.Create(samples);
        if (!bs.IsCreated)
        {
            return Handle<BlendSpace2D>.Invalid;
        }

        lock (_resourceLock)
        {
            var id = _blendSpaces2D.Add(bs, out var gen);
            return new Handle<BlendSpace2D>(id, gen);
        }
    }

    public void ReleaseBlendSpace2D(Handle<BlendSpace2D> handle)
    {
        if (_disposed || handle.IsInvalid)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.ReleaseBlendSpace2D, handleId = handle.ID, handleGen = handle.Generation });
            return;
        }

        ApplyReleaseBlendSpace2D(handle);
    }

    private void ApplyReleaseBlendSpace2D(Handle<BlendSpace2D> handle)
    {
        lock (_resourceLock)
        {
            if (_blendSpaces2D.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public RefResult<BlendSpace2D, Error> GetBlendSpace2DReference(Handle<BlendSpace2D> handle)
    {
        if (handle.IsInvalid)
        {
            return Error.NotFound;
        }

        ref var bs = ref _blendSpaces2D.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        return exists ? RefResult<BlendSpace2D, Error>.Success(ref bs) : Error.NotFound;
    }

    /// <summary>
    /// Registers a code-first <see cref="IAnimController"/> and returns a handle assignable to animated entities.
    /// </summary>
    public Handle<IAnimController> RegisterController(IAnimController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);

        lock (_resourceLock)
        {
            if (_freeControllerIds.Count > 0)
            {
                var id = _freeControllerIds.Pop();
                var entry = _controllers[id];
                entry.instance = controller;
                entry.generation++;
                entry.inUse = true;
                _controllers[id] = entry;
                return new Handle<IAnimController>(id, entry.generation);
            }

            var newId = _controllers.Count;
            _controllers.Add(new ControllerEntry { instance = controller, generation = 1, inUse = true });
            return new Handle<IAnimController>(newId, 1);
        }
    }

    public void UnregisterController(Handle<IAnimController> handle)
    {
        if (_disposed || handle.IsInvalid)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.UnregisterController, handleId = handle.ID, handleGen = handle.Generation });
            return;
        }

        ApplyUnregisterController(handle);
    }

    private void ApplyUnregisterController(Handle<IAnimController> handle)
    {
        lock (_resourceLock)
        {
            if (handle.ID < _controllers.Count)
            {
                var entry = _controllers[handle.ID];
                if (entry.inUse && entry.generation == handle.Generation)
                {
                    entry.instance = null;
                    entry.inUse = false;
                    _controllers[handle.ID] = entry;
                    _freeControllerIds.Push(handle.ID);
                }
            }
        }
    }

    internal IAnimController? ResolveController(Handle<IAnimController> handle)
    {
        if (handle.IsInvalid || handle.ID >= _controllers.Count)
        {
            return null;
        }

        var entry = _controllers[handle.ID];
        return entry.inUse && entry.generation == handle.Generation ? entry.instance : null;
    }

    /// <summary>
    /// Registers a reusable <see cref="IAnimPostProcessor"/> executed after Action Slots, Inertialization, and built-in IK.
    /// </summary>
    public Handle<IAnimPostProcessor> RegisterPostProcessor(IAnimPostProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);

        lock (_resourceLock)
        {
            if (_freePostProcessorIds.Count > 0)
            {
                var id = _freePostProcessorIds.Pop();
                var entry = _postProcessors[id];
                entry.instance = processor;
                entry.generation++;
                entry.inUse = true;
                _postProcessors[id] = entry;
                return new Handle<IAnimPostProcessor>(id, entry.generation);
            }

            var newId = _postProcessors.Count;
            _postProcessors.Add(new PostProcessorEntry { instance = processor, generation = 1, inUse = true });
            return new Handle<IAnimPostProcessor>(newId, 1);
        }
    }

    public void UnregisterPostProcessor(Handle<IAnimPostProcessor> handle)
    {
        if (_disposed || handle.IsInvalid)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.UnregisterPostProcessor, handleId = handle.ID, handleGen = handle.Generation });
            return;
        }

        ApplyUnregisterPostProcessor(handle);
    }

    private void ApplyUnregisterPostProcessor(Handle<IAnimPostProcessor> handle)
    {
        lock (_resourceLock)
        {
            if (handle.ID < _postProcessors.Count)
            {
                var entry = _postProcessors[handle.ID];
                if (entry.inUse && entry.generation == handle.Generation)
                {
                    entry.instance = null;
                    entry.inUse = false;
                    _postProcessors[handle.ID] = entry;
                    _freePostProcessorIds.Push(handle.ID);
                }
            }
        }
    }

    internal IAnimPostProcessor? ResolvePostProcessor(Handle<IAnimPostProcessor> handle)
    {
        if (handle.IsInvalid || handle.ID >= _postProcessors.Count)
        {
            return null;
        }

        var entry = _postProcessors[handle.ID];
        return entry.inUse && entry.generation == handle.Generation ? entry.instance : null;
    }

    /// <summary>
    /// Assigns an <see cref="IAnimPostProcessor"/> to <paramref name="entity"/>. Pass <see cref="Handle{T}.Invalid"/> to clear.
    /// </summary>
    public void SetPostProcessor(World world, Entity entity, Handle<IAnimPostProcessor> processor)
    {
        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.SetPostProcessor, worldId = world.ID.Value, entity = entity, handleId = processor.ID, handleGen = processor.Generation });
            return;
        }

        ApplySetPostProcessor(world.ID.Value, entity, processor);
    }

    private void ApplySetPostProcessor(int worldId, Entity entity, Handle<IAnimPostProcessor> processor)
    {
        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(worldId, entity, 0);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (exists)
            {
                slot.postProcessor = processor;
            }
        }
    }

    /// <summary>
    /// Switches the base clip on <paramref name="entity"/> and automatically requests inertialization over <paramref name="blendDuration"/> seconds.
    /// </summary>
    public void PlayClip(World world, Entity entity, Handle<AnimationClip> clip, float blendDuration = 0.2f, float speed = 1.0f, bool loop = true, bool resetTime = true)
    {
        var em = world.EntityManager;
        if (!em.Exists(entity) || !em.HasComponent<Animator>(entity))
        {
            return;
        }

        ref var animator = ref em.GetComponent<Animator>(entity);
        var changed = animator.clip != clip || resetTime;
        animator.clip = clip;
        animator.speed = speed;
        if (resetTime)
        {
            animator.time = 0.0f;
        }

        if (loop)
        {
            animator.flags |= AnimatorFlags.Loop;
        }
        else
        {
            animator.flags &= ~AnimatorFlags.Loop;
        }

        if (changed && blendDuration > 1e-4f)
        {
            RequestInertialization(world, entity, blendDuration);
        }
    }

    /// <summary>
    /// Plays a fire-and-forget action (montage-style override or additive clip) on <paramref name="layer"/> with optional bone mask and priority.
    /// </summary>
    public bool PlayAction(World world, Entity entity, Handle<AnimationClip> clip, AnimSlotLayer layer = AnimSlotLayer.FullBody, float blendIn = 0.1f, float blendOut = 0.15f, int priority = 0, Handle<BoneMask> mask = default, float speed = 1.0f, AnimActionFlags flags = AnimActionFlags.None)
    {
        if (layer == AnimSlotLayer.Additive)
        {
            flags |= AnimActionFlags.Additive;
        }
        return PlayAction(world, entity, clip, (byte)layer, blendIn, blendOut, priority, mask, speed, flags);
    }

    /// <summary>
    /// Plays a fire-and-forget action on an arbitrary dynamic slot index (<c>0 .. maxSlotsPerAnimator - 1</c>).
    /// </summary>
    public bool PlayAction(World world, Entity entity, Handle<AnimationClip> clip, byte layerIndex, float blendIn = 0.1f, float blendOut = 0.15f, int priority = 0, Handle<BoneMask> mask = default, float speed = 1.0f, AnimActionFlags flags = AnimActionFlags.None)
    {
        if (clip.IsInvalid)
        {
            return false;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand
            {
                kind = PendingCommandKind.PlayAction,
                worldId = world.ID.Value,
                entity = entity,
                handleId = clip.ID,
                handleGen = clip.Generation,
                auxHandleId = mask.ID,
                auxHandleGen = mask.Generation,
                layerIndex = layerIndex,
                actionFlags = flags,
                float0 = blendIn,
                float1 = blendOut,
                float2 = speed,
                int0 = priority,
            });
            return true;
        }

        return ApplyPlayAction(world.ID.Value, entity, clip, layerIndex, blendIn, blendOut, priority, mask, speed, flags);
    }

    private bool ApplyPlayAction(int worldId, Entity entity, Handle<AnimationClip> clip, byte layerIndex, float blendIn, float blendOut, int priority, Handle<BoneMask> mask, float speed, AnimActionFlags flags)
    {
        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(worldId, entity, 0);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (!exists)
            {
                return false;
            }

            var slotPtr = (AnimatorRuntimeSlot*)Unsafe.AsPointer(ref slot);
            var actionSlot = AnimatorRuntimeSlot.GetActionSlotPtr(slotPtr, layerIndex);
            return actionSlot != null && actionSlot->TryStart(clip, blendIn, blendOut, priority, mask, speed, flags);
        }
    }

    /// <summary>
    /// Fades out any active action playing on <paramref name="layer"/> for <paramref name="entity"/>.
    /// </summary>
    public void StopAction(World world, Entity entity, AnimSlotLayer layer, float blendOut = 0.15f)
    {
        StopAction(world, entity, (byte)layer, blendOut);
    }

    /// <summary>
    /// Fades out any active action playing on dynamic slot <paramref name="layerIndex"/> for <paramref name="entity"/>.
    /// </summary>
    public void StopAction(World world, Entity entity, byte layerIndex, float blendOut = 0.15f)
    {
        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.StopAction, worldId = world.ID.Value, entity = entity, layerIndex = layerIndex, float0 = blendOut });
            return;
        }

        ApplyStopAction(world.ID.Value, entity, layerIndex, blendOut);
    }

    private void ApplyStopAction(int worldId, Entity entity, byte layerIndex, float blendOut)
    {
        lock (_slotLock)
        {
            if (!_entityToSlot.TryGetValue(new WorldEntityKey(worldId, entity), out var slotHandle))
            {
                return;
            }

            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (exists)
            {
                var slotPtr = (AnimatorRuntimeSlot*)Unsafe.AsPointer(ref slot);
                var actionSlot = AnimatorRuntimeSlot.GetActionSlotPtr(slotPtr, layerIndex);
                if (actionSlot != null)
                {
                    actionSlot->Stop(blendOut);
                }
            }
        }
    }

    /// <summary>
    /// Requests an inertialized transition on <paramref name="entity"/> starting on the next evaluation.
    /// </summary>
    public void RequestInertialization(World world, Entity entity, float duration)
    {
        if (duration <= 1e-4f)
        {
            return;
        }

        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.RequestInertialization, worldId = world.ID.Value, entity = entity, float0 = duration });
            return;
        }

        ApplyRequestInertialization(world.ID.Value, entity, duration);
    }

    private void ApplyRequestInertialization(int worldId, Entity entity, float duration)
    {
        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(worldId, entity, 0);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (exists)
            {
                slot.inertialization.Request(duration);
            }
        }
    }

    /// <summary>
    /// Assigns a code-first <see cref="IAnimController"/> to <paramref name="entity"/>. Pass <see cref="Handle{T}.Invalid"/> to revert to simple <see cref="Animator.clip"/> playback.
    /// </summary>
    public void SetController(World world, Entity entity, Handle<IAnimController> controller)
    {
        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.SetController, worldId = world.ID.Value, entity = entity, handleId = controller.ID, handleGen = controller.Generation });
            return;
        }

        ApplySetController(world.ID.Value, entity, controller);
    }

    private void ApplySetController(int worldId, Entity entity, Handle<IAnimController> controller)
    {
        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(worldId, entity, 0);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (exists)
            {
                slot.controller = controller;
            }
        }
    }

    /// <summary>
    /// Sets a strongly-typed animation parameter value on <paramref name="entity"/>.
    /// </summary>
    public void SetParam<T>(World world, Entity entity, AnimParam<T> param, T value) where T : unmanaged
    {
        var packed = AnimatorRuntimeSlot.PackParam(value);
        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.SetParam, worldId = world.ID.Value, entity = entity, paramId = param.Id, paramValue = packed });
            return;
        }

        ApplySetParamRaw(world.ID.Value, entity, param.Id, packed);
    }

    private void ApplySetParamRaw(int worldId, Entity entity, ulong paramId, float4 packedValue)
    {
        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(worldId, entity, 0);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (exists)
            {
                if (!slot.parameters.IsCreated)
                {
                    slot.parameters = new UnsafeHashMap<ulong, float4>(16, AllocationHandle.Persistent);
                }
                slot.parameters[paramId] = packedValue;
            }
        }
    }

    /// <summary>
    /// Reads a strongly-typed animation parameter value on <paramref name="entity"/>.
    /// </summary>
    public T GetParam<T>(World world, Entity entity, AnimParam<T> param, T defaultValue = default) where T : unmanaged
    {
        lock (_slotLock)
        {
            if (!_entityToSlot.TryGetValue(new WorldEntityKey(world.ID.Value, entity), out var slotHandle))
            {
                return defaultValue;
            }

            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            return exists ? slot.GetParam(param, defaultValue) : defaultValue;
        }
    }

    /// <summary>
    /// Attaches spring/jiggle dynamics to <paramref name="boneName"/> on <paramref name="entity"/>.
    /// Automatically derives bone length and tip axis from its first child bone when available.
    /// </summary>
    public bool AddSpringBone(World world, Entity entity, string boneName, float stiffness = 120.0f, float damping = 12.0f, float gravityScale = 0.35f, float maxAngleDeg = 35.0f, float weight = 1.0f, float fallbackLength = 0.25f, float3? fallbackTipAxis = null)
    {
        var em = world.EntityManager;
        if (!em.Exists(entity) || !em.HasComponent<Animator>(entity))
        {
            return false;
        }

        var skelHandle = em.GetComponent<Animator>(entity).skeleton;
        var skelRef = _assets.GetSkeletonReference(skelHandle);
        if (skelRef.IsFailure || !skelRef.Value.IsCreated)
        {
            return false;
        }

        ref readonly var skel = ref skelRef.Value;
        var boneIdx = skel.FindBoneIndex(boneName);
        if (boneIdx < 0)
        {
            return false;
        }

        // Find first child bone to compute exact tip axis and bone length.
        var childIdx = -1;
        var tipAxis = fallbackTipAxis.HasValue && math.lengthsq(fallbackTipAxis.Value) > 1e-5f
            ? math.normalize(fallbackTipAxis.Value)
            : new float3(0.0f, 1.0f, 0.0f);
        var boneLen = MathF.Max(0.05f, fallbackLength);

        for (var c = boneIdx + 1; c < skel.boneCount; c++)
        {
            if (skel.parentIndices[c] == boneIdx)
            {
                childIdx = c;
                var childOffset = skel.refTranslations[c];
                var len = math.length(childOffset);
                if (len > 1e-4f)
                {
                    tipAxis = childOffset / len;
                    boneLen = len;
                }
                break;
            }
        }

        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(world.ID.Value, entity, skel.boneCount);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (!exists)
            {
                return false;
            }

            if (!slot.springBones.IsCreated)
            {
                slot.springBones = new UnsafeList<SpringBoneState>(4, AllocationHandle.Persistent);
            }

            var spring = new SpringBoneState
            {
                boneIndex = boneIdx,
                childBoneIndex = childIdx,
                localTipAxis = tipAxis,
                boneLength = boneLen,
                stiffness = stiffness,
                damping = damping,
                gravityScale = gravityScale,
                maxAngleRad = math.radians(maxAngleDeg),
                weight = Math.Clamp(weight, 0.0f, 1.0f),
                initialized = 0,
            };

            // Replace existing entry for the same bone if already registered.
            for (var i = 0; i < slot.springBones.Count; i++)
            {
                if (slot.springBones[i].boneIndex == boneIdx)
                {
                    slot.springBones[i] = spring;
                    return true;
                }
            }

            slot.springBones.Add(spring);
            return true;
        }
    }

    /// <summary>
    /// Attaches spring dynamics to an entire descendant chain starting at <paramref name="rootBoneName"/> (e.g., hair, cape, or tail).
    /// </summary>
    public int AddSpringChain(World world, Entity entity, string rootBoneName, float stiffness = 120.0f, float damping = 12.0f, float gravityScale = 0.35f, float maxAngleDeg = 35.0f, float weight = 1.0f)
    {
        var em = world.EntityManager;
        if (!em.Exists(entity) || !em.HasComponent<Animator>(entity))
        {
            return 0;
        }

        var skelHandle = em.GetComponent<Animator>(entity).skeleton;
        var skelRef = _assets.GetSkeletonReference(skelHandle);
        if (skelRef.IsFailure || !skelRef.Value.IsCreated)
        {
            return 0;
        }

        ref readonly var skel = ref skelRef.Value;
        var rootIdx = skel.FindBoneIndex(rootBoneName);
        if (rootIdx < 0)
        {
            return 0;
        }

        var added = 0;
        var clampedWeight = Math.Clamp(weight, 0.0f, 1.0f);
        var maxAngleRad = math.radians(maxAngleDeg);

        lock (_slotLock)
        {
            var slotHandle = EnsureSlotLocked(world.ID.Value, entity, skel.boneCount);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
            if (!exists)
            {
                return 0;
            }

            if (!slot.springBones.IsCreated)
            {
                slot.springBones = new UnsafeList<SpringBoneState>(4, AllocationHandle.Persistent);
            }

            var cur = rootIdx;
            while (cur >= 0)
            {
                var nextChild = -1;
                for (var c = cur + 1; c < skel.boneCount; c++)
                {
                    if (skel.parentIndices[c] == cur)
                    {
                        nextChild = c;
                        break;
                    }
                }

                var tipAxis = new float3(0, 1, 0);
                var boneLen = 0.2f;
                if (nextChild >= 0)
                {
                    var off = skel.refTranslations[nextChild];
                    var l = math.length(off);
                    if (l > 1e-4f)
                    {
                        tipAxis = off / l;
                        boneLen = l;
                    }
                }

                var spring = new SpringBoneState
                {
                    boneIndex = cur,
                    childBoneIndex = nextChild,
                    localTipAxis = tipAxis,
                    boneLength = boneLen,
                    stiffness = stiffness,
                    damping = damping,
                    gravityScale = gravityScale,
                    maxAngleRad = maxAngleRad,
                    weight = clampedWeight,
                    initialized = 0,
                };

                var replaced = false;
                for (var i = 0; i < slot.springBones.Count; i++)
                {
                    if (slot.springBones[i].boneIndex == cur)
                    {
                        slot.springBones[i] = spring;
                        replaced = true;
                        break;
                    }
                }

                if (!replaced)
                {
                    slot.springBones.Add(spring);
                }

                added++;
                cur = nextChild;
            }
        }

        return added;
    }

    public void ClearSpringBones(World world, Entity entity)
    {
        if (IsEvaluatingNow)
        {
            EnqueueCommand(new PendingAnimCommand { kind = PendingCommandKind.ClearSpringBones, worldId = world.ID.Value, entity = entity });
            return;
        }

        ApplyClearSpringBones(world.ID.Value, entity);
    }

    private void ApplyClearSpringBones(int worldId, Entity entity)
    {
        lock (_slotLock)
        {
            if (_entityToSlot.TryGetValue(new WorldEntityKey(worldId, entity), out var slotHandle))
            {
                ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
                if (exists && slot.springBones.IsCreated)
                {
                    slot.springBones.Clear();
                }
            }
        }
    }

    /// <summary>
    /// Returns the latest evaluated model-space bone matrix for <paramref name="boneIndex"/> on <paramref name="entity"/>.
    /// </summary>
    public bool TryGetBoneModelTransform(World world, Entity entity, int boneIndex, out float3x4 modelMatrix)
    {
        lock (_slotLock)
        {
            if (_entityToSlot.TryGetValue(new WorldEntityKey(world.ID.Value, entity), out var slotHandle))
            {
                ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
                if (exists && slot.hasModelMatrices != 0 && (uint)boneIndex < (uint)slot.boneCount)
                {
                    modelMatrix = slot.modelMatrices[boneIndex];
                    return true;
                }
            }
        }

        modelMatrix = AffineMatrix3x4.Identity;
        return false;
    }

    /// <summary>
    /// Returns the latest extracted local-space root motion delta for <paramref name="entity"/>, if any was produced this frame.
    /// </summary>
    public bool TryGetRootMotionDelta(World world, Entity entity, out float3 deltaPosition, out quaternion deltaRotation)
    {
        lock (_slotLock)
        {
            if (_entityToSlot.TryGetValue(new WorldEntityKey(world.ID.Value, entity), out var slotHandle))
            {
                ref var slot = ref _runtimeSlots.GetElementReferenceAt(slotHandle.ID, slotHandle.Generation, out var exists);
                if (exists && slot.hasRootMotion != 0)
                {
                    deltaPosition = slot.rootDeltaPosition;
                    deltaRotation = slot.rootDeltaRotation;
                    return true;
                }
            }
        }

        deltaPosition = float3.zero;
        deltaRotation = quaternion.identity;
        return false;
    }

    /// <summary>
    /// Returns the latest model-space transform for a named socket (from <see cref="Skeleton.sockets"/>) or bone on <paramref name="entity"/>.
    /// </summary>
    public bool TryGetSocketModelTransform(World world, Entity entity, ulong socketOrBoneNameHash, ref short cachedBoneIndex, out float3x4 modelMatrix)
    {
        modelMatrix = AffineMatrix3x4.Identity;
        var em = world.EntityManager;
        if (!em.Exists(entity) || !em.HasComponent<Animator>(entity))
        {
            return false;
        }

        ref readonly var animator = ref em.GetComponent<Animator>(entity);
        var skelRef = _assets.GetSkeletonReference(animator.skeleton);
        if (skelRef.IsFailure || !skelRef.Value.IsCreated)
        {
            return false;
        }

        ref readonly var skeleton = ref skelRef.Value;
        var socketIdx = skeleton.FindSocketIndex(socketOrBoneNameHash);
        if (socketIdx >= 0)
        {
            ref readonly var sock = ref skeleton.sockets[socketIdx];
            if (!TryGetBoneModelTransform(world, entity, sock.boneIndex, out var boneMat))
            {
                return false;
            }
            var sockLocal = AffineMatrix3x4.FromTRS(sock.localPosition, sock.localRotation, sock.localScale);
            modelMatrix = AffineMatrix3x4.Multiply(in boneMat, in sockLocal);
            return true;
        }

        var boneIdx = (int)cachedBoneIndex;
        if (boneIdx < 0 || boneIdx >= skeleton.boneCount)
        {
            boneIdx = skeleton.FindBoneIndex(socketOrBoneNameHash);
            if (boneIdx < 0)
            {
                return false;
            }
            cachedBoneIndex = (short)boneIdx;
        }

        return TryGetBoneModelTransform(world, entity, boneIdx, out modelMatrix);
    }

    /// <summary>
    /// Returns the latest world-space matrix for a named socket or bone on <paramref name="entity"/>.
    /// </summary>
    public bool TryGetSocketWorldTransform(World world, Entity entity, string socketOrBoneName, out float4x4 worldMatrix)
    {
        short cached = -1;
        return TryGetSocketWorldTransform(world, entity, AnimationNameHash.Hash(socketOrBoneName), ref cached, out worldMatrix);
    }

    public bool TryGetSocketWorldTransform(World world, Entity entity, ulong socketOrBoneNameHash, ref short cachedBoneIndex, out float4x4 worldMatrix)
    {
        if (!TryGetSocketModelTransform(world, entity, socketOrBoneNameHash, ref cachedBoneIndex, out var modelMat))
        {
            worldMatrix = float4x4.identity;
            return false;
        }

        var entityWorld = float4x4.identity;
        var em = world.EntityManager;
        if (em.HasComponent<LocalToWorld>(entity))
        {
            entityWorld = em.GetComponent<LocalToWorld>(entity).matrix;
        }
        else if (em.HasComponent<LocalTransform>(entity))
        {
            entityWorld = em.GetComponent<LocalTransform>(entity).ToMatrix();
        }

        worldMatrix = math.mul(entityWorld, AffineMatrix3x4.ToFloat4x4(in modelMat));
        return true;
    }

    /// <summary>
    /// Releases all per-entity runtime slots and notify buffers belonging to <paramref name="world"/> without disposing shared resources.
    /// </summary>
    public void CleanupWorld(World world)
    {
        if (_disposed)
        {
            return;
        }

        var wid = world.ID.Value;

        lock (_slotLock)
        {
            var toRemove = new List<(WorldEntityKey key, Handle<AnimatorRuntimeSlot> handle)>();
            foreach (var kvp in _entityToSlot)
            {
                if (kvp.Key.worldId == wid)
                {
                    toRemove.Add((kvp.Key, kvp.Value));
                }
            }

            for (var i = 0; i < toRemove.Count; i++)
            {
                _entityToSlot.Remove(toRemove[i].key);
                var h = toRemove[i].handle;
                if (h.IsValid && _runtimeSlots.Remove(h.ID, h.Generation, out var removed))
                {
                    removed.Dispose();
                }
            }
        }

        lock (_notifyLock)
        {
            if (_worldNotifies.Remove(wid, out var collector))
            {
                collector.Dispose();
            }
        }
    }

    internal Handle<AnimatorRuntimeSlot> BindEntitySlot(World world, Entity entity, int boneCount)
    {
        lock (_slotLock)
        {
            var handle = EnsureSlotLocked(world.ID.Value, entity, boneCount);
            ref var slot = ref _runtimeSlots.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
            if (exists)
            {
                slot.EnsureBoneCapacity(boneCount);
            }
            return handle;
        }
    }

    internal void ReleaseEntitySlot(World world, Entity entity, Handle<AnimatorRuntimeSlot> handle)
    {
        if (_disposed)
        {
            return;
        }

        lock (_slotLock)
        {
            var key = new WorldEntityKey(world.ID.Value, entity);
            if (_entityToSlot.TryGetValue(key, out var mapped))
            {
                _entityToSlot.Remove(key);
                if (handle.IsInvalid)
                {
                    handle = mapped;
                }
            }

            if (handle.IsValid && _runtimeSlots.Remove(handle.ID, handle.Generation, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    internal AnimatorRuntimeSlot* GetSlotPointer(Handle<AnimatorRuntimeSlot> handle)
    {
        if (handle.IsInvalid)
        {
            return null;
        }

        ref var slot = ref _runtimeSlots.GetElementReferenceAt(handle.ID, handle.Generation, out var exists);
        return exists ? (AnimatorRuntimeSlot*)Unsafe.AsPointer(ref slot) : null;
    }

    internal AnimationNotifyCollector GetOrCreateNotifyCollector(World world)
    {
        var wid = world.ID.Value;
        lock (_notifyLock)
        {
            if (!_worldNotifies.TryGetValue(wid, out var collector))
            {
                collector = new AnimationNotifyCollector(_workerCount, _config.maxNotifyEvents);
                _worldNotifies[wid] = collector;
            }
            return collector;
        }
    }

    internal void MergeAndSwapNotifies(World world)
    {
        lock (_notifyLock)
        {
            if (_worldNotifies.TryGetValue(world.ID.Value, out var collector))
            {
                collector.MergeAndSwap();
            }
        }
    }

    private Handle<AnimatorRuntimeSlot> EnsureSlotLocked(int worldId, Entity entity, int boneCount)
    {
        var key = new WorldEntityKey(worldId, entity);
        if (_entityToSlot.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var slot = new AnimatorRuntimeSlot();
        slot.Initialize(worldId, boneCount, _config.maxSlotsPerAnimator);
        var id = _runtimeSlots.Add(slot, out var gen);
        var handle = new Handle<AnimatorRuntimeSlot>(id, gen);
        _entityToSlot[key] = handle;
        return handle;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_commandLock)
        {
            if (_pendingCommands.IsCreated)
            {
                _pendingCommands.Dispose();
            }
        }

        lock (_slotLock)
        {
            foreach (ref var slot in _runtimeSlots)
            {
                slot.Dispose();
            }
            _runtimeSlots.Dispose();
            _entityToSlot.Dispose();
        }

        lock (_notifyLock)
        {
            foreach (var collector in _worldNotifies.Values)
            {
                collector.Dispose();
            }
            _worldNotifies.Clear();
        }

        lock (_resourceLock)
        {
            foreach (ref var mask in _boneMasks)
            {
                mask.Dispose();
            }
            _boneMasks.Dispose();

            foreach (ref var bs1 in _blendSpaces1D)
            {
                bs1.Dispose();
            }
            _blendSpaces1D.Dispose();

            foreach (ref var bs2 in _blendSpaces2D)
            {
                bs2.Dispose();
            }
            _blendSpaces2D.Dispose();

            _controllers.Clear();
            _freeControllerIds.Clear();
            _postProcessors.Clear();
            _freePostProcessorIds.Clear();
        }
    }
}

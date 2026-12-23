using Ghost.Entities;
using Ghost.Jolt;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

/// <summary>
/// Per-thread, lock-free, zero-atomic collector that gathers Jolt contact callbacks and merges them once per step.
/// </summary>
internal sealed unsafe class JoltEventCollector : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ThreadBucket
    {
        public UnsafeList<ContactEvent> contacts;
        public UnsafeList<TriggerEvent> triggers;
        // Pad between adjacent buckets so per-thread list headers do not share a 64-byte cache line.
        private ulong _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6, _pad7;
    }

    private GCHandle _selfHandle;
    private JPH_ContactListener* _listener;
    private readonly JoltPhysicsBackend _backend;

    private UnsafeArray<ThreadBucket> _buckets;
    private UnsafeList<ContactEvent> _contacts;
    private UnsafeList<TriggerEvent> _triggers;
    private bool _disposed;

    public JPH_ContactListener* NativeListener => _listener;

    public ReadOnlySpan<ContactEvent> Contacts => _contacts.IsCreated ? _contacts.AsSpan() : ReadOnlySpan<ContactEvent>.Empty;
    public ReadOnlySpan<TriggerEvent> Triggers => _triggers.IsCreated ? _triggers.AsSpan() : ReadOnlySpan<TriggerEvent>.Empty;

    public JoltEventCollector(JoltPhysicsBackend backend, int threadLocalCount, uint initialContactCapacity, uint initialTriggerCapacity)
    {
        _backend = backend;

        var bucketCount = Math.Max(1, threadLocalCount);
        var perThreadContacts = Math.Max(32, (int)initialContactCapacity / bucketCount);
        var perThreadTriggers = Math.Max(16, (int)initialTriggerCapacity / bucketCount);

        _buckets = new UnsafeArray<ThreadBucket>(bucketCount, AllocationHandle.Persistent, AllocationOption.Clear);
        for (var i = 0; i < bucketCount; i++)
        {
            _buckets[i].contacts = new UnsafeList<ContactEvent>(perThreadContacts, AllocationHandle.Persistent);
            _buckets[i].triggers = new UnsafeList<TriggerEvent>(perThreadTriggers, AllocationHandle.Persistent);
        }

        _contacts = new UnsafeList<ContactEvent>(Math.Max(64, (int)initialContactCapacity), AllocationHandle.Persistent);
        _triggers = new UnsafeList<TriggerEvent>(Math.Max(32, (int)initialTriggerCapacity), AllocationHandle.Persistent);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        _listener = JPH_ContactListener.Create((void*)GCHandle.ToIntPtr(_selfHandle));
    }

    // joltc stores the raw pointer passed to JPH_ContactListener_SetProcs without copying, so allocate it permanently in native memory.
    private static JPH_ContactListener_Procs* s_globalProcs;

    public static void RegisterGlobalProcs()
    {
        if (s_globalProcs == null)
        {
            s_globalProcs = (JPH_ContactListener_Procs*)NativeMemory.Alloc((nuint)sizeof(JPH_ContactListener_Procs));
            *s_globalProcs = new JPH_ContactListener_Procs
            {
                OnContactValidate = &OnContactValidate,
                OnContactAdded = &OnContactAdded,
                OnContactPersisted = &OnContactPersisted,
                OnContactRemoved = &OnContactRemoved,
            };
        }

        Api.JPH_ContactListener_SetProcs(s_globalProcs);
    }

    public void BeginStep()
    {
        for (var i = 0; i < _buckets.Length; i++)
        {
            _buckets[i].contacts.Clear();
            _buckets[i].triggers.Clear();
        }

        _contacts.Clear();
        _triggers.Clear();
    }

    public void EndStep()
    {
        for (var i = 0; i < _buckets.Length; i++)
        {
            ref var bucket = ref _buckets[i];
            if (bucket.contacts.Count > 0)
            {
                _contacts.AddRange(bucket.contacts.AsSpan());
            }

            if (bucket.triggers.Count > 0)
            {
                _triggers.AddRange(bucket.triggers.AsSpan());
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetBucketIndex()
    {
        var idx = JoltJobSystemBridge.CurrentThreadIndex;
        return (uint)idx < (uint)_buckets.Length ? idx : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushContact(in ContactEvent evt)
    {
        _buckets[GetBucketIndex()].contacts.Add(in evt);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushTrigger(in TriggerEvent evt)
    {
        _buckets[GetBucketIndex()].triggers.Add(in evt);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static JPH_ValidateResult OnContactValidate(void* userData, JPH_Body* body1, JPH_Body* body2, JPH_Vec3* baseOffset, JPH_CollideShapeResult* collisionResult)
    {
        return JPH_ValidateResult.JPH_ValidateResult_AcceptAllContactsForThisBodyPair;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContactAdded(void* userData, JPH_Body* body1, JPH_Body* body2, JPH_ContactManifold* manifold, JPH_ContactSettings* settings)
    {
        RecordContact(userData, body1, body2, manifold, ContactEventType.Added, TriggerEventType.Enter);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContactPersisted(void* userData, JPH_Body* body1, JPH_Body* body2, JPH_ContactManifold* manifold, JPH_ContactSettings* settings)
    {
        RecordContact(userData, body1, body2, manifold, ContactEventType.Persisted, TriggerEventType.Stay);
    }

    private static void RecordContact(void* userData, JPH_Body* body1, JPH_Body* body2, JPH_ContactManifold* manifold, ContactEventType contactType, TriggerEventType triggerType)
    {
        var collector = (JoltEventCollector)GCHandle.FromIntPtr((nint)userData).Target!;
        var entityA = JoltMath.UnpackEntity(body1->GetUserData());
        var entityB = JoltMath.UnpackEntity(body2->GetUserData());

        var sensorA = body1->IsSensor();
        var sensorB = body2->IsSensor();
        if (sensorA || sensorB)
        {
            var evt = new TriggerEvent
            {
                triggerEntity = sensorA ? entityA : entityB,
                otherEntity = sensorA ? entityB : entityA,
                type = triggerType,
            };
            collector.PushTrigger(in evt);
            return;
        }

        JPH_Vec3 normal;
        JPH_Vec3 point;
        manifold->GetWorldSpaceNormal(&normal);
        if (manifold->GetPointCount() > 0)
        {
            manifold->GetWorldSpaceContactPointOn1(0, &point);
        }
        else
        {
            point = default;
        }

        var contactEvt = new ContactEvent
        {
            entityA = entityA,
            entityB = entityB,
            point = JoltMath.ToGhost(point),
            normal = JoltMath.ToGhost(normal),
            penetrationDepth = manifold->GetPenetrationDepth(),
            type = contactType,
        };
        collector.PushContact(in contactEvt);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnContactRemoved(void* userData, JPH_SubShapeIDPair* subShapePair)
    {
        var collector = (JoltEventCollector)GCHandle.FromIntPtr((nint)userData).Target!;
        var backend = collector._backend;

        var entityA = backend.ResolveEntity(subShapePair->Body1ID, out var isSensorA);
        var entityB = backend.ResolveEntity(subShapePair->Body2ID, out var isSensorB);
        if (!entityA.IsValid && !entityB.IsValid)
        {
            return;
        }

        if (isSensorA || isSensorB)
        {
            var evt = new TriggerEvent
            {
                triggerEntity = isSensorA ? entityA : entityB,
                otherEntity = isSensorA ? entityB : entityA,
                type = TriggerEventType.Exit,
            };
            collector.PushTrigger(in evt);
            return;
        }

        var contactEvt = new ContactEvent
        {
            entityA = entityA,
            entityB = entityB,
            type = ContactEventType.Removed,
        };
        collector.PushContact(in contactEvt);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_listener != null)
        {
            _listener->Dispose();
            _listener = null;
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        if (_buckets.IsCreated)
        {
            for (var i = 0; i < _buckets.Length; i++)
            {
                if (_buckets[i].contacts.IsCreated)
                {
                    _buckets[i].contacts.Dispose();
                }

                if (_buckets[i].triggers.IsCreated)
                {
                    _buckets[i].triggers.Dispose();
                }
            }

            _buckets.Dispose();
        }

        _contacts.Dispose();
        _triggers.Dispose();
        _disposed = true;
    }
}

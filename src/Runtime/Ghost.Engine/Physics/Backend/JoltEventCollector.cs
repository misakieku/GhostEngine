using Ghost.Core;
using Ghost.Jolt;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

/// <summary>
/// Thread-safe, zero-GC collector that receives Jolt contact callbacks and writes engine-native events into unmanaged buffers.
/// </summary>
internal sealed unsafe class JoltEventCollector : IDisposable
{
    private GCHandle _selfHandle;
    private JPH_ContactListener* _listener;
    private JoltPhysicsBackend _backend;

    private UnsafeArray<ContactEvent> _contacts;
    private UnsafeArray<TriggerEvent> _triggers;
    private int _contactWriteCount;
    private int _triggerWriteCount;
    private int _contactCount;
    private int _triggerCount;
    private int _overflowWarned;
    private bool _disposed;

    public JPH_ContactListener* NativeListener => _listener;

    public ReadOnlySpan<ContactEvent> Contacts => _contacts.IsCreated ? _contacts.AsSpan().Slice(0, _contactCount) : ReadOnlySpan<ContactEvent>.Empty;
    public ReadOnlySpan<TriggerEvent> Triggers => _triggers.IsCreated ? _triggers.AsSpan().Slice(0, _triggerCount) : ReadOnlySpan<TriggerEvent>.Empty;

    public JoltEventCollector(JoltPhysicsBackend backend, uint maxContactEvents, uint maxTriggerEvents)
    {
        _backend = backend;
        _contacts = new UnsafeArray<ContactEvent>((int)Math.Max(1u, maxContactEvents), AllocationHandle.Persistent, AllocationOption.Clear);
        _triggers = new UnsafeArray<TriggerEvent>((int)Math.Max(1u, maxTriggerEvents), AllocationHandle.Persistent, AllocationOption.Clear);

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
        Volatile.Write(ref _contactWriteCount, 0);
        Volatile.Write(ref _triggerWriteCount, 0);
        _contactCount = 0;
        _triggerCount = 0;
        Volatile.Write(ref _overflowWarned, 0);
    }

    public void EndStep()
    {
        _contactCount = Math.Min(Volatile.Read(ref _contactWriteCount), _contacts.Length);
        _triggerCount = Math.Min(Volatile.Read(ref _triggerWriteCount), _triggers.Length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushContact(in ContactEvent evt)
    {
        var idx = Interlocked.Increment(ref _contactWriteCount) - 1;
        if ((uint)idx < (uint)_contacts.Length)
        {
            _contacts[idx] = evt;
        }
        else if (Interlocked.Exchange(ref _overflowWarned, 1) == 0)
        {
            Logger.Warning($"Physics contact event buffer overflow (capacity: {_contacts.Length}).");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushTrigger(in TriggerEvent evt)
    {
        var idx = Interlocked.Increment(ref _triggerWriteCount) - 1;
        if ((uint)idx < (uint)_triggers.Length)
        {
            _triggers[idx] = evt;
        }
        else if (Interlocked.Exchange(ref _overflowWarned, 1) == 0)
        {
            Logger.Warning($"Physics trigger event buffer overflow (capacity: {_triggers.Length}).");
        }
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

        _contacts.Dispose();
        _triggers.Dispose();
        _disposed = true;
    }
}

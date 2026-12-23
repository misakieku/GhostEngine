using Ghost.Entities;
using Ghost.Jolt;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Physics.Backend;

internal struct CharacterCreateDesc
{
    public float radius;
    public float halfHeight;
    public float maxSlopeAngleDeg;
    public float stepUpHeight;
    public float stickToFloorDistance;
    public float mass;
    public float maxPushStrength;
    public uint layer;
    public uint collisionMask;
    public float3 position;
    public quaternion rotation;
    public Entity entity;
}

internal sealed unsafe class JoltCharacterManager : IDisposable
{
    private struct CharacterEntry
    {
        public nint nativePtr;
        public nint shapePtr;
        public uint layer;
        public uint collisionMask;
        public float stepUpHeight;
        public float stickToFloorDistance;
        public Entity entity;
    }

    private readonly JoltShapeCache _shapeCache;
    private UnsafeHashMap<uint, CharacterEntry> _characters;
    private uint _nextCharacterId = 1;
    private bool _disposed;

    public JoltCharacterManager(JoltShapeCache shapeCache)
    {
        _shapeCache = shapeCache;
        _characters = new UnsafeHashMap<uint, CharacterEntry>(16, AllocationHandle.Persistent);
    }

    public uint CreateCharacter(JPH_PhysicsSystem* system, in CharacterCreateDesc desc)
    {
        var radius = math.max(desc.radius, 0.05f);
        var halfHeight = math.max(desc.halfHeight, 0.05f);
        var shapeKey = new ShapeKey(ColliderShapeType.Capsule, new float3(radius, halfHeight, 0.0f), new float3(0.0f, halfHeight + radius, 0.0f), quaternion.identity, 0.0f);
        var shape = _shapeCache.Acquire(in shapeKey);
        if (shape == null)
        {
            return uint.MaxValue;
        }

        JPH_CharacterVirtualSettings settings = default;
        settings.Init();
        settings.@base.shape = shape;
        settings.@base.maxSlopeAngle = math.radians(desc.maxSlopeAngleDeg);
        settings.@base.up = JoltMath.ToJolt(new float3(0.0f, 1.0f, 0.0f));
        settings.@base.supportingVolume = new JPH_Plane { normal = new JPH_Vec3 { x = 0.0f, y = 1.0f, z = 0.0f }, distance = -radius };
        settings.mass = desc.mass;
        settings.maxStrength = desc.maxPushStrength;

        var pos = JoltMath.ToJolt(desc.position);
        var rot = JoltMath.ToJolt(desc.rotation);
        var userData = JoltMath.PackEntity(desc.entity);
        var character = JPH_CharacterVirtual.Create(&settings, &pos, &rot, userData, system);
        if (character == null)
        {
            _shapeCache.Release(shape);
            return uint.MaxValue;
        }

        var id = _nextCharacterId++;
        _characters.Add(id, new CharacterEntry
        {
            nativePtr = (nint)character,
            shapePtr = (nint)shape,
            layer = desc.layer,
            collisionMask = desc.collisionMask,
            stepUpHeight = desc.stepUpHeight,
            stickToFloorDistance = desc.stickToFloorDistance,
            entity = desc.entity,
        });

        return id;
    }

    public void DestroyCharacter(uint characterId)
    {
        if (!_characters.TryGetValue(characterId, out var entry))
        {
            return;
        }

        if (entry.nativePtr != 0)
        {
            ((JPH_CharacterBase*)entry.nativePtr)->Dispose();
        }

        if (entry.shapePtr != 0)
        {
            _shapeCache.Release((JPH_Shape*)entry.shapePtr);
        }

        _characters.Remove(characterId);
    }

    public void UpdateCharacter(uint characterId, JPH_PhysicsSystem* system, JPH_TempAllocator* tempAllocator, float deltaTime, float3 desiredVelocity, out float3 outPosition, out quaternion outRotation, out CharacterGroundInfo outGroundInfo)
    {
        outPosition = default;
        outRotation = quaternion.identity;
        outGroundInfo = default;

        if (!_characters.TryGetValue(characterId, out var entry) || entry.nativePtr == 0)
        {
            return;
        }

        var character = (JPH_CharacterVirtual*)entry.nativePtr;
        var vel = JoltMath.ToJolt(desiredVelocity);
        character->SetLinearVelocity(&vel);

        var extSettings = new JPH_ExtendedUpdateSettings
        {
            stickToFloorStepDown = new JPH_Vec3 { x = 0.0f, y = -entry.stickToFloorDistance, z = 0.0f },
            walkStairsStepUp = new JPH_Vec3 { x = 0.0f, y = entry.stepUpHeight, z = 0.0f },
            walkStairsMinStepForward = 0.02f,
            walkStairsStepForwardTest = 0.15f,
            walkStairsCosAngleForwardContact = MathF.Cos(math.radians(75.0f)),
            walkStairsStepDownExtra = default,
        };

        character->ExtendedUpdate(deltaTime, &extSettings, entry.layer, system, null, null, tempAllocator);

        JPH_Vec3 pos;
        JPH_Quat rot;
        character->GetPosition(&pos);
        character->GetRotation(&rot);
        outPosition = JoltMath.ToGhost(pos);
        outRotation = JoltMath.ToGhost(rot);

        outGroundInfo = ReadGroundInfo(character);
    }

    public void SetVelocity(uint characterId, float3 linearVelocity)
    {
        if (_characters.TryGetValue(characterId, out var entry) && entry.nativePtr != 0)
        {
            var vel = JoltMath.ToJolt(linearVelocity);
            ((JPH_CharacterVirtual*)entry.nativePtr)->SetLinearVelocity(&vel);
        }
    }

    public void Teleport(uint characterId, float3 position, quaternion rotation)
    {
        if (_characters.TryGetValue(characterId, out var entry) && entry.nativePtr != 0)
        {
            var character = (JPH_CharacterVirtual*)entry.nativePtr;
            var pos = JoltMath.ToJolt(position);
            var rot = JoltMath.ToJolt(rotation);
            character->SetPosition(&pos);
            character->SetRotation(&rot);
        }
    }

    public bool TryGetGroundInfo(uint characterId, out CharacterGroundInfo info)
    {
        if (_characters.TryGetValue(characterId, out var entry) && entry.nativePtr != 0)
        {
            info = ReadGroundInfo((JPH_CharacterVirtual*)entry.nativePtr);
            return true;
        }

        info = default;
        return false;
    }

    private static CharacterGroundInfo ReadGroundInfo(JPH_CharacterVirtual* character)
    {
        var baseChar = (JPH_CharacterBase*)character;
        JPH_Vec3 normal;
        JPH_Vec3 velocity;
        baseChar->GetGroundNormal(&normal);
        baseChar->GetGroundVelocity(&velocity);

        return new CharacterGroundInfo
        {
            state = JoltMath.ToGhost(baseChar->GetGroundState()),
            isSupported = (byte)(baseChar->IsSupported() ? 1 : 0),
            groundEntity = JoltMath.UnpackEntity(baseChar->GetGroundUserData()),
            groundNormal = JoltMath.ToGhost(normal),
            groundVelocity = JoltMath.ToGhost(velocity),
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var pair in _characters)
        {
            var entry = pair.Value;
            if (entry.nativePtr != 0)
            {
                ((JPH_CharacterBase*)entry.nativePtr)->Dispose();
            }

            if (entry.shapePtr != 0)
            {
                _shapeCache.Release((JPH_Shape*)entry.shapePtr);
            }
        }

        _characters.Dispose();
        _disposed = true;
    }
}

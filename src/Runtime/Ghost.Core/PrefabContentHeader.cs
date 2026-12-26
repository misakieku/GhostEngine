using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Ghost.Core;

public static class PrefabComponentTypeNames
{
    public const string LOCAL_TRANSFORM = "Ghost.Engine.Components.LocalTransform";
    public const string LOCAL_TO_WORLD = "Ghost.Engine.Components.LocalToWorld";
    public const string HIERARCHY = "Ghost.Engine.Components.Hierarchy";
    public const string MESH_INSTANCE = "Ghost.Engine.Components.MeshInstance";
    public const string DIRECTIONAL_LIGHT = "Ghost.Engine.Components.DirectionalLight";
    public const string PUNCTUAL_LIGHT = "Ghost.Engine.Components.PunctualLight";
    public const string CAMERA = "Ghost.Engine.Components.Camera";
    public const string ANIMATOR = "Ghost.Engine.Components.Animator";
    public const string SKINNED_MESH = "Ghost.Engine.Components.SkinnedMesh";
}

public enum PrefabLocalTransformField : ushort
{
    Position = 1,
    Rotation = 2,
    Scale = 3,
}

public enum PrefabLocalToWorldField : ushort
{
    Matrix = 1,
}

public enum PrefabMeshInstanceField : ushort
{
    RenderingLayerMask = 1,
    ShadowCastingMode = 2,
}

public enum PrefabDirectionalLightField : ushort
{
    Color = 1,
    Intensity = 2,
    ShadowResolution = 3,
    SunDiskAngularDiameter = 4,
}

public enum PrefabPunctualLightField : ushort
{
    Type = 1,
    Color = 2,
    Intensity = 3,
    Range = 4,
    InnerSpotAngle = 5,
    OuterSpotAngle = 6,
    ShadowResolution = 7,
}

public enum PrefabCameraField : ushort
{
    NearClipPlane = 1,
    FarClipPlane = 2,
    FocalLength = 3,
    SensorSize = 4,
}

public enum PrefabAnimatorField : ushort
{
    SkeletonDependencyIndex = 1,
    ClipDependencyIndex = 2,
    Speed = 3,
    Flags = 4,
}

public enum PrefabSkinnedMeshField : ushort
{
    AnimatorEntityIndex = 1,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PrefabContentHeader
{
    public const uint MAGIC = 0x42465250; // 'PRFB'
    public const uint VERSION = 2;

    public uint magic;
    public uint version;
    public int entityCount;
    public int materialDependencyIndexCount;
    public int componentTypeCount;
    public int meshMaterialFixupCount;
    public long materialDependencyIndicesOffset;
    public long componentTypesOffset;
    public long entitiesOffset;
    public long meshMaterialFixupsOffset;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PrefabEntityHeader
{
    public int parentIndex; // -1 for root
    public int firstChildIndex; // -1 if none
    public int nextSiblingIndex; // -1 if none
    public int componentCount;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PrefabComponentHeader
{
    public int componentTypeIndex;
    public int dataSize;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PrefabMeshMaterialFixup
{
    public int entityIndex;
    public int meshDependencyIndex;
    public int materialCount;
    public int materialDependencyStartIndex;
}

public sealed unsafe class PrefabFieldWriter
{
    private byte[] _buffer = new byte[128];
    private int _length;
    private ushort _fieldCount;

    public void Reset()
    {
        EnsureCapacity(2);
        _length = 2;
        _fieldCount = 0;
    }

    public void Write<T>(ushort fieldId, scoped in T value) where T : unmanaged
    {
        var size = (ushort)sizeof(T);
        EnsureCapacity(_length + 4 + size);
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_length, 2), fieldId);
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_length + 2, 2), size);
        _length += 4;
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in value), 1)).CopyTo(_buffer.AsSpan(_length, size));
        _length += size;
        _fieldCount++;
    }

    public byte[] ToArray()
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(0, 2), _fieldCount);
        var result = new byte[_length];
        _buffer.AsSpan(0, _length).CopyTo(result);
        return result;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length)
        {
            return;
        }

        var newSize = Math.Max(_buffer.Length * 2, required);
        Array.Resize(ref _buffer, newSize);
    }
}

public ref struct PrefabFieldReader
{
    private ReadOnlySpan<byte> _data;
    private int _offset;
    private ushort _remaining;

    public PrefabFieldReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        if (data.Length >= sizeof(ushort))
        {
            _remaining = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2));
            _offset = 2;
        }
        else
        {
            _remaining = 0;
            _offset = data.Length;
        }
    }

    public bool TryReadNext(out ushort fieldId, out ReadOnlySpan<byte> valueBytes)
    {
        if (_remaining == 0 || _offset + 4 > _data.Length)
        {
            fieldId = 0;
            valueBytes = default;
            return false;
        }

        fieldId = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(_offset, 2));
        var valueSize = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(_offset + 2, 2));
        _offset += 4;
        if (_offset + valueSize > _data.Length)
        {
            fieldId = 0;
            valueBytes = default;
            _remaining = 0;
            return false;
        }

        valueBytes = _data.Slice(_offset, valueSize);
        _offset += valueSize;
        _remaining--;
        return true;
    }
}

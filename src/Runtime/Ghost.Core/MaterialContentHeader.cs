using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Core;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MaterialRTAlphaMaskData
{
    public Guid textureGuid;
    public uint flagsAndChannel;
    public float cutoff;
    public float4 uvScaleOffset;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MaterialContentHeader
{
    public const uint MAGIC = 0x54414D47; // 'GMAT'
    public const uint VERSION = 3;

    public uint magic;
    public uint version;
    public Guid shaderId;
    public uint propertyBufferSize;
    public uint textureFixupCount;
    public uint samplerFixupCount;
    public long propertyBufferOffset;
    public long textureFixupOffset;
    public long samplerFixupOffset;
    public MaterialRTAlphaMaskData rtAlphaMask;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MaterialTextureFixup
{
    public uint byteOffset;
    public Guid textureGuid;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MaterialSamplerFixup
{
    public uint byteOffset;
    public StaticSamplerType samplerType;
}

using System.Runtime.InteropServices;

namespace Ghost.Core.Graphics;

[StructLayout(LayoutKind.Sequential)]
public readonly struct Texture2DHandle
{
    public readonly uint descriptorIndex;

    public Texture2DHandle(uint descriptorIndex)
    {
        this.descriptorIndex = descriptorIndex;
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct Texture3DHandle
{
    public readonly uint descriptorIndex;

    public Texture3DHandle(uint descriptorIndex)
    {
        this.descriptorIndex = descriptorIndex;
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct BufferHandle
{
    public readonly uint descriptorIndex;

    public BufferHandle(uint descriptorIndex)
    {
        this.descriptorIndex = descriptorIndex;
    }
}

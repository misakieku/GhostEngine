using System.Runtime.CompilerServices;

namespace Ghost.AssetForge.Core.Utilities;

public static class TextureProcessing
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T GetOrDefaultT<T>(ReadOnlySpan<T> value, int index, T defaultValue)
        where T : unmanaged
    {
        return index < value.Length ? value[index] : defaultValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Swizzle<T>(ReadOnlySpan<T> color, string swizzle, int componentCount, Span<T> result, T defaultValue = default)
        where T : unmanaged
    {
        if (color.Length != result.Length)
        {
            throw new ArgumentException("Color length must match the result span length.");
        }

        if (color.Length % componentCount != 0)
        {
            throw new ArgumentException("Color length must be a multiple of the component count.");
        }

        for (var i = 0; i < color.Length; i += componentCount)
        {
            for (var j = 0; j < componentCount; j++)
            {
                var swizzleChar = j < swizzle.Length ? swizzle[j] : '0';
                result[i + j] = swizzleChar switch
                {
                    'r' => GetOrDefaultT(color, i + 0, defaultValue),
                    'g' => GetOrDefaultT(color, i + 1, defaultValue),
                    'b' => GetOrDefaultT(color, i + 2, defaultValue),
                    'a' => GetOrDefaultT(color, i + 3, defaultValue),
                    '0' => defaultValue,
                    '1' => (dynamic)1,
                    _ => throw new ArgumentException($"Invalid swizzle character: {swizzleChar}")
                };
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetChannels<T>(Span<T> color, ReadOnlySpan<T> values, ReadOnlySpan<int> indices, int componentCount)
        where T : unmanaged
    {
        if (values.Length != indices.Length)
        {
            throw new ArgumentException("Value and indices must have the same length.");
        }

        if (color.Length % componentCount != 0)
        {
            throw new ArgumentException("Color length must be a multiple of the component count.");
        }

        for (var i = 0; i < color.Length; i += componentCount)
        {
            for (var j = 0; j < indices.Length; j++)
            {
                var index = indices[j];
                if (index < 0 || index >= componentCount)
                {
                    throw new ArgumentException($"Channel index {index} is out of range for component count {componentCount}.");
                }

                color[i + index] = values[j];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void FilpNormalMapY(Span<float> color)
    {
        var componentCount = color.Length % 4 == 0
            ? 4 : color.Length % 3 == 0
                ? 3 : throw new ArgumentException("Color array length must be a multiple of 4 or 3 for RGBA or RGB formats.");

        for (var i = 0; i < color.Length; i += componentCount)
        {
            color[i + 1] = 1.0f - color[i + 1]; // Flip the G channel
        }
    }
}

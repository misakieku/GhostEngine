using Ghost.AssetForge.Core.Utilities;
using Ghost.StbI;
using Misaki.CommandLine.Args;
using Misaki.CommandLine.Args.Contracts;
using System.Runtime.CompilerServices;
using System.Text;

namespace Ghost.AssetForge.CLI;

internal static unsafe class TextureProcess
{

    public static ICommandBuilder BuildTextureProcessCommand(this ICommandBuilder builder)
    {
        return builder
            .AddSubCommand(
                CommandBuilder.Create("swizzle", "Swizzle texture channels")
                .AddOption<string>("input", "The input texture file path", isRequired: true)
                .AddOption<string>("output", "The output texture file path. If not specified, the input file will be overwritten.")
                .AddOption<string>("swizzle", "The swizzle string to use", isRequired: true)
                .SetCommandAction(SwizzleTexture)
                .Build())
            .AddSubCommand(
                CommandBuilder.Create("set-channel", "Set channel value")
                .AddOption<string>("input", "The input texture file path", isRequired: true)
                .AddOption<string>("output", "The output texture file path. If not specified, the input file will be overwritten.")
                .AddOptionArray<float>("values", "The channel values to set.", isRequired: true, maxArity: 4)
                .AddOptionArray<int>("indices", "The channel indices to set. 0 = R, 1 = G, 2 = B, 3 = A.", isRequired: true, maxArity: 4)
                .SetCommandAction(SetChannelValue)
                .Build());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte[] ToByteArray(ReadOnlySpan<float> values)
    {
        var byteArray = new byte[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            var v = Math.Clamp(values[i], 0.0f, 1.0f);
            byteArray[i] = (byte)Math.Round(v * 255);
        }

        return byteArray;
    }

    private static void SwizzleTexture(CommandContext ctx)
    {
        var inputPath = ctx.Options["input"].As<string>();
        var outputPath = ctx.Options["output"].As<string>();
        var swizzle = ctx.Options["swizzle"].As<string>();

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("Input file not found", inputPath);
        }

        if (string.IsNullOrEmpty(swizzle) || swizzle.Length == 0 || swizzle.Length > 4)
        {
            throw new ArgumentException("Swizzle string must be between 1 and 4 characters long.");
        }

        var isPng = Path.GetExtension(inputPath).Equals(".png", StringComparison.OrdinalIgnoreCase);
        var isJpg = Path.GetExtension(inputPath).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        || Path.GetExtension(inputPath).Equals(".jpeg", StringComparison.OrdinalIgnoreCase);

        if (!isPng && !isJpg)
        {
            throw new ArgumentException("Input file must be a PNG or JPG image.");
        }

        if (string.IsNullOrEmpty(outputPath))
        {
            outputPath = inputPath;
        }

        var inputPathByte = Encoding.UTF8.GetBytes(inputPath);
        var outputPathByte = Encoding.UTF8.GetBytes(outputPath);

        fixed (byte* inputPathPtr = inputPathByte)
        fixed (byte* outputPathPtr = outputPathByte)
        {
            int width, height, channels;
            // Load the texture from the input path
            var texture = StbIApi.Loadf((sbyte*)inputPathPtr, &width, &height, &channels, 0);
            if (texture == null)
            {
                throw new Exception($"Failed to load texture from {inputPath}");
            }

            var resultTexture = new float[width * height * channels];
            TextureProcessing.Swizzle(new ReadOnlySpan<float>(texture, width * height * channels), swizzle, channels, new Span<float>(resultTexture));

            var bytes = ToByteArray(resultTexture);
            fixed (byte* resultTexturePtr = bytes)
            {
                if (isPng)
                {
                    StbIApi.WritePng((sbyte*)outputPathPtr, width, height, channels, resultTexturePtr, width * channels);
                }
                else if (isJpg)
                {
                    StbIApi.WriteJpg((sbyte*)outputPathPtr, width, height, channels, resultTexturePtr, 90);
                }
            }
        }
    }

    private static void SetChannelValue(CommandContext ctx)
    {
        var inputPath = ctx.Options["input"].As<string>();
        var outputPath = ctx.Options["output"].As<string>();
        var values = ctx.Options["values"].AsArray<float>();
        var indices = ctx.Options["indices"].AsArray<int>();

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("Input file not found", inputPath);
        }

        if (values == null || values.Length == 0)
        {
            throw new ArgumentException("Channel values must be provided.");
        }

        if (indices == null || indices.Length == 0)
        {
            throw new ArgumentException("Channel indices must be provided.");
        }

        if (values.Length != indices.Length)
        {
            throw new ArgumentException("Channel values and indices must have the same length.");
        }

        var isPng = Path.GetExtension(inputPath).Equals(".png", StringComparison.OrdinalIgnoreCase);
        var isJpg = Path.GetExtension(inputPath).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        || Path.GetExtension(inputPath).Equals(".jpeg", StringComparison.OrdinalIgnoreCase);

        if (!isPng && !isJpg)
        {
            throw new ArgumentException("Input file must be a PNG or JPG image.");
        }

        if (string.IsNullOrEmpty(outputPath))
        {
            outputPath = inputPath;
        }

        var inputPathByte = Encoding.UTF8.GetBytes(inputPath);
        var outputPathByte = Encoding.UTF8.GetBytes(outputPath);

        fixed (byte* inputPathPtr = inputPathByte)
        fixed (byte* outputPathPtr = outputPathByte)
        {
            int width, height, channels;
            // Load the texture from the input path
            var texture = StbIApi.Loadf((sbyte*)inputPathPtr, &width, &height, &channels, 0);
            if (texture == null)
            {
                throw new Exception($"Failed to load texture from {inputPath}");
            }

            TextureProcessing.SetChannels(new Span<float>(texture, width * height * channels), values, indices, channels);
            
            var bytes = ToByteArray(new ReadOnlySpan<float>(texture, width * height * channels));
            fixed (byte* bytesPtr = bytes)
            {
                if (isPng)
                {
                    StbIApi.WritePng((sbyte*)outputPathPtr, width, height, channels, (float*)bytesPtr, width * channels);
                }
                else if (isJpg)
                {
                    StbIApi.WriteJpg((sbyte*)outputPathPtr, width, height, channels, (float*)bytesPtr, 90);
                }
            }
        }
    }
}

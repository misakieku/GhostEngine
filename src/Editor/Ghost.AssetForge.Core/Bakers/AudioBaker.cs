using Ghost.Core;
using System.Buffers.Binary;

namespace Ghost.AssetForge.Core.Bakers;

[AssetBaker(Extensions = [".wav", ".ogg", ".flac", ".mp3"], SettingsType = typeof(AudioBakeSettings), SettingsVersion = AudioBakeSettings.VERSION)]
internal sealed class AudioBaker : IAssetBaker
{
    private const uint RIFF_MAGIC = 0x46464952; // "RIFF"
    private const uint WAVE_MAGIC = 0x45564157; // "WAVE"
    private const uint FMT_CHUNK_ID = 0x20746D66; // "fmt "
    private const uint DATA_CHUNK_ID = 0x61746164; // "data"

    public async Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        var audioSettings = settings as AudioBakeSettings ?? new AudioBakeSettings();
        var ext = Path.GetExtension(src);
        var isAlreadyCompressed = ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
                                  ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                                  ext.Equals(".flac", StringComparison.OrdinalIgnoreCase);

        ctx.OutputAssetType = AssetType.Audio;

        // Skip outer pack LZ4 compression for streamed and already-compressed formats so FMOD can seek/stream byte ranges directly from GSPK.
        ctx.CompressOutput = audioSettings.LoadMode != AudioLoadMode.Stream && !isAlreadyCompressed;

        await using var fs = File.OpenRead(src);
        var header = new AudioContentHeader
        {
            loadMode = audioSettings.LoadMode,
            defaultBus = audioSettings.DefaultBus,
            loopStartSamples = audioSettings.LoopStartSamples,
            loopEndSamples = audioSettings.LoopEndSamples,
            dataOffset = 0,
            dataSize = fs.Length,
        };

        if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            TryPopulateWavMetadata(fs, ref header);
            fs.Position = 0;
        }

        ctx.SetAssetHeader(in header);
        await fs.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
    }

    private static void TryPopulateWavMetadata(Stream stream, ref AudioContentHeader header)
    {
        if (stream.Length < 12)
        {
            return;
        }

        Span<byte> scratch = stackalloc byte[16];
        if (!TryReadExact(stream, scratch[..12]))
        {
            return;
        }

        var riff = BinaryPrimitives.ReadUInt32LittleEndian(scratch[..4]);
        var wave = BinaryPrimitives.ReadUInt32LittleEndian(scratch.Slice(8, 4));
        if (riff != RIFF_MAGIC || wave != WAVE_MAGIC)
        {
            return;
        }

        ushort channels = 0;
        uint sampleRate = 0;
        uint byteRate = 0;
        ushort bitsPerSample = 0;
        uint dataBytes = 0;

        while (stream.Position + 8 <= stream.Length)
        {
            if (!TryReadExact(stream, scratch[..8]))
            {
                break;
            }

            var chunkId = BinaryPrimitives.ReadUInt32LittleEndian(scratch[..4]);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(scratch.Slice(4, 4));
            var chunkEnd = stream.Position + chunkSize;

            if (chunkId == FMT_CHUNK_ID && chunkSize >= 16)
            {
                if (!TryReadExact(stream, scratch[..16]))
                {
                    break;
                }

                channels = BinaryPrimitives.ReadUInt16LittleEndian(scratch.Slice(2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(scratch.Slice(4, 4));
                byteRate = BinaryPrimitives.ReadUInt32LittleEndian(scratch.Slice(8, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(scratch.Slice(14, 2));
            }
            else if (chunkId == DATA_CHUNK_ID)
            {
                dataBytes = chunkSize;
                if (channels > 0 && sampleRate > 0)
                {
                    break;
                }
            }

            // RIFF chunks are padded to even byte boundaries.
            var paddedEnd = chunkEnd + (chunkSize & 1u);
            if (paddedEnd <= stream.Position || paddedEnd > stream.Length)
            {
                break;
            }

            stream.Position = paddedEnd;
        }

        if (channels > 0 && sampleRate > 0)
        {
            header.channels = (byte)Math.Min(channels, byte.MaxValue);
            header.bitDepth = (byte)Math.Min(bitsPerSample, byte.MaxValue);
            header.sampleRate = sampleRate;
            if (byteRate > 0 && dataBytes > 0)
            {
                header.durationSeconds = (float)((double)dataBytes / byteRate);
            }
        }
    }

    private static bool TryReadExact(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }
}

using System.Buffers;
using System.IO.Compression;

namespace Ghost.Engine.Streaming;

internal static class StreamingReadUtility
{
    public static bool TryReadAndDecompressZstd(IAsyncPageReader pageReader, in PageReadRequest request, Span<byte> destination, out int bytesWritten)
    {
        var rented = ArrayPool<byte>.Shared.Rent(request.length);
        try
        {
            var compressedSpan = rented.AsSpan(0, request.length);
            var readRes = pageReader.Read(in request, compressedSpan);
            if (readRes.IsSuccess && ZstandardDecoder.TryDecompress(compressedSpan, destination, out bytesWritten))
            {
                return true;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        bytesWritten = 0;
        return false;
    }
}

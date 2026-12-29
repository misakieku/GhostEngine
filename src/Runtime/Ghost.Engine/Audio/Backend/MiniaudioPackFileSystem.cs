using Ghost.Engine.Streaming;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// NativeAOT-safe callback bridge letting <c>miniaudio.dll</c> stream byte ranges directly from <see cref="IAsyncPageReader"/>.
/// </summary>
internal static unsafe class MiniaudioPackFileSystem
{
    private const int RC_OK = 0;
    private const int RC_EOF = 1;
    private const int RC_ERROR = -1;

    private sealed class StreamHandle
    {
        public readonly IAsyncPageReader pageReader;
        public readonly int fileId;
        public readonly long baseOffset;
        public readonly long length;
        public long position;

        public StreamHandle(IAsyncPageReader pageReader, int fileId, long baseOffset, long length)
        {
            this.pageReader = pageReader;
            this.fileId = fileId;
            this.baseOffset = baseOffset;
            this.length = length;
        }
    }

    private static readonly ConcurrentDictionary<int, StreamHandle> s_handles = new();
    private static int s_nextHandleId;

    public static int Register(IAsyncPageReader pageReader, int fileId, long baseOffset, long length)
    {
        var id = Interlocked.Increment(ref s_nextHandleId);
        s_handles[id] = new StreamHandle(pageReader, fileId, baseOffset, length);
        return id;
    }

    public static void Unregister(int handleId)
    {
        if (handleId > 0)
        {
            s_handles.TryRemove(handleId, out _);
        }
    }

    public static delegate* unmanaged[Cdecl]<void*, void*, nuint, nuint*, int> ReadCallback => &OnRead;
    public static delegate* unmanaged[Cdecl]<void*, long, int, int> SeekCallback => &OnSeek;
    public static delegate* unmanaged[Cdecl]<void*, long*, int> TellCallback => &OnTell;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnRead(void* userData, void* bufferOut, nuint bytesToRead, nuint* bytesRead)
    {
        try
        {
            if (bytesRead != null)
            {
                *bytesRead = 0;
            }

            if (!s_handles.TryGetValue((int)(nint)userData, out var handle))
            {
                return RC_ERROR;
            }

            var remaining = handle.length - handle.position;
            if (remaining <= 0)
            {
                return RC_EOF;
            }

            var toRead = (int)Math.Min((long)bytesToRead, remaining);
            var req = new PageReadRequest(handle.fileId, handle.baseOffset + handle.position, toRead);
            var dst = new Span<byte>(bufferOut, toRead);

            var res = handle.pageReader.Read(in req, dst);
            if (res.IsFailure)
            {
                return RC_ERROR;
            }

            var actual = res.Value;
            handle.position += actual;
            if (bytesRead != null)
            {
                *bytesRead = (nuint)actual;
            }

            return actual < toRead ? RC_EOF : RC_OK;
        }
        catch
        {
            return RC_ERROR;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSeek(void* userData, long byteOffset, int origin)
    {
        try
        {
            if (!s_handles.TryGetValue((int)(nint)userData, out var handle))
            {
                return RC_ERROR;
            }

            var target = origin switch
            {
                0 => byteOffset,
                1 => handle.position + byteOffset,
                2 => handle.length + byteOffset,
                _ => -1,
            };

            if (target < 0 || target > handle.length)
            {
                return RC_ERROR;
            }

            handle.position = target;
            return RC_OK;
        }
        catch
        {
            return RC_ERROR;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnTell(void* userData, long* cursorOut)
    {
        try
        {
            if (!s_handles.TryGetValue((int)(nint)userData, out var handle))
            {
                return RC_ERROR;
            }

            if (cursorOut != null)
            {
                *cursorOut = handle.position;
            }

            return RC_OK;
        }
        catch
        {
            return RC_ERROR;
        }
    }
}

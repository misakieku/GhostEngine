using Ghost.Engine.Streaming;
using Ghost.FMOD.Core;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// NativeAOT-safe per-sound FMOD file callback bridge that streams byte ranges directly from <see cref="IAsyncPageReader"/>.
/// </summary>
internal static unsafe class FmodPackFileSystem
{
    private sealed class StreamDescriptor
    {
        public readonly IAsyncPageReader pageReader;
        public readonly int fileId;
        public readonly long baseOffset;
        public readonly long length;

        public StreamDescriptor(IAsyncPageReader pageReader, int fileId, long baseOffset, long length)
        {
            this.pageReader = pageReader;
            this.fileId = fileId;
            this.baseOffset = baseOffset;
            this.length = length;
        }
    }

    private sealed class OpenHandle
    {
        public readonly StreamDescriptor descriptor;
        public long position;

        public OpenHandle(StreamDescriptor descriptor)
        {
            this.descriptor = descriptor;
        }
    }

    private static readonly ConcurrentDictionary<int, StreamDescriptor> s_streams = new();
    private static readonly ConcurrentDictionary<int, OpenHandle> s_openHandles = new();
    private static int s_nextStreamId;
    private static int s_nextHandleId;

    public static int RegisterStream(IAsyncPageReader pageReader, int fileId, long baseOffset, long length)
    {
        var id = Interlocked.Increment(ref s_nextStreamId);
        s_streams[id] = new StreamDescriptor(pageReader, fileId, baseOffset, length);
        return id;
    }

    public static void UnregisterStream(int streamId)
    {
        if (streamId > 0)
        {
            s_streams.TryRemove(streamId, out _);
        }
    }

    public static void PopulateExInfo(ref CREATESOUNDEXINFO exinfo, int streamId)
    {
        exinfo.fileuseropen_internal = (nint)(delegate* unmanaged[Cdecl]<IntPtr, uint*, IntPtr*, IntPtr, RESULT>)&OnOpen;
        exinfo.fileuserclose_internal = (nint)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, RESULT>)&OnClose;
        exinfo.fileuserread_internal = (nint)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, uint*, IntPtr, RESULT>)&OnRead;
        exinfo.fileuserseek_internal = (nint)(delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr, RESULT>)&OnSeek;
        exinfo.fileuserdata = (nint)streamId;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static RESULT OnOpen(IntPtr name, uint* filesize, IntPtr* handle, IntPtr userdata)
    {
        try
        {
            var streamId = (int)userdata;
            if (!s_streams.TryGetValue(streamId, out var descriptor))
            {
                return RESULT.ERR_FILE_NOTFOUND;
            }

            var handleId = Interlocked.Increment(ref s_nextHandleId);
            s_openHandles[handleId] = new OpenHandle(descriptor);
            *filesize = (uint)Math.Clamp(descriptor.length, 0L, uint.MaxValue);
            *handle = (nint)handleId;
            return RESULT.OK;
        }
        catch
        {
            return RESULT.ERR_FILE_BAD;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static RESULT OnClose(IntPtr handle, IntPtr userdata)
    {
        try
        {
            s_openHandles.TryRemove((int)handle, out _);
            return RESULT.OK;
        }
        catch
        {
            return RESULT.OK;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static RESULT OnRead(IntPtr handle, IntPtr buffer, uint sizebytes, uint* bytesread, IntPtr userdata)
    {
        try
        {
            *bytesread = 0;
            if (!s_openHandles.TryGetValue((int)handle, out var open))
            {
                return RESULT.ERR_INVALID_HANDLE;
            }

            var remaining = open.descriptor.length - open.position;
            if (remaining <= 0)
            {
                return RESULT.ERR_FILE_EOF;
            }

            var toRead = (int)Math.Min(sizebytes, remaining);
            var req = new PageReadRequest(open.descriptor.fileId, open.descriptor.baseOffset + open.position, toRead);
            var dst = new Span<byte>((void*)buffer, toRead);

            var result = open.descriptor.pageReader.Read(in req, dst);
            if (result.IsFailure)
            {
                return RESULT.ERR_FILE_BAD;
            }

            var actual = result.Value;
            open.position += actual;
            *bytesread = (uint)actual;
            return actual < sizebytes ? RESULT.ERR_FILE_EOF : RESULT.OK;
        }
        catch
        {
            return RESULT.ERR_FILE_BAD;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static RESULT OnSeek(IntPtr handle, uint pos, IntPtr userdata)
    {
        try
        {
            if (!s_openHandles.TryGetValue((int)handle, out var open))
            {
                return RESULT.ERR_INVALID_HANDLE;
            }

            if (pos > open.descriptor.length)
            {
                return RESULT.ERR_FILE_COULDNOTSEEK;
            }

            open.position = pos;
            return RESULT.OK;
        }
        catch
        {
            return RESULT.ERR_FILE_COULDNOTSEEK;
        }
    }
}

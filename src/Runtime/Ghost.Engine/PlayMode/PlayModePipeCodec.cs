using System.Buffers.Binary;
using System.IO;
using System.Text;
using Ghost.Core;

namespace Ghost.Engine.PlayMode;

/// <summary>
/// Message types exchanged over the out-of-process play mode named pipe.
/// </summary>
public enum PlayModeMessageType : byte
{
    Ready = 1,
    Log = 2,
    Exiting = 3,
    Stop = 10,
    AssetReimported = 11,
}

/// <summary>
/// Decoded message from the play mode named pipe.
/// </summary>
public readonly struct PlayModeMessage
{
    public PlayModeMessageType Type { get; init; }
    public int ProcessId { get; init; }
    public int ExitCode { get; init; }
    public LogLevel LogLevel { get; init; }
    public string? Text { get; init; }
    public string? StackTrace { get; init; }
    public Guid AssetGuid { get; init; }
}

/// <summary>
/// NativeAOT-safe binary codec for the out-of-process play mode named pipe protocol.
/// </summary>
public static class PlayModePipeCodec
{
    private const int MaxPayloadLength = 4 * 1024 * 1024;
    private const int HeaderLength = 5;

    /// <summary>
    /// Writes a <see cref="PlayModeMessageType.Ready"/> frame containing the child process ID.
    /// </summary>
    public static async Task WriteReadyAsync(Stream stream, int processId, CancellationToken ct = default)
    {
        byte[] buffer = new byte[HeaderLength + 4];
        WriteHeader(buffer, PlayModeMessageType.Ready, 4);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(HeaderLength), processId);
        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a <see cref="PlayModeMessageType.Log"/> frame containing a log entry.
    /// </summary>
    public static async Task WriteLogAsync(Stream stream, LogLevel level, string message, string? stackTrace, CancellationToken ct = default)
    {
        int msgByteCount = Encoding.UTF8.GetByteCount(message);
        int stackByteCount = stackTrace != null ? Encoding.UTF8.GetByteCount(stackTrace) : 0;
        int payloadLen = 1 + 4 + msgByteCount + 4 + stackByteCount;
        if (payloadLen > MaxPayloadLength)
        {
            throw new InvalidDataException($"PlayMode log payload length {payloadLen} exceeds maximum {MaxPayloadLength}.");
        }

        byte[] buffer = new byte[HeaderLength + payloadLen];
        WriteHeader(buffer, PlayModeMessageType.Log, payloadLen);
        Span<byte> payload = buffer.AsSpan(HeaderLength);
        payload[0] = (byte)level;
        BinaryPrimitives.WriteInt32LittleEndian(payload.Slice(1), msgByteCount);
        Encoding.UTF8.GetBytes(message, payload.Slice(5, msgByteCount));
        BinaryPrimitives.WriteInt32LittleEndian(payload.Slice(5 + msgByteCount), stackTrace != null ? stackByteCount : -1);
        if (stackTrace != null)
        {
            Encoding.UTF8.GetBytes(stackTrace, payload.Slice(9 + msgByteCount, stackByteCount));
        }

        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a <see cref="PlayModeMessageType.Exiting"/> frame containing the child exit code.
    /// </summary>
    public static async Task WriteExitingAsync(Stream stream, int exitCode, CancellationToken ct = default)
    {
        byte[] buffer = new byte[HeaderLength + 4];
        WriteHeader(buffer, PlayModeMessageType.Exiting, 4);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(HeaderLength), exitCode);
        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a <see cref="PlayModeMessageType.Stop"/> frame requesting graceful shutdown.
    /// </summary>
    public static async Task WriteStopAsync(Stream stream, CancellationToken ct = default)
    {
        byte[] buffer = new byte[HeaderLength];
        WriteHeader(buffer, PlayModeMessageType.Stop, 0);
        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a <see cref="PlayModeMessageType.AssetReimported"/> frame notifying of an asset reimport.
    /// </summary>
    public static async Task WriteAssetReimportedAsync(Stream stream, Guid assetGuid, CancellationToken ct = default)
    {
        byte[] buffer = new byte[HeaderLength + 16];
        WriteHeader(buffer, PlayModeMessageType.AssetReimported, 16);
        assetGuid.TryWriteBytes(buffer.AsSpan(HeaderLength, 16));
        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the next message from the pipe stream, returning <see langword="null"/> on EOF, cancellation, or stream I/O closure.
    /// </summary>
    public static async Task<PlayModeMessage?> TryReadMessageAsync(Stream stream, CancellationToken ct = default)
    {
        byte[] header = new byte[HeaderLength];
        int headerRead;
        try
        {
            headerRead = await ReadExactOrEofAsync(stream, header, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }

        if (headerRead == 0)
        {
            return null;
        }

        if (headerRead < HeaderLength)
        {
            return null;
        }

        var type = (PlayModeMessageType)header[0];
        int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (payloadLen < 0 || payloadLen > MaxPayloadLength)
        {
            throw new InvalidDataException($"Invalid PlayMode pipe payload length: {payloadLen}.");
        }

        byte[] payload = payloadLen > 0 ? new byte[payloadLen] : Array.Empty<byte>();
        if (payloadLen > 0)
        {
            int payloadRead;
            try
            {
                payloadRead = await ReadExactOrEofAsync(stream, payload, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }

            if (payloadRead < payloadLen)
            {
                return null;
            }
        }

        return DecodePayload(type, payload);
    }

    private static void WriteHeader(Span<byte> destination, PlayModeMessageType type, int payloadLength)
    {
        destination[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(1), payloadLength);
    }

    private static PlayModeMessage DecodePayload(PlayModeMessageType type, ReadOnlySpan<byte> payload)
    {
        switch (type)
        {
            case PlayModeMessageType.Ready:
                if (payload.Length < 4)
                {
                    throw new InvalidDataException("Truncated Ready payload.");
                }

                return new PlayModeMessage
                {
                    Type = type,
                    ProcessId = BinaryPrimitives.ReadInt32LittleEndian(payload),
                };

            case PlayModeMessageType.Exiting:
                if (payload.Length < 4)
                {
                    throw new InvalidDataException("Truncated Exiting payload.");
                }

                return new PlayModeMessage
                {
                    Type = type,
                    ExitCode = BinaryPrimitives.ReadInt32LittleEndian(payload),
                };

            case PlayModeMessageType.Stop:
                return new PlayModeMessage
                {
                    Type = type,
                };

            case PlayModeMessageType.AssetReimported:
                if (payload.Length < 16)
                {
                    throw new InvalidDataException("Truncated AssetReimported payload.");
                }

                return new PlayModeMessage
                {
                    Type = type,
                    AssetGuid = new Guid(payload.Slice(0, 16)),
                };

            case PlayModeMessageType.Log:
                if (payload.Length < 9)
                {
                    throw new InvalidDataException("Truncated Log payload.");
                }

                var level = (LogLevel)payload[0];
                int msgLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(1));
                if (msgLen < 0 || 5 + msgLen + 4 > payload.Length)
                {
                    throw new InvalidDataException("Invalid Log message length.");
                }

                string msg = Encoding.UTF8.GetString(payload.Slice(5, msgLen));
                int stackLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(5 + msgLen));
                string? stack = null;
                if (stackLen >= 0)
                {
                    if (9 + msgLen + stackLen > payload.Length)
                    {
                        throw new InvalidDataException("Invalid Log stack trace length.");
                    }

                    stack = Encoding.UTF8.GetString(payload.Slice(9 + msgLen, stackLen));
                }

                return new PlayModeMessage
                {
                    Type = type,
                    LogLevel = level,
                    Text = msg,
                    StackTrace = stack,
                };

            default:
                throw new InvalidDataException($"Unknown PlayMode message type: {(byte)type}.");
        }
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }
}

using Ghost.Core;

namespace Ghost.Engine.Streaming;

/// <summary>
/// Describes a contiguous byte-range read from a file previously registered with <see cref="IAsyncPageReader"/>.
/// </summary>
public readonly struct PageReadRequest : IEquatable<PageReadRequest>
{
    public const int INVALID_FILE_ID = -1;

    public readonly int fileId;
    public readonly long offset;
    public readonly int length;

    public bool IsValid => fileId >= 0 && offset >= 0 && length > 0;

    public PageReadRequest(int fileId, long offset, int length)
    {
        this.fileId = fileId;
        this.offset = offset;
        this.length = length;
    }

    public bool Equals(PageReadRequest other) => fileId == other.fileId && offset == other.offset && length == other.length;
    public override bool Equals(object? obj) => obj is PageReadRequest other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(fileId, offset, length);
}

/// <summary>
/// Abstraction for explicit async/sync page and tile reads with a bounded CPU cache and cancellation support.
/// </summary>
/// <remarks>
/// Designed as a portable seam: <see cref="RandomAccessPageReader"/> handles cross-platform file I/O today,
/// while a Windows/D3D12 DirectStorage implementation can be plugged in behind this interface without changing
/// streaming managers.
/// </remarks>
public interface IAsyncPageReader : IDisposable
{
    long CacheBudgetBytes { get; }
    long CachedBytes { get; }

    /// <summary>
    /// Registers a backing file path and returns a stable non-negative file identifier for <see cref="PageReadRequest"/>.
    /// </summary>
    int RegisterFile(string filePath);

    /// <summary>
    /// Reads the requested byte range synchronously into <paramref name="destination"/>, servicing from cache when possible.
    /// </summary>
    Result<int> Read(in PageReadRequest request, Span<byte> destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the requested byte range asynchronously into <paramref name="destination"/>, servicing from cache when possible.
    /// </summary>
    ValueTask<Result<int>> ReadAsync(PageReadRequest request, Memory<byte> destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues a best-effort asynchronous prefetch of the given requests sorted by file and offset.
    /// </summary>
    void Prefetch(ReadOnlySpan<PageReadRequest> requests, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evicts all entries from the bounded CPU cache.
    /// </summary>
    void ClearCache();

    /// <summary>
    /// Updates the bounded CPU cache budget in bytes, evicting least-recently-used entries if needed.
    /// </summary>
    void SetCacheBudget(long cacheBudgetBytes) { }
}

using Ghost.Core;
using Microsoft.Win32.SafeHandles;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

/// <summary>
/// Cross-platform <see cref="IAsyncPageReader"/> backed by <see cref="RandomAccess"/> and a bounded native-memory LRU cache.
/// </summary>
public sealed class RandomAccessPageReader : IAsyncPageReader
{
    public const long DEFAULT_CACHE_BUDGET_BYTES = 128L * 1024L * 1024L;

    private sealed class RegisteredFile : IDisposable
    {
        public readonly string path;
        public readonly SafeFileHandle handle;

        public RegisteredFile(string path, SafeFileHandle handle)
        {
            this.path = path;
            this.handle = handle;
        }

        public void Dispose()
        {
            handle.Dispose();
        }
    }

    private unsafe struct CacheNode
    {
        public PageReadRequest key;
        public byte* ptr;
        public int length;
        public int prev;
        public int next;
    }

    private readonly Lock _fileLock = new();
    private readonly List<RegisteredFile> _files = new();
    private readonly Dictionary<string, int> _pathToFileId = new(StringComparer.Ordinal);

    private readonly Lock _cacheLock = new();
    private readonly Dictionary<PageReadRequest, int> _cacheMap = new();
    private CacheNode[] _nodes = new CacheNode[64];
    private readonly Stack<int> _freeNodes = new();
    private int _nextNodeIndex;
    private int _lruHead = -1; // Most recently used
    private int _lruTail = -1; // Least recently used
    private long _cachedBytes;
    private long _cacheBudgetBytes;

    private bool _disposed;

    public long CacheBudgetBytes => Volatile.Read(ref _cacheBudgetBytes);
    public long CachedBytes => Volatile.Read(ref _cachedBytes);

    public RandomAccessPageReader(long cacheBudgetBytes = DEFAULT_CACHE_BUDGET_BYTES)
    {
        _cacheBudgetBytes = Math.Max(0L, cacheBudgetBytes);
    }

    ~RandomAccessPageReader()
    {
        Dispose();
    }

    public int RegisterFile(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return PageReadRequest.INVALID_FILE_ID;
        }

        lock (_fileLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_pathToFileId.TryGetValue(filePath, out var existingId))
            {
                return existingId;
            }

            SafeFileHandle handle;
            try
            {
                handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous | FileOptions.RandomAccess);
            }
            catch (Exception ex)
            {
                Logger.Error($"RandomAccessPageReader failed to open '{filePath}': {ex.Message}");
                return PageReadRequest.INVALID_FILE_ID;
            }

            var fileId = _files.Count;
            _files.Add(new RegisteredFile(filePath, handle));
            _pathToFileId[filePath] = fileId;
            return fileId;
        }
    }

    public Result<int> Read(in PageReadRequest request, Span<byte> destination, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result.Failure("Page read was cancelled.");
        }

        if (!request.IsValid || destination.Length < request.length)
        {
            return Result.Failure("Invalid page read request or destination buffer is too small.");
        }

        if (TryReadFromCache(request, destination))
        {
            return request.length;
        }

        var file = GetRegisteredFile(request.fileId);
        if (file == null)
        {
            return Result.Failure($"Unknown file ID {request.fileId}.");
        }

        var totalRead = 0;
        try
        {
            while (totalRead < request.length)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Result.Failure("Page read was cancelled.");
                }

                var bytesRead = RandomAccess.Read(file.handle, destination.Slice(totalRead, request.length - totalRead), request.offset + totalRead);
                if (bytesRead == 0)
                {
                    return Result.Failure($"Unexpected EOF reading {request.length} bytes at offset {request.offset} from '{file.path}'.");
                }
                totalRead += bytesRead;
            }
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to read page from '{file.path}': {ex.Message}");
        }

        TryInsertIntoCache(request, destination[..request.length]);
        return totalRead;
    }

    public async ValueTask<Result<int>> ReadAsync(PageReadRequest request, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result.Failure("Page read was cancelled.");
        }

        if (!request.IsValid || destination.Length < request.length)
        {
            return Result.Failure("Invalid page read request or destination buffer is too small.");
        }

        if (TryReadFromCache(request, destination.Span))
        {
            return request.length;
        }

        var file = GetRegisteredFile(request.fileId);
        if (file == null)
        {
            return Result.Failure($"Unknown file ID {request.fileId}.");
        }

        var totalRead = 0;
        try
        {
            while (totalRead < request.length)
            {
                var bytesRead = await RandomAccess.ReadAsync(file.handle, destination.Slice(totalRead, request.length - totalRead), request.offset + totalRead, cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    return Result.Failure($"Unexpected EOF reading {request.length} bytes at offset {request.offset} from '{file.path}'.");
                }
                totalRead += bytesRead;
            }
        }
        catch (OperationCanceledException)
        {
            return Result.Failure("Page read was cancelled.");
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to read page from '{file.path}': {ex.Message}");
        }

        TryInsertIntoCache(request, destination.Span[..request.length]);
        return totalRead;
    }

    public void Prefetch(ReadOnlySpan<PageReadRequest> requests, CancellationToken cancellationToken = default)
    {
        if (_cacheBudgetBytes <= 0 || requests.Length == 0 || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var copy = requests.ToArray();
        Array.Sort(copy, static (a, b) =>
        {
            var fileCmp = a.fileId.CompareTo(b.fileId);
            return fileCmp != 0 ? fileCmp : a.offset.CompareTo(b.offset);
        });

        _ = Task.Run(async () =>
        {
            for (var i = 0; i < copy.Length; i++)
            {
                if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _disposed))
                {
                    return;
                }

                var req = copy[i];
                if (!req.IsValid || req.length > _cacheBudgetBytes || ContainsInCache(req))
                {
                    continue;
                }

                var scratch = ArrayPool<byte>.Shared.Rent(req.length);
                try
                {
                    await ReadAsync(req, scratch.AsMemory(0, req.length), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(scratch);
                }
            }
        }, cancellationToken);
    }

    public unsafe void ClearCache()
    {
        lock (_cacheLock)
        {
            foreach (var nodeIdx in _cacheMap.Values)
            {
                var ptr = _nodes[nodeIdx].ptr;
                if (ptr != null)
                {
                    NativeMemory.Free(ptr);
                }
                _nodes[nodeIdx] = default;
                _freeNodes.Push(nodeIdx);
            }

            _cacheMap.Clear();
            _lruHead = -1;
            _lruTail = -1;
            Volatile.Write(ref _cachedBytes, 0L);
        }
    }

    public void SetCacheBudget(long cacheBudgetBytes)
    {
        var clamped = Math.Max(0L, cacheBudgetBytes);
        lock (_cacheLock)
        {
            Volatile.Write(ref _cacheBudgetBytes, clamped);
            while (_cachedBytes > clamped && _lruTail != -1)
            {
                EvictTail();
            }
        }
    }

    private RegisteredFile? GetRegisteredFile(int fileId)
    {
        lock (_fileLock)
        {
            return (fileId >= 0 && fileId < _files.Count) ? _files[fileId] : null;
        }
    }

    private bool ContainsInCache(PageReadRequest request)
    {
        lock (_cacheLock)
        {
            return _cacheMap.ContainsKey(request);
        }
    }

    private unsafe bool TryReadFromCache(PageReadRequest request, Span<byte> destination)
    {
        if (_cacheBudgetBytes <= 0)
        {
            return false;
        }

        lock (_cacheLock)
        {
            if (!_cacheMap.TryGetValue(request, out var nodeIdx))
            {
                return false;
            }

            ref readonly var node = ref _nodes[nodeIdx];
            new ReadOnlySpan<byte>(node.ptr, node.length).CopyTo(destination);
            MoveToHead(nodeIdx);
            return true;
        }
    }

    private unsafe void TryInsertIntoCache(PageReadRequest request, ReadOnlySpan<byte> data)
    {
        if (_cacheBudgetBytes <= 0 || request.length > _cacheBudgetBytes)
        {
            return;
        }

        lock (_cacheLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_cacheMap.TryGetValue(request, out var existingIdx))
            {
                MoveToHead(existingIdx);
                return;
            }

            while (_cachedBytes + request.length > _cacheBudgetBytes && _lruTail != -1)
            {
                EvictTail();
            }

            var pData = (byte*)NativeMemory.Alloc((nuint)request.length);
            data.CopyTo(new Span<byte>(pData, request.length));

            var nodeIdx = AllocateNode();
            _nodes[nodeIdx] = new CacheNode
            {
                key = request,
                ptr = pData,
                length = request.length,
                prev = -1,
                next = _lruHead,
            };

            if (_lruHead != -1)
            {
                _nodes[_lruHead].prev = nodeIdx;
            }
            else
            {
                _lruTail = nodeIdx;
            }

            _lruHead = nodeIdx;
            _cacheMap[request] = nodeIdx;
            Volatile.Write(ref _cachedBytes, _cachedBytes + request.length);
        }
    }

    private int AllocateNode()
    {
        if (_freeNodes.Count > 0)
        {
            return _freeNodes.Pop();
        }

        if (_nextNodeIndex == _nodes.Length)
        {
            Array.Resize(ref _nodes, _nodes.Length * 2);
        }

        return _nextNodeIndex++;
    }

    private void MoveToHead(int nodeIdx)
    {
        if (nodeIdx == _lruHead)
        {
            return;
        }

        var prev = _nodes[nodeIdx].prev;
        var next = _nodes[nodeIdx].next;

        if (prev != -1)
        {
            _nodes[prev].next = next;
        }
        if (next != -1)
        {
            _nodes[next].prev = prev;
        }
        else
        {
            _lruTail = prev;
        }

        _nodes[nodeIdx].prev = -1;
        _nodes[nodeIdx].next = _lruHead;
        if (_lruHead != -1)
        {
            _nodes[_lruHead].prev = nodeIdx;
        }
        _lruHead = nodeIdx;
    }

    private unsafe void EvictTail()
    {
        var tailIdx = _lruTail;
        if (tailIdx == -1)
        {
            return;
        }

        var prev = _nodes[tailIdx].prev;
        var evictedKey = _nodes[tailIdx].key;
        var evictedPtr = _nodes[tailIdx].ptr;
        var evictedLen = _nodes[tailIdx].length;

        if (prev != -1)
        {
            _nodes[prev].next = -1;
        }
        else
        {
            _lruHead = -1;
        }
        _lruTail = prev;

        _cacheMap.Remove(evictedKey);
        if (evictedPtr != null)
        {
            NativeMemory.Free(evictedPtr);
        }
        _nodes[tailIdx] = default;
        _freeNodes.Push(tailIdx);
        Volatile.Write(ref _cachedBytes, _cachedBytes - evictedLen);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearCache();

        lock (_fileLock)
        {
            for (var i = 0; i < _files.Count; i++)
            {
                _files[i].Dispose();
            }
            _files.Clear();
            _pathToFileId.Clear();
        }

        GC.SuppressFinalize(this);
    }
}

#if GHOST_UNITTEST
using Ghost.Engine.Streaming;
#endif

namespace Ghost.UnitTest.Streaming;

#if GHOST_UNITTEST
[TestClass]
public sealed class AsyncPageReaderTests
{
    private string _tempFilePath = null!;
    private byte[] _testData = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempFilePath = Path.Combine(Path.GetTempPath(), $"ghost_page_reader_test_{Guid.NewGuid():N}.bin");
        _testData = new byte[16 * 1024];
        for (var i = 0; i < _testData.Length; i++)
        {
            _testData[i] = (byte)((i * 31 + 17) & 0xFF);
        }
        File.WriteAllBytes(_tempFilePath, _testData);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (!string.IsNullOrEmpty(_tempFilePath) && File.Exists(_tempFilePath))
        {
            File.Delete(_tempFilePath);
        }
    }

    [TestMethod]
    public async Task Test_ReadAndReadAsync_ReturnExactBytesAndCache()
    {
        using var reader = new RandomAccessPageReader(cacheBudgetBytes: 16 * 1024);
        var fileId = reader.RegisterFile(_tempFilePath);
        Assert.IsGreaterThanOrEqualTo(0, fileId);
        Assert.AreEqual(fileId, reader.RegisterFile(_tempFilePath));

        var syncBuf = new byte[4096];
        var req0 = new PageReadRequest(fileId, 0, 4096);
        var syncRes = reader.Read(in req0, syncBuf);
        Assert.IsTrue(syncRes.IsSuccess);
        Assert.AreEqual(4096, syncRes.Value);
        CollectionAssert.AreEqual(_testData.AsSpan(0, 4096).ToArray(), syncBuf);
        Assert.AreEqual(4096L, reader.CachedBytes);

        // Cache hit on same range does not increase CachedBytes.
        var syncBuf2 = new byte[4096];
        var hitRes = reader.Read(in req0, syncBuf2);
        Assert.IsTrue(hitRes.IsSuccess);
        CollectionAssert.AreEqual(syncBuf, syncBuf2);
        Assert.AreEqual(4096L, reader.CachedBytes);

        var asyncBuf = new byte[4096];
        var req1 = new PageReadRequest(fileId, 4096, 4096);
        var asyncRes = await reader.ReadAsync(req1, asyncBuf);
        Assert.IsTrue(asyncRes.IsSuccess);
        Assert.AreEqual(4096, asyncRes.Value);
        CollectionAssert.AreEqual(_testData.AsSpan(4096, 4096).ToArray(), asyncBuf);
        Assert.AreEqual(8192L, reader.CachedBytes);

        reader.SetCacheBudget(4096L);
        Assert.AreEqual(4096L, reader.CacheBudgetBytes);
        Assert.AreEqual(4096L, reader.CachedBytes);

        reader.ClearCache();
        Assert.AreEqual(0L, reader.CachedBytes);
    }

    [TestMethod]
    public void Test_BoundedLruCache_EnforcesBudgetAndBypassOversized()
    {
        using var reader = new RandomAccessPageReader(cacheBudgetBytes: 8192);
        var fileId = reader.RegisterFile(_tempFilePath);
        var dst = new byte[4096];

        for (var i = 0; i < 4; i++)
        {
            var req = new PageReadRequest(fileId, i * 4096, 4096);
            var res = reader.Read(in req, dst);
            Assert.IsTrue(res.IsSuccess);
            CollectionAssert.AreEqual(_testData.AsSpan(i * 4096, 4096).ToArray(), dst);
            Assert.IsLessThanOrEqualTo(8192L, reader.CachedBytes);
        }

        Assert.AreEqual(8192L, reader.CachedBytes);

        // Oversized read bypasses cache and still returns exact bytes.
        var bigDst = new byte[12 * 1024];
        var bigReq = new PageReadRequest(fileId, 0, 12 * 1024);
        var bigRes = reader.Read(in bigReq, bigDst);
        Assert.IsTrue(bigRes.IsSuccess);
        CollectionAssert.AreEqual(_testData.AsSpan(0, 12 * 1024).ToArray(), bigDst);
        Assert.AreEqual(8192L, reader.CachedBytes);
    }

    [TestMethod]
    public async Task Test_Cancellation_ReturnsFailureWithoutThrowing()
    {
        using var reader = new RandomAccessPageReader(cacheBudgetBytes: 8192);
        var fileId = reader.RegisterFile(_tempFilePath);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var dst = new byte[1024];
        var req = new PageReadRequest(fileId, 0, 1024);
        Assert.IsTrue(reader.Read(in req, dst, cts.Token).IsFailure);
        Assert.IsTrue((await reader.ReadAsync(req, dst, cts.Token)).IsFailure);
        Assert.AreEqual(0L, reader.CachedBytes);
    }

    [TestMethod]
    public void Test_Prefetch_WarmsBoundedCache()
    {
        using var reader = new RandomAccessPageReader(cacheBudgetBytes: 8192);
        var fileId = reader.RegisterFile(_tempFilePath);
        Span<PageReadRequest> reqs = stackalloc PageReadRequest[3];
        reqs[0] = new PageReadRequest(fileId, 8192, 4096);
        reqs[1] = new PageReadRequest(fileId, 0, 4096);
        reqs[2] = new PageReadRequest(fileId, 4096, 4096);

        reader.Prefetch(reqs);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (reader.CachedBytes < 8192L && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(5);
        }

        Assert.AreEqual(8192L, reader.CachedBytes);
    }
}
#endif

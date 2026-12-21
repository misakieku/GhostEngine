using Ghost.Core;
using Ghost.Graphics;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Collections.Concurrent;

namespace Ghost.Engine.Streaming;

internal class ResourceStreamingProcessor
{
    public const int DEFAULT_MAX_UPLOADS_PER_FRAME = 8;

    private readonly ConcurrentQueue<IProcessableAssetEntry> _pendingProcess;
    private readonly ConcurrentQueue<IUploadableAssetEntry> _pendingUpload;
    private readonly ConcurrentQueue<IShaderCommitableAssetEntry> _pendingShaderCommit;
    private readonly ConcurrentQueue<ICommitableAssetEntry> _pendingCommit;
    private readonly ConcurrentQueue<IUploadableAssetEntry> _pendingFinalize;
    private readonly List<IUploadableAssetEntry> _recordedUploads;
    private readonly List<IUploadableAssetEntry> _deferredUploads;
    private SubmissionHandle _pendingCopySubmission;

    public int MaxUploadsPerFrame { get; set; } = DEFAULT_MAX_UPLOADS_PER_FRAME;

    public ResourceStreamingProcessor()
    {
        _pendingProcess = new ConcurrentQueue<IProcessableAssetEntry>();
        _pendingUpload = new ConcurrentQueue<IUploadableAssetEntry>();
        _pendingShaderCommit = new ConcurrentQueue<IShaderCommitableAssetEntry>();
        _pendingCommit = new ConcurrentQueue<ICommitableAssetEntry>();
        _pendingFinalize = new ConcurrentQueue<IUploadableAssetEntry>();
        _recordedUploads = new List<IUploadableAssetEntry>(DEFAULT_MAX_UPLOADS_PER_FRAME);
        _deferredUploads = new List<IUploadableAssetEntry>(DEFAULT_MAX_UPLOADS_PER_FRAME);
    }

    public bool EnqueueForProcess(AssetEntry entry)
    {
        if (entry is IUploadableAssetEntry uploadable)
        {
            _pendingUpload.Enqueue(uploadable);
            return true;
        }

        if (entry is IShaderCommitableAssetEntry shaderCommitable)
        {
            _pendingShaderCommit.Enqueue(shaderCommitable);
            return true;
        }

        if (entry is ICommitableAssetEntry commitable)
        {
            _pendingCommit.Enqueue(commitable);
            return true;
        }

        if (entry is IProcessableAssetEntry processable)
        {
            _pendingProcess.Enqueue(processable);
            return true;
        }

        return false;
    }

    public void ProcessPendingCommits(in RenderContext context)
    {
        while (_pendingCommit.TryDequeue(out var entry))
        {
            var assetEntry = (AssetEntry)entry;
            if (entry.State != AssetState.Loaded)
            {
                Logger.Warning($"Asset {entry.AssetId} is in state {entry.State}, expected Loaded. Skipping commit.");
                continue;
            }

            if (assetEntry.IsStaging)
            {
                assetEntry.Manager.CompleteStagingCommit(assetEntry, context, commandBuffer: null);
                continue;
            }

            var result = entry.OnCommit(context);
            if (result.IsFailure)
            {
                assetEntry.State = AssetState.Failed;
                Logger.Error($"Failed to commit asset {entry.AssetId}: {result.Message}");
                continue;
            }

            assetEntry.Manager.CompleteInitialLoad(assetEntry);
        }
    }

    public void ProcessPendingShaderCommits(in RenderContext context)
    {
        while (_pendingShaderCommit.TryDequeue(out var entry))
        {
            var assetEntry = (AssetEntry)entry;
            if (entry.State != AssetState.Loaded)
            {
                Logger.Warning($"Asset {entry.AssetId} is in state {entry.State}, expected Loaded. Skipping shader commit.");
                continue;
            }

            var result = entry.CommitShaderBytecode(context.ShaderLibrary);
            if (result.IsFailure)
            {
                if (assetEntry.IsStaging)
                {
                    assetEntry.Manager.FailStagingEntry(assetEntry);
                }
                else
                {
                    assetEntry.State = AssetState.Failed;
                }

                Logger.Error($"Failed to commit shader bytecode for asset {entry.AssetId}: {result.Message}");
                continue;
            }

            if (assetEntry.IsStaging)
            {
                assetEntry.Manager.CompleteStagingCommit(assetEntry, context, commandBuffer: null);
            }
            else
            {
                assetEntry.Manager.CompleteInitialLoad(assetEntry);
            }
        }
    }

    public void ProcessPendingResource(JobScheduler jobScheduler)
    {
        using var scope = AllocationManager.CreateStackScope();
        using var handles = new UnsafeList<JobHandle>(_pendingProcess.Count, scope.AllocationHandle);

        while (_pendingProcess.TryDequeue(out var entry))
        {
            var result = entry.OnProcessing();
            if (result.IsFailure)
            {
                Logger.Error(result.Message);
                continue;
            }

            var handle = result.Value;
            if (!handle.IsValid)
            {
                continue;
            }

            handles.Add(handle);
        }

        jobScheduler.WaitAll(handles);
    }

    public void ProcessPendingUploads(in RenderContext context, ICommandBuffer commandBuffer)
    {
        // If there is a pending copy batch from a previous frame, check its opaque completion handle.
        if (_pendingCopySubmission.IsValid && context.FrameScheduler.IsComplete(_pendingCopySubmission))
        {
            while (_pendingFinalize.TryDequeue(out var item))
            {
                var assetEntry = (AssetEntry)item;
                if (assetEntry.IsStaging)
                {
                    assetEntry.Manager.CompleteStagingCommit(assetEntry, context, commandBuffer);
                }
                else
                {
                    item.OnUploadComplete(context, commandBuffer);
                    assetEntry.Manager.CompleteInitialLoad(assetEntry);
                }
            }

            _pendingCopySubmission = default;
        }

        if (_pendingCopySubmission.IsValid)
        {
            return;
        }

        // Collect entries that are in state == Loaded (I/O done, not yet uploaded).
        //    Cap per frame to avoid stalling (e.g., max 8 textures per frame).
        if (_pendingUpload.IsEmpty)
        {
            return;
        }

        var copyCommandBuffer = context.FrameScheduler.GetPooledCommandBuffer(CommandBufferType.Copy);
        var submitted = false;

        try
        {
            copyCommandBuffer.Begin(context.CopyCommandAllocator);

            var maxUploads = Math.Max(1, MaxUploadsPerFrame);
            var scanned = 0;
            while (_recordedUploads.Count < maxUploads && scanned < maxUploads * 2 && _pendingUpload.TryDequeue(out var entry))
            {
                scanned++;
                if (entry.State != AssetState.Loaded)
                {
                    Logger.Warning($"Asset {entry.AssetId} is in state {entry.State}, expected Loaded. Skipping upload.");
                    continue;
                }

                if (!entry.CanRecordUploadCommands(context))
                {
                    _deferredUploads.Add(entry);
                    continue;
                }

                if (entry.OnRecordUploadCommands(context, copyCommandBuffer).IsFailure)
                {
                    var assetEntry = (AssetEntry)entry;
                    Logger.Error($"Failed to record upload commands for asset {entry.AssetId}. Skipping upload.");
                    if (assetEntry.IsStaging)
                    {
                        assetEntry.Manager.FailStagingEntry(assetEntry);
                    }
                    else
                    {
                        assetEntry.State = AssetState.Failed;
                    }
                    continue;
                }

                _recordedUploads.Add(entry);
            }

            if (copyCommandBuffer.End().IsFailure)
            {
                Logger.Error("Failed to end copy command list for resource streaming.");
                return;
            }

            if (_recordedUploads.Count == 0)
            {
                return;
            }

            var submission = context.FrameScheduler.Submit(copyCommandBuffer);
            submitted = true;

            for (var i = 0; i < _recordedUploads.Count; i++)
            {
                var entry = _recordedUploads[i];
                entry.State = AssetState.Processing;
                _pendingFinalize.Enqueue(entry);
            }

            _recordedUploads.Clear();
            _pendingCopySubmission = submission;
        }
        finally
        {
            for (var i = 0; i < _deferredUploads.Count; i++)
            {
                _pendingUpload.Enqueue(_deferredUploads[i]);
            }
            _deferredUploads.Clear();

            if (!submitted)
            {
                for (var i = 0; i < _recordedUploads.Count; i++)
                {
                    var assetEntry = (AssetEntry)_recordedUploads[i];
                    if (assetEntry.IsStaging)
                    {
                        assetEntry.Manager.FailStagingEntry(assetEntry);
                    }
                    else
                    {
                        assetEntry.State = AssetState.Failed;
                    }
                }

                _recordedUploads.Clear();
            }
        }
    }
}

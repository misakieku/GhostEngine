using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Rendering;

internal struct PendingGpuPickRequest
{
    public uint2 pixelCoord;
    public bool includeTransparent;
    public bool additiveToggle;
    public uint requestToken;
}

/// <summary>
/// Coordinates Scene View single-click GPU picking requests and asynchronous readback selection updates.
/// </summary>
public sealed class EditorPickingCoordinator
{
    private readonly Dictionary<uint, bool> _tokenAdditiveLookup = new();
    private PendingGpuPickRequest? _pendingGpuPick;
    private uint _nextToken = 1;

    public void QueueGpuPick(uint2 pixelCoord, bool includeTransparent, bool additiveToggle)
    {
        var token = _nextToken++;
        if (_nextToken == 0)
        {
            _nextToken = 1;
        }

        _tokenAdditiveLookup[token] = additiveToggle;
        _pendingGpuPick = new PendingGpuPickRequest
        {
            pixelCoord = pixelCoord,
            includeTransparent = includeTransparent,
            additiveToggle = additiveToggle,
            requestToken = token
        };
    }

    public static void ApplyDirectEntitySelection(EntityManager em, Entity entity, bool additiveToggle)
    {
        if (!entity.IsValid || !em.Exists(entity))
        {
            return;
        }

        var node = EditorSyncBridge.Instance.FindEntityNode(entity);
        if (node == null)
        {
            return;
        }

        if (additiveToggle)
        {
            EditorSelection.Instance.ToggleSelection(node);
        }
        else
        {
            EditorSelection.Instance.Select(node);
        }
    }

    public void SubmitPendingForView(GhostRenderPayload payload, uint viewId)
    {
#if GHOST_EDITOR
        if (_pendingGpuPick is not { } pending)
        {
            return;
        }

        _pendingGpuPick = null;
        payload.RequestPicking(new PickingRequest
        {
            viewId = viewId,
            pixelCoord = pending.pixelCoord,
            includeTransparent = pending.includeTransparent,
            alphaThreshold = 0.05f,
            requestToken = pending.requestToken
        });
#endif
    }

    public void PollCompletedResults(RenderEngine? renderEngine, EntityManager em)
    {
#if GHOST_EDITOR
        if (renderEngine?.RenderPipeline is not GhostRenderPipeline pipeline)
        {
            return;
        }

        while (pipeline.TryDequeuePickingResult(out var result))
        {
            var additive = _tokenAdditiveLookup.Remove(result.requestToken, out var isAdditive) && isAdditive;

            if (result.entityId == 0u)
            {
                if (!additive)
                {
                    EditorSelection.Instance.Clear();
                }

                continue;
            }

            var rawId = (int)(result.entityId - 1u);
            var matchedNode = FindEntityNodeByRawId(rawId, em);
            if (matchedNode == null)
            {
                if (!additive)
                {
                    EditorSelection.Instance.Clear();
                }

                continue;
            }

            if (additive)
            {
                EditorSelection.Instance.ToggleSelection(matchedNode);
            }
            else
            {
                EditorSelection.Instance.Select(matchedNode);
            }
        }
#endif
    }

    private static EntityNode? FindEntityNodeByRawId(int rawEntityId, EntityManager em)
    {
        var entities = EditorSyncBridge.Instance.Entities;
        for (var i = 0; i < entities.Count; i++)
        {
            var node = entities[i];
            if (node.EcsEntity.IsValid && node.EcsEntity.ID == rawEntityId && em.Exists(node.EcsEntity))
            {
                return node;
            }
        }

        return null;
    }
}

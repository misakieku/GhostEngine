using Ghost.Core.Profiling;

namespace Ghost.Profiler.Core;

public static class CallTreeBuilder
{
    public static List<ProfileTreeNode> BuildForFrame(ProfilerTraceSession session, CapturedFrame frame, CallTreeMode mode, int? trackFilter = null, string? searchFilter = null)
    {
        return BuildCore(session, frame.StartTick, frame.EndTick, frame.FrameIndex, mode, trackFilter, searchFilter);
    }

    public static List<ProfileTreeNode> BuildForRange(ProfilerTraceSession session, long rangeStartTick, long rangeEndTick, CallTreeMode mode, int? trackFilter = null, string? searchFilter = null)
    {
        return BuildCore(session, rangeStartTick, rangeEndTick, frameIndex: null, mode, trackFilter, searchFilter);
    }

    private static List<ProfileTreeNode> BuildCore(ProfilerTraceSession session, long rangeStartTick, long rangeEndTick, ulong? frameIndex, CallTreeMode mode, int? trackFilter, string? searchFilter)
    {
        var totalRangeMs = session.TicksToMs(Math.Max(1L, rangeEndTick - rangeStartTick));
        var roots = new List<ProfileTreeNode>();

        lock (session.SyncLock)
        {
            for (var t = 0; t < session.Tracks.Count; t++)
            {
                var track = session.Tracks[t];
                if (trackFilter.HasValue && track.TrackIndex != trackFilter.Value)
                {
                    continue;
                }

                var trackNodes = BuildTrackTree(track, session.StopwatchFrequency, rangeStartTick, rangeEndTick, totalRangeMs, mode, frameIndex);
                if (trackNodes.Count == 0)
                {
                    continue;
                }

                var threadRoot = new ProfileTreeNode
                {
                    Name = track.Name,
                    ThreadName = track.Name,
                    TrackIndex = track.TrackIndex,
                    ScopeId = -1,
                    StartTick = rangeStartTick,
                    EndTick = rangeEndTick,
                    Calls = 1,
                };

                var threadSumMs = 0.0;
                long threadAlloc = 0;
                long threadNativeAlloc = 0;
                long threadPersistentNativeAlloc = 0;
                for (var i = 0; i < trackNodes.Count; i++)
                {
                    var child = trackNodes[i];
                    child.Parent = threadRoot;
                    threadRoot.Children.Add(child);
                    threadSumMs += child.TotalMs;
                    threadAlloc += child.AllocBytes;
                    threadNativeAlloc += child.NativeAllocBytes;
                    threadPersistentNativeAlloc += child.PersistentNativeAllocBytes;
                }

                threadRoot.TotalMs = threadSumMs;
                threadRoot.SelfMs = 0.0;
                threadRoot.FramePercent = totalRangeMs > 0.0 ? threadSumMs / totalRangeMs * 100.0 : 0.0;
                threadRoot.AllocBytes = threadAlloc;
                threadRoot.NativeAllocBytes = threadNativeAlloc;
                threadRoot.PersistentNativeAllocBytes = threadPersistentNativeAlloc;
                roots.Add(threadRoot);
            }
        }

        SortTreeByTotalDesc(roots);

        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            roots = FilterTree(roots, searchFilter);
        }

        return roots;
    }

    public static List<ProfileTreeNode> BuildForSubtree(ProfilerTraceSession session, int trackIndex, int rootScopeId, CallTreeMode mode, string? searchFilter = null)
    {
        var roots = new List<ProfileTreeNode>();

        lock (session.SyncLock)
        {
            if (trackIndex < 0 || trackIndex >= session.Tracks.Count)
            {
                return roots;
            }

            var track = session.Tracks[trackIndex];
            var rootIndex = -1;
            for (var i = 0; i < track.Scopes.Count; i++)
            {
                if (track.Scopes[i].ScopeId == rootScopeId)
                {
                    rootIndex = i;
                    break;
                }
            }

            if (rootIndex < 0)
            {
                return roots;
            }

            var rootScope = track.Scopes[rootIndex];
            var rootMs = Math.Max(0.0001, session.TicksToMs(rootScope.DurationTicks));

            var byScopeId = new Dictionary<int, ProfileTreeNode>();
            var rootNode = CreateRawNode(track, in rootScope, session.StopwatchFrequency, rootMs);
            byScopeId[rootScope.ScopeId] = rootNode;

            var startIdx = track.FindFirstIndexAtOrAfter(rootScope.StartTick);
            for (var i = startIdx; i < track.Scopes.Count; i++)
            {
                var scope = track.Scopes[i];
                if (scope.StartTick > rootScope.EndTick)
                {
                    break;
                }

                if (scope.ScopeId == rootScope.ScopeId)
                {
                    continue;
                }

                if (byScopeId.TryGetValue(scope.ParentScopeId, out var parentNode))
                {
                    var node = CreateRawNode(track, in scope, session.StopwatchFrequency, rootMs);
                    node.Parent = parentNode;
                    parentNode.Children.Add(node);
                    byScopeId[scope.ScopeId] = node;
                }
            }

            FinalizeSelfTimes(rootNode);

            if (mode == CallTreeMode.Merged)
            {
                MergeChildrenRecursive(rootNode);
            }

            roots.Add(rootNode);
        }

        SortTreeByTotalDesc(roots);

        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            roots = FilterTree(roots, searchFilter);
        }

        return roots;
    }

    private static List<ProfileTreeNode> BuildTrackTree(ProfilerThreadTrack track, long frequency, long rangeStartTick, long rangeEndTick, double totalRangeMs, CallTreeMode mode, ulong? frameIndex)
    {
        var rawNodes = new Dictionary<int, ProfileTreeNode>(64);
        var rawRoots = new List<ProfileTreeNode>(16);
        var ordered = new List<TimelineScope>(64);

        if (frameIndex.HasValue && track.TryGetFrameTickRange(frameIndex.Value, out var frameMinStart, out var frameMaxStart))
        {
            var startIdx = track.FindFirstIndexAtOrAfter(frameMinStart);
            for (var i = startIdx; i < track.Scopes.Count; i++)
            {
                var scope = track.Scopes[i];
                if (scope.StartTick > frameMaxStart)
                {
                    break;
                }

                if (scope.FrameIndex == frameIndex.Value)
                {
                    ordered.Add(scope);
                }
            }
        }
        else
        {
            var startIdx = track.FindFirstIndexAtOrAfter(rangeStartTick - track.MaxScopeDurationTicks);
            for (var i = startIdx; i < track.Scopes.Count; i++)
            {
                var scope = track.Scopes[i];
                if (scope.StartTick > rangeEndTick)
                {
                    break;
                }

                if (scope.EndTick < rangeStartTick)
                {
                    continue;
                }

                if (frameIndex.HasValue && scope.FrameIndex != ProfilerBinaryFormat.UNASSIGNED_FRAME)
                {
                    continue;
                }

                ordered.Add(scope);
            }
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var scope = ordered[i];
            var node = CreateRawNode(track, in scope, frequency, totalRangeMs);
            rawNodes[scope.ScopeId] = node;
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var scope = ordered[i];
            var node = rawNodes[scope.ScopeId];
            if (scope.ParentScopeId >= 0 && rawNodes.TryGetValue(scope.ParentScopeId, out var parentNode))
            {
                node.Parent = parentNode;
                parentNode.Children.Add(node);
            }
            else
            {
                rawRoots.Add(node);
            }
        }

        for (var i = 0; i < rawRoots.Count; i++)
        {
            FinalizeSelfTimes(rawRoots[i]);
        }

        if (mode == CallTreeMode.Merged)
        {
            rawRoots = MergeSiblingList(rawRoots, parent: null);
        }

        return rawRoots;
    }

    private static ProfileTreeNode CreateRawNode(ProfilerThreadTrack track, in TimelineScope scope, long frequency, double frameMs)
    {
        var totalMs = scope.DurationTicks * 1000.0 / frequency;
        var node = new ProfileTreeNode
        {
            Name = scope.Name,
            ThreadName = track.Name,
            TrackIndex = track.TrackIndex,
            ScopeId = scope.ScopeId,
            StartTick = scope.StartTick,
            EndTick = scope.EndTick,
            TotalMs = totalMs,
            SelfMs = totalMs,
            FramePercent = frameMs > 0.0 ? totalMs / frameMs * 100.0 : 0.0,
            Calls = 1,
            AllocBytes = scope.AllocBytes,
            NativeAllocBytes = scope.NativeAllocBytes,
            PersistentNativeAllocBytes = scope.PersistentNativeAllocBytes,
            Flags = scope.Flags,
        };
        node.TimelineRefs.Add((track.TrackIndex, scope.ScopeId));
        return node;
    }

    private static void FinalizeSelfTimes(ProfileTreeNode node)
    {
        var childSum = 0.0;
        for (var i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            FinalizeSelfTimes(child);
            childSum += child.TotalMs;
        }

        node.SelfMs = Math.Max(0.0, node.TotalMs - childSum);
    }

    private static void MergeChildrenRecursive(ProfileTreeNode parent)
    {
        if (parent.Children.Count == 0)
        {
            return;
        }

        var merged = MergeSiblingList(parent.Children, parent);
        parent.Children.Clear();
        parent.Children.AddRange(merged);
    }

    private static List<ProfileTreeNode> MergeSiblingList(List<ProfileTreeNode> siblings, ProfileTreeNode? parent)
    {
        var map = new Dictionary<string, ProfileTreeNode>(StringComparer.Ordinal);
        var result = new List<ProfileTreeNode>(siblings.Count);

        for (var i = 0; i < siblings.Count; i++)
        {
            var src = siblings[i];
            if (!map.TryGetValue(src.Name, out var dst))
            {
                dst = new ProfileTreeNode
                {
                    Name = src.Name,
                    ThreadName = src.ThreadName,
                    TrackIndex = src.TrackIndex,
                    ScopeId = src.ScopeId,
                    StartTick = src.StartTick,
                    EndTick = src.EndTick,
                    TotalMs = src.TotalMs,
                    SelfMs = src.SelfMs,
                    FramePercent = src.FramePercent,
                    Calls = src.Calls,
                    AllocBytes = src.AllocBytes,
                    NativeAllocBytes = src.NativeAllocBytes,
                    PersistentNativeAllocBytes = src.PersistentNativeAllocBytes,
                    Flags = src.Flags,
                    Parent = parent,
                };
                dst.TimelineRefs.AddRange(src.TimelineRefs);
                dst.Children.AddRange(src.Children);
                map[src.Name] = dst;
                result.Add(dst);
            }
            else
            {
                dst.TotalMs += src.TotalMs;
                dst.SelfMs += src.SelfMs;
                dst.FramePercent += src.FramePercent;
                dst.Calls += src.Calls;
                dst.AllocBytes += src.AllocBytes;
                dst.NativeAllocBytes += src.NativeAllocBytes;
                dst.PersistentNativeAllocBytes += src.PersistentNativeAllocBytes;
                dst.TimelineRefs.AddRange(src.TimelineRefs);
                dst.Children.AddRange(src.Children);
            }
        }

        for (var i = 0; i < result.Count; i++)
        {
            MergeChildrenRecursive(result[i]);
        }

        return result;
    }

    private static void SortTreeByTotalDesc(List<ProfileTreeNode> nodes)
    {
        nodes.Sort(static (a, b) => b.TotalMs.CompareTo(a.TotalMs));
        for (var i = 0; i < nodes.Count; i++)
        {
            SortTreeByTotalDesc(nodes[i].Children);
        }
    }

    private static List<ProfileTreeNode> FilterTree(List<ProfileTreeNode> nodes, string query)
    {
        var filtered = new List<ProfileTreeNode>();
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var filteredChildren = FilterTree(node.Children, query);
            var selfMatches = node.Name.Contains(query, StringComparison.OrdinalIgnoreCase);

            if (selfMatches || filteredChildren.Count > 0)
            {
                var copy = new ProfileTreeNode
                {
                    Name = node.Name,
                    ThreadName = node.ThreadName,
                    TrackIndex = node.TrackIndex,
                    ScopeId = node.ScopeId,
                    StartTick = node.StartTick,
                    EndTick = node.EndTick,
                    TotalMs = node.TotalMs,
                    SelfMs = node.SelfMs,
                    FramePercent = node.FramePercent,
                    Calls = node.Calls,
                    AllocBytes = node.AllocBytes,
                    NativeAllocBytes = node.NativeAllocBytes,
                    PersistentNativeAllocBytes = node.PersistentNativeAllocBytes,
                    Flags = node.Flags,
                };
                copy.TimelineRefs.AddRange(node.TimelineRefs);
                for (var c = 0; c < filteredChildren.Count; c++)
                {
                    filteredChildren[c].Parent = copy;
                    copy.Children.Add(filteredChildren[c]);
                }

                filtered.Add(copy);
            }
        }

        return filtered;
    }
}

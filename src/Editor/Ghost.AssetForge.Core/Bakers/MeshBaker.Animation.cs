using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Core.Utilities;
using Ghost.Ufbx;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.AssetForge.Core.Bakers;

public sealed unsafe class ParsedSkeleton
{
    public ufbx_node*[] BoneNodes { get; }
    public short[] ParentIndices { get; }
    public string[] BoneNames { get; }
    public ulong[] NameHashes { get; }
    public float3[] RefTranslations { get; }
    public quaternion[] RefRotations { get; }
    public float3[] RefScales { get; }
    public float3x4[] InverseBindMatrices { get; }
    public TranslationRetargetMode[] RetargetModes { get; }
    public BoneLocalBounds[] BoneLocalBounds { get; }
    public SkeletonSocketDef[] Sockets { get; }
    public Dictionary<IntPtr, int> NodeToBoneIndex { get; }
    public int PelvisBoneIndex { get; }
    public float PelvisRestHeight { get; }

    public int BoneCount => BoneNodes.Length;

    public ParsedSkeleton(
        ufbx_node*[] boneNodes,
        short[] parentIndices,
        string[] boneNames,
        ulong[] nameHashes,
        float3[] refTranslations,
        quaternion[] refRotations,
        float3[] refScales,
        float3x4[] inverseBindMatrices,
        TranslationRetargetMode[] retargetModes,
        BoneLocalBounds[] boneLocalBounds,
        SkeletonSocketDef[] sockets,
        Dictionary<IntPtr, int> nodeToBoneIndex,
        int pelvisBoneIndex,
        float pelvisRestHeight)
    {
        BoneNodes = boneNodes;
        ParentIndices = parentIndices;
        BoneNames = boneNames;
        NameHashes = nameHashes;
        RefTranslations = refTranslations;
        RefRotations = refRotations;
        RefScales = refScales;
        InverseBindMatrices = inverseBindMatrices;
        RetargetModes = retargetModes;
        BoneLocalBounds = boneLocalBounds;
        Sockets = sockets;
        NodeToBoneIndex = nodeToBoneIndex;
        PelvisBoneIndex = pelvisBoneIndex;
        PelvisRestHeight = pelvisRestHeight;
    }

    public void ExpandBoneLocalBounds(int boneIndex, float3 meshSpacePos)
    {
        if ((uint)boneIndex >= (uint)BoneLocalBounds.Length)
        {
            return;
        }

        var boneSpacePos = AffineMatrix3x4.TransformPoint(in InverseBindMatrices[boneIndex], meshSpacePos);
        ref var bounds = ref BoneLocalBounds[boneIndex];
        if (bounds.hasVertices == 0u)
        {
            bounds.min = boneSpacePos;
            bounds.max = boneSpacePos;
            bounds.hasVertices = 1u;
        }
        else
        {
            bounds.min = math.min(bounds.min, boneSpacePos);
            bounds.max = math.max(bounds.max, boneSpacePos);
        }
    }
}

public sealed class ParsedAnimationClip
{
    public string Name { get; set; } = string.Empty;
    public float Duration { get; set; }
    public float SampleRate { get; set; }
    public int FrameCount { get; set; }
    public AnimationClipFlags Flags { get; set; }
    public int RootBoneIndex { get; set; }
    public float PelvisRestHeight { get; set; }
    public AnimationTrackHeader[] TrackHeaders { get; set; } = Array.Empty<AnimationTrackHeader>();
    public byte[] ConstantData { get; set; } = Array.Empty<byte>();
    public byte[] FrameData { get; set; } = Array.Empty<byte>();
    public AnimationNotifyDef[] Notifies { get; set; } = Array.Empty<AnimationNotifyDef>();
}

internal static unsafe partial class MeshProcessor
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float3x4 ToFloat3x4(in ufbx_matrix m)
    {
        return new float3x4(
            new float3(m.m00, m.m10, m.m20),
            new float3(m.m01, m.m11, m.m21),
            new float3(m.m02, m.m12, m.m22),
            new float3(m.m03, m.m13, m.m23));
    }

    private static float3x4 InvertOrIdentity(in float3x4 m)
    {
        var full = AffineMatrix3x4.ToFloat4x4(in m);
        var inv = math.inverse(full);
        if (float.IsNaN(inv.c0.x) || float.IsInfinity(inv.c0.x))
        {
            return AffineMatrix3x4.Identity;
        }
        return AffineMatrix3x4.FromFloat4x4(in inv);
    }

    public static ParsedSkeleton? ExtractSkeleton(ufbx_scene* scene)
    {
        if (scene == null)
        {
            return null;
        }

        var boneSet = new HashSet<IntPtr>();
        var clusterInverseBind = new Dictionary<IntPtr, float3x4>();

        for (var i = 0u; i < scene->meshes.count; i++)
        {
            var mesh = scene->meshes.data[i];
            for (var d = 0u; d < mesh->skin_deformers.count; d++)
            {
                var deformer = mesh->skin_deformers.data[d];
                for (var c = 0u; c < deformer->clusters.count; c++)
                {
                    var cluster = deformer->clusters.data[c];
                    if (cluster->bone_node == null)
                    {
                        continue;
                    }

                    var ptr = (IntPtr)cluster->bone_node;
                    boneSet.Add(ptr);
                    // Use inverse(bind_to_world) so the skeleton's inverse bind matrices are in unified scene-root bind space across all sub-meshes.
                    clusterInverseBind.TryAdd(ptr, InvertOrIdentity(ToFloat3x4(in cluster->bind_to_world)));
                }
            }
        }

        // Support animation-only FBX files with skeleton nodes but no skinned mesh.
        if (boneSet.Count == 0 && scene->anim_stacks.count > 0)
        {
            for (var i = 0u; i < scene->nodes.count; i++)
            {
                var node = scene->nodes.data[i];
                if (node != scene->root_node && node->bone != null)
                {
                    boneSet.Add((IntPtr)node);
                }
            }
        }

        if (boneSet.Count == 0)
        {
            return null;
        }

        // Include intermediate parent nodes up to scene->root_node so the hierarchy is unbroken.
        var initialBones = new List<IntPtr>(boneSet);
        foreach (var ptr in initialBones)
        {
            var cur = ((ufbx_node*)ptr)->parent;
            while (cur != null && cur != scene->root_node)
            {
                if (!boneSet.Add((IntPtr)cur))
                {
                    break;
                }
                cur = cur->parent;
            }
        }

        // Topological BFS order from roots so parentIndex < boneIndex is guaranteed.
        var orderedNodes = new List<IntPtr>(boneSet.Count);
        var visited = new HashSet<IntPtr>(boneSet.Count);
        var queue = new Queue<IntPtr>();

        foreach (var ptr in boneSet)
        {
            var node = (ufbx_node*)ptr;
            if (node->parent == null || node->parent == scene->root_node || !boneSet.Contains((IntPtr)node->parent))
            {
                queue.Enqueue(ptr);
                visited.Add(ptr);
            }
        }

        while (queue.Count > 0)
        {
            var ptr = queue.Dequeue();
            orderedNodes.Add(ptr);
            var node = (ufbx_node*)ptr;
            for (var c = 0u; c < node->children.count; c++)
            {
                var childPtr = (IntPtr)node->children.data[c];
                if (boneSet.Contains(childPtr) && visited.Add(childPtr))
                {
                    queue.Enqueue(childPtr);
                }
            }
        }

        // Append any disconnected nodes safely.
        foreach (var ptr in boneSet)
        {
            if (visited.Add(ptr))
            {
                orderedNodes.Add(ptr);
            }
        }

        var count = orderedNodes.Count;
        var boneNodes = new ufbx_node*[count];
        var parentIndices = new short[count];
        var boneNames = new string[count];
        var nameHashes = new ulong[count];
        var refTranslations = new float3[count];
        var refRotations = new quaternion[count];
        var refScales = new float3[count];
        var inverseBindMatrices = new float3x4[count];
        var retargetModes = new TranslationRetargetMode[count];
        var boneLocalBounds = new BoneLocalBounds[count];
        var nodeToBoneIndex = new Dictionary<IntPtr, int>(count);

        for (var i = 0; i < count; i++)
        {
            nodeToBoneIndex[orderedNodes[i]] = i;
        }

        var pelvisBoneIndex = -1;
        var pelvisRestHeight = 1.0f;

        for (var i = 0; i < count; i++)
        {
            var node = (ufbx_node*)orderedNodes[i];
            boneNodes[i] = node;

            if (node->parent != null && nodeToBoneIndex.TryGetValue((IntPtr)node->parent, out var pIdx))
            {
                parentIndices[i] = (short)pIdx;
            }
            else
            {
                parentIndices[i] = -1;
            }

            var name = node->name.ToString();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"Bone_{i}";
            }

            boneNames[i] = name;
            nameHashes[i] = AnimationNameHash.Hash(name);

            var t = node->local_transform.translation;
            var r = node->local_transform.rotation;
            var s = node->local_transform.scale;
            refTranslations[i] = new float3(t.x, t.y, t.z);
            refRotations[i] = math.normalize(new quaternion(r.x, r.y, r.z, r.w));
            refScales[i] = new float3(s.x, s.y, s.z);

            if (clusterInverseBind.TryGetValue((IntPtr)node, out var invBind))
            {
                inverseBindMatrices[i] = invBind;
            }
            else
            {
                var nodeToWorld = ToFloat3x4(in node->node_to_world);
                inverseBindMatrices[i] = InvertOrIdentity(in nodeToWorld);
            }

            if (pelvisBoneIndex < 0 && RetargetProfile.IsPelvisBoneName(name))
            {
                pelvisBoneIndex = i;
                pelvisRestHeight = MathF.Max(MathF.Abs(node->node_to_world.m13), 1e-4f);
                retargetModes[i] = TranslationRetargetMode.AnimationScaled;
            }
            else if (parentIndices[i] < 0)
            {
                retargetModes[i] = TranslationRetargetMode.AnimationScaled;
            }
            else
            {
                retargetModes[i] = TranslationRetargetMode.Skeleton;
            }
        }

        if (pelvisBoneIndex < 0 && count > 0)
        {
            pelvisBoneIndex = 0;
            pelvisRestHeight = MathF.Max(MathF.Abs(boneNodes[0]->node_to_world.m13), 1e-4f);
            retargetModes[0] = TranslationRetargetMode.AnimationScaled;
        }

        return new ParsedSkeleton(
            boneNodes,
            parentIndices,
            boneNames,
            nameHashes,
            refTranslations,
            refRotations,
            refScales,
            inverseBindMatrices,
            retargetModes,
            boneLocalBounds,
            Array.Empty<SkeletonSocketDef>(),
            nodeToBoneIndex,
            pelvisBoneIndex,
            pelvisRestHeight);
    }

    public static List<ParsedAnimationClip> ExtractAnimationClips(ufbx_scene* scene, ParsedSkeleton skeleton, MeshBakeSettings settings)
    {
        var clips = new List<ParsedAnimationClip>();
        if (scene == null || !settings.BakeAnimations || scene->anim_stacks.count == 0)
        {
            return clips;
        }

        var sampleRate = Math.Clamp(settings.AnimationSampleRate, 1.0f, 240.0f);
        var boneCount = skeleton.BoneCount;

        for (var s = 0u; s < scene->anim_stacks.count; s++)
        {
            var stack = scene->anim_stacks.data[s];
            if (stack == null || stack->anim == null)
            {
                continue;
            }

            var timeBegin = stack->time_begin;
            var timeEnd = stack->time_end;
            var duration = (float)Math.Max(0.0, timeEnd - timeBegin);
            var frameCount = Math.Max(1, (int)MathF.Ceiling(duration * sampleRate) + 1);

            var clipName = stack->name.ToString();
            if (string.IsNullOrWhiteSpace(clipName))
            {
                clipName = $"Clip_{s}";
            }

            var trackHeaders = new List<AnimationTrackHeader>(boneCount);
            using var constantStream = new MemoryStream(boneCount * 32);
            using var frameStream = new MemoryStream(boneCount * frameCount * 24);

            var translations = new float3[frameCount];
            var rotations = new quaternion[frameCount];
            var scales = new float3[frameCount];

            for (var b = 0; b < boneCount; b++)
            {
                var boneNode = skeleton.BoneNodes[b];
                for (var f = 0; f < frameCount; f++)
                {
                    var alpha = frameCount > 1 ? (double)f / (frameCount - 1) : 0.0;
                    var sampleTime = timeBegin + alpha * Math.Max(0.0, timeEnd - timeBegin);
                    var xform = Api.ufbx_evaluate_transform(stack->anim, boneNode, sampleTime);

                    translations[f] = new float3(xform.translation.x, xform.translation.y, xform.translation.z);
                    var q = new quaternion(xform.rotation.x, xform.rotation.y, xform.rotation.z, xform.rotation.w);
                    var qLenSq = math.dot(q.value, q.value);
                    q = qLenSq > 1e-12f ? new quaternion(q.value * math.rsqrt(qLenSq)) : quaternion.identity;
                    if (f > 0 && math.dot(rotations[f - 1].value, q.value) < 0.0f)
                    {
                        q = new quaternion(-q.value);
                    }
                    rotations[f] = q;
                    scales[f] = new float3(xform.scale.x, xform.scale.y, xform.scale.z);
                }

                var comp = AnimationCompressionSettings.Default;
                var tConst = AnimationCompressionSettings.IsConstantVec3(translations, comp.translationTolerance);
                var rConst = AnimationCompressionSettings.IsConstantQuat(rotations, comp.rotationTolerance);
                var sConst = AnimationCompressionSettings.IsConstantVec3(scales, comp.scaleTolerance);

                var tMatchesRef = tConst && AnimationCompressionSettings.Vec3Close(translations[0], skeleton.RefTranslations[b], comp.translationTolerance);
                var rMatchesRef = rConst && AnimationCompressionSettings.QuatClose(rotations[0], skeleton.RefRotations[b], comp.rotationTolerance);
                var sMatchesRef = sConst && AnimationCompressionSettings.Vec3Close(scales[0], skeleton.RefScales[b], comp.scaleTolerance);

                if (tMatchesRef && rMatchesRef && sMatchesRef)
                {
                    continue;
                }

                var flags = AnimationTrackFlags.None;
                var tOffset = 0u;
                var rOffset = 0u;
                var sOffset = 0u;

                if (!tMatchesRef)
                {
                    if (tConst)
                    {
                        flags |= AnimationTrackFlags.TranslationConstant;
                        AlignStream(constantStream, 4);
                        tOffset = (uint)constantStream.Position;
                        WriteStruct(constantStream, in translations[0]);
                    }
                    else
                    {
                        flags |= AnimationTrackFlags.TranslationSampled;
                        AlignStream(frameStream, 4);
                        tOffset = (uint)frameStream.Position;
                        frameStream.Write(MemoryMarshal.AsBytes(translations.AsSpan()));
                    }
                }

                if (!rMatchesRef)
                {
                    if (rConst)
                    {
                        flags |= AnimationTrackFlags.RotationConstant;
                        AlignStream(constantStream, 2);
                        rOffset = (uint)constantStream.Position;
                        var packed = PackedQuaternion48.Pack(rotations[0]);
                        WriteStruct(constantStream, in packed);
                    }
                    else
                    {
                        flags |= AnimationTrackFlags.RotationSampled;
                        AlignStream(frameStream, 2);
                        rOffset = (uint)frameStream.Position;
                        for (var f = 0; f < frameCount; f++)
                        {
                            var packed = PackedQuaternion48.Pack(rotations[f]);
                            WriteStruct(frameStream, in packed);
                        }
                    }
                }

                if (!sMatchesRef)
                {
                    if (sConst)
                    {
                        flags |= AnimationTrackFlags.ScaleConstant;
                        AlignStream(constantStream, 4);
                        sOffset = (uint)constantStream.Position;
                        WriteStruct(constantStream, in scales[0]);
                    }
                    else
                    {
                        flags |= AnimationTrackFlags.ScaleSampled;
                        AlignStream(frameStream, 4);
                        sOffset = (uint)frameStream.Position;
                        frameStream.Write(MemoryMarshal.AsBytes(scales.AsSpan()));
                    }
                }

                trackHeaders.Add(new AnimationTrackHeader
                {
                    boneNameHash = skeleton.NameHashes[b],
                    targetBoneIndex = b,
                    flags = flags,
                    translationOffset = tOffset,
                    rotationOffset = rOffset,
                    scaleOffset = sOffset,
                });
            }

            clips.Add(new ParsedAnimationClip
            {
                Name = clipName,
                Duration = duration,
                SampleRate = sampleRate,
                FrameCount = frameCount,
                Flags = AnimationClipFlags.Looping,
                RootBoneIndex = 0,
                PelvisRestHeight = skeleton.PelvisRestHeight,
                TrackHeaders = trackHeaders.ToArray(),
                ConstantData = constantStream.ToArray(),
                FrameData = frameStream.ToArray(),
                Notifies = Array.Empty<AnimationNotifyDef>(),
            });
        }

        return clips;
    }

    internal static void AlignStream(Stream stream, int alignment)
    {
        var rem = (int)(stream.Position % alignment);
        if (rem != 0)
        {
            var pad = alignment - rem;
            Span<byte> zeros = stackalloc byte[16];
            zeros.Clear();
            stream.Write(zeros[..pad]);
        }
    }

    private static void WriteStruct<T>(Stream stream, scoped in T value) where T : unmanaged
    {
        stream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in value), 1)));
    }
}

public unsafe partial class MeshBaker
{
    internal static void WriteSkeletonContent(Stream dst, ParsedSkeleton skeleton)
    {
        var assetStart = dst.Position;
        var header = new SkeletonContentHeader
        {
            magic = SkeletonContentHeader.MAGIC,
            version = SkeletonContentHeader.VERSION,
            boneCount = skeleton.BoneCount,
            socketCount = skeleton.Sockets.Length,
            flags = 0u,
            pelvisBoneIndex = skeleton.PelvisBoneIndex,
            pelvisRestHeight = skeleton.PelvisRestHeight,
        };

        dst.Write(header);

        header.parentIndicesOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.ParentIndices.AsSpan()));
        MeshProcessor.AlignStream(dst, 8);

        header.nameHashesOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.NameHashes.AsSpan()));
        MeshProcessor.AlignStream(dst, 4);

        header.refTranslationsOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.RefTranslations.AsSpan()));

        header.refRotationsOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.RefRotations.AsSpan()));

        header.refScalesOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.RefScales.AsSpan()));

        header.inverseBindMatricesOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.InverseBindMatrices.AsSpan()));

        header.retargetModesOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.RetargetModes.AsSpan()));
        MeshProcessor.AlignStream(dst, 4);

        header.boneLocalBoundsOffset = dst.Position - assetStart;
        dst.Write(MemoryMarshal.AsBytes(skeleton.BoneLocalBounds.AsSpan()));

        header.socketsOffset = dst.Position - assetStart;
        if (skeleton.Sockets.Length > 0)
        {
            dst.Write(MemoryMarshal.AsBytes(skeleton.Sockets.AsSpan()));
        }

        header.nameTableOffset = dst.Position - assetStart;
        for (var i = 0; i < skeleton.BoneNames.Length; i++)
        {
            var utf8 = Encoding.UTF8.GetBytes(skeleton.BoneNames[i]);
            var len = (ushort)utf8.Length;
            dst.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            dst.Write(utf8);
        }
        header.nameTableSize = (dst.Position - assetStart) - header.nameTableOffset;

        var endPos = dst.Position;
        dst.Position = assetStart;
        dst.Write(header);
        dst.Position = endPos;
        dst.Flush();
    }

    internal static void WriteAnimationClipContent(Stream dst, ParsedAnimationClip clip, Guid skeletonGuid)
    {
        var assetStart = dst.Position;
        var header = new AnimationClipContentHeader
        {
            magic = AnimationClipContentHeader.MAGIC,
            version = AnimationClipContentHeader.VERSION,
            skeletonGuid = skeletonGuid,
            duration = clip.Duration,
            sampleRate = clip.SampleRate,
            frameCount = clip.FrameCount,
            trackCount = clip.TrackHeaders.Length,
            notifyCount = clip.Notifies.Length,
            flags = clip.Flags,
            rootBoneIndex = clip.RootBoneIndex,
            pelvisRestHeight = clip.PelvisRestHeight,
        };

        dst.Write(header);

        header.trackHeadersOffset = dst.Position - assetStart;
        if (clip.TrackHeaders.Length > 0)
        {
            dst.Write(MemoryMarshal.AsBytes(clip.TrackHeaders.AsSpan()));
        }

        MeshProcessor.AlignStream(dst, 4);
        header.constantDataOffset = dst.Position - assetStart;
        header.constantDataSize = clip.ConstantData.Length;
        if (clip.ConstantData.Length > 0)
        {
            dst.Write(clip.ConstantData);
        }

        MeshProcessor.AlignStream(dst, 4);
        header.frameDataOffset = dst.Position - assetStart;
        header.frameDataSize = clip.FrameData.Length;
        if (clip.FrameData.Length > 0)
        {
            dst.Write(clip.FrameData);
        }

        MeshProcessor.AlignStream(dst, 4);
        header.notifiesOffset = dst.Position - assetStart;
        if (clip.Notifies.Length > 0)
        {
            dst.Write(MemoryMarshal.AsBytes(clip.Notifies.AsSpan()));
        }

        var endPos = dst.Position;
        dst.Position = assetStart;
        dst.Write(header);
        dst.Position = endPos;
        dst.Flush();
    }

    internal static SkeletonSocketDef[] BuildMergedSockets(ParsedSkeleton skeleton, List<SocketAuthoringEntry>? authoredSockets)
    {
        if (authoredSockets == null || authoredSockets.Count == 0)
        {
            return skeleton.Sockets;
        }

        var list = new List<SkeletonSocketDef>(skeleton.Sockets.Length + authoredSockets.Count);
        list.AddRange(skeleton.Sockets);

        for (var i = 0; i < authoredSockets.Count; i++)
        {
            var entry = authoredSockets[i];
            if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.BoneName))
            {
                continue;
            }

            var boneIdx = Array.FindIndex(skeleton.BoneNames, b => string.Equals(b, entry.BoneName, StringComparison.OrdinalIgnoreCase));
            if (boneIdx < 0)
            {
                continue;
            }

            var p = entry.LocalPosition;
            var r = entry.LocalRotationEulerDeg;
            var s = entry.LocalScale;
            var pos = p != null && p.Length >= 3 ? new float3(p[0], p[1], p[2]) : float3.zero;
            var rot = r != null && r.Length >= 3 ? quaternion.EulerXYZ(math.radians(new float3(r[0], r[1], r[2]))) : quaternion.identity;
            var scl = s != null && s.Length >= 3 ? new float3(s[0], s[1], s[2]) : float3.one;

            var def = new SkeletonSocketDef
            {
                nameHash = AnimationNameHash.Hash(entry.Name),
                localPosition = pos,
                localRotation = rot,
                localScale = scl,
                boneIndex = (short)boneIdx,
            };

            var existingIdx = list.FindIndex(x => x.nameHash == def.nameHash);
            if (existingIdx >= 0)
            {
                list[existingIdx] = def;
            }
            else
            {
                list.Add(def);
            }
        }

        return list.ToArray();
    }

    internal static AnimationNotifyDef[] BuildMergedClipNotifies(ParsedAnimationClip clip, List<ClipNotifyAuthoringEntry>? authoredNotifies)
    {
        if (authoredNotifies == null || authoredNotifies.Count == 0)
        {
            return clip.Notifies;
        }

        var list = new List<AnimationNotifyDef>(clip.Notifies.Length + authoredNotifies.Count);
        list.AddRange(clip.Notifies);

        for (var i = 0; i < authoredNotifies.Count; i++)
        {
            var entry = authoredNotifies[i];
            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(entry.ClipName) && !string.Equals(entry.ClipName, clip.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(new AnimationNotifyDef
            {
                eventId = AnimationNameHash.Hash(entry.Name),
                socketHash = AnimationNameHash.Hash(entry.Socket),
                assetGuid = entry.AssetGuid,
                time = Math.Clamp(entry.Time, 0.0f, MathF.Max(0.0f, clip.Duration)),
                duration = MathF.Max(0.0f, entry.Duration),
                param0 = entry.Param0,
                payload = entry.UserData,
            });
        }

        list.Sort((a, b) => a.time.CompareTo(b.time));
        return list.ToArray();
    }

    internal static void ApplyClipImportSettings(ParsedAnimationClip clip, ParsedSkeleton skeleton, List<ClipImportSettingsEntry>? clipSettings)
    {
        if (clipSettings == null || clipSettings.Count == 0)
        {
            return;
        }

        // Apply wildcard entries (empty ClipName) first, then exact clip-name overrides.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < clipSettings.Count; i++)
            {
                var entry = clipSettings[i];
                var isWildcard = string.IsNullOrWhiteSpace(entry.ClipName);
                if ((pass == 0) != isWildcard)
                {
                    continue;
                }
                if (!isWildcard && !string.Equals(entry.ClipName, clip.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Looping.HasValue)
                {
                    if (entry.Looping.Value)
                    {
                        clip.Flags |= AnimationClipFlags.Looping;
                    }
                    else
                    {
                        clip.Flags &= ~AnimationClipFlags.Looping;
                    }
                }

                if (entry.EnableRootMotion)
                {
                    clip.Flags |= AnimationClipFlags.HasRootMotion;
                }

                if (!string.IsNullOrWhiteSpace(entry.RootBoneName))
                {
                    var boneIdx = Array.FindIndex(skeleton.BoneNames, b => string.Equals(b, entry.RootBoneName, StringComparison.OrdinalIgnoreCase));
                    if (boneIdx >= 0)
                    {
                        clip.RootBoneIndex = boneIdx;
                    }
                }
            }
        }
    }

    internal static RetargetProfile? TryLoadRetargetProfile(MeshBakeSettings settings, AssetBakerContext ctx)
    {
        string? resolvedPath = null;
        if (!string.IsNullOrWhiteSpace(settings.RetargetProfilePath))
        {
            if (Path.IsPathRooted(settings.RetargetProfilePath) && File.Exists(settings.RetargetProfilePath))
            {
                resolvedPath = settings.RetargetProfilePath;
            }
            else
            {
                var rel = settings.RetargetProfilePath.Replace('\\', '/').TrimStart('/');
                for (var i = ctx.AssetDirectories.Count - 1; i >= 0; i--)
                {
                    var candidate = Path.Combine(ctx.AssetDirectories[i], rel);
                    if (File.Exists(candidate))
                    {
                        resolvedPath = candidate;
                        break;
                    }
                }
            }
        }

        if (resolvedPath == null && settings.RetargetProfileGuid != Guid.Empty)
        {
            for (var i = ctx.AssetDirectories.Count - 1; i >= 0 && resolvedPath == null; i--)
            {
                var dir = ctx.AssetDirectories[i];
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var metaFile in Directory.EnumerateFiles(dir, $"*{RetargetProfile.EXTENSION}.meta", SearchOption.AllDirectories))
                {
                    var meta = Models.ProjectContext.LoadMetadata(metaFile);
                    if (meta != null && meta.Id == settings.RetargetProfileGuid)
                    {
                        var candidate = metaFile[..^5];
                        if (File.Exists(candidate))
                        {
                            resolvedPath = candidate;
                            break;
                        }
                    }
                }
            }
        }

        if (resolvedPath == null)
        {
            return null;
        }

        try
        {
            ctx.AddDependency(resolvedPath);
            return RetargetProfile.FromJson(File.ReadAllText(resolvedPath));
        }
        catch (Exception ex)
        {
            Logger.Warning($"MeshBaker: Failed to load RetargetProfile '{resolvedPath}': {ex.Message}");
            return null;
        }
    }

    internal static ParsedSkeleton? TryLoadExternalTargetSkeleton(Guid externalSkeletonGuid, AssetBakerContext ctx)
    {
        if (externalSkeletonGuid == Guid.Empty)
        {
            return null;
        }

        for (var i = ctx.AssetDirectories.Count - 1; i >= 0; i--)
        {
            var dir = ctx.AssetDirectories[i];
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var metaFile in Directory.EnumerateFiles(dir, "*.fbx.meta", SearchOption.AllDirectories))
            {
                var meta = Models.ProjectContext.LoadMetadata(metaFile);
                if (meta == null)
                {
                    continue;
                }

                var skelSubGuid = Ghost.Core.Utilities.GuidUtility.DeriveSubAssetGuid(meta.Id, "Skeleton");
                if (skelSubGuid != externalSkeletonGuid)
                {
                    continue;
                }

                var fbxPath = metaFile[..^5];
                if (!File.Exists(fbxPath))
                {
                    continue;
                }

                ctx.AddDependency(fbxPath);
                var targetSettings = meta.Settings as MeshBakeSettings ?? new MeshBakeSettings();
                var parsed = MeshProcessor.ParseModelScene(fbxPath, targetSettings, AllocationHandle.Persistent);
                if (parsed.IsSuccess)
                {
                    using var targetScene = parsed.Value;
                    return targetScene.Skeleton;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Parses skeleton hierarchy and animation clip metadata from a model source file (<c>.fbx</c>) for editor inspection.
    /// </summary>
    public static ModelAnimationInspectionResult InspectModelAnimation(string fbxPath, MeshBakeSettings? settings = null)
    {
        var effectiveSettings = settings ?? new MeshBakeSettings();
        var parseResult = MeshProcessor.ParseModelScene(fbxPath, effectiveSettings, Misaki.HighPerformance.LowLevel.Buffer.AllocationHandle.Persistent);
        if (parseResult.IsFailure)
        {
            return new ModelAnimationInspectionResult { ErrorMessage = parseResult.Message ?? "Failed to parse model scene." };
        }

        using var scene = parseResult.Value;
        var result = new ModelAnimationInspectionResult();

        if (scene.Skeleton != null)
        {
            var skel = scene.Skeleton;
            result.HasSkeleton = true;
            result.PelvisBoneIndex = skel.PelvisBoneIndex;
            result.PelvisRestHeight = skel.PelvisRestHeight;

            for (var i = 0; i < skel.BoneCount; i++)
            {
                result.Bones.Add(new ModelBoneInspectionInfo
                {
                    Index = i,
                    ParentIndex = skel.ParentIndices[i],
                    Name = skel.BoneNames[i],
                    NameHash = skel.NameHashes[i],
                    RetargetMode = skel.RetargetModes[i],
                    RefTranslation = skel.RefTranslations[i],
                    RefRotation = skel.RefRotations[i],
                    RefScale = skel.RefScales[i],
                });
            }
        }

        for (var i = 0; i < scene.AnimationClips.Count; i++)
        {
            var clip = scene.AnimationClips[i];
            result.Clips.Add(new ModelClipInspectionInfo
            {
                Name = clip.Name,
                Duration = clip.Duration,
                SampleRate = clip.SampleRate,
                FrameCount = clip.FrameCount,
                TrackCount = clip.TrackHeaders.Length,
                Flags = clip.Flags,
                RootBoneIndex = clip.RootBoneIndex,
            });
        }

        return result;
    }
}

public sealed class ModelBoneInspectionInfo
{
    public int Index { get; init; }
    public int ParentIndex { get; init; }
    public string Name { get; init; } = string.Empty;
    public ulong NameHash { get; init; }
    public TranslationRetargetMode RetargetMode { get; init; }
    public float3 RefTranslation { get; init; }
    public quaternion RefRotation { get; init; }
    public float3 RefScale { get; init; }
}

public sealed class ModelClipInspectionInfo
{
    public string Name { get; init; } = string.Empty;
    public float Duration { get; init; }
    public float SampleRate { get; init; }
    public int FrameCount { get; init; }
    public int TrackCount { get; init; }
    public AnimationClipFlags Flags { get; init; }
    public int RootBoneIndex { get; init; }
}

public sealed class ModelAnimationInspectionResult
{
    public bool HasSkeleton { get; set; }
    public int PelvisBoneIndex { get; set; } = -1;
    public float PelvisRestHeight { get; set; }
    public List<ModelBoneInspectionInfo> Bones { get; } = new();
    public List<ModelClipInspectionInfo> Clips { get; } = new();
    public string ErrorMessage { get; set; } = string.Empty;
    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);
}

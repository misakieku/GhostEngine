using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;
using Ghost.Core.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

AllocationManager.Initialize(AllocationManagerDesc.Default);
var path = @"F:\csharp\GhostEngine\src\Test\TestGame\Assets\Meshes\Dwarf Idle.fbx";
var settings = new MeshBakeSettings();
using var parsed = MeshProcessor.ParseModelScene(path, settings, AllocationHandle.Persistent).GetValueOrThrow();
var skel = parsed.Skeleton!;
Console.WriteLine($"Parsed meshes={parsed.Meshes.Count}, bones={skel.BoneCount}");

// Check actual bind-pose vertex min/max across all meshes vs BoneLocalBounds
var vMin = new float3(float.MaxValue);
var vMax = new float3(float.MinValue);
foreach (var m in parsed.Meshes)
{
    for (var i = 0; i < m.vertices.Count; i++)
    {
        var p = m.vertices[i].position;
        vMin = math.min(vMin, p);
        vMax = math.max(vMax, p);
    }
}
Console.WriteLine($"Actual bind-pose verts: min=({vMin.x:F3},{vMin.y:F3},{vMin.z:F3}) max=({vMax.x:F3},{vMax.y:F3},{vMax.z:F3})");

// Now check animated frame 0 actual skinned vertices of feet_low vs dynamicBounds!
var cacheDir = @"F:\csharp\GhostEngine\src\Test\TestGame\obj\x64\Debug\net11.0\AssetCache\Meshes\Dwarf Idle.sub";
var skelBytes = File.ReadAllBytes(Path.Combine(cacheDir, "Skeleton"));
var clipBytes = File.ReadAllBytes(Path.Combine(cacheDir, "Anim_mixamo.com"));
var sh = MemoryMarshal.Read<SkeletonContentHeader>(skelBytes);
var n = sh.boneCount;
var parents = MemoryMarshal.Cast<byte, short>(skelBytes.AsSpan((int)sh.parentIndicesOffset, n * 2));
var refT = MemoryMarshal.Cast<byte, float3>(skelBytes.AsSpan((int)sh.refTranslationsOffset, n * 12));
var refR = MemoryMarshal.Cast<byte, quaternion>(skelBytes.AsSpan((int)sh.refRotationsOffset, n * 16));
var refS = MemoryMarshal.Cast<byte, float3>(skelBytes.AsSpan((int)sh.refScalesOffset, n * 12));
var invBind = MemoryMarshal.Cast<byte, float3x4>(skelBytes.AsSpan((int)sh.inverseBindMatricesOffset, n * 48));
var retarget = MemoryMarshal.Cast<byte, TranslationRetargetMode>(skelBytes.AsSpan((int)sh.retargetModesOffset, n));
var bounds = MemoryMarshal.Cast<byte, BoneLocalBounds>(skelBytes.AsSpan((int)sh.boneLocalBoundsOffset, n * 32));

var ch = MemoryMarshal.Read<AnimationClipContentHeader>(clipBytes);
var tracks = MemoryMarshal.Cast<byte, AnimationTrackHeader>(clipBytes.AsSpan((int)ch.trackHeadersOffset, ch.trackCount * Marshal.SizeOf<AnimationTrackHeader>()));
var constData = clipBytes.AsSpan((int)ch.constantDataOffset, (int)ch.constantDataSize);
var frameData = clipBytes.AsSpan((int)ch.frameDataOffset, (int)ch.frameDataSize);

var lt = refT.ToArray();
var lr = refR.ToArray();
var ls = refS.ToArray();
for (var i = 0; i < tracks.Length; i++)
{
    ref readonly var tr = ref tracks[i];
    var b = tr.targetBoneIndex;
    if (retarget[b] != TranslationRetargetMode.Skeleton)
    {
        if ((tr.flags & AnimationTrackFlags.TranslationConstant) != 0) lt[b] = MemoryMarshal.Read<float3>(constData.Slice((int)tr.translationOffset, 12));
        else if ((tr.flags & AnimationTrackFlags.TranslationSampled) != 0) lt[b] = MemoryMarshal.Read<float3>(frameData.Slice((int)tr.translationOffset, 12));
    }
    if ((tr.flags & AnimationTrackFlags.RotationConstant) != 0) lr[b] = MemoryMarshal.Read<PackedQuaternion48>(constData.Slice((int)tr.rotationOffset, 6)).Unpack();
    else if ((tr.flags & AnimationTrackFlags.RotationSampled) != 0) lr[b] = MemoryMarshal.Read<PackedQuaternion48>(frameData.Slice((int)tr.rotationOffset, 6)).Unpack();
    if ((tr.flags & AnimationTrackFlags.ScaleConstant) != 0) ls[b] = MemoryMarshal.Read<float3>(constData.Slice((int)tr.scaleOffset, 12));
    else if ((tr.flags & AnimationTrackFlags.ScaleSampled) != 0) ls[b] = MemoryMarshal.Read<float3>(frameData.Slice((int)tr.scaleOffset, 12));
}

var mm = new float3x4[n];
var sm = new float3x4[n];
var dMin = new float3(float.MaxValue);
var dMax = new float3(float.MinValue);
for (var i = 0; i < n; i++)
{
    var localMat = AffineMatrix3x4.FromTRS(lt[i], lr[i], ls[i]);
    var p = parents[i];
    mm[i] = (p >= 0 && p < i) ? AffineMatrix3x4.Multiply(in mm[p], in localMat) : localMat;
    sm[i] = AffineMatrix3x4.Multiply(in mm[i], in invBind[i]);
    ref readonly var lb = ref bounds[i];
    if (lb.hasVertices != 0u)
    {
        var center = (lb.min + lb.max) * 0.5f;
        var half = (lb.max - lb.min) * 0.5f;
        var wCenter = AffineMatrix3x4.TransformPoint(in mm[i], center);
        var wExtent = math.abs(mm[i].c0) * half.x + math.abs(mm[i].c1) * half.y + math.abs(mm[i].c2) * half.z;
        dMin = math.min(dMin, wCenter - wExtent);
        dMax = math.max(dMax, wCenter + wExtent);
    }
}

var sMin = new float3(float.MaxValue);
var sMax = new float3(float.MinValue);
foreach (var m in parsed.Meshes)
{
    for (var i = 0; i < m.vertices.Count; i++)
    {
        var p = m.vertices[i].position;
        var w = m.skinWeights[i];
        var sp = AffineMatrix3x4.TransformPoint(in sm[w.bone0], p) * (w.weight0 / 255.0f)
               + AffineMatrix3x4.TransformPoint(in sm[w.bone1], p) * (w.weight1 / 255.0f)
               + AffineMatrix3x4.TransformPoint(in sm[w.bone2], p) * (w.weight2 / 255.0f)
               + AffineMatrix3x4.TransformPoint(in sm[w.bone3], p) * (w.weight3 / 255.0f);
        sMin = math.min(sMin, sp);
        sMax = math.max(sMax, sp);
    }
}
Console.WriteLine($"Frame 0 dynamicBounds: min=({dMin.x:F3},{dMin.y:F3},{dMin.z:F3}) max=({dMax.x:F3},{dMax.y:F3},{dMax.z:F3})");
Console.WriteLine($"Frame 0 ACTUAL verts:  min=({sMin.x:F3},{sMin.y:F3},{sMin.z:F3}) max=({sMax.x:F3},{sMax.y:F3},{sMax.z:F3})");

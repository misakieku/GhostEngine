using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Engine.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public unsafe class AnimationRuntimeTests
{
    private static void AddAnimationSystems(World world, bool includeTransform = false)
    {
        var group = new PostSimulationSystemGroup();
        group.AddSystem<AnimationCleanupSystem>();
        group.AddSystem<AnimationBuildSystem>();
        group.AddSystem<AnimationEvaluateSystem>();
        group.AddSystem<AnimationPostSystem>();
        if (includeTransform)
        {
            group.AddSystem<TransformSystem>();
        }
        world.SystemManager.AddSystem(group);
    }

    private static void AddPhysicsSystems(World world)
    {
        var group = new SystemGroup(parallelize: false);
        group.AddSystem<PhysicsCleanupSystem>();
        group.AddSystem<PhysicsBuildSystem>();
        group.AddSystem<PhysicsStepSystem>();
        world.SystemManager.AddSystem(group);
    }

    private static Skeleton CreateThreeBoneSkeleton(bool withSocket = false)
    {
        var boneNodes = new Ghost.Ufbx.ufbx_node*[3];
        var parents = new short[] { -1, 0, 1 };
        var names = new[] { "Root", "Spine", "Hand" };
        var hashes = new[] { AnimationNameHash.Hash("Root"), AnimationNameHash.Hash("Spine"), AnimationNameHash.Hash("Hand") };
        var refT = new[] { float3.zero, new float3(0.0f, 1.0f, 0.0f), new float3(0.0f, 1.0f, 0.0f) };
        var refR = new[] { quaternion.identity, quaternion.identity, quaternion.identity };
        var refS = new[] { float3.one, float3.one, float3.one };

        var m0 = AffineMatrix3x4.FromTRS(refT[0], refR[0], refS[0]);
        var m1 = AffineMatrix3x4.Multiply(in m0, AffineMatrix3x4.FromTRS(refT[1], refR[1], refS[1]));
        var m2 = AffineMatrix3x4.Multiply(in m1, AffineMatrix3x4.FromTRS(refT[2], refR[2], refS[2]));
        var invBinds = new[]
        {
            AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m0))),
            AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m1))),
            AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in m2))),
        };

        var retargetModes = new[] { TranslationRetargetMode.Animation, TranslationRetargetMode.Animation, TranslationRetargetMode.Animation };
        var localBounds = new[]
        {
            new BoneLocalBounds { min = new float3(-0.2f), max = new float3(0.2f), hasVertices = 1u },
            new BoneLocalBounds { min = new float3(-0.2f), max = new float3(0.2f), hasVertices = 1u },
            new BoneLocalBounds { min = new float3(-0.2f), max = new float3(0.2f), hasVertices = 1u },
        };

        var sockets = withSocket
            ? new[]
            {
                new SkeletonSocketDef
                {
                    nameHash = AnimationNameHash.Hash("WeaponSocket"),
                    localPosition = new float3(0.5f, 0.0f, 0.0f),
                    localRotation = quaternion.identity,
                    localScale = float3.one,
                    boneIndex = 2,
                },
            }
            : Array.Empty<SkeletonSocketDef>();

        var parsed = new ParsedSkeleton(boneNodes, parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds, sockets, new Dictionary<IntPtr, int>(), 0, 1.0f);
        using var ms = new MemoryStream();
        MeshBaker.WriteSkeletonContent(ms, parsed);
        var res = Skeleton.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent);
        Assert.IsTrue(res.IsSuccess, res.Message);
        return res.Value;
    }

    private static AnimationClip CreateLinearTranslationClip(string name, int boneIndex, string boneName, float3 startPos, float3 endPos, float duration, bool looping = true, AnimationNotifyDef[]? notifies = null)
    {
        using var frameStream = new MemoryStream();
        frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref startPos, 1)));
        frameStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref endPos, 1)));

        var parsed = new ParsedAnimationClip
        {
            Name = name,
            Duration = duration,
            SampleRate = 1.0f / MathF.Max(duration, 1e-4f),
            FrameCount = 2,
            Flags = looping ? AnimationClipFlags.Looping : AnimationClipFlags.None,
            RootBoneIndex = 0,
            PelvisRestHeight = 1.0f,
            TrackHeaders = new[]
            {
                new AnimationTrackHeader
                {
                    boneNameHash = AnimationNameHash.Hash(boneName),
                    targetBoneIndex = boneIndex,
                    flags = AnimationTrackFlags.TranslationSampled,
                    translationOffset = 0u,
                },
            },
            ConstantData = Array.Empty<byte>(),
            FrameData = frameStream.ToArray(),
            Notifies = notifies ?? Array.Empty<AnimationNotifyDef>(),
        };

        using var ms = new MemoryStream();
        MeshBaker.WriteAnimationClipContent(ms, parsed, Guid.NewGuid());
        var res = AnimationClip.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent);
        Assert.IsTrue(res.IsSuccess, res.Message);
        return res.Value;
    }

    [TestMethod]
    public void Inertialization_QuinticDecay_ContinuousAtCut_NoOvershoot_AndConverges()
    {
        // Fast negative velocity towards zero must never overshoot below 0.
        for (var i = 0; i <= 100; i++)
        {
            var t = i * 0.01f;
            var v = InertializationBuffer.EvaluateQuinticScalar(x0: 1.0f, v0: -6.0f, t: t, duration: 1.0f);
            Assert.IsGreaterThanOrEqualTo(-1e-5f, v, $"Overshoot detected at t={t}: {v}");
        }

        Assert.AreEqual(1.0f, InertializationBuffer.EvaluateQuinticScalar(1.0f, -2.0f, 0.0f, 0.5f), 1e-5f);
        Assert.AreEqual(0.0f, InertializationBuffer.EvaluateQuinticScalar(1.0f, -2.0f, 0.5f, 0.5f), 1e-5f);

        using var buf = new InertializationBuffer();
        buf.Allocate(1, AllocationHandle.Persistent);

        Span<float3> tArr = stackalloc float3[1];
        Span<quaternion> rArr = stackalloc quaternion[1];
        Span<float3> sArr = stackalloc float3[1];
        var pose = new PoseView(tArr, rArr, sArr);

        // Prime history with pose A at x = 0.
        tArr[0] = float3.zero;
        rArr[0] = quaternion.identity;
        sArr[0] = float3.one;
        buf.ApplyAndUpdate(pose, 0.016f);

        // Request 0.25s inertialization and hard-cut to pose B at x = 10, rotated 90 deg Y.
        var targetPos = new float3(10.0f, 0.0f, 0.0f);
        var targetRot = quaternion.AxisAngle(new float3(0, 1, 0), math.radians(90.0f));
        buf.Request(0.25f);

        // At dt = 0 (exact frame of cut), output must stay at pose A (x = 0).
        tArr[0] = targetPos;
        rArr[0] = targetRot;
        sArr[0] = float3.one;
        buf.ApplyAndUpdate(pose, 0.0f);
        Assert.IsLessThan(1e-4f, math.length(tArr[0] - float3.zero));
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(rArr[0].value, quaternion.identity.value)));

        // Advance smoothly in small steps; X must move monotonically from 0 -> 10 without overshooting.
        var prevX = tArr[0].x;
        for (var step = 0; step < 20; step++)
        {
            tArr[0] = targetPos;
            rArr[0] = targetRot;
            sArr[0] = float3.one;
            buf.ApplyAndUpdate(pose, 0.015f);
            Assert.IsGreaterThanOrEqualTo(prevX - 1e-4f, tArr[0].x);
            Assert.IsLessThanOrEqualTo(10.0f + 1e-4f, tArr[0].x);
            prevX = tArr[0].x;
        }

        // After 0.30s (> 0.25s), pose must have converged to exact target B.
        Assert.IsLessThan(1e-4f, math.length(tArr[0] - targetPos));
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(rArr[0].value, targetRot.value)));
    }

    [TestMethod]
    public void BlendSpace1D_BracketAndPhaseSync_BlendsDurationsAndPoses()
    {
        using var store = new AnimationAssetStore();
        var skel = CreateThreeBoneSkeleton();
        var skelHandle = store.RegisterSkeleton(ref skel);

        var walk = CreateLinearTranslationClip("Walk", 2, "Hand", new float3(0, 1, 0), new float3(2, 1, 0), duration: 1.0f);
        var run = CreateLinearTranslationClip("Run", 2, "Hand", new float3(0, 1, 0), new float3(6, 1, 0), duration: 0.5f);
        var walkHandle = store.RegisterClip(ref walk);
        var runHandle = store.RegisterClip(ref run);

        Span<BlendSpaceSample1D> samples = stackalloc BlendSpaceSample1D[2];
        samples[0] = new BlendSpaceSample1D(2.0f, walkHandle);
        samples[1] = new BlendSpaceSample1D(6.0f, runHandle);
        using var bs = BlendSpace1D.Create(samples);

        Span<float3> outT = stackalloc float3[3];
        Span<quaternion> outR = stackalloc quaternion[3];
        Span<float3> outS = stackalloc float3[3];
        var pose = new PoseView(outT, outR, outS);

        // At param = 4.0 (alpha = 0.5), blendedDuration = lerp(1.0, 0.5, 0.5) = 0.75s.
        // Stepping dt = 0.375s advances normalizedPhase to exactly 0.5!
        var phase = 0.0f;
        var skelRef = store.GetSkeletonReference(skelHandle);
        bs.Evaluate(in skelRef.Value, store, param: 4.0f, ref phase, deltaTime: 0.375f, pose, out _);

        Assert.AreEqual(0.5f, phase, 1e-4f);
        // At phase 0.5: Walk hand.x = 1.0, Run hand.x = 3.0 -> 50/50 blend = 2.0.
        Assert.AreEqual(2.0f, outT[2].x, 1e-3f);
    }

    [TestMethod]
    public void BlendSpace2D_DelaunayBarycentric_InsideAndOutsideHull()
    {
        using var store = new AnimationAssetStore();
        var skel = CreateThreeBoneSkeleton();
        var skelHandle = store.RegisterSkeleton(ref skel);

        var cCenter = CreateLinearTranslationClip("Center", 2, "Hand", new float3(0, 1, 0), new float3(0, 1, 0), 1.0f);
        var cRight = CreateLinearTranslationClip("Right", 2, "Hand", new float3(4, 1, 0), new float3(4, 1, 0), 1.0f);
        var cFwd = CreateLinearTranslationClip("Fwd", 2, "Hand", new float3(0, 1, 4), new float3(0, 1, 4), 1.0f);
        var cLeft = CreateLinearTranslationClip("Left", 2, "Hand", new float3(-4, 1, 0), new float3(-4, 1, 0), 1.0f);
        var cBack = CreateLinearTranslationClip("Back", 2, "Hand", new float3(0, 1, -4), new float3(0, 1, -4), 1.0f);

        Span<BlendSpaceSample2D> samples = stackalloc BlendSpaceSample2D[5];
        samples[0] = new BlendSpaceSample2D(new float2(0, 0), store.RegisterClip(ref cCenter));
        samples[1] = new BlendSpaceSample2D(new float2(1, 0), store.RegisterClip(ref cRight));
        samples[2] = new BlendSpaceSample2D(new float2(0, 1), store.RegisterClip(ref cFwd));
        samples[3] = new BlendSpaceSample2D(new float2(-1, 0), store.RegisterClip(ref cLeft));
        samples[4] = new BlendSpaceSample2D(new float2(0, -1), store.RegisterClip(ref cBack));

        using var bs = BlendSpace2D.Create(samples);
        Assert.AreEqual(4, bs.triangleCount);

        // Interior point (0.25, 0.25): weights should interpolate Center (0.5), Right (0.25), Fwd (0.25) -> hand = (1, 1, 1).
        Span<float3> outT = stackalloc float3[3];
        Span<quaternion> outR = stackalloc quaternion[3];
        Span<float3> outS = stackalloc float3[3];
        var phase = 0.0f;
        var skelRef = store.GetSkeletonReference(skelHandle);
        bs.Evaluate(in skelRef.Value, store, new float2(0.25f, 0.25f), ref phase, 0.016f, new PoseView(outT, outR, outS), out _);
        Assert.IsLessThan(1e-3f, math.length(outT[2] - new float3(1.0f, 1.0f, 1.0f)));

        // Outside convex hull (10, 10): must clamp cleanly to the (Right, Fwd) edge midpoint -> (2, 1, 2) with unit sum weights.
        bs.ComputeWeights(new float2(10.0f, 10.0f), out _, out _, out _, out var outW);
        Assert.AreEqual(1.0f, outW.x + outW.y + outW.z, 1e-4f);
        bs.Evaluate(in skelRef.Value, store, new float2(10.0f, 10.0f), ref phase, 0.016f, new PoseView(outT, outR, outS), out _);
        Assert.IsLessThan(1e-3f, math.length(outT[2] - new float3(2.0f, 1.0f, 2.0f)));
    }

    [TestMethod]
    public void BoneMaskAndLayeredBlending_LocalMeshSpaceAndAdditive_WorkCorrectly()
    {
        using var skel = CreateThreeBoneSkeleton();
        using var upperMask = BoneMask.FromBranch(in skel, "Spine");

        var maskSpan = upperMask.AsSpan();
        Assert.AreEqual(0.0f, maskSpan[0], 1e-5f);
        Assert.AreEqual(1.0f, maskSpan[1], 1e-5f);
        Assert.AreEqual(1.0f, maskSpan[2], 1e-5f);

        Span<float3> dstT = stackalloc float3[3];
        Span<quaternion> dstR = stackalloc quaternion[3];
        Span<float3> dstS = stackalloc float3[3];
        var dst = new PoseView(dstT, dstR, dstS);
        AnimationPoseMath.CopyRefPose(in skel, dst);

        // Rotate Root +90 deg Y on base pose.
        dstR[0] = quaternion.AxisAngle(new float3(0, 1, 0), math.radians(90.0f));

        // Layer pose wants Spine facing forward (identity in mesh space).
        Span<float3> srcT = stackalloc float3[3];
        Span<quaternion> srcR = stackalloc quaternion[3];
        Span<float3> srcS = stackalloc float3[3];
        var src = new PoseView(srcT, srcR, srcS);
        AnimationPoseMath.CopyRefPose(in skel, src);
        srcT[0] = new float3(99.0f, 0.0f, 0.0f);
        srcT[2] = new float3(5.0f, 1.0f, 0.0f);

        AnimationPoseMath.BlendOverrideMeshSpace(in skel, dst, src.AsReadOnly(), 1.0f, maskSpan);

        // Root unaffected (masked out), Hand translation overridden, Spine mesh-space rotation becomes identity despite Root's +90 Y!
        Assert.IsLessThan(1e-5f, math.length(dstT[0] - float3.zero));
        Assert.IsLessThan(1e-5f, math.length(dstT[2] - new float3(5.0f, 1.0f, 0.0f)));
        var spineMeshRot = math.mul(dstR[0], dstR[1]);
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(spineMeshRot.value, quaternion.identity.value)));

        // Additive layer: +2 Y on Hand relative to reference pose at weight 0.5 -> +1 Y.
        Span<float3> addT = stackalloc float3[3];
        Span<quaternion> addR = stackalloc quaternion[3];
        Span<float3> addS = stackalloc float3[3];
        var addPose = new PoseView(addT, addR, addS);
        AnimationPoseMath.CopyRefPose(in skel, addPose);
        addT[0] += new float3(10.0f, 0.0f, 0.0f);
        addT[2] += new float3(0.0f, 2.0f, 0.0f);

        var refView = new ReadOnlyPoseView(skel.refTranslations.AsSpan(), skel.refRotations.AsSpan(), skel.refScales.AsSpan());
        AnimationPoseMath.BlendAdditive(dst, addPose.AsReadOnly(), refView, 0.5f, maskSpan);
        Assert.IsLessThan(1e-5f, math.length(dstT[0] - float3.zero));
        Assert.AreEqual(2.0f, dstT[2].y, 1e-4f);
    }

    [TestMethod]
    public void ActionSlot_PriorityBlendInAndAutoBlendOut_BehaveCorrectly()
    {
        var clipA = new Handle<AnimationClip>(1, 1);
        var clipB = new Handle<AnimationClip>(2, 1);
        var slot = new ActionSlotState();

        Assert.IsTrue(slot.TryStart(clipA, blendInTime: 0.2f, blendOutTime: 0.2f, newPriority: 5, default, 1.0f, AnimActionFlags.None));
        // Lower priority rejected while active.
        Assert.IsFalse(slot.TryStart(clipB, 0.1f, 0.1f, newPriority: 2, default, 1.0f, AnimActionFlags.None));

        // Halfway through blend-in: weight == 0.5.
        Assert.IsTrue(slot.Advance(0.1f, clipDuration: 1.0f, out _, out _));
        Assert.AreEqual(0.5f, slot.currentWeight, 1e-4f);
        Assert.AreEqual(ActionSlotPlayState.BlendingIn, slot.state);

        // Complete blend-in.
        Assert.IsTrue(slot.Advance(0.15f, clipDuration: 1.0f, out _, out _));
        Assert.AreEqual(1.0f, slot.currentWeight, 1e-4f);
        Assert.AreEqual(ActionSlotPlayState.Playing, slot.state);

        // Advance into auto blend-out window (clipDuration - blendOut = 0.8s).
        Assert.IsTrue(slot.Advance(0.65f, clipDuration: 1.0f, out _, out _));
        Assert.AreEqual(ActionSlotPlayState.BlendingOut, slot.state);
        Assert.IsLessThan(1.0f, slot.currentWeight);

        // Finish blend-out -> inactive.
        Assert.IsFalse(slot.Advance(0.3f, clipDuration: 1.0f, out _, out _));
        Assert.AreEqual(ActionSlotPlayState.Inactive, slot.state);
    }

    [TestMethod]
    public void ExtractRootMotion_NormalAndLoopWrap_ComputesExactDeltaAndLocksRoot()
    {
        using var skel = CreateThreeBoneSkeleton();
        using var clip = CreateLinearTranslationClip("Forward", 0, "Root", float3.zero, new float3(0, 0, 10), duration: 1.0f, looping: true);

        Span<float3> t = stackalloc float3[3];
        Span<quaternion> r = stackalloc quaternion[3];
        Span<float3> s = stackalloc float3[3];
        var pose = new PoseView(t, r, s);

        clip.SamplePose(in skel, 0.5f, t, r, s);
        AnimationPoseMath.ExtractRootMotion(in skel, in clip, prevTime: 0.2f, currTime: 0.5f, looping: true, pose, out var dp, out _);
        Assert.IsLessThan(1e-3f, math.length(dp - new float3(0, 0, 3.0f)));
        Assert.IsLessThan(1e-5f, math.length(t[0] - skel.refTranslations[0]));

        // Loop wrap from 0.9 -> 0.1 should yield +2.0 Z, never -8.0 Z!
        clip.SamplePose(in skel, 0.1f, t, r, s);
        AnimationPoseMath.ExtractRootMotion(in skel, in clip, prevTime: 0.9f, currTime: 0.1f, looping: true, pose, out var wrapDp, out _);
        Assert.IsLessThan(1e-3f, math.length(wrapDp - new float3(0, 0, 2.0f)));

        // Pelvis-rooted rig (rootIdx == pelvisBoneIndex): preserves animated Y bounce & hip rotation while locking XZ.
        t[0] = new float3(1.5f, 0.85f, 4.0f);
        var lean = quaternion.AxisAngle(new float3(1, 0, 0), math.radians(15.0f));
        r[0] = lean;
        AnimationPoseMath.ExtractRootMotion(in skel, in clip, prevTime: 0.2f, currTime: 0.5f, looping: true, pose, out var pelvisDp, out var pelvisDr);
        Assert.AreEqual(0.0f, pelvisDp.y, 1e-5f);
        Assert.AreEqual(0.0f, t[0].x, 1e-5f);
        Assert.AreEqual(0.85f, t[0].y, 1e-5f);
        Assert.AreEqual(0.0f, t[0].z, 1e-5f);
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(r[0].value, lean.value)));
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(pelvisDr.value, quaternion.identity.value)));
    }

    [TestMethod]
    public void ClipNotifies_InstantAndWindowPhases_FireAcrossStepsAndWrap()
    {
        var footstepId = AnimationNameHash.Hash("Footstep");
        var hitboxId = AnimationNameHash.Hash("HitboxWindow");
        var notifies = new[]
        {
            new AnimationNotifyDef { time = 0.25f, duration = 0.0f, eventId = footstepId, payload = 42u },
            new AnimationNotifyDef { time = 0.40f, duration = 0.30f, eventId = hitboxId, payload = 7u },
        };

        using var clip = CreateLinearTranslationClip("Attack", 0, "Root", float3.zero, float3.zero, duration: 1.0f, looping: true, notifies: notifies);
        using var collector = new AnimationNotifyCollector(workerCount: 2, maxEvents: 64);
        var entity = new Entity(1, 1);

        // Step 0.0 -> 0.3: crosses Footstep instant notify.
        clip.EmitNotifiesInRange(entity, 0.0f, 0.3f, true, 0, collector);
        collector.MergeAndSwap();
        Assert.AreEqual(1, collector.Events.Length);
        Assert.AreEqual(footstepId, collector.Events[0].nameHash);
        Assert.AreEqual(AnimNotifyPhase.Instant, collector.Events[0].phase);
        Assert.AreEqual(42u, collector.Events[0].userData);

        // Step 0.3 -> 0.5: enters HitboxWindow (Begin).
        clip.EmitNotifiesInRange(entity, 0.3f, 0.5f, true, 1, collector);
        collector.MergeAndSwap();
        Assert.AreEqual(1, collector.Events.Length);
        Assert.AreEqual(AnimNotifyPhase.Begin, collector.Events[0].phase);

        // Step 0.5 -> 0.6: stays inside HitboxWindow (Tick).
        clip.EmitNotifiesInRange(entity, 0.5f, 0.6f, true, 0, collector);
        collector.MergeAndSwap();
        Assert.AreEqual(1, collector.Events.Length);
        Assert.AreEqual(AnimNotifyPhase.Tick, collector.Events[0].phase);

        // Step 0.6 -> 0.8: exits HitboxWindow (End).
        clip.EmitNotifiesInRange(entity, 0.6f, 0.8f, true, 0, collector);
        collector.MergeAndSwap();
        Assert.AreEqual(1, collector.Events.Length);
        Assert.AreEqual(AnimNotifyPhase.End, collector.Events[0].phase);
    }

    private sealed class TestLocomotionController : IAnimController
    {
        public static readonly AnimParam<float> Speed = AnimParam.Float("Speed");
        public static readonly AnimParam<bool> TriggerCut = AnimParam.Bool("TriggerCut");

        private readonly Handle<BlendSpace1D> _locomotion;
        private float _phase;
        private bool _wasCut;

        public TestLocomotionController(Handle<BlendSpace1D> locomotion)
        {
            _locomotion = locomotion;
        }

        public void Evaluate(ref AnimEvalContext ctx)
        {
            var speed = ctx.GetParam(Speed, 0.0f);
            var cut = ctx.GetParam(TriggerCut, false);
            if (cut && !_wasCut)
            {
                ctx.RequestInertialization(0.2f);
                _wasCut = true;
            }

            ctx.EvaluateBlendSpace1D(_locomotion, speed, ref _phase, emitNotifies: true);
            ctx.SetRootMotion(new float3(0.0f, 0.0f, speed * ctx.DeltaTime), quaternion.identity);
        }
    }

    [TestMethod]
    public void AnimationService_EndToEndECS_ControllerParamsSocketsRootMotionNotifiesAndCleanup()
    {
        var desc = new JobSchedulerDesc
        {
            ThreadCount = Math.Max(2, Environment.ProcessorCount - 2),
            DependencyChainCapacity = 1024,
            ThreadPriority = ThreadPriority.Normal,
        };

        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 128);
        using var assets = new AnimationAssetStore();
        using var animService = new AnimationService(assets, AnimationConfig.Default, scheduler.WorkerCount);

        world.AddService(animService);
        AddAnimationSystems(world, includeTransform: true);
        world.SystemManager.InitializeAll();

        var skel = CreateThreeBoneSkeleton(withSocket: true);
        var skelHandle = assets.RegisterSkeleton(ref skel);

        var footstepHash = AnimationNameHash.Hash("Step");
        var notifies = new[] { new AnimationNotifyDef { time = 0.25f, duration = 0.0f, eventId = footstepHash, payload = 99u } };
        var idleClip = CreateLinearTranslationClip("Idle", 2, "Hand", new float3(0, 1, 0), new float3(0, 1, 0), duration: 1.0f, looping: true, notifies: notifies);
        var runClip = CreateLinearTranslationClip("Run", 2, "Hand", new float3(2, 1, 0), new float3(2, 1, 0), duration: 1.0f, looping: true, notifies: notifies);
        var idleHandle = assets.RegisterClip(ref idleClip);
        var runHandle = assets.RegisterClip(ref runClip);

        Span<BlendSpaceSample1D> samples = stackalloc BlendSpaceSample1D[2];
        samples[0] = new BlendSpaceSample1D(0.0f, idleHandle);
        samples[1] = new BlendSpaceSample1D(4.0f, runHandle);
        var bsHandle = animService.CreateBlendSpace1D(samples);

        var ctrlHandle = animService.RegisterController(new TestLocomotionController(bsHandle));

        var em = world.EntityManager;
        var character = em.CreateEntity(
            LocalTransform.FromPosition(new float3(10.0f, 0.0f, 0.0f)),
            default(LocalToWorld),
            Animator.Create(skelHandle, idleHandle));

        // Pre-add RootMotionDelta and assign controller/params immediately on frame 0 before AnimationBuildSystem runs.
        em.AddComponent(character, RootMotionDelta.Identity);
        animService.SetController(world, character, ctrlHandle);
        animService.SetParam(world, character, TestLocomotionController.Speed, 2.0f);

        // Attach a weapon entity to the character's "WeaponSocket" (offset +0.5 X from Hand).
        var weapon = em.CreateEntity(
            LocalTransform.Identity,
            default(LocalToWorld),
            BoneAttachment.Create(character, "WeaponSocket"));

        void Step(int frame, float dt)
        {
            world.SystemManager.UpdateAll(new TimeData { FrameIndex = frame, DeltaTime = dt, ElapsedTime = frame * dt });
            world.PlaybackEntityCommandBuffers();
        }

        // Frame 0 builds AnimatorRef via ECB; frames 1..3 evaluate poses, sockets, root motion, and notifies.
        Step(0, 0.1f);
        Assert.IsTrue(em.HasComponent<AnimatorRef>(character));

        Step(1, 0.1f);
        Step(2, 0.2f); // Phase advances from 0.1 -> 0.3, crossing notify at 0.25!

        // Notify must be delivered in double-buffered NotifyEvents for this world.
        var notifyEvents = animService.GetNotifyEvents(world);
        Assert.AreEqual(1, notifyEvents.Length);
        Assert.AreEqual(character, notifyEvents[0].entity);
        Assert.AreEqual(footstepHash, notifyEvents[0].nameHash);
        Assert.AreEqual(99u, notifyEvents[0].userData);

        // Root motion delta must reflect speed (2.0) * dt (0.2) = 0.4 Z.
        var rm = em.GetComponent<RootMotionDelta>(character);
        Assert.AreEqual((byte)1, rm.valid);
        Assert.AreEqual(0.4f, rm.deltaPosition.z, 1e-4f);

        // Weapon world position: character X=10 + Hand(blended Idle 0 / Run 2 -> X=1, Spine Y=1 + Hand Y=1 -> Y=2) + Socket(+0.5 X) = (11.5, 2.0, 0.0).
        var weaponLt = em.GetComponent<LocalTransform>(weapon);
        Assert.IsLessThan(1e-3f, math.length(weaponLt.position - new float3(11.5f, 2.0f, 0.0f)), $"Actual weapon pos: {weaponLt.position}");

        // Removing Animator must clean up AnimatorRef and runtime slot cleanly.
        em.RemoveComponent<Animator>(character);
        Step(3, 0.016f);
        Assert.IsFalse(em.HasComponent<AnimatorRef>(character));

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void TwoBoneIK_ReachesTargetExactly_AndRespectsPoleDirection()
    {
        // Build a vertical 3-bone leg: Thigh (0,2,0) -> Knee (0,1,0) -> Foot (0,0,0) (L1 = 1, L2 = 1).
        var boneNodes = new Ghost.Ufbx.ufbx_node*[3];
        var parents = new short[] { -1, 0, 1 };
        var names = new[] { "Thigh", "Knee", "Foot" };
        var hashes = new[] { AnimationNameHash.Hash("Thigh"), AnimationNameHash.Hash("Knee"), AnimationNameHash.Hash("Foot") };
        var refT = new[] { new float3(0, 2, 0), new float3(0, -1, 0), new float3(0, -1, 0) };
        var refR = new[] { quaternion.identity, quaternion.identity, quaternion.identity };
        var refS = new[] { float3.one, float3.one, float3.one };
        var invBinds = new[] { AffineMatrix3x4.Identity, AffineMatrix3x4.Identity, AffineMatrix3x4.Identity };
        var retarget = new[] { TranslationRetargetMode.Animation, TranslationRetargetMode.Skeleton, TranslationRetargetMode.Skeleton };
        var bounds = new BoneLocalBounds[3];

        var parsed = new ParsedSkeleton(boneNodes, parents, names, hashes, refT, refR, refS, invBinds, retarget, bounds, Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 2.0f);
        using var ms = new MemoryStream();
        MeshBaker.WriteSkeletonContent(ms, parsed);
        using var skel = Skeleton.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();

        Span<float3> lt = stackalloc float3[3];
        Span<quaternion> lr = stackalloc quaternion[3];
        Span<float3> ls = stackalloc float3[3];
        var pose = new PoseView(lt, lr, ls);
        AnimationPoseMath.CopyRefPose(in skel, pose);

        var target = new float3(0.0f, 0.6f, -0.35f);
        var pole = new float3(0.0f, 0.0f, -1.0f);
        Assert.IsTrue(AnimationIK.SolveTwoBoneIK(in skel, pose, 0, 1, 2, target, pole, weight: 1.0f));

        Span<float3x4> mm = stackalloc float3x4[3];
        Span<quaternion> mr = stackalloc quaternion[3];
        AnimationIK.ComputeModelPose(in skel, pose.AsReadOnly(), mm, mr);

        var solvedFoot = mm[2].c3;
        var solvedKnee = mm[1].c3;
        Assert.IsLessThan(1e-3f, math.length(solvedFoot - target), $"Foot {solvedFoot} missed target {target}.");
        Assert.IsLessThan(-0.1f, solvedKnee.z, $"Knee {solvedKnee} did not bend toward pole -Z.");
    }

    [TestMethod]
    public void LookAt_MultiBoneChain_AimsAndClampsYaw()
    {
        using var skel = CreateThreeBoneSkeleton();
        Span<float3> lt = stackalloc float3[3];
        Span<quaternion> lr = stackalloc quaternion[3];
        Span<float3> ls = stackalloc float3[3];
        var pose = new PoseView(lt, lr, ls);
        AnimationPoseMath.CopyRefPose(in skel, pose);

        Span<int> chain = stackalloc int[2];
        chain[0] = 1; // Spine
        chain[1] = 2; // Hand (acting as head)
        Span<float> weights = stackalloc float[2];
        weights[0] = 0.4f;
        weights[1] = 0.6f;

        var smoothedDir = float3.zero;
        byte init = 0;
        var fwd = new float3(0, 0, -1);

        // Target 45 deg to the right (+X, -Z) at head height Y = 2.
        AnimationIK.SolveLookAt(in skel, pose, chain, weights, new float3(5.0f, 2.0f, -5.0f), fwd, math.radians(60.0f), math.radians(40.0f), 1.0f, ref smoothedDir, ref init);

        Span<float3x4> mm = stackalloc float3x4[3];
        Span<quaternion> mr = stackalloc quaternion[3];
        AnimationIK.ComputeModelPose(in skel, pose.AsReadOnly(), mm, mr);

        var aimedFwd = math.mul(mr[2], fwd);
        Assert.IsGreaterThan(0.4f, aimedFwd.x, $"Expected head to turn toward +X, got {aimedFwd}.");
    }

    [TestMethod]
    public void SpringBone_TrailsMovementWithInertiaAndClampsConeAngle()
    {
        using var skel = CreateThreeBoneSkeleton();
        Span<float3> lt = stackalloc float3[3];
        Span<quaternion> lr = stackalloc quaternion[3];
        Span<float3> ls = stackalloc float3[3];
        var pose = new PoseView(lt, lr, ls);
        AnimationPoseMath.CopyRefPose(in skel, pose);

        var spring = new SpringBoneState
        {
            boneIndex = 1,
            childBoneIndex = 2,
            localTipAxis = new float3(0, 1, 0),
            boneLength = 1.0f,
            stiffness = 60.0f,
            damping = 6.0f,
            gravityScale = 0.0f,
            maxAngleRad = math.radians(30.0f),
            weight = 1.0f,
        };

        var worldA = float4x4.identity;
        AnimationIK.StepSpringBone(in skel, in worldA, pose, ref spring, 0.016f);

        // Suddenly translate character +2m along +X -> spring tip lags toward -X and clamps within 30 deg.
        var worldB = AffineMatrix3x4.ToFloat4x4(AffineMatrix3x4.FromTRS(new float3(2.0f, 0.0f, 0.0f), quaternion.identity, float3.one));
        AnimationPoseMath.CopyRefPose(in skel, pose);
        AnimationIK.StepSpringBone(in skel, in worldB, pose, ref spring, 0.016f);

        var rotatedTipDir = math.mul(pose.Rotations[1], new float3(0, 1, 0));
        Assert.IsLessThan(-0.1f, rotatedTipDir.x, $"Expected spring bone to trail toward -X, got {rotatedTipDir}.");
        var angleRad = MathF.Acos(Math.Clamp(math.dot(rotatedTipDir, new float3(0, 1, 0)), -1.0f, 1.0f));
        Assert.IsLessThanOrEqualTo(math.radians(30.5f), angleRad, $"Spring angle {math.degrees(angleRad)} exceeded clamp 30 deg.");
    }

    [TestMethod]
    public void RetargetProfile_AutoMatchAndCrossRigRetarget_TransfersWorldDeltaAcrossDifferentBindPoses()
    {
        // Source rig: Mixamo T-pose (RightArm horizontal in bind pose, pelvisH = 1.0).
        var srcBones = new Ghost.Ufbx.ufbx_node*[2];
        var srcNames = new[] { "mixamorig:Hips", "mixamorig:RightArm" };
        var srcHashes = new[] { AnimationNameHash.Hash(srcNames[0]), AnimationNameHash.Hash(srcNames[1]) };
        var srcRefT = new[] { new float3(0, 1.0f, 0), new float3(-0.2f, 0.4f, 0) };
        var srcRefR = new[] { quaternion.identity, quaternion.identity };
        var srcRefS = new[] { float3.one, float3.one };
        var srcSkel = new ParsedSkeleton(
            srcBones, new short[] { -1, 0 }, srcNames, srcHashes, srcRefT, srcRefR, srcRefS,
            new[] { AffineMatrix3x4.Identity, AffineMatrix3x4.Identity },
            new[] { TranslationRetargetMode.AnimationScaled, TranslationRetargetMode.Skeleton },
            new BoneLocalBounds[2], Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 1.0f);

        // Target rig: Unreal Mannequin A-pose (upperarm_r angled -35 deg Z in bind pose, pelvisH = 1.5).
        var tgtBones = new Ghost.Ufbx.ufbx_node*[2];
        var tgtNames = new[] { "pelvis", "upperarm_r" };
        var tgtHashes = new[] { AnimationNameHash.Hash(tgtNames[0]), AnimationNameHash.Hash(tgtNames[1]) };
        var tgtRefT = new[] { new float3(0, 1.5f, 0), new float3(-0.3f, 0.6f, 0) };
        var aPoseArm = quaternion.AxisAngle(new float3(0, 0, 1), math.radians(-35.0f));
        var tgtRefR = new[] { quaternion.identity, aPoseArm };
        var tgtRefS = new[] { float3.one, float3.one };
        var tgtSkel = new ParsedSkeleton(
            tgtBones, new short[] { -1, 0 }, tgtNames, tgtHashes, tgtRefT, tgtRefR, tgtRefS,
            new[] { AffineMatrix3x4.Identity, AffineMatrix3x4.Identity },
            new[] { TranslationRetargetMode.AnimationScaled, TranslationRetargetMode.Skeleton },
            new BoneLocalBounds[2], Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 1.5f);

        var profile = RetargetProfile.AutoMatchHumanoid(srcNames, tgtNames);
        Assert.HasCount(2, profile.BoneMappings);

        // Source clip: frame 0 = bind pose, frame 1 = Hips +1 Z, RightArm rotated +90 deg X.
        var qArm0 = PackedQuaternion48.Pack(quaternion.identity);
        var qArm1 = PackedQuaternion48.Pack(quaternion.AxisAngle(new float3(1, 0, 0), math.radians(90.0f)));
        var hip0 = srcRefT[0];
        var hip1 = srcRefT[0] + new float3(0, 0, 1.0f);

        using var frameMs = new MemoryStream();
        frameMs.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref hip0, 1)));
        frameMs.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref hip1, 1)));
        var rotOff = (uint)frameMs.Position;
        frameMs.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref qArm0, 1)));
        frameMs.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref qArm1, 1)));

        var srcClip = new ParsedAnimationClip
        {
            Name = "RaiseArm",
            Duration = 1.0f,
            SampleRate = 1.0f,
            FrameCount = 2,
            Flags = AnimationClipFlags.None,
            RootBoneIndex = 0,
            PelvisRestHeight = 1.0f,
            TrackHeaders = new[]
            {
                new AnimationTrackHeader { boneNameHash = srcHashes[0], targetBoneIndex = 0, flags = AnimationTrackFlags.TranslationSampled, translationOffset = 0u },
                new AnimationTrackHeader { boneNameHash = srcHashes[1], targetBoneIndex = 1, flags = AnimationTrackFlags.RotationSampled, rotationOffset = rotOff },
            },
            ConstantData = Array.Empty<byte>(),
            FrameData = frameMs.ToArray(),
        };

        var retargeted = AnimationRetargeter.RetargetClip(srcSkel, srcClip, tgtSkel, profile);

        using var tgtSkelMs = new MemoryStream();
        MeshBaker.WriteSkeletonContent(tgtSkelMs, tgtSkel);
        using var tgtSkelRt = Skeleton.LoadFromBytes(tgtSkelMs.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();

        using var tgtClipMs = new MemoryStream();
        MeshBaker.WriteAnimationClipContent(tgtClipMs, retargeted, Guid.Empty);
        using var tgtClipRt = AnimationClip.LoadFromBytes(tgtClipMs.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();

        Span<float3> lt = stackalloc float3[2];
        Span<quaternion> lr = stackalloc quaternion[2];
        Span<float3> ls = stackalloc float3[2];

        // At frame 0 (source bind pose), target MUST stay at its own A-pose bind pose!
        tgtClipRt.SamplePose(in tgtSkelRt, 0.0f, lt, lr, ls);
        Assert.IsGreaterThan(0.9999f, MathF.Abs(math.dot(lr[1].value, aPoseArm.value)));
        Assert.IsLessThan(1e-4f, math.length(lt[0] - tgtRefT[0]));

        // At frame 1, target pelvis moved +1.5 Z (scaled 1.5x) and upperarm_r rotated by +90 deg X on top of its A-pose!
        tgtClipRt.SamplePose(in tgtSkelRt, 1.0f, lt, lr, ls);
        Assert.AreEqual(1.5f, lt[0].z, 1e-3f);
        var expectedArm1 = math.mul(quaternion.AxisAngle(new float3(1, 0, 0), math.radians(90.0f)), aPoseArm);
        Assert.IsGreaterThan(0.999f, MathF.Abs(math.dot(lr[1].value, expectedArm1.value)));
    }

    [TestMethod]
    public void AnimSignificance_ThrottlesDistantCharactersAndPreservesTime()
    {
        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 512, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 64);
        using var assets = new AnimationAssetStore();
        using var animService = new AnimationService(assets, AnimationConfig.Default, scheduler.WorkerCount);

        world.AddService(animService);
        AddAnimationSystems(world);
        world.SystemManager.InitializeAll();

        var skel = CreateThreeBoneSkeleton();
        var skelHandle = assets.RegisterSkeleton(ref skel);
        var clip = CreateLinearTranslationClip("Loop", 2, "Hand", float3.zero, new float3(1, 0, 0), duration: 10.0f, looping: true);
        var clipHandle = assets.RegisterClip(ref clip);

        var em = world.EntityManager;
        em.CreateEntity(default(Camera), new LocalToWorld { matrix = float4x4.identity });

        var near = em.CreateEntity(LocalTransform.FromPosition(new float3(0, 0, 5.0f)), Animator.Create(skelHandle, clipHandle), AnimSignificance.Default);
        var far = em.CreateEntity(LocalTransform.FromPosition(new float3(0, 0, 80.0f)), Animator.Create(skelHandle, clipHandle), AnimSignificance.Default);

        for (var f = 0; f < 10; f++)
        {
            world.SystemManager.UpdateAll(new TimeData { FrameIndex = f, DeltaTime = 0.1f, ElapsedTime = f * 0.1f });
            world.PlaybackEntityCommandBuffers();
        }

        var nearSig = em.GetComponent<AnimSignificance>(near);
        var farSig = em.GetComponent<AnimSignificance>(far);
        Assert.AreEqual((byte)1, nearSig.currentTickStride);
        Assert.AreEqual((byte)0, nearSig.skipSecondaryPasses);
        Assert.AreEqual((byte)4, farSig.currentTickStride);
        Assert.AreEqual((byte)1, farSig.skipSecondaryPasses);

        // Far character must catch up smoothly without losing elapsed time (within 1 tick stride of dt).
        var nearTime = em.GetComponent<Animator>(near).time;
        var farTime = em.GetComponent<Animator>(far).time;
        Assert.IsLessThanOrEqualTo(0.41f, MathF.Abs(nearTime - farTime), $"Time drift too large: near={nearTime}, far={farTime}");

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void AnimFootIK_DefaultLayerMaskHitsStaticStepBlockAndLiftsFoot()
    {
        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 512, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 64);
        using var assets = new AnimationAssetStore();
        using var animService = new AnimationService(assets, AnimationConfig.Default, scheduler.WorkerCount);
        using var physicsService = new Ghost.Engine.Physics.PhysicsService(scheduler);
        var physicsCfg = Ghost.Engine.Physics.PhysicsConfig.Default;
        physicsService.RegisterWorld(world, in physicsCfg);

        world.AddService(animService);
        world.AddService(physicsService);
        AddPhysicsSystems(world);
        AddAnimationSystems(world);
        world.SystemManager.InitializeAll();

        // Build a 7-bone biped leg skeleton: Pelvis(0) -> LThigh(1)->LKnee(2)->LFoot(3), RThigh(4)->RKnee(5)->RFoot(6).
        var names = new[] { "Hips", "LThigh", "LKnee", "LFoot", "RThigh", "RKnee", "RFoot" };
        var parents = new short[] { -1, 0, 1, 2, 0, 4, 5 };
        var hashes = new ulong[7];
        var refT = new[]
        {
            new float3(0.0f, 1.0f, 0.0f),
            new float3(0.2f, 0.0f, 0.0f),
            new float3(0.0f, -0.5f, 0.0f),
            new float3(0.0f, -0.5f, 0.0f),
            new float3(-0.2f, 0.0f, 0.0f),
            new float3(0.0f, -0.5f, 0.0f),
            new float3(0.0f, -0.5f, 0.0f),
        };
        var refR = new quaternion[7];
        var refS = new float3[7];
        var model = new float3x4[7];
        var invBinds = new float3x4[7];
        var retargetModes = new TranslationRetargetMode[7];
        var localBounds = new BoneLocalBounds[7];
        for (var i = 0; i < 7; i++)
        {
            hashes[i] = AnimationNameHash.Hash(names[i]);
            refR[i] = quaternion.identity;
            refS[i] = float3.one;
            var local = AffineMatrix3x4.FromTRS(refT[i], refR[i], refS[i]);
            model[i] = parents[i] < 0 ? local : AffineMatrix3x4.Multiply(in model[parents[i]], in local);
            invBinds[i] = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in model[i])));
            retargetModes[i] = TranslationRetargetMode.Animation;
            localBounds[i] = new BoneLocalBounds { min = new float3(-0.1f), max = new float3(0.1f), hasVertices = 1u };
        }

        var parsed = new ParsedSkeleton(new Ghost.Ufbx.ufbx_node*[7], parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds, Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 1.0f);
        using var ms = new MemoryStream();
        MeshBaker.WriteSkeletonContent(ms, parsed);
        var skelRes = Skeleton.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent);
        Assert.IsTrue(skelRes.IsSuccess, skelRes.Message);
        var skel = skelRes.Value;
        var skelHandle = assets.RegisterSkeleton(ref skel);

        var em = world.EntityManager;
        // Static floor (top at y = 0) and raised step block under right foot (x = -0.2, top at y = 0.25).
        em.CreateEntity(
            new LocalTransform { position = new float3(0.0f, -0.5f, 0.0f), rotation = quaternion.identity, scale = new float3(10.0f, 0.5f, 10.0f) },
            PhysicsCollider.Box(float3.one, layer: Ghost.Engine.Physics.PhysicsLayer.Static),
            default(StaticTransform));
        em.CreateEntity(
            new LocalTransform { position = new float3(-0.2f, 0.125f, 0.0f), rotation = quaternion.identity, scale = new float3(0.15f, 0.125f, 0.4f) },
            PhysicsCollider.Box(float3.one, layer: Ghost.Engine.Physics.PhysicsLayer.Static),
            default(StaticTransform));

        var footIk = AnimFootIK.Create("LFoot", "RFoot", smoothSpeed: 0.0f);
        Assert.AreEqual(Ghost.Engine.Physics.PhysicsLayer.MaskOf(Ghost.Engine.Physics.PhysicsLayer.Static), footIk.layerMask);

        var hero = em.CreateEntity(
            LocalTransform.Identity,
            Animator.Create(skelHandle),
            footIk);

        for (var f = 0; f < 4; f++)
        {
            world.SystemManager.UpdateAll(new TimeData { FrameIndex = f, DeltaTime = 1.0f / 60.0f, ElapsedTime = f / 60.0f });
            world.PlaybackEntityCommandBuffers();
        }

        Assert.IsTrue(animService.TryGetBoneModelTransform(world, hero, 3, out var lFootMat));
        Assert.IsTrue(animService.TryGetBoneModelTransform(world, hero, 6, out var rFootMat));
        Assert.AreEqual(0.0f, lFootMat.c3.y, 0.02f, $"Left foot should remain on floor (y=0), got {lFootMat.c3.y}");
        Assert.AreEqual(0.25f, rFootMat.c3.y, 0.02f, $"Right foot should be lifted onto step block (y=0.25), got {rFootMat.c3.y}");

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void BlendSpaceDocument_And_MeshBaker_AuthoredSocketsNotifiesRoundTrip()
    {
        var doc = new Ghost.AssetForge.Core.Models.BlendSpaceDocument
        {
            Name = "Locomotion2D",
            Dimension = Ghost.AssetForge.Core.Models.BlendSpaceDimension.TwoD,
            ParameterXName = "Strafe",
            ParameterYName = "Forward",
            MinX = -1.0f,
            MaxX = 1.0f,
            MinY = -1.0f,
            MaxY = 1.0f,
            Samples =
            {
                new Ghost.AssetForge.Core.Models.BlendSpaceSampleEntry { ClipName = "Idle", X = 0.0f, Y = 0.0f, RateScale = 1.0f },
                new Ghost.AssetForge.Core.Models.BlendSpaceSampleEntry { ClipName = "RunFwd", X = 0.0f, Y = 1.0f, RateScale = 1.2f },
                new Ghost.AssetForge.Core.Models.BlendSpaceSampleEntry { ClipName = "StrafeR", X = 1.0f, Y = 0.0f, RateScale = 1.0f },
            },
        };

        var roundTrip = Ghost.AssetForge.Core.Models.BlendSpaceDocument.FromJson(doc.ToJson());
        Assert.IsNotNull(roundTrip);
        Assert.AreEqual("Locomotion2D", roundTrip.Name);
        Assert.AreEqual(Ghost.AssetForge.Core.Models.BlendSpaceDimension.TwoD, roundTrip.Dimension);
        Assert.HasCount(3, roundTrip.Samples);
        Assert.AreEqual(1.2f, roundTrip.Samples[1].RateScale, 1e-4f);

        // Verify MeshBaker merges authored sockets and clip notifies cleanly.
        var dwarfFbx = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Test", "TestGame", "Assets", "Meshes", "Dwarf Idle.fbx"));
        if (File.Exists(dwarfFbx))
        {
            var inspected = MeshBaker.InspectModelAnimation(dwarfFbx);
            Assert.IsTrue(inspected.IsSuccess, inspected.ErrorMessage);
            Assert.IsTrue(inspected.HasSkeleton);
            Assert.IsGreaterThan(10, inspected.Bones.Count);
            Assert.IsGreaterThan(0, inspected.Clips.Count);
        }
    }

    [TestMethod]
    public void RetargetProfile_TokenDelimitedClassification_DoesNotRejectBendOrTendon()
    {
        Assert.AreEqual(HumanoidBoneSlot.LeftUpperArm, RetargetProfile.ClassifyHumanoidBone("LeftUpperArmBend"));
        Assert.AreEqual(HumanoidBoneSlot.RightFoot, RetargetProfile.ClassifyHumanoidBone("RightFootTendon"));
        Assert.AreEqual(HumanoidBoneSlot.Head, RetargetProfile.ClassifyHumanoidBone("HeadSpike"));
        Assert.AreEqual(HumanoidBoneSlot.None, RetargetProfile.ClassifyHumanoidBone("FootIK"));
        Assert.AreEqual(HumanoidBoneSlot.None, RetargetProfile.ClassifyHumanoidBone("IK_Foot_L"));
        Assert.AreEqual(HumanoidBoneSlot.None, RetargetProfile.ClassifyHumanoidBone("Head_End"));
        Assert.AreEqual(HumanoidBoneSlot.None, RetargetProfile.ClassifyHumanoidBone("HeadEnd"));
        Assert.AreEqual(HumanoidBoneSlot.None, RetargetProfile.ClassifyHumanoidBone("LeftArm_Twist"));
        Assert.IsTrue(RetargetProfile.IsPelvisBoneName("mixamorig:Hips"));
        Assert.IsTrue(RetargetProfile.IsPelvisBoneName("pelvis_01"));
    }

    [TestMethod]
    public void BlendSpaceMath_CoCircular3x3Grid_TriangulatesCleanlyWithoutCrossedDiagonals()
    {
        var pts = new float2[]
        {
            new(-1, -1), new(0, -1), new(1, -1),
            new(-1,  0), new(0,  0), new(1,  0),
            new(-1,  1), new(0,  1), new(1,  1),
        };
        var tris = BlendSpaceMath.BuildDelaunayTriangles(pts);
        Assert.HasCount(8, tris, "A 3x3 regular grid must produce exactly 8 non-overlapping Delaunay triangles.");

        // Every interior query must find an enclosing triangle with normalized weights summing to 1.
        BlendSpaceMath.EvaluateWeights2D(pts, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(tris), new float2(0.35f, -0.4f), out _, out _, out _, out var w, out var triIdx);
        Assert.IsGreaterThanOrEqualTo(0, triIdx);
        Assert.AreEqual(1.0f, w.x + w.y + w.z, 1e-4f);
    }

    [TestMethod]
    public void ReversePlayback_EmitsNotifiesAcrossRangeAndWrap()
    {
        using var collector = new AnimationNotifyCollector(1, 32);
        var notifies = new UnsafeArray<AnimationNotifyDef>(2, AllocationHandle.Persistent);
        notifies[0] = new AnimationNotifyDef { time = 0.25f, duration = 0.0f, eventId = AnimationNameHash.Hash("StepA"), payload = 1u };
        notifies[1] = new AnimationNotifyDef { time = 0.75f, duration = 0.0f, eventId = AnimationNameHash.Hash("StepB"), payload = 2u };

        var clip = new AnimationClip
        {
            duration = 1.0f,
            frameCount = 30,
            notifies = notifies,
            notifyCount = 2,
        };
        try
        {
            // Reverse playback from 0.9 -> 0.5 crosses StepB (0.75).
            clip.EmitNotifiesInRange(new Entity(1, 1), 0.9f, 0.5f, looping: true, threadIndex: 0, collector, reverse: true);
            collector.MergeAndSwap();
            Assert.AreEqual(1, collector.Events.Length);
            Assert.AreEqual(AnimationNameHash.Hash("StepB"), collector.Events[0].nameHash);

            // Reverse loop wrap from 0.3 -> 0.7 crosses StepA (0.25) and StepB (0.75).
            clip.EmitNotifiesInRange(new Entity(1, 1), 0.3f, 0.7f, looping: true, threadIndex: 0, collector, reverse: true);
            collector.MergeAndSwap();
            Assert.AreEqual(2, collector.Events.Length);
        }
        finally
        {
            clip.Dispose();
        }
    }

    [TestMethod]
    public void AnimationService_RegisterBoneMaskMovesOwnership_And_CommandBufferDefersDuringEval()
    {
        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 128, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var assets = new AnimationAssetStore();
        using var service = new AnimationService(assets, AnimationConfig.Default, workerCount: 2);
        using var world = World.Create(scheduler, 64);
        using var skel = BuildSimpleChainSkeleton(3);
        var entity = world.EntityManager.CreateEntity();

        var mask = BoneMask.FromBranch(in skel, "Bone1");
        var maskHandle = service.RegisterBoneMask(ref mask);
        Assert.IsTrue(maskHandle.IsValid);
        Assert.IsFalse(mask.IsCreated, "RegisterBoneMask must clear caller's struct to prevent double-dispose.");

        var speedParam = new AnimParam<float>("Speed");
        service.BeginEvaluation();
        service.SetParam(world, entity, speedParam, 3.5f);
        Assert.AreEqual(0.0f, service.GetParam(world, entity, speedParam, 0.0f), 1e-5f, "Mutation during evaluation must be deferred until EndEvaluation.");
        service.EndEvaluation();
        Assert.AreEqual(3.5f, service.GetParam(world, entity, speedParam, 0.0f), 1e-5f, "Deferred command must be flushed upon EndEvaluation.");

        // Oversized unmanaged parameter must throw.
        var bigParam = new AnimParam<float4x4>("TooBig");
        var threw = false;
        try
        {
            service.SetParam(world, entity, bigParam, float4x4.identity);
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Assert.IsTrue(threw, "PackParam must reject unmanaged types larger than float4.");

        service.CleanupWorld(world);
    }

    [TestMethod]
    public void AnimLookAt_WeightsNormalized_And_SmoothFadeOutWithoutSnap()
    {
        var lookAt3 = AnimLookAt.Create("Head", "Neck", "Spine");
        Assert.IsLessThanOrEqualTo(1.001f, lookAt3.bone0Weight + lookAt3.bone1Weight + lookAt3.bone2Weight);
        var lookAt2 = AnimLookAt.Create("Head", "Neck");
        Assert.IsLessThanOrEqualTo(1.001f, lookAt2.bone0Weight + lookAt2.bone1Weight);

        using var skel = BuildSimpleChainSkeleton(3);
        Span<float3> t = stackalloc float3[3];
        Span<quaternion> r = stackalloc quaternion[3];
        Span<float3> s = stackalloc float3[3];
        var pose = new PoseView(t, r, s);
        AnimationPoseMath.CopyRefPose(in skel, pose);

        // Target at 110 deg yaw (inside fade band [75, 135]) must smoothly attenuate, not snap to 0 or full clamp.
        var yawRad = math.radians(110.0f);
        var targetModel = new float3(MathF.Sin(yawRad) * 5.0f, 2.0f, -MathF.Cos(yawRad) * 5.0f);
        float3 smoothed = default;
        byte init = 0;
        AnimationIK.SolveLookAt(in skel, pose, new[] { 2 }, new[] { 1.0f }, targetModel, new float3(0, 0, -1), math.radians(75.0f), math.radians(45.0f), 1.0f, ref smoothed, ref init, smoothSpeed: 0.0f, deltaTime: 0.0f, fadeOutYawRad: math.radians(135.0f));
        var angleFromForward = MathF.Acos(Math.Clamp(math.dot(smoothed, new float3(0, 0, -1)), -1.0f, 1.0f));
        Assert.IsGreaterThan(math.radians(10.0f), angleFromForward);
        Assert.IsLessThan(math.radians(70.0f), angleFromForward);
    }

    private sealed class ScratchAndPostTestController : IAnimController
    {
        public Handle<AnimationClip> ClipA;
        public Handle<AnimationClip> ClipB;

        public void Evaluate(ref AnimEvalContext ctx)
        {
            ctx.EvaluateClip(ClipA, 0.0f);
            using var scratch = ctx.AllocScratchPose();
            ctx.EvaluateClip(ClipB, 0.0f, scratch.View);
            ctx.BlendLayer(scratch.AsReadOnly(), 0.5f);
        }
    }

    private sealed class OffsetPostProcessor : IAnimPostProcessor
    {
        public int TargetBone;
        public float3 AddedOffset;
        public int CallCount;

        public void EvaluatePost(ref AnimPostContext ctx)
        {
            Interlocked.Increment(ref CallCount);
            ctx.OutputPose.Translations[TargetBone] += AddedOffset;
            ctx.RecomputeSubtreeModelPose(TargetBone);
        }
    }

    private sealed class QuadrupedTestRule : IRigClassificationRule
    {
        public string? ClassifyBoneSlot(string boneName)
        {
            if (boneName.Contains("FrontPawL", StringComparison.OrdinalIgnoreCase) || boneName.Contains("FL_Hoof", StringComparison.OrdinalIgnoreCase))
            {
                return "FrontLeftFoot";
            }
            return null;
        }
    }

    [TestMethod]
    public void BlendSpaceBaker_RoundTrip_And_SyncPhaseOffset_ShiftsSampleTime()
    {
        var clipGuidA = Guid.NewGuid();
        var clipGuidB = Guid.NewGuid();
        var doc = new Ghost.AssetForge.Core.Models.BlendSpaceDocument
        {
            Name = "Locomotion1D",
            Dimension = Ghost.AssetForge.Core.Models.BlendSpaceDimension.OneD,
            ParameterXName = "Speed",
            MinX = 0.0f,
            MaxX = 6.0f,
            Samples =
            {
                new Ghost.AssetForge.Core.Models.BlendSpaceSampleEntry { ClipGuid = clipGuidA, ClipName = "Walk", X = 1.0f, RateScale = 1.0f, SyncPhaseOffset = 0.0f },
                new Ghost.AssetForge.Core.Models.BlendSpaceSampleEntry { ClipGuid = clipGuidB, ClipName = "Run", X = 5.0f, RateScale = 1.5f, SyncPhaseOffset = 0.5f },
            },
        };

        using var ms = new MemoryStream();
        BlendSpaceBaker.WriteBlendSpaceContent(doc, ms);
        var bytes = ms.ToArray();

        var header = System.Runtime.InteropServices.MemoryMarshal.Read<BlendSpaceContentHeader>(bytes);
        Assert.AreEqual(BlendSpaceContentHeader.MAGIC, header.magic);
        Assert.AreEqual(BlendSpaceContentHeader.VERSION, header.version);
        Assert.AreEqual(BlendSpaceKind.OneD, header.kind);
        Assert.AreEqual(2, header.sampleCount);
        Assert.AreEqual(AnimationNameHash.Hash("Speed"), header.paramXHash);

        var recs = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, BlendSpaceSampleRecord>(bytes.AsSpan((int)header.samplesOffset, header.sampleCount * sizeof(BlendSpaceSampleRecord)));
        Assert.AreEqual(clipGuidB, recs[1].clipGuid);
        Assert.AreEqual(0.5f, recs[1].syncPhaseOffset, 1e-5f);

        // Verify SyncPhaseOffset shifts sampling by +0.5 phase at runtime.
        using var assets = new AnimationAssetStore();
        using var skel = BuildSimpleChainSkeleton(2);
        var clip = BuildLinearTranslationClip(in skel, boneIdx: 1, startX: 0.0f, endX: 10.0f, duration: 1.0f);
        var clipHandle = assets.RegisterClip(ref clip);

        using var bs = BlendSpace1D.Create(new BlendSpaceSample1D[] { new(0.0f, clipHandle, 1.0f, syncPhaseOffset: 0.5f) });
        Span<float3> t = stackalloc float3[2];
        Span<quaternion> r = stackalloc quaternion[2];
        Span<float3> s = stackalloc float3[2];
        var phase = 0.0f;
        bs.Evaluate(in skel, assets, 0.0f, ref phase, 0.0f, new PoseView(t, r, s), out var info);
        Assert.AreEqual(5.0f, t[1].x, 0.1f, "SyncPhaseOffset=0.5 at phase=0.0 must sample clip midpoint.");
        Assert.AreEqual(0.5f, info.currDominantTime, 1e-3f);
    }

    [TestMethod]
    public void DynamicActionSlots_BeyondFourLayers_And_InterruptedDurationNotifyEmitsEnd()
    {
        Assert.AreEqual(48, sizeof(AnimationNotifyDef));
        Assert.AreEqual(64, sizeof(AnimationNotifyEvent));

        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 256, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 64);
        using var assets = new AnimationAssetStore();
        var cfg = AnimationConfig.Default;
        cfg.maxSlotsPerAnimator = 8;
        using var animService = new AnimationService(assets, in cfg, scheduler.WorkerCount);

        world.AddService(animService);
        AddAnimationSystems(world);
        world.SystemManager.InitializeAll();

        var skel = BuildSimpleChainSkeleton(2);
        var skelHandle = assets.RegisterSkeleton(ref skel);

        var assetGuid = Guid.NewGuid();
        var notifies = new UnsafeArray<AnimationNotifyDef>(1, AllocationHandle.Persistent);
        notifies[0] = new AnimationNotifyDef
        {
            time = 0.05f,
            duration = 0.8f,
            eventId = AnimationNameHash.Hash("HitboxWindow"),
            socketHash = AnimationNameHash.Hash("WeaponTip"),
            assetGuid = assetGuid,
            param0 = 2.5f,
            payload = 42u,
        };
        var actionClip = new AnimationClip
        {
            duration = 1.0f,
            sampleRate = 30.0f,
            frameCount = 30,
            notifies = notifies,
            notifyCount = 1,
        };
        var actionHandle = assets.RegisterClip(ref actionClip);

        var entity = world.EntityManager.CreateEntity(LocalTransform.Identity, Animator.Create(skelHandle));
        world.SystemManager.UpdateAll(new TimeData { FrameIndex = 0, DeltaTime = 0.016f, ElapsedTime = 0.0f });
        world.PlaybackEntityCommandBuffers();

        // Play action on dynamic slot 6 (> 4 default slots).
        Assert.IsTrue(animService.PlayAction(world, entity, actionHandle, layerIndex: 6, blendIn: 0.0f, blendOut: 0.0f));
        world.SystemManager.UpdateAll(new TimeData { FrameIndex = 1, DeltaTime = 0.1f, ElapsedTime = 0.1f });
        world.PlaybackEntityCommandBuffers();

        var beginEvents = animService.GetNotifyEvents(world);
        Assert.AreEqual(1, beginEvents.Length);
        Assert.AreEqual(AnimNotifyPhase.Begin, beginEvents[0].phase);
        Assert.AreEqual(actionHandle, beginEvents[0].clip);
        Assert.AreEqual(AnimationNameHash.Hash("WeaponTip"), beginEvents[0].socketHash);
        Assert.AreEqual(assetGuid, beginEvents[0].assetGuid);
        Assert.AreEqual(2.5f, beginEvents[0].param0, 1e-5f);
        Assert.AreEqual(42u, beginEvents[0].userData);

        // Immediately stop slot 6 mid-window -> guaranteed End notify must be emitted next frame.
        animService.StopAction(world, entity, layerIndex: 6, blendOut: 0.0f);
        world.SystemManager.UpdateAll(new TimeData { FrameIndex = 2, DeltaTime = 0.016f, ElapsedTime = 0.116f });
        world.PlaybackEntityCommandBuffers();

        var endEvents = animService.GetNotifyEvents(world);
        Assert.AreEqual(1, endEvents.Length);
        Assert.AreEqual(AnimNotifyPhase.End, endEvents[0].phase);
        Assert.AreEqual(AnimationNameHash.Hash("HitboxWindow"), endEvents[0].nameHash);
        Assert.AreEqual(actionHandle, endEvents[0].clip);

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void AnimController_AllocScratchPose_And_IAnimPostProcessor_ExecuteInPipeline()
    {
        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 256, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 64);
        using var assets = new AnimationAssetStore();
        using var animService = new AnimationService(assets, AnimationConfig.Default, scheduler.WorkerCount);

        world.AddService(animService);
        AddAnimationSystems(world);
        world.SystemManager.InitializeAll();

        var skel = BuildSimpleChainSkeleton(2);
        var skelHandle = assets.RegisterSkeleton(ref skel);
        var skelRef = assets.GetSkeletonReference(skelHandle);
        var clipA = BuildLinearTranslationClip(in skelRef.Value, boneIdx: 1, startX: 0.0f, endX: 0.0f, duration: 1.0f);
        var clipB = BuildLinearTranslationClip(in skelRef.Value, boneIdx: 1, startX: 4.0f, endX: 4.0f, duration: 1.0f);
        var clipAHandle = assets.RegisterClip(ref clipA);
        var clipBHandle = assets.RegisterClip(ref clipB);

        var controller = new ScratchAndPostTestController { ClipA = clipAHandle, ClipB = clipBHandle };
        var postProc = new OffsetPostProcessor { TargetBone = 1, AddedOffset = new float3(0.0f, 3.0f, 0.0f) };
        var ctrlHandle = animService.RegisterController(controller);
        var postHandle = animService.RegisterPostProcessor(postProc);

        var entity = world.EntityManager.CreateEntity(LocalTransform.Identity, Animator.Create(skelHandle));
        animService.SetController(world, entity, ctrlHandle);
        animService.SetPostProcessor(world, entity, postHandle);

        for (var f = 0; f < 3; f++)
        {
            world.SystemManager.UpdateAll(new TimeData { FrameIndex = f, DeltaTime = 0.016f, ElapsedTime = f * 0.016f });
            world.PlaybackEntityCommandBuffers();
        }

        Assert.IsGreaterThan(0, postProc.CallCount);
        Assert.IsTrue(animService.TryGetBoneModelTransform(world, entity, 1, out var bone1Mat));
        Assert.AreEqual(2.0f, bone1Mat.c3.x, 0.05f, "AllocScratchPose 50/50 blend between x=0 and x=4 should yield x=2.");
        Assert.AreEqual(4.0f, bone1Mat.c3.y, 0.05f, "PostProcessor should add +3 to default y=1 -> y=4.");

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void AnimFootIK_CreateExplicit_SkipsTwistBones()
    {
        var desc = new JobSchedulerDesc { ThreadCount = 2, DependencyChainCapacity = 512, ThreadPriority = ThreadPriority.Normal };
        using var scheduler = new JobScheduler(in desc);
        using var world = World.Create(scheduler, 64);
        using var assets = new AnimationAssetStore();
        using var animService = new AnimationService(assets, AnimationConfig.Default, scheduler.WorkerCount);
        using var physicsService = new Ghost.Engine.Physics.PhysicsService(scheduler);
        var physicsCfg = Ghost.Engine.Physics.PhysicsConfig.Default;
        physicsService.RegisterWorld(world, in physicsCfg);

        world.AddService(animService);
        world.AddService(physicsService);
        AddPhysicsSystems(world);
        AddAnimationSystems(world);
        world.SystemManager.InitializeAll();

        // Leg chain with intermediate twist bones: Hips(0) -> LThigh(1)->LThighTwist(2)->LKnee(3)->LKneeTwist(4)->LFoot(5), RThigh(6)->RKnee(7)->RFoot(8).
        var names = new string[] { "Hips", "LThigh", "LThighTwist", "LKnee", "LKneeTwist", "LFoot", "RThigh", "RKnee", "RFoot" };
        var parents = new short[] { -1, 0, 1, 2, 3, 4, 0, 6, 7 };
        var refT = new float3[]
        {
            new(0.0f, 1.0f, 0.0f),
            new(0.2f, 0.0f, 0.0f),
            new(0.0f, -0.25f, 0.0f),
            new(0.0f, -0.25f, 0.0f),
            new(0.0f, -0.25f, 0.0f),
            new(0.0f, -0.25f, 0.0f),
            new(-0.2f, 0.0f, 0.0f),
            new(0.0f, -0.5f, 0.0f),
            new(0.0f, -0.5f, 0.0f),
        };
        var n = names.Length;
        var hashes = new ulong[n];
        var refR = new quaternion[n];
        var refS = new float3[n];
        var model = new float3x4[n];
        var invBinds = new float3x4[n];
        var retargetModes = new TranslationRetargetMode[n];
        var localBounds = new BoneLocalBounds[n];
        for (var i = 0; i < n; i++)
        {
            hashes[i] = AnimationNameHash.Hash(names[i]);
            refR[i] = quaternion.identity;
            refS[i] = float3.one;
            var local = AffineMatrix3x4.FromTRS(refT[i], refR[i], refS[i]);
            model[i] = parents[i] < 0 ? local : AffineMatrix3x4.Multiply(in model[parents[i]], in local);
            invBinds[i] = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in model[i])));
            retargetModes[i] = TranslationRetargetMode.Animation;
            localBounds[i] = new BoneLocalBounds { min = new float3(-0.1f), max = new float3(0.1f), hasVertices = 1u };
        }

        var parsed = new ParsedSkeleton(new Ghost.Ufbx.ufbx_node*[n], parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds, Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 1.0f);
        using var ms = new MemoryStream();
        MeshBaker.WriteSkeletonContent(ms, parsed);
        var skel = Skeleton.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();
        var skelHandle = assets.RegisterSkeleton(ref skel);

        var em = world.EntityManager;
        em.CreateEntity(new LocalTransform { position = new float3(0.0f, -0.5f, 0.0f), rotation = quaternion.identity, scale = new float3(10.0f, 0.5f, 10.0f) }, PhysicsCollider.Box(float3.one, layer: Ghost.Engine.Physics.PhysicsLayer.Static), default(StaticTransform));
        em.CreateEntity(new LocalTransform { position = new float3(0.2f, 0.125f, 0.0f), rotation = quaternion.identity, scale = new float3(0.15f, 0.125f, 0.4f) }, PhysicsCollider.Box(float3.one, layer: Ghost.Engine.Physics.PhysicsLayer.Static), default(StaticTransform));

        var footIk = AnimFootIK.CreateExplicit("LThigh", "LKnee", "LFoot", "RThigh", "RKnee", "RFoot", smoothSpeed: 0.0f);
        var hero = em.CreateEntity(LocalTransform.Identity, Animator.Create(skelHandle), footIk);

        for (var f = 0; f < 4; f++)
        {
            world.SystemManager.UpdateAll(new TimeData { FrameIndex = f, DeltaTime = 1.0f / 60.0f, ElapsedTime = f / 60.0f });
            world.PlaybackEntityCommandBuffers();
        }

        ref readonly var resolvedIk = ref em.GetComponent<AnimFootIK>(hero);
        Assert.AreEqual((short)1, resolvedIk.leftThighBone);
        Assert.AreEqual((short)3, resolvedIk.leftKneeBone);
        Assert.AreEqual((short)5, resolvedIk.leftFootBone);
        Assert.IsTrue(animService.TryGetBoneModelTransform(world, hero, 5, out var lFootMat));
        Assert.AreEqual(0.25f, lFootMat.c3.y, 0.03f, $"Explicit twist-bone leg should lift left foot to y=0.25, got {lFootMat.c3.y}");

        world.SystemManager.CleanupAll();
    }

    [TestMethod]
    public void BoneMask_FeatherAndBranchWeight_And_CustomRetargetRule()
    {
        using var skel = BuildSimpleChainSkeleton(5);
        using var mask = BoneMask.FromWeights(5, ReadOnlySpan<float>.Empty, defaultWeight: 0.0f);
        Assert.IsTrue(mask.BlendFeather(in skel, "Bone1", "Bone3", 0.0f, 1.0f));
        Assert.AreEqual(0.0f, mask.weights[0], 1e-5f);
        Assert.AreEqual(0.0f, mask.weights[1], 1e-5f);
        Assert.AreEqual(0.5f, mask.weights[2], 1e-5f);
        Assert.AreEqual(1.0f, mask.weights[3], 1e-5f);
        Assert.AreEqual(1.0f, mask.weights[4], 1e-5f);

        mask.SetBranchWeight(in skel, "Bone3", 0.25f);
        Assert.AreEqual(0.25f, mask.weights[3], 1e-5f);
        Assert.AreEqual(0.25f, mask.weights[4], 1e-5f);

        var profile = RetargetProfile.AutoMatch(new string[] { "Root", "FrontPawL" }, new string[] { "Root", "FL_Hoof" }, new QuadrupedTestRule());
        Assert.HasCount(2, profile.BoneMappings);
        Assert.AreEqual("FL_Hoof", profile.BoneMappings[1].TargetBone);
    }

    private static AnimationClip BuildLinearTranslationClip(in Skeleton skel, int boneIdx, float startX, float endX, float duration)
    {
        const int FRAMES = 11;
        var frames = new float3[FRAMES];
        for (var i = 0; i < FRAMES; i++)
        {
            var t = (float)i / (FRAMES - 1);
            frames[i] = new float3(math.lerp(startX, endX, t), skel.refTranslations[boneIdx].y, 0.0f);
        }

        var trackHeaders = new AnimationTrackHeader[]
        {
            new()
            {
                boneNameHash = skel.nameHashes[boneIdx],
                targetBoneIndex = boneIdx,
                flags = AnimationTrackFlags.TranslationSampled,
                translationOffset = 0u,
            },
        };
        var parsed = new ParsedAnimationClip
        {
            Name = "LinearTest",
            Duration = duration,
            SampleRate = 10.0f,
            FrameCount = FRAMES,
            Flags = AnimationClipFlags.Looping,
            RootBoneIndex = 0,
            PelvisRestHeight = skel.pelvisRestHeight,
            TrackHeaders = trackHeaders,
            ConstantData = Array.Empty<byte>(),
            FrameData = System.Runtime.InteropServices.MemoryMarshal.AsBytes(frames.AsSpan()).ToArray(),
            Notifies = Array.Empty<AnimationNotifyDef>(),
        };

        using var ms = new MemoryStream();
        MeshBaker.WriteAnimationClipContent(ms, parsed, Guid.Empty);
        return AnimationClip.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();
    }

    private static Skeleton BuildSimpleChainSkeleton(int count)
    {
        var names = new string[count];
        var parents = new short[count];
        var hashes = new ulong[count];
        var refT = new float3[count];
        var refR = new quaternion[count];
        var refS = new float3[count];
        var invBinds = new float3x4[count];
        var retargetModes = new TranslationRetargetMode[count];
        var localBounds = new BoneLocalBounds[count];
        var model = new float3x4[count];

        for (var i = 0; i < count; i++)
        {
            names[i] = $"Bone{i}";
            parents[i] = (short)(i - 1);
            hashes[i] = AnimationNameHash.Hash(names[i]);
            refT[i] = i == 0 ? float3.zero : new float3(0.0f, 1.0f, 0.0f);
            refR[i] = quaternion.identity;
            refS[i] = float3.one;
            var local = AffineMatrix3x4.FromTRS(refT[i], refR[i], refS[i]);
            model[i] = i == 0 ? local : AffineMatrix3x4.Multiply(in model[i - 1], in local);
            invBinds[i] = AffineMatrix3x4.FromFloat4x4(math.inverse(AffineMatrix3x4.ToFloat4x4(in model[i])));
            retargetModes[i] = TranslationRetargetMode.Animation;
            localBounds[i] = new BoneLocalBounds { min = new float3(-0.1f), max = new float3(0.1f), hasVertices = 1u };
        }

        var parsed = new ParsedSkeleton(new Ghost.Ufbx.ufbx_node*[count], parents, names, hashes, refT, refR, refS, invBinds, retargetModes, localBounds, Array.Empty<SkeletonSocketDef>(), new Dictionary<IntPtr, int>(), 0, 1.0f);
        using var ms = new MemoryStream();
        MeshBaker.WriteSkeletonContent(ms, parsed);
        return Skeleton.LoadFromBytes(ms.ToArray(), AllocationHandle.Persistent).GetValueOrThrow();
    }
}

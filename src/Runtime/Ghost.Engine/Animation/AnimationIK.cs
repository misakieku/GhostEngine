using Ghost.Core.Animation;
using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Unmanaged per-bone spring/jiggle dynamics state stored inside <see cref="AnimationService"/>.
/// Simulates trailing secondary motion (hair, capes, tails, armor tassels) in world space with angular cone clamping.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SpringBoneState
{
    public int boneIndex;
    public int childBoneIndex;
    public float3 localTipAxis;
    public float boneLength;
    public float stiffness;
    public float damping;
    public float gravityScale;
    public float maxAngleRad;
    public float weight;
    public float3 currentTipWorld;
    public float3 prevTipWorld;
    public byte initialized;
}

/// <summary>
/// Per-entity smoothed runtime state for <see cref="AnimFootIK"/> and <see cref="AnimLookAt"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct ProceduralIKRuntimeState
{
    public float pelvisOffsetY;
    public float leftFootOffsetY;
    public float rightFootOffsetY;
    public float3 leftFootNormal;
    public float3 rightFootNormal;
    public float3 smoothedLookDirModel;
    public byte footIkInitialized;
    public byte lookAtInitialized;
}

/// <summary>
/// Stateless analytical IK, multi-bone LookAt, foot ground placement, and spring-bone solvers.
/// </summary>
public static class AnimationIK
{
    /// <summary>
    /// Computes the shortest-arc quaternion rotating unit vector <paramref name="from"/> onto unit vector <paramref name="to"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static quaternion FromToRotation(float3 from, float3 to)
    {
        var d = math.dot(from, to);
        if (d >= 1.0f - 1e-6f)
        {
            return quaternion.identity;
        }
        if (d <= -1.0f + 1e-6f)
        {
            var ortho = MathF.Abs(from.x) < 0.9f ? new float3(1, 0, 0) : new float3(0, 1, 0);
            var axis = math.normalize(math.cross(from, ortho));
            return new quaternion(axis.x, axis.y, axis.z, 0.0f);
        }

        var c = math.cross(from, to);
        var s = MathF.Sqrt((1.0f + d) * 2.0f);
        var invS = 1.0f / s;
        return math.normalize(new quaternion(c.x * invS, c.y * invS, c.z * invS, s * 0.5f));
    }

    /// <summary>
    /// Evaluates model-space matrices and accumulated model-space rotations for all bones in <paramref name="skeleton"/>.
    /// </summary>
    public static void ComputeModelPose(in Skeleton skeleton, ReadOnlyPoseView localPose, Span<float3x4> outModelMatrices, Span<quaternion> outModelRotations)
    {
        var count = Math.Min(skeleton.boneCount, Math.Min(localPose.BoneCount, outModelMatrices.Length));
        for (var i = 0; i < count; i++)
        {
            var localMat = AffineMatrix3x4.FromTRS(localPose.Translations[i], localPose.Rotations[i], localPose.Scales[i]);
            var p = skeleton.parentIndices[i];
            if (p >= 0 && p < i)
            {
                outModelMatrices[i] = AffineMatrix3x4.Multiply(in outModelMatrices[p], in localMat);
                outModelRotations[i] = math.normalize(math.mul(outModelRotations[p], localPose.Rotations[i]));
            }
            else
            {
                outModelMatrices[i] = localMat;
                outModelRotations[i] = localPose.Rotations[i];
            }
        }
    }

    /// <summary>
    /// Analytical two-bone IK solver (Law of Cosines + pole-plane projection).
    /// Updates <paramref name="pose"/> rotations on <paramref name="rootBone"/> and <paramref name="midBone"/>
    /// so <paramref name="tipBone"/> reaches <paramref name="targetModelPos"/> with <paramref name="midBone"/> bending toward <paramref name="poleModelDir"/>.
    /// </summary>
    public static bool SolveTwoBoneIK(in Skeleton skeleton, PoseView pose, int rootBone, int midBone, int tipBone, float3 targetModelPos, float3 poleModelDir, float weight = 1.0f, float maxStretchRatio = 0.999f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (weight <= 1e-5f || (uint)rootBone >= (uint)n || (uint)midBone >= (uint)n || (uint)tipBone >= (uint)n)
        {
            return false;
        }

        using var scratchScope = AllocationManager.CreateStackScope();
        using var modelMats = new UnsafeArray<float3x4>(n, scratchScope.AllocationHandle);
        using var modelRots = new UnsafeArray<quaternion>(n, scratchScope.AllocationHandle);
        ComputeModelPose(in skeleton, pose.AsReadOnly(), modelMats.AsSpan(), modelRots.AsSpan());
        return SolveTwoBoneIKCached(in skeleton, pose, modelMats.AsSpan(), modelRots.AsSpan(), rootBone, midBone, tipBone, targetModelPos, poleModelDir, weight, maxStretchRatio);
    }

    internal static bool SolveTwoBoneIKCached(in Skeleton skeleton, PoseView pose, Span<float3x4> modelMats, Span<quaternion> modelRots, int rootBone, int midBone, int tipBone, float3 targetModelPos, float3 poleModelDir, float weight = 1.0f, float maxStretchRatio = 0.999f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (weight <= 1e-5f || (uint)rootBone >= (uint)n || (uint)midBone >= (uint)n || (uint)tipBone >= (uint)n)
        {
            return false;
        }

        var a = modelMats[rootBone].c3;
        var b = modelMats[midBone].c3;
        var c = modelMats[tipBone].c3;

        var ab = b - a;
        var bc = c - b;
        var l1 = math.length(ab);
        var l2 = math.length(bc);
        if (!float.IsFinite(l1) || !float.IsFinite(l2) || l1 < 1e-5f || l2 < 1e-5f)
        {
            return false;
        }

        var at = targetModelPos - a;
        var rawDist = math.length(at);
        if (!float.IsFinite(rawDist) || rawDist < 1e-5f)
        {
            return false;
        }

        var minDist = MathF.Abs(l1 - l2) + 1e-4f;
        var maxDist = (l1 + l2) * Math.Clamp(maxStretchRatio, 0.5f, 0.9999f);
        if (minDist >= maxDist)
        {
            return false;
        }
        var dist = Math.Clamp(rawDist, minDist, maxDist);
        var dirAT = at / rawDist;

        // Build bend-plane perpendicular pointing toward poleModelDir (fallback to current bend plane).
        var perp = poleModelDir - dirAT * math.dot(poleModelDir, dirAT);
        if (math.lengthsq(perp) < 1e-6f)
        {
            perp = ab - dirAT * math.dot(ab, dirAT);
        }
        if (math.lengthsq(perp) < 1e-6f)
        {
            var fallback = MathF.Abs(dirAT.x) < 0.9f ? new float3(1, 0, 0) : new float3(0, 1, 0);
            perp = math.cross(dirAT, fallback);
        }
        var bendDir = math.normalize(perp);

        var cosAlpha = Math.Clamp((l1 * l1 + dist * dist - l2 * l2) / (2.0f * l1 * dist), -1.0f, 1.0f);
        var sinAlpha = MathF.Sqrt(MathF.Max(0.0f, 1.0f - cosAlpha * cosAlpha));

        var bDes = a + dirAT * (l1 * cosAlpha) + bendDir * (l1 * sinAlpha);
        var cDes = a + dirAT * dist;

        // Rotate root bone so ab aligns with (bDes - a).
        var abDir = ab / l1;
        var abDesDir = math.normalize(bDes - a);
        var deltaRootModel = FromToRotation(abDir, abDesDir);

        var rootParent = skeleton.parentIndices[rootBone];
        var rootParentModelRot = (rootParent >= 0 && rootParent < n) ? modelRots[rootParent] : quaternion.identity;
        var desiredRootModelRot = math.normalize(math.mul(deltaRootModel, modelRots[rootBone]));
        var desiredRootLocalRot = math.normalize(math.mul(math.conjugate(rootParentModelRot), desiredRootModelRot));
        pose.Rotations[rootBone] = AnimationPoseMath.NlerpShortest(pose.Rotations[rootBone], desiredRootLocalRot, Math.Clamp(weight, 0.0f, 1.0f));

        // Rotate mid bone so post-root bc aligns with (cDes - bDes).
        var actualRootModelRot = math.normalize(math.mul(rootParentModelRot, pose.Rotations[rootBone]));
        var actualRootDelta = math.normalize(math.mul(actualRootModelRot, math.conjugate(modelRots[rootBone])));
        var bcAfterRoot = math.mul(actualRootDelta, bc);
        var bcDesDir = math.normalize(cDes - bDes);
        var deltaMidModel = FromToRotation(math.normalize(bcAfterRoot), bcDesDir);

        var midParent = skeleton.parentIndices[midBone];
        var midParentModelRot = midParent == rootBone ? actualRootModelRot : ((midParent >= 0 && midParent < n) ? math.normalize(math.mul(actualRootDelta, modelRots[midParent])) : quaternion.identity);
        var midModelRotAfterRoot = math.normalize(math.mul(midParentModelRot, pose.Rotations[midBone]));
        var desiredMidModelRot = math.normalize(math.mul(deltaMidModel, midModelRotAfterRoot));
        var desiredMidLocalRot = math.normalize(math.mul(math.conjugate(midParentModelRot), desiredMidModelRot));
        pose.Rotations[midBone] = AnimationPoseMath.NlerpShortest(pose.Rotations[midBone], desiredMidLocalRot, Math.Clamp(weight, 0.0f, 1.0f));
        AnimationPoseMath.RecomputeSubtreeModelPose(in skeleton, pose.AsReadOnly(), rootBone, modelMats, modelRots);

        return true;
    }

    /// <summary>
    /// Evaluates bipedal ground Foot IK using <see cref="PhysicsService.RayCast"/>:
    /// raycasts beneath both feet, smoothly lowers the pelvis so the lower foot stays reachable,
    /// solves two-bone IK for both legs, and optionally aligns foot pitch/roll to ground normals.
    /// </summary>
    internal static void EvaluateFootIK(World world, PhysicsService physicsService, Entity entity, in Skeleton skeleton, in float4x4 entityWorldMatrix, in float4x4 invEntityWorld, ref AnimFootIK ik, ref ProceduralIKRuntimeState state, PoseView pose, Span<float3x4> modelMats, Span<quaternion> modelRots, float deltaTime)
    {
        if (ik.weight <= 1e-4f || !physicsService.HasWorld(world))
        {
            return;
        }

        var n = Math.Min(skeleton.boneCount, pose.BoneCount);

        // Lazily resolve foot -> knee -> thigh bone chains once per entity (prefer explicit hashes for twist-bone rigs).
        if (ik.leftFootBone < 0 && ik.leftFootBoneHash != 0ul)
        {
            ResolveLegChain(in skeleton, ik.leftThighBoneHash, ik.leftKneeBoneHash, ik.leftFootBoneHash, out ik.leftThighBone, out ik.leftKneeBone, out ik.leftFootBone);
        }
        if (ik.rightFootBone < 0 && ik.rightFootBoneHash != 0ul)
        {
            ResolveLegChain(in skeleton, ik.rightThighBoneHash, ik.rightKneeBoneHash, ik.rightFootBoneHash, out ik.rightThighBone, out ik.rightKneeBone, out ik.rightFootBone);
        }

        var hasLeft = (uint)ik.leftThighBone < (uint)n && (uint)ik.leftKneeBone < (uint)n && (uint)ik.leftFootBone < (uint)n;
        var hasRight = (uint)ik.rightThighBone < (uint)n && (uint)ik.rightKneeBone < (uint)n && (uint)ik.rightFootBone < (uint)n;
        if (!hasLeft && !hasRight)
        {
            return;
        }

        var rayUp = MathF.Max(0.1f, ik.rayUpOffset);
        var rayLen = rayUp + MathF.Max(0.1f, ik.rayDownDistance);
        var downDir = new float3(0.0f, -1.0f, 0.0f);

        var leftTargetOffset = 0.0f;
        var rightTargetOffset = 0.0f;
        var leftTargetNormal = new float3(0.0f, 1.0f, 0.0f);
        var rightTargetNormal = new float3(0.0f, 1.0f, 0.0f);
        var hitLeft = false;
        var hitRight = false;

        var entityBaseY = entityWorldMatrix.c3.y;

        if (hasLeft)
        {
            var footModel = modelMats[ik.leftFootBone].c3;
            var footWorld = math.mul(entityWorldMatrix, new float4(footModel, 1.0f)).xyz;
            var rayOrigin = new float3(footWorld.x, entityBaseY + rayUp, footWorld.z);
            if (physicsService.RayCast(world, rayOrigin, downDir, rayLen, out var hit, ik.layerMask, ignoreEntity: entity))
            {
                hitLeft = true;
                leftTargetOffset = Math.Clamp(hit.position.y - entityBaseY, -ik.maxPelvisDrop, ik.maxStepUp);
                leftTargetNormal = hit.normal;
            }
        }

        if (hasRight)
        {
            var footModel = modelMats[ik.rightFootBone].c3;
            var footWorld = math.mul(entityWorldMatrix, new float4(footModel, 1.0f)).xyz;
            var rayOrigin = new float3(footWorld.x, entityBaseY + rayUp, footWorld.z);
            if (physicsService.RayCast(world, rayOrigin, downDir, rayLen, out var hit, ik.layerMask, ignoreEntity: entity))
            {
                hitRight = true;
                rightTargetOffset = Math.Clamp(hit.position.y - entityBaseY, -ik.maxPelvisDrop, ik.maxStepUp);
                rightTargetNormal = hit.normal;
            }
        }

        var targetPelvisOffset = 0.0f;
        if (hitLeft && hitRight)
        {
            targetPelvisOffset = MathF.Min(0.0f, MathF.Min(leftTargetOffset, rightTargetOffset));
        }
        else if (hitLeft)
        {
            targetPelvisOffset = MathF.Min(0.0f, leftTargetOffset);
        }
        else if (hitRight)
        {
            targetPelvisOffset = MathF.Min(0.0f, rightTargetOffset);
        }
        targetPelvisOffset = Math.Clamp(targetPelvisOffset, -ik.maxPelvisDrop, 0.0f);

        // Smooth pelvis drop and per-foot ground offsets over time to prevent popping on stairs/edges.
        var smoothAlpha = (state.footIkInitialized == 0 || ik.smoothSpeed <= 0.0f || deltaTime <= 0.0f)
            ? 1.0f
            : (1.0f - MathF.Exp(-ik.smoothSpeed * deltaTime));

        if (state.footIkInitialized == 0)
        {
            state.leftFootNormal = new float3(0, 1, 0);
            state.rightFootNormal = new float3(0, 1, 0);
            state.footIkInitialized = 1;
        }

        state.pelvisOffsetY = math.lerp(state.pelvisOffsetY, targetPelvisOffset, smoothAlpha);
        state.leftFootOffsetY = math.lerp(state.leftFootOffsetY, leftTargetOffset, smoothAlpha);
        state.rightFootOffsetY = math.lerp(state.rightFootOffsetY, rightTargetOffset, smoothAlpha);
        state.leftFootNormal = math.normalize(math.lerp(state.leftFootNormal, leftTargetNormal, smoothAlpha));
        state.rightFootNormal = math.normalize(math.lerp(state.rightFootNormal, rightTargetNormal, smoothAlpha));

        var w = Math.Clamp(ik.weight, 0.0f, 1.0f);

        // Apply pelvis drop converted into pelvis-parent local space so rotated FBX root nodes behave correctly.
        var pelvisIdx = skeleton.pelvisBoneIndex;
        if ((uint)pelvisIdx < (uint)n && MathF.Abs(state.pelvisOffsetY) > 1e-5f)
        {
            var deltaModel = new float3(0.0f, state.pelvisOffsetY * w, 0.0f);
            var pelvisParent = skeleton.parentIndices[pelvisIdx];
            var deltaLocal = deltaModel;
            if (pelvisParent >= 0 && pelvisParent < n)
            {
                var invParent = math.inverse(AffineMatrix3x4.ToFloat4x4(in modelMats[pelvisParent]));
                if (!float.IsNaN(invParent.c0.x))
                {
                    deltaLocal = math.mul(invParent, new float4(deltaModel, 0.0f)).xyz;
                }
            }

            pose.Translations[pelvisIdx] += deltaLocal;
            AnimationPoseMath.RecomputeSubtreeModelPose(in skeleton, pose.AsReadOnly(), pelvisIdx, modelMats, modelRots);
        }

        var poleDir = math.lengthsq(ik.kneePoleLocalDir) > 1e-4f ? math.normalize(ik.kneePoleLocalDir) : new float3(0.0f, 0.0f, -1.0f);

        if (hasLeft && (hitLeft || MathF.Abs(state.leftFootOffsetY) > 1e-4f))
        {
            var curFootModel = modelMats[ik.leftFootBone].c3;
            var targetModel = curFootModel + new float3(0.0f, (state.leftFootOffsetY - state.pelvisOffsetY) + ik.footHeightOffset, 0.0f);
            SolveTwoBoneIKCached(in skeleton, pose, modelMats, modelRots, ik.leftThighBone, ik.leftKneeBone, ik.leftFootBone, targetModel, poleDir, w);
            if (ik.alignFootRotation != 0)
            {
                AlignFootToGroundNormal(in skeleton, in invEntityWorld, pose, modelMats, modelRots, ik.leftFootBone, state.leftFootNormal, w);
            }
        }

        if (hasRight && (hitRight || MathF.Abs(state.rightFootOffsetY) > 1e-4f))
        {
            var curFootModel = modelMats[ik.rightFootBone].c3;
            var targetModel = curFootModel + new float3(0.0f, (state.rightFootOffsetY - state.pelvisOffsetY) + ik.footHeightOffset, 0.0f);
            SolveTwoBoneIKCached(in skeleton, pose, modelMats, modelRots, ik.rightThighBone, ik.rightKneeBone, ik.rightFootBone, targetModel, poleDir, w);
            if (ik.alignFootRotation != 0)
            {
                AlignFootToGroundNormal(in skeleton, in invEntityWorld, pose, modelMats, modelRots, ik.rightFootBone, state.rightFootNormal, w);
            }
        }
    }

    private static void AlignFootToGroundNormal(in Skeleton skeleton, in float4x4 invEntityWorld, PoseView pose, Span<float3x4> modelMats, Span<quaternion> modelRots, int footBone, float3 worldGroundNormal, float weight)
    {
        var modelNormal = math.mul(invEntityWorld, new float4(worldGroundNormal, 0.0f)).xyz;
        if (math.lengthsq(modelNormal) < 1e-6f)
        {
            return;
        }
        modelNormal = math.normalize(modelNormal);

        var tiltModel = FromToRotation(new float3(0.0f, 1.0f, 0.0f), modelNormal);
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        var parent = skeleton.parentIndices[footBone];
        var parentModelRot = (parent >= 0 && parent < n) ? modelRots[parent] : quaternion.identity;
        var desiredModelRot = math.normalize(math.mul(tiltModel, modelRots[footBone]));
        var desiredLocalRot = math.normalize(math.mul(math.conjugate(parentModelRot), desiredModelRot));
        pose.Rotations[footBone] = AnimationPoseMath.NlerpShortest(pose.Rotations[footBone], desiredLocalRot, weight);
        AnimationPoseMath.RecomputeSubtreeModelPose(in skeleton, pose.AsReadOnly(), footBone, modelMats, modelRots);
    }

    private static void ResolveLegChain(in Skeleton skeleton, ulong thighHash, ulong kneeHash, ulong footHash, out short thigh, out short knee, out short foot)
    {
        thigh = -1;
        knee = -1;
        foot = (short)skeleton.FindBoneIndex(footHash);
        if (foot < 0)
        {
            return;
        }

        if (thighHash != 0ul && kneeHash != 0ul)
        {
            var explicitKnee = skeleton.FindBoneIndex(kneeHash);
            var explicitThigh = skeleton.FindBoneIndex(thighHash);
            if (explicitKnee >= 0 && explicitThigh >= 0)
            {
                knee = (short)explicitKnee;
                thigh = (short)explicitThigh;
                return;
            }
        }

        var k = skeleton.parentIndices[foot];
        if (k < 0)
        {
            return;
        }

        var t = skeleton.parentIndices[k];
        if (t < 0)
        {
            return;
        }

        knee = k;
        thigh = t;
    }

    /// <summary>
    /// Multi-bone LookAt / AimOffset solver: smoothly distributes clamped yaw and pitch rotations across
    /// a bone chain (e.g., Spine2 -> Neck -> Head) toward <paramref name="targetModelPos"/>.
    /// </summary>
    public static void SolveLookAt(in Skeleton skeleton, PoseView pose, ReadOnlySpan<int> chainBones, ReadOnlySpan<float> chainWeights, float3 targetModelPos, float3 modelForwardAxis, float maxYawRad, float maxPitchRad, float weight, ref float3 smoothedDirModel, ref byte initialized, float smoothSpeed = 0.0f, float deltaTime = 0.0f, float fadeOutYawRad = 0.0f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (weight <= 1e-5f || chainBones.IsEmpty || chainBones.Length != chainWeights.Length)
        {
            return;
        }

        using var scratchScope = AllocationManager.CreateStackScope();
        using var modelMats = new UnsafeArray<float3x4>(n, scratchScope.AllocationHandle);
        using var modelRots = new UnsafeArray<quaternion>(n, scratchScope.AllocationHandle);
        ComputeModelPose(in skeleton, pose.AsReadOnly(), modelMats.AsSpan(), modelRots.AsSpan());
        SolveLookAtCached(in skeleton, pose, modelMats.AsSpan(), modelRots.AsSpan(), chainBones, chainWeights, targetModelPos, modelForwardAxis, maxYawRad, maxPitchRad, weight, ref smoothedDirModel, ref initialized, smoothSpeed, deltaTime, fadeOutYawRad);
    }

    internal static void SolveLookAtCached(in Skeleton skeleton, PoseView pose, Span<float3x4> modelMats, Span<quaternion> modelRots, ReadOnlySpan<int> chainBones, ReadOnlySpan<float> chainWeights, float3 targetModelPos, float3 modelForwardAxis, float maxYawRad, float maxPitchRad, float weight, ref float3 smoothedDirModel, ref byte initialized, float smoothSpeed = 0.0f, float deltaTime = 0.0f, float fadeOutYawRad = 0.0f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (weight <= 1e-5f || chainBones.IsEmpty || chainBones.Length != chainWeights.Length)
        {
            return;
        }

        var headBone = chainBones[^1];
        if ((uint)headBone >= (uint)n)
        {
            return;
        }

        var fwd = math.lengthsq(modelForwardAxis) > 1e-5f ? math.normalize(modelForwardAxis) : new float3(0, 0, -1);
        var up = new float3(0, 1, 0);
        var right = math.normalize(math.cross(up, fwd));

        var headPos = modelMats[headBone].c3;
        var toTarget = targetModelPos - headPos;
        if (math.lengthsq(toTarget) < 1e-6f)
        {
            return;
        }

        var desiredDir = math.normalize(toTarget);

        // Compute yaw & pitch in character basis; smoothly fade back to neutral across [maxYawRad .. fadeEndYaw].
        var fComp = math.dot(desiredDir, fwd);
        var rComp = math.dot(desiredDir, right);
        var uComp = math.dot(desiredDir, up);

        var rawYaw = MathF.Atan2(rComp, fComp);
        var horizLen = MathF.Sqrt(fComp * fComp + rComp * rComp);
        var rawPitch = MathF.Atan2(uComp, horizLen);

        var absYaw = MathF.Abs(rawYaw);
        var fadeEnd = fadeOutYawRad > maxYawRad + 1e-3f ? fadeOutYawRad : MathF.Max(maxYawRad + math.radians(30.0f), math.radians(135.0f));
        var behindFade = 1.0f;
        if (absYaw > maxYawRad)
        {
            var t = Math.Clamp((absYaw - maxYawRad) / MathF.Max(1e-4f, fadeEnd - maxYawRad), 0.0f, 1.0f);
            behindFade = 1.0f - (t * t * (3.0f - 2.0f * t));
        }

        var yaw = Math.Clamp(rawYaw, -maxYawRad, maxYawRad) * behindFade;
        var pitch = Math.Clamp(rawPitch, -maxPitchRad, maxPitchRad) * behindFade;

        var cosP = MathF.Cos(pitch);
        var clampedDir = math.normalize(fwd * (MathF.Cos(yaw) * cosP) + right * (MathF.Sin(yaw) * cosP) + up * MathF.Sin(pitch));

        if (initialized == 0 || smoothSpeed <= 0.0f || deltaTime <= 0.0f)
        {
            smoothedDirModel = clampedDir;
            initialized = 1;
        }
        else
        {
            var alpha = 1.0f - MathF.Exp(-smoothSpeed * deltaTime);
            var lerped = math.lerp(smoothedDirModel, clampedDir, alpha);
            smoothedDirModel = math.lengthsq(lerped) > 1e-6f ? math.normalize(lerped) : clampedDir;
        }

        var totalDeltaModel = FromToRotation(fwd, smoothedDirModel);

        // Apply weighted fractions along the chain from root-most to head, updating only each bone's subtree.
        for (var i = 0; i < chainBones.Length; i++)
        {
            var b = chainBones[i];
            var bw = Math.Clamp(chainWeights[i] * weight, 0.0f, 1.0f);
            if ((uint)b >= (uint)n || bw <= 1e-5f)
            {
                continue;
            }

            var parent = skeleton.parentIndices[b];
            var parentModelRot = (parent >= 0 && parent < n) ? modelRots[parent] : quaternion.identity;

            var fracDelta = AnimationPoseMath.NlerpShortest(quaternion.identity, totalDeltaModel, bw);
            var desiredModelRot = math.normalize(math.mul(fracDelta, modelRots[b]));
            var desiredLocalRot = math.normalize(math.mul(math.conjugate(parentModelRot), desiredModelRot));
            pose.Rotations[b] = desiredLocalRot;
            AnimationPoseMath.RecomputeSubtreeModelPose(in skeleton, pose.AsReadOnly(), b, modelMats, modelRots);
        }
    }

    /// <summary>
    /// Steps a single spring/jiggle bone in world space (Verlet velocity + stiffness pull toward rest pose + gravity + angular cone clamp)
    /// and writes the resulting local rotation back onto <paramref name="pose"/>.
    /// </summary>
    public static void StepSpringBone(in Skeleton skeleton, in float4x4 entityWorldMatrix, PoseView pose, ref SpringBoneState spring, float deltaTime, float3? worldGravity = null, float maxSubstepDt = 0.05f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (spring.weight <= 1e-5f || (uint)spring.boneIndex >= (uint)n)
        {
            return;
        }

        var invEntityWorld = math.inverse(entityWorldMatrix);
        if (float.IsNaN(invEntityWorld.c0.x))
        {
            return;
        }

        using var scratchScope = AllocationManager.CreateStackScope();
        using var modelMats = new UnsafeArray<float3x4>(n, scratchScope.AllocationHandle);
        using var modelRots = new UnsafeArray<quaternion>(n, scratchScope.AllocationHandle);
        ComputeModelPose(in skeleton, pose.AsReadOnly(), modelMats.AsSpan(), modelRots.AsSpan());
        StepSpringBoneCached(in skeleton, in entityWorldMatrix, in invEntityWorld, pose, modelMats.AsSpan(), modelRots.AsSpan(), ref spring, deltaTime, worldGravity ?? new float3(0.0f, -9.81f, 0.0f), maxSubstepDt);
    }

    internal static void StepSpringBoneCached(in Skeleton skeleton, in float4x4 entityWorldMatrix, in float4x4 invEntityWorld, PoseView pose, Span<float3x4> modelMats, Span<quaternion> modelRots, ref SpringBoneState spring, float deltaTime, float3 worldGravity, float maxSubstepDt = 0.05f)
    {
        var n = Math.Min(skeleton.boneCount, pose.BoneCount);
        if (spring.weight <= 1e-5f || (uint)spring.boneIndex >= (uint)n)
        {
            return;
        }

        var boneModelMat = modelMats[spring.boneIndex];
        var boneWorldMat = math.mul(entityWorldMatrix, AffineMatrix3x4.ToFloat4x4(in boneModelMat));
        var boneWorldPos = boneWorldMat.c3.xyz;

        var tipLocalOffset = spring.localTipAxis * spring.boneLength;
        var restTipWorld = math.mul(boneWorldMat, new float4(tipLocalOffset, 1.0f)).xyz;
        var restDirWorld = restTipWorld - boneWorldPos;
        var worldLen = math.length(restDirWorld);
        if (worldLen < 1e-5f)
        {
            return;
        }
        restDirWorld /= worldLen;

        if (spring.initialized == 0 || deltaTime <= 1e-6f)
        {
            spring.currentTipWorld = restTipWorld;
            spring.prevTipWorld = restTipWorld;
            spring.initialized = 1;
            return;
        }

        var dt = Math.Min(deltaTime, MathF.Max(1e-4f, maxSubstepDt));
        var dampingFactor = MathF.Exp(-MathF.Max(0.0f, spring.damping) * dt);
        var vel = (spring.currentTipWorld - spring.prevTipWorld) * dampingFactor;

        var stiffnessForce = (restTipWorld - spring.currentTipWorld) * (spring.stiffness * dt * dt);
        var gravityForce = worldGravity * (spring.gravityScale * dt * dt);

        spring.prevTipWorld = spring.currentTipWorld;
        var nextTip = spring.currentTipWorld + vel + stiffnessForce + gravityForce;

        // Enforce fixed bone length from pivot.
        var toNext = nextTip - boneWorldPos;
        var nextDir = math.lengthsq(toNext) > 1e-8f ? math.normalize(toNext) : restDirWorld;

        // Enforce angular cone clamp relative to animated rest direction.
        if (spring.maxAngleRad > 1e-4f)
        {
            var cosAngle = Math.Clamp(math.dot(restDirWorld, nextDir), -1.0f, 1.0f);
            var angle = MathF.Acos(cosAngle);
            if (angle > spring.maxAngleRad)
            {
                var axis = math.cross(restDirWorld, nextDir);
                if (math.lengthsq(axis) > 1e-8f)
                {
                    var clampedRot = quaternion.AxisAngle(math.normalize(axis), spring.maxAngleRad);
                    nextDir = math.normalize(math.mul(clampedRot, restDirWorld));
                }
            }
        }

        spring.currentTipWorld = boneWorldPos + nextDir * worldLen;

        var restDirModel = math.normalize(math.mul(invEntityWorld, new float4(restDirWorld, 0.0f)).xyz);
        var nextDirModel = math.normalize(math.mul(invEntityWorld, new float4(nextDir, 0.0f)).xyz);
        var deltaModel = FromToRotation(restDirModel, nextDirModel);

        var parent = skeleton.parentIndices[spring.boneIndex];
        var parentModelRot = (parent >= 0 && parent < n) ? modelRots[parent] : quaternion.identity;
        var desiredModelRot = math.normalize(math.mul(deltaModel, modelRots[spring.boneIndex]));
        var desiredLocalRot = math.normalize(math.mul(math.conjugate(parentModelRot), desiredModelRot));
        pose.Rotations[spring.boneIndex] = AnimationPoseMath.NlerpShortest(pose.Rotations[spring.boneIndex], desiredLocalRot, Math.Clamp(spring.weight, 0.0f, 1.0f));
        AnimationPoseMath.RecomputeSubtreeModelPose(in skeleton, pose.AsReadOnly(), spring.boneIndex, modelMats, modelRots);
    }
}

using Ghost.Core;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Named overlay layer slot for one-shot or looping actions (attacks, reloads, hit-reacts) without state-machine boilerplate.
/// </summary>
public enum AnimSlotLayer : byte
{
    FullBody = 0,
    UpperBody = 1,
    LowerBody = 2,
    Additive = 3,
    Count = 4,
}

[Flags]
public enum AnimActionFlags : uint
{
    None = 0,
    Loop = 1 << 0,
    Additive = 1 << 1,
    ApplyRootMotion = 1 << 2,
    MeshSpaceBlend = 1 << 3,
}

public enum ActionSlotPlayState : byte
{
    Inactive = 0,
    BlendingIn = 1,
    Playing = 2,
    BlendingOut = 3,
}

/// <summary>
/// Unmanaged runtime state for a single animation action slot (montage-style fire-and-forget override or additive layer).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ActionSlotState
{
    public Handle<AnimationClip> clip;
    public Handle<BoneMask> mask;
    public Handle<AnimationClip> interruptedClip;
    public float interruptedTime;
    public float time;
    public float speed;
    public float blendIn;
    public float blendOut;
    public float blendTimer;
    public float currentWeight;
    public float blendOutStartWeight;
    public int priority;
    public AnimActionFlags flags;
    public ActionSlotPlayState state;

    public readonly bool IsActive => state != ActionSlotPlayState.Inactive && clip.IsValid;
    public readonly bool HasPendingInterrupt => interruptedClip.IsValid;

    public bool TryStart(Handle<AnimationClip> newClip, float blendInTime, float blendOutTime, int newPriority, Handle<BoneMask> boneMask, float playSpeed, AnimActionFlags actionFlags)
    {
        if (newClip.IsInvalid)
        {
            return false;
        }

        if (state != ActionSlotPlayState.Inactive && state != ActionSlotPlayState.BlendingOut && newPriority < priority)
        {
            return false;
        }

        // Preserve any active clip being preempted so evaluation emits guaranteed End notifies for open duration windows.
        if (state != ActionSlotPlayState.Inactive && clip.IsValid)
        {
            interruptedClip = clip;
            interruptedTime = time;
        }

        clip = newClip;
        mask = boneMask;
        time = 0.0f;
        speed = playSpeed;
        blendIn = Math.Max(0.0f, blendInTime);
        blendOut = Math.Max(0.0f, blendOutTime);
        blendTimer = 0.0f;
        priority = newPriority;
        flags = actionFlags;

        if (blendIn <= 1e-4f)
        {
            currentWeight = 1.0f;
            state = ActionSlotPlayState.Playing;
        }
        else
        {
            currentWeight = 0.0f;
            state = ActionSlotPlayState.BlendingIn;
        }

        blendOutStartWeight = 1.0f;
        return true;
    }

    public void Stop(float blendOutOverride = -1.0f)
    {
        if (state == ActionSlotPlayState.Inactive)
        {
            return;
        }

        var effectiveOut = blendOutOverride >= 0.0f ? blendOutOverride : blendOut;
        if (effectiveOut <= 1e-4f)
        {
            if (clip.IsValid)
            {
                interruptedClip = clip;
                interruptedTime = time;
            }
            Reset(clearInterrupt: false);
            return;
        }

        blendOut = effectiveOut;
        blendOutStartWeight = currentWeight;
        blendTimer = 0.0f;
        state = ActionSlotPlayState.BlendingOut;
    }

    public bool ConsumePendingInterrupt(out Handle<AnimationClip> prevClip, out float prevTime)
    {
        if (interruptedClip.IsValid)
        {
            prevClip = interruptedClip;
            prevTime = interruptedTime;
            interruptedClip = default;
            interruptedTime = 0.0f;
            return true;
        }

        prevClip = default;
        prevTime = 0.0f;
        return false;
    }

    public void Reset(bool clearInterrupt = true)
    {
        clip = default;
        mask = default;
        if (clearInterrupt)
        {
            interruptedClip = default;
            interruptedTime = 0.0f;
        }
        time = 0.0f;
        speed = 1.0f;
        blendIn = 0.0f;
        blendOut = 0.0f;
        blendTimer = 0.0f;
        currentWeight = 0.0f;
        blendOutStartWeight = 0.0f;
        priority = 0;
        flags = AnimActionFlags.None;
        state = ActionSlotPlayState.Inactive;
    }

    public bool Advance(float deltaTime, float clipDuration, out float prevTime, out float currTime)
    {
        return Advance(deltaTime, clipDuration, out prevTime, out currTime, out _);
    }

    /// <summary>
    /// Advances clip playback and blend-in/out weights for one frame. Returns true if the slot should be composited this frame.
    /// Sets <paramref name="endedEarly"/> when blend-out finishes before clip end so open duration notifies receive a guaranteed End event.
    /// </summary>
    public bool Advance(float deltaTime, float clipDuration, out float prevTime, out float currTime, out bool endedEarly)
    {
        prevTime = time;
        currTime = time;
        endedEarly = false;

        if (state == ActionSlotPlayState.Inactive || clip.IsInvalid)
        {
            return false;
        }

        var dt = Math.Max(0.0f, deltaTime);
        var looping = (flags & AnimActionFlags.Loop) != 0;

        time += dt * speed;
        if (clipDuration > 1e-6f)
        {
            if (looping)
            {
                time %= clipDuration;
                if (time < 0.0f)
                {
                    time += clipDuration;
                }
            }
            else if (time > clipDuration)
            {
                time = clipDuration;
            }
            else if (time < 0.0f)
            {
                time = 0.0f;
            }
        }
        currTime = time;

        // Auto-begin blend-out near the end of non-looping clips.
        var enteredBlendOutThisFrame = false;
        if (!looping && state != ActionSlotPlayState.BlendingOut && clipDuration > 1e-6f)
        {
            var fadeStart = Math.Max(0.0f, clipDuration - blendOut);
            if (time >= fadeStart)
            {
                if (blendOut <= 1e-4f)
                {
                    if (time >= clipDuration)
                    {
                        endedEarly = true;
                        Reset(clearInterrupt: false);
                        return false;
                    }
                }
                else
                {
                    blendOutStartWeight = currentWeight > 1e-4f ? currentWeight : 1.0f;
                    blendTimer = Math.Max(0.0f, time - fadeStart);
                    state = ActionSlotPlayState.BlendingOut;
                    enteredBlendOutThisFrame = true;
                }
            }
        }

        switch (state)
        {
            case ActionSlotPlayState.BlendingIn:
                blendTimer += dt;
                if (blendIn <= 1e-4f || blendTimer >= blendIn)
                {
                    currentWeight = 1.0f;
                    blendTimer = 0.0f;
                    state = ActionSlotPlayState.Playing;
                }
                else
                {
                    currentWeight = Math.Clamp(blendTimer / blendIn, 0.0f, 1.0f);
                }
                break;

            case ActionSlotPlayState.Playing:
                currentWeight = 1.0f;
                break;

            case ActionSlotPlayState.BlendingOut:
                if (!enteredBlendOutThisFrame)
                {
                    blendTimer += dt;
                }
                if (blendOut <= 1e-4f || blendTimer >= blendOut)
                {
                    endedEarly = true;
                    Reset(clearInterrupt: false);
                    return false;
                }
                currentWeight = blendOutStartWeight * (1.0f - Math.Clamp(blendTimer / blendOut, 0.0f, 1.0f));
                break;
        }

        return currentWeight > 1e-5f;
    }
}

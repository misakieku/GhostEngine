using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[Flags]
public enum AnimatorFlags : uint
{
    None = 0,
    Paused = 1 << 0,
    Loop = 1 << 1,
    ApplyRootMotion = 1 << 2,
}

/// <summary>
/// Authoring component driving skeletal animation on an entity.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Animator : IComponentData
{
    public Handle<Skeleton> skeleton;
    public Handle<AnimationClip> clip;
    public float time;
    public float speed;
    public AnimatorFlags flags;

    public static Animator Create(Handle<Skeleton> skeleton, Handle<AnimationClip> clip = default, float speed = 1.0f, bool loop = true)
    {
        return new Animator
        {
            skeleton = skeleton,
            clip = clip,
            time = 0.0f,
            speed = speed,
            flags = loop ? AnimatorFlags.Loop : AnimatorFlags.None,
        };
    }
}

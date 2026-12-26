using Ghost.Core.Animation;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Strongly-typed, AOT-safe animation parameter identifier backed by a 64-bit FNV-1a hash.
/// Eliminates runtime string lookups when driving <see cref="IAnimController"/> or blend spaces.
/// </summary>
public readonly struct AnimParam<T> : IEquatable<AnimParam<T>> where T : unmanaged
{
    public readonly ulong Id;

    public AnimParam(string name)
    {
        Id = AnimationNameHash.Hash(name);
    }

    public AnimParam(ulong id)
    {
        Id = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(AnimParam<T> other) => Id == other.Id;

    public override bool Equals(object? obj) => obj is AnimParam<T> other && Equals(other);

    public override int GetHashCode() => Id.GetHashCode();

    public static bool operator ==(AnimParam<T> left, AnimParam<T> right) => left.Id == right.Id;
    public static bool operator !=(AnimParam<T> left, AnimParam<T> right) => left.Id != right.Id;
}

/// <summary>
/// Factory helpers for declaring static typed animation parameter keys.
/// </summary>
public static class AnimParam
{
    public static AnimParam<float> Float(string name) => new(name);
    public static AnimParam<float2> Float2(string name) => new(name);
    public static AnimParam<float3> Float3(string name) => new(name);
    public static AnimParam<bool> Bool(string name) => new(name);
    public static AnimParam<int> Int(string name) => new(name);
}

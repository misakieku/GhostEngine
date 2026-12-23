using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Marks an entity's transform and GPU instance as static so runtime transform and GPU instance sync systems skip it.
/// A static entity may only be a root or parented under another static entity; dynamic entities may be parented under a static entity.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 1)]
public struct StaticTransform : IComponentData;

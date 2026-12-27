# Common Mistakes in GhostEngine

This document records recurring pitfalls, subtle bugs, and incorrect assumptions encountered during engine development. **Read this document before implementing low-level systems, unmanaged collections, or memory-sensitive pipelines.**

---

## 1. Unmanaged Collections (`Misaki.HighPerformance`)

### 1.1 `UnsafeList<T>.Resize` Only Changes Capacity, NOT Count

#### The Mistake
Calling `list.Resize(newSize)` expecting it to behave like C++ `std::vector::resize()` or to set `list.Count = newSize`:

```csharp
// BAD: Count remains 0!
list.Resize(offset + size);
MemoryUtility.MemCpy((byte*)list.GetUnsafePtr() + offset, pSource, (nuint)size);
// list.Count is STILL 0! Next append calculates offset = list.Count (0) and overwrites!
```

#### The Reality
In `Misaki.HighPerformance.LowLevel.Collections.UnsafeList<T>`, `Resize(capacity)` **only reallocates the underlying buffer capacity**. It does **not** modify `Count`.

#### The Consequence
Because `Count` was never incremented, subsequent code querying `list.Count` to find the append offset will read `0`. This silently overwrites previous data at offset 0, leading to mysterious data corruption and clobbered components.

#### The Correct Patterns

- **When appending managed/unmanaged elements**:
  ```csharp
  list.Add(value);
  // or
  list.AddRange(span);
  ```

- **When writing raw memory directly via pointers / `MemCpy`**:
  Always ensure capacity, set the count explicitly with `UnsafeSetCount`, and then copy:
  ```csharp
  var requiredCount = offset + size;
  if (list.Capacity < requiredCount)
  {
      list.Resize(requiredCount);
  }

  list.UnsafeSetCount(requiredCount);
  MemoryUtility.MemCpy((byte*)list.GetUnsafePtr() + offset, pSource, (nuint)size);
  ```

### 1.2 `UnsafeArray<T>` Does NOT Zero Memory by Default (Unlike C# or Unity `NativeArray`)

#### The Mistake
Allocating an `UnsafeArray<T>` expecting the elements to be zero-initialized:

```csharp
// BAD: Memory is NOT cleared!
var passes = new UnsafeArray<PassCache>(count, AllocationHandle.Persistent);
```

In standard managed C#, `new T[count]` always zeros all memory. In Unity, `NativeArray<T>` defaults to `NativeArrayOptions.ClearMemory`. Developers transitioning from C# or Unity easily assume unmanaged arrays are automatically zeroed.

#### The Reality
In `Misaki.HighPerformance.LowLevel.Collections.UnsafeArray<T>`, the default constructor argument is `AllocationOption.None`, meaning allocated memory contains **uninitialized garbage data**.

#### The Consequence
If `T` is a struct containing nested unmanaged collections, handles, or pointers (e.g., `struct PassCache { UnsafeArray<PassVariantCache> variants; }`), uninitialized elements contain garbage in internal fields (`_buffer`, `_count`, `_memoryHandle`):

1. **False loop execution**: Calling `pass.variants.Length` directly returns `_count`, which holds non-zero garbage. Code running `for (var i = 0; i < pass.variants.Length; i++)` will enter the loop unexpectedly on uninitialized slots.
2. **`InvalidOperationException: The UnsafeArray is not created.`**: Accessing the indexer `pass.variants[0]` runs internal safety checks (`CheckIndexBounds -> ThrowIfNotCreated`). Because `_memoryHandle` contains garbage, `IsCreated` returns `false` and throws.
3. **Cascading cleanup crashes & leaked allocations**: If this occurs inside `Dispose()`, cleanup aborts midway, leaving other unmanaged resources in memory and triggering leak detection (e.g. `MemoryLeakException: Found X memory leaks!`).

#### The Correct Patterns

- **Always pass `AllocationOption.Clear` when allocating structs with nested unmanaged members**:
  ```csharp
  var passes = new UnsafeArray<PassCache>(count, AllocationHandle.Persistent, AllocationOption.Clear);
  ```

- **Call `.Clear()` if allocating without the option**:
  ```csharp
  var array = new UnsafeArray<T>(count, handle);
  array.Clear(); // Zeroes the entire buffer
  ```

- **Defensively guard nested unmanaged collections with `.IsCreated` before indexing or disposing**:
  ```csharp
  public readonly void Dispose()
  {
      if (variants.IsCreated)
      {
          for (var i = 0; i < variants.Length; i++)
          {
              variants[i].cache.Dispose();
          }

          variants.Dispose();
      }
  }
  ```

### 1.3 Stack Allocator (`CreateStackScope`) Nesting with Resizable Collections

#### The Mistake
Passing a resizable collection (like `UnsafeList<T>` or `BufferWriter`) allocated on an outer stack scope into a method that opens an inner `CreateStackScope()`, and then resizing or appending past the capacity of that collection:

```csharp
// BAD: Outer stack scope holds the collection
using var outerScope = AllocationManager.CreateStackScope();
var list = new UnsafeList<T>(capacity: 128, outerScope.AllocationHandle);

ProcessItems(list);

void ProcessItems(UnsafeList<T> list)
{
    using var innerScope = AllocationManager.CreateStackScope();
    var scratch = new UnsafeArray<T>(100, innerScope.AllocationHandle);

    for (var i = 0; i < 200; i++)
    {
        list.Add(item); // RESIZES past 128!
    }
    // innerScope.Dispose() rewinds stack pointer past list's reallocated buffer!
}
```

#### The Reality
A stack allocator operates as a strict LIFO bump allocator:
1. `list` is allocated at the outer watermark.
2. `innerScope` records the current watermark and allocates `scratch` above it.
3. When `list.Add()` causes `list` to grow, `list.Resize()` allocates its new, larger buffer on top of the stack (above `scratch` and inside `innerScope`).
4. When `innerScope.Dispose()` runs, it rewinds the stack pointer back to the watermark recorded at step 2.
5. The collection's new buffer now sits in **"free" stack space**. The very next stack allocation in the caller will silently allocate directly over the collection's memory, corrupting elements (often producing phantom `-1` values, broken handles, or `IndexOutOfRangeException`).

#### The Correct Patterns
- **If a method appends to or resizes an external collection, it must NOT create an internal `StackScope` around those allocations.**
- **Pass `AllocationHandle` as a parameter**: Allocate both the collection and any local scratch buffers using the caller's handle without creating an inner scope:
  ```csharp
  void ProcessItems(UnsafeList<T> list, AllocationHandle allocationHandle)
  {
      // Scratch uses caller's handle; no stack rewind happens until caller exits
      using var scratch = new UnsafeArray<T>(100, allocationHandle, AllocationOption.Clear);

      for (var i = 0; i < 200; i++)
      {
          list.Add(item);
      }
  }
  ```
- **Size resizable collections accurately upfront**: Precompute or conservatively estimate capacities so `UnsafeList` never reallocates on stack memory.

---

## 2. Memory Alignment in Heterogeneous Buffers

### 2.1 Appending Unmanaged Structs Without Respecting `alignof`

#### The Mistake
Packing unmanaged structs of varying sizes consecutively into a raw `byte` buffer without aligning the start offset:

```csharp
// BAD: Ignores struct alignment requirements
var offset = buffer.Count; // e.g. 2 after storing a 2-byte struct
// Storing HDRISettings (48 bytes, 4/8-byte aligned) at offset 2 is unaligned!
```

#### The Reality
Structs with fields like `float`, `float3`, `float4`, `quaternion`, or 64-bit pointers/handles require 4-byte or 8-byte alignment. If a 1-byte or 2-byte struct is added first, the next struct's address will be unaligned.

#### The Consequence
Casting unaligned pointers (`*(T*)ptr`) degrades CPU memory throughput, causes SIMD instruction traps/faults on certain hardware architectures, and produces undefined behavior.

#### The Correct Pattern
Always compute aligned offsets using `MemoryUtility.AlignOf<T>()` and `MemoryUtility.AlignUp`:

```csharp
var align = MemoryUtility.AlignOf<T>();
var alignedOffset = (int)MemoryUtility.AlignUp((nuint)buffer.Count, align);
var requiredCount = alignedOffset + sizeof(T);

if (buffer.Capacity < requiredCount)
{
    buffer.Resize(requiredCount);
}

buffer.UnsafeSetCount(requiredCount);
MemoryUtility.MemCpy((byte*)buffer.GetUnsafePtr() + alignedOffset, pValue, (nuint)sizeof(T));
```
Or encapsulate into a dedicated [`UnmanagedTypeMap`](file:///f:/csharp/GhostEngine/src/Runtime/Ghost.Engine/Volumes/UnmanagedTypeMap.cs).

---

## 3. .NET / C# Zero-GC Pitfalls

### 3.1 `Span<T>.Sort()` (and Struct `IComparer<T>` on .NET 8–10) Can Allocate `System.Comparison<T>` Per Call

#### The Mistake
Calling parameterless `span.Sort()` on a per-frame hot path assuming `Span<T>` sorting is always allocation-free:

```csharp
// BAD on hot paths (can allocate System.Comparison<T> every call when span.Length > 1):
_scratchSortChunks.AsSpan().Sort();
```

#### The Reality
`MemoryExtensions.Sort<T>(this Span<T> span)` forwards to `Sort<T, IComparer<T>?>(span, null)`:
1. Because `TComparer` is the interface `IComparer<T>?`, `typeof(TComparer).IsValueType` is `false`, so it calls `ArraySortHelper<T>.Default.Sort(span, null)`.
2. Whenever the base `ArraySortHelper<T>.Sort` executes (for example under NativeAOT or when `GenericArraySortHelper<T>` is not selected), it runs:
   ```csharp
   comparer ??= Comparer<T>.Default;
   IntrospectiveSort(keys, comparer.Compare);
   ```
   `comparer.Compare` is an **instance method-group conversion**. C# never caches instance-bound delegates, so it allocates a new `System.Comparison<T>` on the managed heap **every single call** where `span.Length > 1`.
3. Furthermore, in .NET 8–10, passing a `struct` implementing `IComparer<T>` to `Span<T>.Sort(comparer)` boxed the struct into `IComparer<T>` (only fixed in .NET 11 via `ArraySortHelperForTComparer<T, TComparer>`).

#### The Consequence
Steady-state per-frame GC pressure (`System.Comparison<T>` allocations in `FlushDirtyChunks`, tile mapping flushes, etc.) that triggers Gen0 collections even when all backing storage uses unmanaged `UnsafeList<T>` buffers.

#### The Correct Pattern
Pass a **`static` lambda** so Roslyn caches the `Comparison<T>` delegate once in a compiler-generated static field and invokes the `Sort(Span<T>, Comparison<T>)` overload with **zero per-frame allocations** across all .NET versions:

```csharp
// GOOD: 0 GC per frame across CoreCLR, NativeAOT, and .NET 8–11
_scratchSortChunks.AsSpan().Sort(static (a, b) => a.CompareTo(b));
```

(On .NET 11+ where inlining `Compare` matters for very large spans, a `readonly struct` `IComparer<T>` also avoids allocations via `ArraySortHelperForTComparer<T, TComparer>`.)

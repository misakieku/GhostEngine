namespace Ghost.Graphics.RHI;

/// <summary>
/// Represents a GPU query heap used for timestamp profiling queries.
/// </summary>
public interface IGpuQueryHeap : IRHIObject
{
    /// <summary>
    /// Gets the maximum number of query slots in the heap.
    /// </summary>
    uint Capacity
    {
        get;
    }
}

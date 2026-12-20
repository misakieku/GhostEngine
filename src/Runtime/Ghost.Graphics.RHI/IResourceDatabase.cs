using Ghost.Core;

namespace Ghost.Graphics.RHI;

public interface IResourceReleasable
{
    /// <summary>
    /// A method to release GPU resources.
    /// </summary>
    void ReleaseResource(IResourceDatabase database);
}

public struct ResourceBarrierData
{
    public BarrierLayout layout;
    public BarrierAccess access;
    public BarrierSync sync;

    public static readonly ResourceBarrierData Common = new ResourceBarrierData(BarrierLayout.Common, BarrierAccess.Common, BarrierSync.None);
    public static readonly ResourceBarrierData RenderTarget = new ResourceBarrierData(BarrierLayout.RenderTarget, BarrierAccess.RenderTarget, BarrierSync.RenderTarget);
    public static readonly ResourceBarrierData DepthStencilRead = new ResourceBarrierData(BarrierLayout.DepthStencilRead, BarrierAccess.DepthStencilRead, BarrierSync.DepthStencil);
    public static readonly ResourceBarrierData DepthStencilWrite = new ResourceBarrierData(BarrierLayout.DepthStencilWrite, BarrierAccess.DepthStencilWrite, BarrierSync.DepthStencil);
    public static readonly ResourceBarrierData ShaderResource = new ResourceBarrierData(BarrierLayout.ShaderResource, BarrierAccess.ShaderResource, BarrierSync.AllShading);
    public static readonly ResourceBarrierData UnorderedAccess = new ResourceBarrierData(BarrierLayout.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierSync.AllShading);
    public static readonly ResourceBarrierData Present = new ResourceBarrierData(BarrierLayout.Present, BarrierAccess.NoAccess, BarrierSync.None);

    public ResourceBarrierData(BarrierLayout layout, BarrierAccess access, BarrierSync sync)
    {
        this.layout = layout;
        this.access = access;
        this.sync = sync;
    }
}

public enum BindlessAccess
{
    ShaderResource,
    ConstantBuffer,
    UnorderedAccess,
}

public unsafe interface IResourceDatabase : IDisposable
{
    public const uint ALL_SUBRESOURCES = 0xFFFFFFFF;

    /// <summary>
    /// Checks if a resource with the specified handle exists in the database.
    /// </summary>
    /// <param name="handle">The handle of the resource to check for existence.</param>
    bool HasResource(Handle<GPUResource> handle);

    /// <summary>
    /// Checks if a resource with the specified handle is existing and currently allocated in the database.
    /// </summary>
    /// <param name="handle">The handle of the resource to check for allocation.</param>
    /// <returns></returns>
    bool IsAllocated(Handle<GPUResource> handle);

    /// <summary>
    /// Retrieves the description of a GPU resource associated with the specified handle.
    /// </summary>
    /// <param name="handle">A handle that identifies the GPU resource for which to obtain the description. Must reference a valid resource.</param>
    /// <returns>A ResourceDesc structure containing details about the specified GPU resource.</returns>
    Result<ResourceDesc, Error> GetResourceDescription(Handle<GPUResource> handle);

    /// <summary>
    /// Retrieves the bindless index associated with the specified GPU resource handle.
    /// </summary>
    /// <param name="handle">A handle to the GPU resource for which to obtain the bindless index. Must reference a valid, currently registered resource.</param>
    /// <param name="access">The type of bindless access for which to obtain the index.</param>
    /// <param name="subResource">The sub-resource index of the resource to get. Defaults to <see cref="ALL_SUBRESOURCES"/> for the primary/full-resource view.</param>
    /// <returns>The bindless index corresponding to the specified GPU resource handle. 0 if the resource does not support bindless access or is not found.</returns>
    uint GetBindlessIndex(Handle<GPUResource> handle, BindlessAccess access = BindlessAccess.ShaderResource, uint subResource = ALL_SUBRESOURCES);

    /// <summary>
    /// Retrieves the bindless indices for multiple sub-resources of a GPU resource associated with the specified handle.
    /// </summary>
    /// <param name="handle">A handle to the GPU resource for which to obtain the bindless indices. Must reference a valid, currently registered resource.</param>
    /// <param name="subResources">A span of sub-resource indices for which to obtain bindless indices.</param>
    /// <param name="outIndices">A span to receive the resulting bindless indices.</param>
    /// <param name="access">The type of bindless access for which to obtain the indices.</param>
    void GetBindlessIndices(Handle<GPUResource> handle, ReadOnlySpan<uint> subResources, Span<uint> outIndices, BindlessAccess access = BindlessAccess.ShaderResource);

    /// <summary>
    /// Creates a raw byte-address SRV descriptor for a sub-range of a buffer and returns its bindless index.
    /// </summary>
    /// <param name="buffer">A handle to the GPU buffer for which to create the raw buffer SRV descriptor. Must reference a valid buffer resource.</param>
    /// <param name="offsetInBytes">The offset in bytes from the start of the buffer to the beginning of the sub-range for which to create the SRV descriptor.</param>
    /// <param name="sizeInBytes">The size in bytes of the sub-range for which to create the SRV descriptor.</param>
    /// <returns>The bindless index of the newly created raw buffer SRV descriptor. Returns 0 if the allocation fails.</returns>
    uint AllocateRawBufferSRV(Handle<GPUBuffer> buffer, ulong offsetInBytes, uint sizeInBytes);

    /// <summary>
    /// Releases a raw buffer SRV descriptor previously allocated with AllocateRawBufferSRV.
    /// </summary>
    /// <param name="descriptorIndex">The bindless index of the raw buffer SRV descriptor to release.</param>
    void ReleaseRawBufferSRV(uint descriptorIndex);

    /// <summary>
    /// Retrieves the 64-bit GPU virtual address of a buffer or acceleration structure resource.
    /// </summary>
    /// <param name="handle">A handle that identifies the GPU resource. Must reference a valid resource.</param>
    /// <returns>The 64-bit GPU virtual address, or 0 if invalid.</returns>
    ulong GetGPUVirtualAddress(Handle<GPUResource> handle);

    /// <summary>
    /// Retrieves the name of the GPU resource associated with the specified handle.
    /// </summary>
    /// <remarks>
    /// You should only use this method in debug builds or inside engine editor.
    /// </remarks>
    /// <param name="handle">A handle to the GPU resource for which to obtain the name. Must reference a valid resource.</param>
    /// <returns>The name of the GPU resource associated with the specified handle, or null if the resource does not have a name.</returns>
    string? GetResourceName(Handle<GPUResource> handle);

    /// <summary>
    /// Sets the name of the GPU resource associated with the specified handle. This name can be used for debugging and profiling purposes.
    /// </summary>
    /// <param name="handle">A handle to the GPU resource for which to set the name. Must reference a valid resource.</param>
    /// <param name="name">The name to set for the GPU resource.</param>
    void SetResourceName(Handle<GPUResource> handle, string name);

    /// <summary>
    /// Releases the GPU resource associated with the specified handle, freeing any resources allocated to it.
    /// </summary>
    /// <param name="handle">The handle of the resource to be removed.</param>
    void ReleaseResource(Handle<GPUResource> handle);

    /// <summary>
    /// Releases the GPU resource associated with the specified handle immediately, freeing any resources allocated to it.
    /// </summary>
    /// <param name="handle">The handle of the resource to be removed.</param>
    void ReleaseResourceImmediately(Handle<GPUResource> handle);

    /// <summary>
    /// Retrieves an existing sampler identifier that matches the specified description, or creates a new one if none
    /// exists.
    /// </summary>
    /// <param name="desc">A read-only reference to a <see cref="SamplerDesc"/> structure that defines the properties of the sampler to retrieve or create.</param>
    /// <param name="id">An integer identifier to associate with the sampler.</param>
    /// <returns>An <see cref="Identifier{Sampler}"/> representing the sampler that matches the specified description.
    ///     If a matching sampler does not exist, a new sampler is created and its identifier is returned.</returns>
    Identifier<Sampler> AddSampler(scoped in SamplerDesc desc, int id);

    /// <summary>
    /// Determines whether a sampler with the specified identifier exists.
    /// </summary>
    /// <param name="id">The identifier of the sampler to check for existence.</param>
    /// <returns>true if a sampler with the given identifier exists; otherwise, false.</returns>
    bool TryGetSampler(scoped in SamplerDesc desc, out Identifier<Sampler> id);

    /// <summary>
    /// Releases the sampler associated with the specified identifier and frees any resources allocated to it.
    /// </summary>
    /// <param name="id">The identifier of the sampler to release. Must reference a valid, existing sampler.</param>
    void ReleaseSampler(Identifier<Sampler> id);

    /// <summary>
    /// Swaps the resources associated with the two specified handles, effectively exchanging their identities and all associated data.
    /// </summary>
    /// <param name="handleA">The first handle whose associated resource is to be swapped.</param>
    /// <param name="handleB">The second handle whose associated resource is to be swapped.</param>
    /// <param name="preserveBindlessIndex">If true (default), keeps each handle's existing bindless descriptor slots and rewrites the descriptors; if false, swaps the resource records and view groups directly without mutating descriptors.</param>
    /// <returns>An Error indicating the success or failure of the swap operation.</returns>
    Error Swap(Handle<GPUResource> handleA, Handle<GPUResource> handleB, bool preserveBindlessIndex = true);

    /// <summary>
    /// Replaces the GPU resource associated with the destination handle with the resource associated with the source handle, and release the original resource of the destination handle.
    /// </summary>
    /// <param name="dst">The handle to the destination resource.</param>
    /// <param name="src">The handle to the source resource.</param>
    /// <returns>The handle to the replaced resource.</returns>
    Handle<GPUResource> Replace(Handle<GPUResource> dst, Handle<GPUResource> src);
    /// <summary>
    /// Queues a replace of the destination handle's resource with the source handle's resource, to be applied
    /// once the GPU has retired the frame that was being recorded when this was called (same fence rule as
    /// deferred <see cref="ReleaseResource"/>). Unlike <see cref="Replace"/>, the destination keeps its old
    /// resource and descriptors until then, so in-flight work reading through the destination handle is unaffected.
    /// Use this instead of <see cref="Replace"/> for per-frame persistent handoff such as render-graph extraction,
    /// where the destination is sampled by already-submitted or concurrently-recorded GPU work.
    /// </summary>
    /// <param name="dst">The handle to the destination resource.</param>
    /// <param name="src">The handle to the source resource.</param>
    void QueueReplace(Handle<GPUResource> dst, Handle<GPUResource> src);

    /// <summary>
    /// Queues a swap of the resources associated with the two specified handles, to be applied once the GPU has
    /// retired the frame that was being recorded when this was called (same fence rule as deferred
    /// <see cref="ReleaseResource"/>). Like <see cref="Swap"/>, the swap itself is skipped if either handle died
    /// before the op is applied.
    /// </summary>
    /// <param name="handleA">The first handle whose associated resource is to be swapped.</param>
    /// <param name="handleB">The second handle whose associated resource is to be swapped.</param>
    void QueueSwap(Handle<GPUResource> handleA, Handle<GPUResource> handleB);

    /// <summary>
    /// Creates a new GPU resource that is a share of the specified source resource, including all its properties and data.
    /// The new resource will have the same description and content as the source resource, but will be a distinct entity in the resource database with its own handle.
    /// </summary>
    /// <remarks>
    /// The shared resource created by this method will have the same description and content as the source resource, but will be a distinct entity in the resource database with its own handle.
    /// However, it is important to note that modifications to the shared resource through one handle will affect all other handles that reference the same underlying resource, as they all point to the same GPU memory.
    /// </remarks>
    /// <param name="src">The handle to the source resource.</param>
    /// <returns>The handle to the newly created shared resource.</returns>
    Handle<GPUResource> CreateShared(Handle<GPUResource> src);

    /// <summary>
    /// Creates a slot in the resource database that contains no GPU resource, and returns a handle to that slot. This can be used as a placeholder for a resource that will be created or assigned later, allowing for deferred resource creation and management.
    /// </summary>
    /// <param name="srvDesc">Optional descriptor for an empty null SRV to allocate for this slot (including whether it uses the reserved low range). Pass <c>null</c> to allocate no descriptor.</param>
    /// <param name="name">The name to assign to the empty resource slot.</param>
    /// <returns>The handle to the newly created empty resource slot.</returns>
    Handle<GPUResource> CreateEmpty(EmptySrvDesc? srvDesc = null, string? name = null);

    /// <summary>
    /// Maps a subresource of a GPU resource for CPU access, specifying read and write ranges.
    /// </summary>
    /// <param name="handle">A handle to the GPU resource to be mapped.</param>
    /// <param name="subResource">The zero-based index of the subresource to map.</param>
    /// <param name="readRange">The range of the resource to be read by the CPU. Specify null to indicate read access to the entire resource.</param>
    /// <returns>A pointer to the mapped subresource data, or null if the mapping operation fails.</returns>
    void* MapResource(Handle<GPUResource> handle, uint subResource, ResourceRange? readRange);

    /// <summary>
    /// Unmaps a previously mapped subresource of a GPU resource, optionally specifying the range of data that was written by the CPU.
    /// </summary>
    /// <param name="handle">A handle to the GPU resource to unmap. Must reference a resource that was previously mapped.</param>
    /// <param name="subResource">The zero-based index of the subresource to unmap.</param>
    /// <param name="writtenRange">The range within the resource that was written to by the CPU. Specify null if no data was written or if the entire resource was modified.</param>
    /// <returns>An Error value indicating the result of the operation. Returns Error.None if the resource was successfully unmapped.</returns>
    Error UnmapResource(Handle<GPUResource> handle, uint subResource, ResourceRange? writtenRange);

    /// <summary>
    /// Gets the total size in bytes of the specified GPU resource, including all its subresources. This method is useful for determining the memory footprint of a resource and can be used for memory management and optimization purposes.
    /// </summary>
    /// <param name="resource">The handle to the GPU resource.</param>
    /// <param name="firstSubResource">The index of the first subresource to include in the size calculation.</param>
    /// <param name="numSubResources">The number of subresources to include in the size calculation.</param>
    /// <returns>The total size in bytes of the specified GPU resource and its subresources.</returns>
    ulong GetIntermediateResourceSize(Handle<GPUResource> resource, uint firstSubResource, uint numSubResources);
}

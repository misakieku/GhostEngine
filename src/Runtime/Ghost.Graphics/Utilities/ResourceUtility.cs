using Ghost.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Buffers;

namespace Ghost.Graphics.Utilities;

public static unsafe class ResourceUtility
{
    public static Error UploadBuffer(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUBuffer> buffer, void* pData, nuint sizeInBytes)
    {
        var (desc, error) = resourceDatabase.GetResourceDescription(buffer.AsResource());
        if (error.IsFailure)
        {
            return error;
        }

        Logger.DebugAssert(desc.Type == ResourceType.Buffer);

        var memoryType = desc.BufferDescriptor.HeapType;

        if (memoryType == HeapType.Upload)
        {
            var mappedData = resourceDatabase.MapResource(buffer.AsResource(), 0, null);
            MemoryUtility.MemCpy(mappedData, pData, sizeInBytes);
            resourceDatabase.UnmapResource(buffer.AsResource(), 0, null);
        }
        else
        {
            var uploadDesc = new BufferDesc
            {
                Size = sizeInBytes,
                Usage = BufferUsage.Upload,
                HeapType = HeapType.Upload,
            };

            var uploadHandle = resourceManager.CreateTransientBuffer(uploadDesc, "Transient upload buffer");
            if (uploadHandle.IsInvalid)
            {
                return Error.OutOfMemory;
            }

            var mappedData = resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            MemoryUtility.MemCpy((byte*)mappedData, pData, sizeInBytes);
            resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);

            cmd.Barrier(BarrierDesc.Buffer(buffer, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest));
            cmd.CopyBuffer(buffer, uploadHandle, 0, 0, sizeInBytes);
            cmd.Barrier(BarrierDesc.Buffer(buffer, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopyDest, BarrierAccess.Common));
        }

        return Error.None;
    }

    private static void CopyStreamToPointer(Stream stream, void* pData, long sizeInBytes)
    {
        const int bufferSize = 81920; // 80 KB
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        var totalBytesRead = 0L;

        try
        {
            while (totalBytesRead < sizeInBytes)
            {
                var bytesToRead = (int)Math.Min(bufferSize, sizeInBytes - totalBytesRead);
                var bytesRead = stream.Read(buffer, 0, bytesToRead);
                if (bytesRead == 0)
                {
                    throw new EndOfStreamException("Unexpected end of stream while reading data.");
                }

                fixed (byte* pBuffer = buffer)
                {
                    MemoryUtility.MemCpy((byte*)pData + totalBytesRead, pBuffer, (nuint)bytesRead);
                }

                totalBytesRead += bytesRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static Error UploadBuffer(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUBuffer> buffer, Stream stream, long sizeInBytes)
    {
        var (desc, error) = resourceDatabase.GetResourceDescription(buffer.AsResource());
        if (error.IsFailure)
        {
            return error;
        }

        Logger.DebugAssert(desc.Type == ResourceType.Buffer);

        var memoryType = desc.BufferDescriptor.HeapType;

        if (memoryType == HeapType.Upload)
        {
            var mappedData = resourceDatabase.MapResource(buffer.AsResource(), 0, null);
            CopyStreamToPointer(stream, mappedData, sizeInBytes);
            resourceDatabase.UnmapResource(buffer.AsResource(), 0, null);
        }
        else
        {
            var uploadDesc = new BufferDesc
            {
                Size = (ulong)sizeInBytes,
                Usage = BufferUsage.Upload,
                HeapType = HeapType.Upload,
            };

            var uploadHandle = resourceManager.CreateTransientBuffer(uploadDesc, "Transient upload buffer");
            if (uploadHandle.IsInvalid)
            {
                return Error.OutOfMemory;
            }

            var mappedData = resourceDatabase.MapResource(uploadHandle.AsResource(), 0, null);
            CopyStreamToPointer(stream, (byte*)mappedData, sizeInBytes);
            resourceDatabase.UnmapResource(uploadHandle.AsResource(), 0, null);

            cmd.Barrier(BarrierDesc.Buffer(buffer, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest));
            cmd.CopyBuffer(buffer, uploadHandle, 0, 0, (ulong)sizeInBytes);
            cmd.Barrier(BarrierDesc.Buffer(buffer, BarrierSync.Copy, BarrierSync.None, BarrierAccess.CopyDest, BarrierAccess.Common));
        }

        return Error.None;
    }

    public static Error UploadBuffer<T>(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUBuffer> buffer, params ReadOnlySpan<T> data)
        where T : unmanaged
    {
        fixed (T* pData = data)
        {
            return UploadBuffer(resourceManager, resourceDatabase, cmd, buffer, pData, (nuint)(data.Length * sizeof(T)));
        }
    }

    public static Handle<GPUBuffer> CreateBuffer(ResourceManager resourceManager, IResourceDatabase resourceDatabase, IResourceAllocator resourceAllocator, ICommandBuffer cmd, void* pData, nuint sizeInBytes, scoped in BufferDesc desc, string? name = null)
    {
        var error = Error.UnknownError;
        var bufferHandle = resourceAllocator.CreateBuffer(in desc, name);

        if (!bufferHandle.IsInvalid)
        {
            error = UploadBuffer(resourceManager, resourceDatabase, cmd, bufferHandle, pData, sizeInBytes);
        }

        if (error.IsSuccess)
        {
            return bufferHandle;
        }

        Logger.DebugAssert(error.IsSuccess);
        return Handle<GPUBuffer>.Invalid;
    }

    public static Handle<GPUBuffer> CreateBuffer(ResourceManager resourceManager, IResourceDatabase resourceDatabase, IResourceAllocator resourceAllocator, ICommandBuffer cmd, Stream stream, long sizeInBytes, scoped in BufferDesc desc, string? name = null)
    {
        var error = Error.UnknownError;
        var bufferHandle = resourceAllocator.CreateBuffer(in desc, name);

        if (!bufferHandle.IsInvalid)
        {
            error = UploadBuffer(resourceManager, resourceDatabase, cmd, bufferHandle, stream, sizeInBytes);
        }

        if (error.IsSuccess)
        {
            return bufferHandle;
        }

        Logger.DebugAssert(error.IsSuccess);
        return Handle<GPUBuffer>.Invalid;
    }

    public static Handle<GPUBuffer> CreateBuffer<T>(ResourceManager resourceManager, IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, ICommandBuffer cmd, ReadOnlySpan<T> data, scoped in BufferDesc desc, string? name = null)
        where T : unmanaged
    {
        fixed (T* pData = data)
        {
            return CreateBuffer(resourceManager, resourceDatabase, resourceAllocator, cmd, pData, (nuint)(data.Length * sizeof(T)), in desc, name);
        }
    }

    public static Error UploadTexture(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUTexture> texture, void* pData, nuint sizeInBytes,
        BarrierSync finalSync = BarrierSync.None, BarrierAccess finalAccess = BarrierAccess.Common, BarrierLayout finalLayout = BarrierLayout.Common)
    {
        var (resourceDesc, error) = resourceDatabase.GetResourceDescription(texture.AsResource());
        if (error.IsFailure)
        {
            return error;
        }

        ref readonly var desc = ref resourceDesc.TextureDescriptor;
        var sliceCount = desc.Dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, desc.Slice);
        var mipCount = Math.Max(1u, desc.MipLevels);
        var totalSubresources = sliceCount * mipCount;

        var requiredSize = resourceDatabase.GetIntermediateResourceSize(texture.AsResource(), 0, totalSubresources);

        var uploadDesc = new BufferDesc
        {
            Size = requiredSize,
            Usage = BufferUsage.Upload,
            HeapType = HeapType.Upload,
        };

        var uploadHandle = resourceManager.CreateTransientBuffer(in uploadDesc, "Transient texture upload buffer");
        if (uploadHandle.IsInvalid)
        {
            return Error.OutOfMemory;
        }

        Span<SubResourceData> subresources = stackalloc SubResourceData[(int)totalSubresources];
        var pCurrent = (byte*)pData;
        nuint totalCpuBytes = 0;

        var subIndex = 0;
        for (var slice = 0u; slice < sliceCount; slice++)
        {
            for (var mip = 0u; mip < mipCount; mip++)
            {
                var mipWidth = Math.Max(1u, desc.Width >> (int)mip);
                var mipHeight = Math.Max(1u, desc.Height >> (int)mip);

                desc.Format.GetSurfaceInfo(mipWidth, mipHeight, out var rowPitch, out var slicePitch, out _);

                subresources[subIndex++] = new SubResourceData
                {
                    pData = pCurrent,
                    rowPitch = rowPitch,
                    slicePitch = slicePitch
                };

                pCurrent += slicePitch;
                totalCpuBytes += slicePitch;
            }
        }

        if (sizeInBytes < totalCpuBytes)
        {
            return Error.InvalidArgument;
        }

        var isCopyQueue = cmd.Type == CommandBufferType.Copy;
        var layoutDest = isCopyQueue ? BarrierLayout.Common : BarrierLayout.CopyDest;
        var resolvedFinalSync = isCopyQueue ? BarrierSync.None : finalSync;
        var resolvedFinalAccess = isCopyQueue ? BarrierAccess.Common : finalAccess;
        var resolvedFinalLayout = isCopyQueue ? BarrierLayout.Common : finalLayout;

        cmd.Barrier(BarrierDesc.Texture(texture, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest, BarrierLayout.Undefined, layoutDest));
        cmd.UpdateSubResources(texture.AsResource(), uploadHandle.AsResource(), subresources);
        cmd.Barrier(BarrierDesc.Texture(texture, BarrierSync.Copy, resolvedFinalSync, BarrierAccess.CopyDest, resolvedFinalAccess, layoutDest, resolvedFinalLayout));

        return Error.None;
    }

    /// <summary>
    /// Uploads a contiguous mip range [<paramref name="firstMip"/> .. <paramref name="firstMip"/> + <paramref name="mipCount"/>) for all slices of <paramref name="texture"/>.
    /// </summary>
    public static Error UploadTextureMipRange(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUTexture> texture, uint firstMip, uint mipCount, void* pData, nuint sizeInBytes,
        BarrierSync finalSync = BarrierSync.None, BarrierAccess finalAccess = BarrierAccess.Common, BarrierLayout finalLayout = BarrierLayout.Common)
    {
        if (mipCount == 0)
        {
            return Error.None;
        }

        var (resourceDesc, error) = resourceDatabase.GetResourceDescription(texture.AsResource());
        if (error.IsFailure)
        {
            return error;
        }

        ref readonly var desc = ref resourceDesc.TextureDescriptor;
        var sliceCount = desc.Dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, desc.Slice);
        var totalMips = Math.Max(1u, desc.MipLevels);
        if (firstMip + mipCount > totalMips)
        {
            return Error.InvalidArgument;
        }

        var isCopyQueue = cmd.Type == CommandBufferType.Copy;
        var layoutDest = isCopyQueue ? BarrierLayout.Common : BarrierLayout.CopyDest;
        var resolvedFinalSync = isCopyQueue ? BarrierSync.None : finalSync;
        var resolvedFinalAccess = isCopyQueue ? BarrierAccess.Common : finalAccess;
        var resolvedFinalLayout = isCopyQueue ? BarrierLayout.Common : finalLayout;

        var pCurrent = (byte*)pData;
        nuint totalCpuBytes = 0;
        Span<SubResourceData> sliceSubresources = stackalloc SubResourceData[(int)mipCount];

        cmd.Barrier(BarrierDesc.Texture(texture, BarrierSync.None, BarrierSync.Copy, BarrierAccess.NoAccess, BarrierAccess.CopyDest, BarrierLayout.Undefined, layoutDest));

        for (var slice = 0u; slice < sliceCount; slice++)
        {
            var firstSubresource = slice * totalMips + firstMip;
            var requiredSize = resourceDatabase.GetIntermediateResourceSize(texture.AsResource(), firstSubresource, mipCount);
            var uploadHandle = resourceManager.CreateTransientBuffer(new BufferDesc { Size = requiredSize, Usage = BufferUsage.Upload, HeapType = HeapType.Upload }, "Transient mip tail upload");
            if (uploadHandle.IsInvalid)
            {
                return Error.OutOfMemory;
            }

            for (var i = 0u; i < mipCount; i++)
            {
                var mip = firstMip + i;
                var mipWidth = Math.Max(1u, desc.Width >> (int)mip);
                var mipHeight = Math.Max(1u, desc.Height >> (int)mip);

                desc.Format.GetSurfaceInfo(mipWidth, mipHeight, out var rowPitch, out var slicePitch, out _);
                sliceSubresources[(int)i] = new SubResourceData { pData = pCurrent, rowPitch = rowPitch, slicePitch = slicePitch };
                pCurrent += slicePitch;
                totalCpuBytes += slicePitch;
            }

            if (sizeInBytes < totalCpuBytes)
            {
                return Error.InvalidArgument;
            }

            cmd.UpdateSubResources(texture.AsResource(), uploadHandle.AsResource(), firstSubresource, sliceSubresources);
        }

        cmd.Barrier(BarrierDesc.Texture(texture, BarrierSync.Copy, resolvedFinalSync, BarrierAccess.CopyDest, resolvedFinalAccess, layoutDest, resolvedFinalLayout));
        return Error.None;
    }

    public static Error UploadTexture<T>(ResourceManager resourceManager, IResourceDatabase resourceDatabase, ICommandBuffer cmd, Handle<GPUTexture> texture, ReadOnlySpan<T> data,
        BarrierSync finalSync = BarrierSync.None, BarrierAccess finalAccess = BarrierAccess.Common, BarrierLayout finalLayout = BarrierLayout.Common)
        where T : unmanaged
    {
        fixed (T* pData = data)
        {
            return UploadTexture(resourceManager, resourceDatabase, cmd, texture, pData, (nuint)(data.Length * sizeof(T)), finalSync, finalAccess, finalLayout);
        }
    }

    public static Handle<GPUTexture> CreateTexture(ResourceManager resourceManager, IResourceDatabase resourceDatabase, IResourceAllocator resourceAllocator, ICommandBuffer cmd, void* pData,
        nuint sizeInBytes, scoped in TextureDesc desc, string? name = null, BarrierSync finalSync = BarrierSync.None, BarrierAccess finalAccess = BarrierAccess.Common,
        BarrierLayout finalLayout = BarrierLayout.Common)
    {
        var error = Error.UnknownError;

        var textureHandle = resourceAllocator.CreateTexture(in desc, name);
        if (!textureHandle.IsInvalid)
        {
            error = UploadTexture(resourceManager, resourceDatabase, cmd, textureHandle, pData, sizeInBytes, finalSync, finalAccess, finalLayout);
        }

        if (error.IsSuccess)
        {
            return textureHandle;
        }

        Logger.DebugAssert(error.IsSuccess);
        return Handle<GPUTexture>.Invalid;
    }

    public static Handle<GPUTexture> CreateTexture<T>(ResourceManager resourceManager, IResourceDatabase resourceDatabase, IResourceAllocator resourceAllocator, ICommandBuffer cmd, ReadOnlySpan<T> data,
        scoped in TextureDesc desc, string? name = null, BarrierSync finalSync = BarrierSync.None, BarrierAccess finalAccess = BarrierAccess.Common,
        BarrierLayout finalLayout = BarrierLayout.Common)
        where T : unmanaged
    {
        fixed (T* pData = data)
        {
            return CreateTexture(resourceManager, resourceDatabase, resourceAllocator, cmd, pData, (nuint)(data.Length * sizeof(T)), in desc, name, finalSync, finalAccess, finalLayout);
        }
    }
}

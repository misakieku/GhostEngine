#ifndef GHOST_COMMON_HLSL
#define GHOST_COMMON_HLSL

// Resource descriptor heap definitions

#define GLOBAL_TEXTURE2D_HEAP ResourceDescriptorHeap
#define GLOBAL_TEXTURE3D_HEAP ResourceDescriptorHeap
#define GLOBAL_TEXTURECUBE_HEAP ResourceDescriptorHeap
#define GLOBAL_TEXTURE2D_ARRAY_HEAP ResourceDescriptorHeap
#define GLOBAL_TEXTURECUBE_ARRAY_HEAP ResourceDescriptorHeap
#define GLOBAL_BUFFER_HEAP ResourceDescriptorHeap
#define GLOBAL_SAMPLER_HEAP SamplerDescriptorHeap

// Bindless resource type definitions
// Act as a hint to the code maintainer to understand what type of resource is being used.

#define TEXTURE2D uint
#define TEXTURE3D uint
#define TEXTURECUBE uint
#define TEXTURE2D_ARRAY uint
#define TEXTURECUBE_ARRAY uint

#define SAMPLER uint

#define STRUCT_BUFFER uint
#define BYTE_ADDRESS_BUFFER uint


// Texture and sampler access macros
// Always prefer using those macros instead of directly accessing the global descriptor heaps, as we may add other grphics APIs in the future which may use different resource binding strategies.

#define GET_TEXTURE2D(id) GLOBAL_TEXTURE2D_HEAP[id]
#define GET_TEXTURE2D_ARRAY(id) GLOBAL_TEXTURE2D_ARRAY_HEAP[id]
#define GET_TEXTURE3D(id) GLOBAL_TEXTURE3D_HEAP[id]
#define GET_TEXTURECUBE(id) GLOBAL_TEXTURECUBE_HEAP[id]
#define GET_TEXTURECUBE_ARRAY(id) GLOBAL_TEXTURECUBE_ARRAY_HEAP[id]
#define GET_BUFFER(id) GLOBAL_BUFFER_HEAP[id]
#define GET_SAMPLER(id) GLOBAL_SAMPLER_HEAP[id]
#define GET_TLAS(id) GLOBAL_BUFFER_HEAP[id]



// Static sampler

#define POINT_CLAMP_SAMPLER 1
#define POINT_REPEAT_SAMPLER 2

#define LINEAR_CLAMP_SAMPLER 3
#define LINEAR_REPEAT_SAMPLER 4

#define TRILINEAR_CLAMP_SAMPLER 5
#define TRILINEAR_REPEAT_SAMPLER 6

#define ANISO_CLAMP_SAMPLER 7
#define ANISO_REPEAT_SAMPLER 8

#define LINEAR_CLAMP_GE_SAMPLER 9


#define MAX_VERTICES_PER_MESHLET 64
#define MAX_TRIANGLES_PER_MESHLET 126

#define INVALID_BUFFER_INDEX 0
#define IS_VALID_BUFFER(index) ((index) != INVALID_BUFFER_INDEX)
#define IS_VALID_TEXTURE(index) ((index) != INVALID_BUFFER_INDEX)


// Bitwise flag helpers

#define HAS_FLAG(value, flag) (((value) & (flag)) != 0)


template<typename T>
T SampleTexture2D(TEXTURE2D texId, SAMPLER sampId, float2 uv)
{
    Texture2D<T> tex = GET_TEXTURE2D(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.Sample(samp, uv);
}

template<typename T>
T SampleTexture2DLevel(TEXTURE2D texId, SAMPLER sampId, float2 uv, float level)
{
    Texture2D<T> tex = GET_TEXTURE2D(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.SampleLevel(samp, uv, level);
}

template<typename T>
T SampleTextureArray(TEXTURE2D_ARRAY texId, SAMPLER sampId, float3 uvw)
{
    Texture2DArray<T> tex = GET_TEXTURE2D_ARRAY(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.Sample(samp, uvw);
}

template<typename T>
T SampleTextureArrayLevel(TEXTURE2D_ARRAY texId, SAMPLER sampId, float3 uvw, float level)
{
    Texture2DArray<T> tex = GET_TEXTURE2D_ARRAY(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.SampleLevel(samp, uvw, level);
}

template<typename T>
T SampleTexture2DGrad(TEXTURE2D texId, SAMPLER sampId, float2 uv, float2 ddx, float2 ddy)
{
    Texture2D<T> tex = GET_TEXTURE2D(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.SampleGrad(samp, uv, ddx, ddy);
}

bool TryLoadVirtualTextureInfo(TEXTURE2D texId, float2 uv, bool writeFeedback, out uint4 vtData, out float minMip)
{
    vtData = 0u;
    minMip = 0.0f;
#ifdef GHOST_PROPERTIES_HLSL
    if (texId < g_FrameData.vtIndirectionCount
        && IS_VALID_BUFFER(g_FrameData.vtIndirectionBuffer)
        && IS_VALID_BUFFER(g_FrameData.vtTableBuffer)
        && IS_VALID_BUFFER(g_FrameData.vtMinMipBuffer))
    {
        ByteAddressBuffer indirectionBuf = GET_BUFFER(g_FrameData.vtIndirectionBuffer);
        uint vtId = indirectionBuf.Load(texId * 4u);
        if (vtId < g_FrameData.vtTableCount)
        {
            ByteAddressBuffer vtTable = GET_BUFFER(g_FrameData.vtTableBuffer);
            vtData = vtTable.Load<uint4>(vtId * 16u);
            if (vtData.x != 0xFFFFFFFFu)
            {
                if (writeFeedback && IS_VALID_TEXTURE(vtData.y) && IS_VALID_BUFFER(g_FrameData.vtTouchedBitmaskUav))
                {
                    RWByteAddressBuffer touchedBuf = GET_BUFFER(g_FrameData.vtTouchedBitmaskUav);
                    uint wordOffset = (vtId >> 5u) * 4u;
                    uint bitMask = 1u << (vtId & 31u);
                    if ((touchedBuf.Load(wordOffset) & bitMask) == 0u)
                    {
                        uint unusedPrev;
                        touchedBuf.InterlockedOr(wordOffset, bitMask, unusedPrev);
                    }
                }

                ByteAddressBuffer minMipBuf = GET_BUFFER(g_FrameData.vtMinMipBuffer);
                uint2 regionCount = uint2(vtData.z & 0xFFFFu, vtData.z >> 16u);
                uint2 regionCoord = min((uint2)(frac(uv) * (float2)regionCount), regionCount - 1u);
                uint byteAddr = vtData.x + regionCoord.y * regionCount.x + regionCoord.x;
                uint word = minMipBuf.Load(byteAddr & ~3u);
                minMip = (float)((word >> ((byteAddr & 3u) * 8u)) & 0xFFu);
                return true;
            }
        }
    }
#endif
    return false;
}

template<typename T>
T SampleVirtualTexture2D(TEXTURE2D texId, SAMPLER sampId, float2 uv, bool writeFeedback = false)
{
    Texture2D<T> tex = GET_TEXTURE2D(NonUniformResourceIndex(texId));
    SamplerState samp = GET_SAMPLER(NonUniformResourceIndex(sampId));
    uint4 vtData;
    float minMip;
    if (TryLoadVirtualTextureInfo(texId, uv, writeFeedback, vtData, minMip))
    {
        if (writeFeedback && IS_VALID_TEXTURE(vtData.y))
        {
            FeedbackTexture2D<SAMPLER_FEEDBACK_MIN_MIP> feedbackTex = ResourceDescriptorHeap[NonUniformResourceIndex(vtData.y)];
            feedbackTex.WriteSamplerFeedback(tex, samp, uv);
        }

        return tex.Sample(samp, uv, int2(0, 0), minMip);
    }

    return tex.Sample(samp, uv);
}

template<typename T>
T SampleVirtualTexture2DGrad(TEXTURE2D texId, SAMPLER sampId, float2 uv, float2 ddx, float2 ddy, bool writeFeedback = true)
{
    Texture2D<T> tex = GET_TEXTURE2D(NonUniformResourceIndex(texId));
    SamplerState samp = GET_SAMPLER(NonUniformResourceIndex(sampId));
    uint4 vtData;
    float minMip;
    if (TryLoadVirtualTextureInfo(texId, uv, writeFeedback, vtData, minMip))
    {
        if (writeFeedback && IS_VALID_TEXTURE(vtData.y))
        {
            FeedbackTexture2D<SAMPLER_FEEDBACK_MIN_MIP> feedbackTex = ResourceDescriptorHeap[NonUniformResourceIndex(vtData.y)];
            feedbackTex.WriteSamplerFeedbackGrad(tex, samp, uv, ddx, ddy);
        }

        return tex.SampleGrad(samp, uv, ddx, ddy, int2(0, 0), minMip);
    }

    return tex.SampleGrad(samp, uv, ddx, ddy);
}

template<typename T>
T SampleTextureCube(TEXTURECUBE texId, SAMPLER sampId, float3 dir)
{
    TextureCube<T> tex = GET_TEXTURECUBE(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.Sample(samp, dir);
}

template<typename T>
T SampleTextureCubeLevel(TEXTURECUBE texId, SAMPLER sampId, float3 dir, float level)
{
    TextureCube<T> tex = GET_TEXTURECUBE(texId);
    SamplerState samp = GET_SAMPLER(sampId);
    return tex.SampleLevel(samp, dir, level);
}

template<typename T>
T LoadData(BYTE_ADDRESS_BUFFER buffer, uint index)
{
    ByteAddressBuffer buf = GET_BUFFER(buffer);
    return buf.Load<T>(index * sizeof(T));
}

template<typename T>
T LoadDataWithOffset(BYTE_ADDRESS_BUFFER buffer, uint index, uint offset)
{
    ByteAddressBuffer buf = GET_BUFFER(buffer);
    return buf.Load<T>(index * sizeof(T) + offset);
}

template<typename T>
T LoadDataAtOffset(BYTE_ADDRESS_BUFFER buffer, uint offset)
{
    ByteAddressBuffer buf = GET_BUFFER(buffer);
    return buf.Load<T>(offset);
}

/// Resolves a meshlet's local material index to a global bindless CBuffer descriptor index.
/// Uses the two-buffer indirection: PaletteOffsetBuffer → MaterialIndexBuffer → CBuffer.
///   paletteOffsetBuffer  : from FrameData — one uint per palette, base offset into materialIndexBuffer
///   materialIndexBuffer  : from FrameData — packed bindless CBuffer indices for all palettes
///   paletteIndex         : per-instance value from InstanceData.materialPaletteIndex
///   localMaterialIndex   : per-meshlet value from Meshlet.packedCounts byte 2
uint LoadMaterialBindlessIndex(BYTE_ADDRESS_BUFFER paletteOffsetBuffer, BYTE_ADDRESS_BUFFER materialIndexBuffer, uint paletteIndex, uint localMaterialIndex)
{
    ByteAddressBuffer offsets = GET_BUFFER(paletteOffsetBuffer);
    ByteAddressBuffer indices = GET_BUFFER(materialIndexBuffer);
    uint base = offsets.Load(paletteIndex * 4);
    return indices.Load((base + localMaterialIndex) * 4);
}

#endif // GHOST_COMMON_HLSL

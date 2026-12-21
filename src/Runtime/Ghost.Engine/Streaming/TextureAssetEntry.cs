using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal unsafe class TextureAssetEntry : AssetEntry, ILoadableAssetEntry, IUploadableAssetEntry
{
    private Handle<GPUTexture> _actualHandle;
    private Handle<GPUTexture> _tempHandle;

    private TextureDesc _desc;
    private TextureContentHeader _texHeader;
    private bool _hasValidHeader;
    private AssetPayload _payload;
    private uint _dataOffset;

    public TextureAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName, ReadOnlySpan<byte> header)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Texture, dependencies, assetName)
    {
        if (header.Length >= sizeof(TextureContentHeader))
        {
            var texHeader = MemoryMarshal.Read<TextureContentHeader>(header);
            if (texHeader.magic == TextureContentHeader.MAGIC && texHeader.version == TextureContentHeader.VERSION)
            {
                _texHeader = texHeader;
                _hasValidHeader = true;

                var emptySrvDesc = EmptySrvDesc.FromTextureHeader(texHeader.dxgiFormat, texHeader.dimension, texHeader.mipLevels, texHeader.arraySize, useReservedRange: false);
                _actualHandle = resourceDatabase.CreateEmpty(emptySrvDesc, assetName).AsTexture();
                return;
            }
        }

        _actualHandle = resourceDatabase.CreateEmpty(EmptySrvDesc.DefaultTexture2D(useReservedRange: false), assetName).AsTexture();
    }

    private static TextureFormat GetTextureFormat(uint bpc, uint colorComponents)
    {
        return colorComponents switch
        {
            1 => bpc switch
            {
                8 => TextureFormat.R8_UNorm,
                16 => TextureFormat.R16_UNorm,
                32 => TextureFormat.R32_UInt,
                _ => TextureFormat.Unknown,
            },
            2 => bpc switch
            {
                8 => TextureFormat.R8G8_UNorm,
                16 => TextureFormat.R16G16_UNorm,
                32 => TextureFormat.R32G32_Float,
                _ => TextureFormat.Unknown,
            },
            3 or 4 => bpc switch
            {
                8 => TextureFormat.R8G8B8A8_UNorm,
                16 => TextureFormat.R16G16B16A16_Float,
                32 => TextureFormat.R32G32B32A32_Float,
                _ => TextureFormat.Unknown,
            },
            _ => TextureFormat.Unknown,
        };
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<GPUTexture>));
        Logger.DebugAssert(_actualHandle.IsValid);

        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _actualHandle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<GPUTexture>));
        Logger.DebugAssert(_actualHandle.IsValid);

        dst = Unsafe.BitCast<Handle<GPUTexture>, T>(_actualHandle);
    }

    protected override void OnReleaseResource()
    {
        if (_actualHandle.IsValid)
        {
            ResourceDatabase.ReleaseResource(_actualHandle.AsResource());
            _actualHandle = Handle<GPUTexture>.Invalid;
        }
        if (_tempHandle.IsValid)
        {
            ResourceDatabase.ReleaseResource(_tempHandle.AsResource());
            _tempHandle = Handle<GPUTexture>.Invalid;
        }
        _payload.Dispose();
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            _payload.Dispose();

            var header = Manager.ContentProvider.GetAssetHeader(AssetId);
            if (header.Length >= sizeof(TextureContentHeader))
            {
                var texHeader = MemoryMarshal.Read<TextureContentHeader>(header);
                if (texHeader.magic != TextureContentHeader.MAGIC || texHeader.version != TextureContentHeader.VERSION)
                {
                    payload.Dispose();
                    return Result.Failure($"Texture '{AssetName}' has incompatible header magic/version (0x{texHeader.magic:X8} v{texHeader.version}).");
                }

                _texHeader = texHeader;
                _hasValidHeader = true;
            }

            if (!_hasValidHeader)
            {
                payload.Dispose();
                return Result.Failure($"Texture '{AssetName}' is missing a valid header.");
            }

            var ddsSliceLength = (int)Math.Min(0x7fffffffL, payload.Size);
            var ddsSpan = payload.Slice(0, ddsSliceLength);
            if (DDSUtility.TryParseDdsHeader(ddsSpan, out var ddsHeader, out var dxt10, out var dataOffset))
            {
                _desc = TextureDesc.FromDDSHeader(ddsHeader, dxt10);
                _desc.Usage = TextureUsage.ShaderResource;
                _dataOffset = dataOffset;
            }
            else
            {
                _dataOffset = 0;
                _desc = new TextureDesc
                {
                    Width = _texHeader.width,
                    Height = _texHeader.height,
                    MipLevels = _texHeader.mipLevels,
                    Slice = _texHeader.dimension == TextureDimension.TextureCube ? 6u : Math.Max(1u, _texHeader.arraySize),
                    Format = _texHeader.dxgiFormat != 0 ? RHIUtility.FromDxgiFormat(_texHeader.dxgiFormat) : GetTextureFormat(_texHeader.bpc, _texHeader.colorComponents),
                    Dimension = _texHeader.dimension,
                    Usage = TextureUsage.ShaderResource,
                };
            }

            _payload = payload;

            return Result.Success();
        }
        catch (Exception)
        {
            payload.Dispose();
            throw;
        }
    }

    public Result OnRecordUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        var dataSize = _payload.Size - _dataOffset;
        var pData = _payload.Pointer + _dataOffset;

        var newHandle = ResourceUtility.CreateTexture(context.ResourceManager, context.ResourceDatabase, context.ResourceAllocator, copyCommandBuffer, pData, (nuint)dataSize, in _desc, AssetName);
        if (newHandle.IsInvalid)
        {
            return Result.Failure("Failed to create GPU texture.");
        }

        _tempHandle = newHandle;

        return Result.Success();
    }

    public void OnUploadComplete(scoped in RenderContext context, ICommandBuffer commandBuffer)
    {
        ApplyUploadedTexture(this, in context, commandBuffer);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (TextureAssetEntry)stagingEntry;
        Logger.DebugAssert(commandBuffer != null);
        if (!staging._tempHandle.IsValid)
        {
            return Result.Failure($"Staging texture '{AssetName}' has no uploaded texture handle.");
        }

        ApplyUploadedTexture(staging, in context, commandBuffer!);
        _texHeader = staging._texHeader;
        _hasValidHeader = staging._hasValidHeader;
        _desc = staging._desc;
        _payload.Dispose();
        _payload = default;
        return Result.Success();
    }

    private void ApplyUploadedTexture(TextureAssetEntry src, scoped in RenderContext context, ICommandBuffer commandBuffer)
    {
        try
        {
            var actualHandle = context.ResourceDatabase.Replace(_actualHandle.AsResource(), src._tempHandle.AsResource());
            Logger.DebugAssert(actualHandle.IsValid);

            commandBuffer.Barrier(BarrierDesc.Texture(actualHandle.AsTexture(), BarrierSync.None, BarrierSync.AllShading, BarrierAccess.Common, BarrierAccess.ShaderResource, BarrierLayout.Common, BarrierLayout.ShaderResource));

            _actualHandle = actualHandle.AsTexture();
            src._tempHandle = Handle<GPUTexture>.Invalid;
        }
        finally
        {
            src._payload.Dispose();
        }
    }
}

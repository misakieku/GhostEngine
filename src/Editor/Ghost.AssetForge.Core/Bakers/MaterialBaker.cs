using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Core.Graphics;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ghost.AssetForge.Core.Bakers;

[AssetBaker(Extensions = [".gmat"], SettingsType = typeof(MaterialBakeSettings), SettingsVersion = MaterialBakeSettings.VERSION)]
public class MaterialBaker : IAssetBaker
{
    public async Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        ctx.OutputAssetType = AssetType.Material;
        var jsonText = await File.ReadAllTextAsync(src, cancellationToken).ConfigureAwait(false);
        var doc = JsonSerializer.Deserialize(jsonText, MaterialAssetDocumentContext.Default.MaterialAssetDocument) ?? new MaterialAssetDocument();

        var shaderGuid = doc.Shader != Guid.Empty ? doc.Shader : MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID;
        var semantics = MaterialPropertyPacker.GetShaderSemantics(shaderGuid, ctx.AssetDirectories);
        if (semantics == null)
        {
            throw new InvalidOperationException($"Failed to resolve or parse shader for GUID '{shaderGuid}'.");
        }

        var (propertyBytes, fixups, samplerFixups) = MaterialPropertyPacker.Pack(semantics, doc.Properties, doc.Textures);

        ctx.AddAssetDependency(shaderGuid);
        foreach (var fixup in fixups)
        {
            if (fixup.textureGuid != Guid.Empty)
            {
                ctx.AddAssetDependency(fixup.textureGuid);
            }
        }

        var rtAlphaMask = default(MaterialRTAlphaMaskData);
        if (doc.RayTracingAlphaMask != null && doc.RayTracingAlphaMask.Texture != Guid.Empty)
        {
            ctx.AddAssetDependency(doc.RayTracingAlphaMask.Texture);
            var flags = (uint)Math.Clamp(doc.RayTracingAlphaMask.Channel, 0, 3);
            if (doc.RayTracingAlphaMask.PointSample)
            {
                flags |= RTAlphaMaskDesc.FLAG_POINT_SAMPLE;
            }
            if (doc.RayTracingAlphaMask.Invert)
            {
                flags |= RTAlphaMaskDesc.FLAG_INVERT;
            }
            if (doc.RayTracingAlphaMask.Clamp)
            {
                flags |= RTAlphaMaskDesc.FLAG_CLAMP;
            }

            var st = doc.RayTracingAlphaMask.UvScaleOffset;
            var uvScaleOffset = st != null && st.Length >= 4 ? new float4(st[0], st[1], st[2], st[3]) : new float4(1.0f, 1.0f, 0.0f, 0.0f);
            rtAlphaMask = new MaterialRTAlphaMaskData
            {
                textureGuid = doc.RayTracingAlphaMask.Texture,
                flagsAndChannel = flags,
                cutoff = doc.RayTracingAlphaMask.Cutoff,
                uvScaleOffset = uvScaleOffset
            };
        }

        var propertyBufferOffset = (uint)Marshal.SizeOf<MaterialContentHeader>();
        var textureFixupOffset = propertyBufferOffset + (uint)propertyBytes.Length;
        var samplerFixupOffset = textureFixupOffset + (uint)(fixups.Count * Marshal.SizeOf<MaterialTextureFixup>());

        var header = new MaterialContentHeader
        {
            magic = MaterialContentHeader.MAGIC,
            version = MaterialContentHeader.VERSION,
            shaderId = shaderGuid,
            propertyBufferSize = (uint)propertyBytes.Length,
            textureFixupCount = (uint)fixups.Count,
            samplerFixupCount = (uint)samplerFixups.Count,
            propertyBufferOffset = propertyBufferOffset,
            textureFixupOffset = textureFixupOffset,
            samplerFixupOffset = samplerFixupOffset,
            rtAlphaMask = rtAlphaMask
        };

        var headerSpan = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1));
        dst.Write(headerSpan);
        dst.Write(propertyBytes);

        if (fixups.Count > 0)
        {
            var fixupSpan = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(fixups));
            dst.Write(fixupSpan);
        }

        if (samplerFixups.Count > 0)
        {
            var samplerSpan = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(samplerFixups));
            dst.Write(samplerSpan);
        }
    }
}

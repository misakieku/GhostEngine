using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Generator.Templates;

namespace Ghost.DSL.ShaderCompiler.Templates;

internal sealed class LitTemplate : IShaderTemplate
{
    public const string TEMPLATE_NAME = "Lit";

    public string Name => TEMPLATE_NAME;

    public string CommonTemplateFile => "Lit/Lit_Common.template.hlsl";

    public IReadOnlyList<TemplatePropertyDef> BaseProperties => BuiltInTemplateProperties.Lit;

    private static readonly List<TemplatePassDef> s_passes = new()
    {
        new TemplatePassDef
        {
            name = "Visibility",
            semantic = PassSemantic.Visibility,
            strategy = "ALPHA_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.None
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/Visibility.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/Visibility.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "Shadow",
            semantic = PassSemantic.Shadow,
            strategy = "ALPHA_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.None
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/Shadow.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/Shadow.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "VsmShadow",
            semantic = PassSemantic.VsmShadow,
            strategy = "ALPHA_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.None
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/VsmShadow.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/VsmShadow.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "DeferredTexturing",
            semantic = PassSemantic.DeferredTexturing,
            strategy = "DEFERREDTEXTURING_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Back,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/DeferTexturing.template.hlsl", entryPoint = "CSMain", stage = ShaderStage.ComputeShader }
            }
        },
        new TemplatePassDef
        {
            name = "RisResolveShading",
            semantic = PassSemantic.RisResolveShading,
            strategy = "DEFERREDLIGHTING_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Back,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Lit/Lit_RisResolveShading.template.hlsl", entryPoint = "CSMain", stage = ShaderStage.ComputeShader },
            }
        },
        new TemplatePassDef
        {
            name = "DeferredLighting",
            semantic = PassSemantic.DeferredLighting,
            strategy = "DEFERREDLIGHTING_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Back,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Lit/Lit_DeferredLighting.template.hlsl", entryPoint = "CSMain", stage = ShaderStage.ComputeShader },
            },
            keywordGroups = new()
            {
                new KeywordGroupDef
                {
                    Name = "DIRECTLIGHTING_MODE",
                    Keywords = new[] { "_DIRECTLIGHTING_STANDARD", "_DIRECTLIGHTING_STOCHASTIC" }
                },
                new KeywordGroupDef
                {
                    Name = "SHADOW_MODE",
                    Keywords = new[] { "_SHADOW_SHADOWMAP_LOW", "_SHADOW_SHADOWMAP_HIGH", "_SHADOW_RAYTRACED", "_SHADOW_VIRTUALSHADOWMAP" }
                },
                new KeywordDef
                {
                    Name = "ColoredShadow",
                    Keyword = "COLORED_SHADOW"
                }
            }
        },
        new TemplatePassDef
        {
            name = "TransparentShadow",
            semantic = PassSemantic.TransparentShadow,
            strategy = "TRANSPARENCY_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.Disabled,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.PureAdditive,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/TransparentShadow.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/TransparentShadow.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "TransparentPrepass",
            semantic = PassSemantic.TransparentPrepass,
            strategy = "TRANSPARENCY_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.GreaterEqual,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.None
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/TransparentPrepass.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/TransparentPrepass.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "TransparentPicking",
            semantic = PassSemantic.TransparentPicking,
            strategy = "TRANSPARENCY_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.GreaterEqual,
                zWrite = ZWrite.On,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/TransparentPicking.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/TransparentPicking.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "TransparentDepthPostpass",
            semantic = PassSemantic.TransparentDepthPostpass,
            strategy = "TRANSPARENCY_STRATEGY",
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.GreaterEqual,
                zWrite = ZWrite.On,
                cull = Cull.Off,
                blend = Blend.Opaque,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Common/TransparentDepthPostpass.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Common/TransparentDepthPostpass.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        },
        new TemplatePassDef
        {
            name = "TransparentForward",
            semantic = PassSemantic.TransparentForward,
            strategies = new List<string> { "TRANSPARENCY_STRATEGY", "DEFERREDTEXTURING_STRATEGY", "DEFERREDLIGHTING_STRATEGY" },
            pipeline = new PipelineSemantic
            {
                zTest = ZTest.GreaterEqual,
                zWrite = ZWrite.Off,
                cull = Cull.Off,
                blend = Blend.PureAdditive,
                colorMask = ColorWriteMask.All
            },
            stages = new List<TemplateStage>
            {
                new() { templateFile = "Lit/Lit_TransparentForward.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Lit/Lit_TransparentForward.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            },
            // Option A 2D colored shadow skips TransparentForward to avoid front-surface self-darkening on glass receivers.
            keywordGroups = new()
            {
                new KeywordGroupDef
                {
                    Name = "SHADOW_MODE",
                    Keywords = new[] { "_SHADOW_SHADOWMAP_LOW", "_SHADOW_SHADOWMAP_HIGH", "_SHADOW_RAYTRACED", "_SHADOW_VIRTUALSHADOWMAP" }
                }
            }
        }
    };

    public IReadOnlyList<TemplatePassDef> Passes => s_passes;

    private static readonly string[] s_defines = Array.Empty<string>();
    public IReadOnlyList<string> Defines => s_defines;
}

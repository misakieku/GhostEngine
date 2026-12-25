using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Generator.Templates;

namespace Ghost.DSL.ShaderCompiler.Templates;

internal sealed class UnlitTemplate : IShaderTemplate
{
    public const string TEMPLATE_NAME = "Unlit";

    public string Name => TEMPLATE_NAME;

    public string CommonTemplateFile => "Unlit/Unlit_Common.template.hlsl";

    public IReadOnlyList<TemplatePropertyDef> BaseProperties => BuiltInTemplateProperties.Unlit;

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
                new() { templateFile = "Common/DeferTexturing.template.hlsl", entryPoint = "CSMain", stage = ShaderStage.ComputeShader },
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
            strategies = new List<string> { "TRANSPARENCY_STRATEGY", "DEFERREDTEXTURING_STRATEGY" },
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
                new() { templateFile = "Unlit/Unlit_TransparentForward.template.hlsl", entryPoint = "MSMain", stage = ShaderStage.MeshShader },
                new() { templateFile = "Unlit/Unlit_TransparentForward.template.hlsl", entryPoint = "PSMain", stage = ShaderStage.PixelShader },
            }
        }
    };

    public IReadOnlyList<TemplatePassDef> Passes => s_passes;

    private static readonly string[] s_defines = Array.Empty<string>();
    public IReadOnlyList<string> Defines => s_defines;
}

/// <summary>
/// Registry of built-in templates. User-defined templates are not allowed:
/// all templates ship with the engine so it knows exactly how to render each shader.
/// </summary>
public static class TemplateRegistry
{
    private static readonly Dictionary<string, IShaderTemplate> s_templates = new(StringComparer.Ordinal)
    {
        [UnlitTemplate.TEMPLATE_NAME] = new UnlitTemplate(),
        [LitTemplate.TEMPLATE_NAME] = new LitTemplate(),
    };

    public static Result<IShaderTemplate> GetTemplate(string name)
    {
        if (s_templates.TryGetValue(name, out var template))
        {
            return Result.Success(template);
        }

        return Result.Failure<IShaderTemplate>($"Unknown shader template '{name}'.");
    }

    public static bool HasTemplate(string name)
    {
        return s_templates.ContainsKey(name);
    }
}

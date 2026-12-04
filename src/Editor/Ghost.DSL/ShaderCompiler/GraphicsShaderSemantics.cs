using Ghost.Core.Graphics;

namespace Ghost.DSL.ShaderCompiler;

public enum PropertyScope
{
    Global,
    Local,
}

public struct ShaderEntryPoint
{
    public string? entry;
    public string? shaderPath;

    public readonly bool IsCreated => !string.IsNullOrEmpty(entry) && !string.IsNullOrEmpty(shaderPath);
}

public class PipelineSemantic
{
    public ZTest? zTest;
    public ZWrite? zWrite;
    public Cull? cull;
    public Blend? blend;
    public ColorWriteMask? colorMask;
}

public sealed class PropertyAttributeSemantic
{
    public string name = string.Empty;
    public List<string> arguments = new List<string>();
}

public class PropertySemantic
{
    public string type = string.Empty;
    public string name = string.Empty;
    public string? defaultValue;
    public List<PropertyAttributeSemantic> attributes = new List<PropertyAttributeSemantic>();
}

public class ShaderPassSemantic
{
    public string name = string.Empty;
    public ShaderEntryPoint amplificationShader;
    public ShaderEntryPoint meshShader;
    public ShaderEntryPoint pixelShader;
    public string? hlsl;
    public List<string>? defines;
    public List<string>? includes;
    public PipelineSemantic? localPipeline;
    public List<IKeywordDef> keywordGroups = new();
}

public class GraphicsShaderSemantics
{
    public string name = string.Empty;
    public string? templateName;
    public uint shadingModelId;
    public string? hlsl;
    public List<PropertySemantic> properties = new List<PropertySemantic>();
    public List<string> includes = new List<string>();
    public PipelineSemantic? pipeline;
    public List<IKeywordDef> keywordGroups = new();
    public List<ShaderPassSemantic> passes = new List<ShaderPassSemantic>();
    public Dictionary<string, StrategySemantic> strategies = new(StringComparer.OrdinalIgnoreCase);
}

public class StrategySemantic
{
    public string slotName = string.Empty;
    public string typeName = string.Empty;
    public string? filePath;
    public string? hlsl;
}

public class ComputeShaderSemantics
{
    public string name = string.Empty;
    public string? hlsl;
    public List<PropertySemantic> properties = new List<PropertySemantic>();
    public List<string> defines = new List<string>();
    public List<string> includes = new List<string>();
    public List<IKeywordDef> keywordGroups = new();
    public List<ShaderEntryPoint> entryPoints = new List<ShaderEntryPoint>();
}
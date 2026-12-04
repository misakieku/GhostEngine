using Ghost.Generator.Templates;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;

namespace Ghost.Generator
{
    [Generator]
    internal class ShaderPropertiesGenerator : IIncrementalGenerator
    {
        private sealed class PropertyModel
        {
            public string type = string.Empty;
            public string name = string.Empty;
            public string defaultValue = string.Empty;
            public bool isFromTemplate;
            public List<TemplatePropertyAttributeDef> attributes = new List<TemplatePropertyAttributeDef>();
        }

        private sealed class ParsedShader
        {
            public string shaderName = string.Empty;
            public string templateName = string.Empty;
            public List<PropertyModel> properties = new List<PropertyModel>();
        }

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var shaderFiles = context.AdditionalTextsProvider
                .Where(file => file.Path.EndsWith(".gshdr", StringComparison.OrdinalIgnoreCase) ||
                               file.Path.EndsWith(".gcomp", StringComparison.OrdinalIgnoreCase) ||
                               file.Path.EndsWith(".ggraph", StringComparison.OrdinalIgnoreCase))
                .Select((text, ct) =>
                {
                    var content = text.GetText(ct)?.ToString();
                    if (string.IsNullOrEmpty(content))
                    {
                        return null;
                    }

                    return ParseShaderProperties(content!);
                })
                .Where(x => x != null)
                .Collect();

            context.RegisterSourceOutput(shaderFiles, GenerateShaderPropertyStructs);
        }

        private static ParsedShader? ParseShaderProperties(string content)
        {
            var cleanText = StripCommentsPreservingStrings(content);

            var shaderDeclMatch = Regex.Match(cleanText, @"(?:shader|compute)\s+""([^""]+)""(?:\s*:\s*""([^""]+)"")?");
            if (!shaderDeclMatch.Success)
            {
                return null;
            }

            var shader = new ParsedShader
            {
                shaderName = shaderDeclMatch.Groups[1].Value,
                templateName = shaderDeclMatch.Groups[2].Success ? shaderDeclMatch.Groups[2].Value : string.Empty
            };

            if (TryExtractPropertiesBlock(cleanText, out var propsBlock))
            {
                ParsePropertyStatements(propsBlock, shader.properties);
            }

            return shader;
        }

        private static string StripCommentsPreservingStrings(string text)
        {
            var sb = new StringBuilder(text.Length);
            var inString = false;
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        sb.Append(text[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }

                    i++;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    sb.Append(c);
                    i++;
                    continue;
                }

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    i += 2;
                    while (i < text.Length && text[i] != '\n' && text[i] != '\r')
                    {
                        i++;
                    }
                    continue;
                }

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                    {
                        i++;
                    }
                    i = Math.Min(text.Length, i + 2);
                    continue;
                }

                sb.Append(c);
                i++;
            }

            return sb.ToString();
        }

        private static bool TryExtractPropertiesBlock(string text, out string blockContent)
        {
            var match = Regex.Match(text, @"\bproperties\s*\{");
            if (!match.Success)
            {
                blockContent = string.Empty;
                return false;
            }

            var openBrace = match.Index + match.Length - 1;
            var depth = 0;
            var inString = false;
            for (var i = openBrace; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        i++;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    continue;
                }

                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        blockContent = text.Substring(openBrace + 1, i - openBrace - 1);
                        return true;
                    }
                }
            }

            blockContent = string.Empty;
            return false;
        }

        private static void ParsePropertyStatements(string propsBlock, List<PropertyModel> output)
        {
            var stmtStart = 0;
            var inString = false;
            for (var i = 0; i < propsBlock.Length; i++)
            {
                var c = propsBlock[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < propsBlock.Length)
                    {
                        i++;
                        continue;
                    }

                    if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    continue;
                }

                if (c == ';')
                {
                    var stmt = propsBlock.Substring(stmtStart, i - stmtStart).Trim();
                    stmtStart = i + 1;
                    if (!string.IsNullOrEmpty(stmt) && TryParseSinglePropertyStatement(stmt, out var model))
                    {
                        output.Add(model);
                    }
                }
            }
        }

        private static bool TryParseSinglePropertyStatement(string stmt, out PropertyModel model)
        {
            model = new PropertyModel();
            var idx = 0;
            var attrs = new List<TemplatePropertyAttributeDef>();

            while (idx < stmt.Length)
            {
                while (idx < stmt.Length && char.IsWhiteSpace(stmt[idx]))
                {
                    idx++;
                }

                if (idx >= stmt.Length || stmt[idx] != '[')
                {
                    break;
                }

                var closeIdx = FindMatchingBracket(stmt, idx);
                if (closeIdx < 0)
                {
                    return false;
                }

                var attrBody = stmt.Substring(idx + 1, closeIdx - idx - 1);
                var specs = SplitTopLevelComma(attrBody);
                var parsed = BuiltInTemplateProperties.ParseAttributeSpecs(specs);
                attrs.AddRange(parsed);
                idx = closeIdx + 1;
            }

            var declPart = stmt.Substring(idx).Trim();
            if (string.IsNullOrEmpty(declPart))
            {
                return false;
            }

            var eqIdx = FindTopLevelEquals(declPart);
            var lhs = (eqIdx >= 0 ? declPart.Substring(0, eqIdx) : declPart).Trim();
            var rhs = eqIdx >= 0 ? declPart.Substring(eqIdx + 1).Trim() : string.Empty;

            var parts = Regex.Match(lhs, @"^([a-zA-Z0-9_]+)\s+([a-zA-Z0-9_]+)$");
            if (!parts.Success)
            {
                return false;
            }

            model.type = parts.Groups[1].Value;
            model.name = parts.Groups[2].Value;
            model.defaultValue = rhs;
            model.isFromTemplate = false;
            model.attributes = attrs;
            return true;
        }

        private static int FindMatchingBracket(string text, int openIndex)
        {
            var depth = 0;
            var inString = false;
            for (var i = openIndex; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        i++;
                        continue;
                    }
                    if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                }
                else if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        private static int FindTopLevelEquals(string text)
        {
            var inString = false;
            var parenDepth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        i++;
                        continue;
                    }
                    if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                }
                else if (c == '(')
                {
                    parenDepth++;
                }
                else if (c == ')')
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (c == '=' && parenDepth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        private static string[] SplitTopLevelComma(string text)
        {
            var items = new List<string>();
            var sb = new StringBuilder();
            var inString = false;
            var parenDepth = 0;

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < text.Length)
                    {
                        sb.Append(text[i + 1]);
                        i++;
                        continue;
                    }
                    if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    sb.Append(c);
                }
                else if (c == '(')
                {
                    parenDepth++;
                    sb.Append(c);
                }
                else if (c == ')')
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                    sb.Append(c);
                }
                else if (c == ',' && parenDepth == 0)
                {
                    var s = sb.ToString().Trim();
                    if (s.Length > 0)
                    {
                        items.Add(s);
                    }
                    sb.Clear();
                }
                else
                {
                    sb.Append(c);
                }
            }

            var tail = sb.ToString().Trim();
            if (tail.Length > 0)
            {
                items.Add(tail);
            }

            return items.ToArray();
        }

        private static void GenerateShaderPropertyStructs(SourceProductionContext context, ImmutableArray<ParsedShader?> shaders)
        {
            if (shaders.IsDefaultOrEmpty)
            {
                return;
            }

            foreach (var shader in shaders)
            {
                if (shader == null || string.IsNullOrEmpty(shader.shaderName))
                {
                    continue;
                }

                var structName = SanitizeToIdentifier(shader.shaderName);
                var allProperties = new List<PropertyModel>();

                // Template base properties from BuiltInTemplateProperties
                if (!string.IsNullOrEmpty(shader.templateName) &&
                    BuiltInTemplateProperties.TryGetBaseProperties(shader.templateName, out var baseProps))
                {
                    foreach (var prop in baseProps)
                    {
                        allProperties.Add(new PropertyModel
                        {
                            type = prop.type,
                            name = prop.name,
                            defaultValue = prop.defaultValue ?? string.Empty,
                            isFromTemplate = true,
                            attributes = prop.attributes != null ? new List<TemplatePropertyAttributeDef>(prop.attributes) : new List<TemplatePropertyAttributeDef>()
                        });
                    }
                }

                // Custom properties declared in shader (deduplicating against template base properties)
                foreach (var prop in shader.properties)
                {
                    var isDuplicate = allProperties.Any(p => string.Equals(p.name, prop.name, StringComparison.OrdinalIgnoreCase));
                    if (!isDuplicate)
                    {
                        allProperties.Add(prop);
                    }
                }

                if (allProperties.Count == 0)
                {
                    continue;
                }

                // Generate field code with initializers and explicit offsets
                // Template shaders use raw ByteAddressBuffer layout (packed at 4-byte boundaries);
                // non-template shaders use HLSL cbuffer register packing rules.
                var fieldsSb = new StringBuilder();
                var inCustomSection = false;

                var isTemplateShader = !string.IsNullOrEmpty(shader.templateName);
                var registerIndex = 0;
                var byteOffsetInRegister = 0;
                var currentRawOffset = 0;

                for (var i = 0; i < allProperties.Count; i++)
                {
                    var prop = allProperties[i];
                    var csType = MapHlslTypeToCSharp(prop.type);
                    var fieldOffset = isTemplateShader
                        ? ComputeRawFieldOffset(prop.type, ref currentRawOffset)
                        : ComputeFieldOffset(prop.type, ref registerIndex, ref byteOffsetInRegister);

                    if (i == 0 && prop.isFromTemplate)
                    {
                        fieldsSb.AppendLine($"        // --- Base properties from template: {shader.templateName} ---");
                    }
                    else if (!prop.isFromTemplate && !inCustomSection)
                    {
                        inCustomSection = true;
                        if (i > 0)
                        {
                            fieldsSb.AppendLine();
                        }
                        fieldsSb.AppendLine($"        // --- Custom properties from shader: {shader.shaderName} ---");
                    }

                    var defVal = FormatDefaultValueToCSharp(prop.type, csType, prop.defaultValue);
                    for (var a = 0; a < prop.attributes.Count; a++)
                    {
                        var attrLine = FormatAttributeToCSharp(prop.attributes[a]);
                        if (!string.IsNullOrEmpty(attrLine))
                        {
                            fieldsSb.AppendLine($"        {attrLine}");
                        }
                    }

                    fieldsSb.AppendLine($"        [FieldOffset({fieldOffset})]");
                    if (!string.IsNullOrEmpty(defVal))
                    {
                        fieldsSb.AppendLine($"        public {csType} {prop.name} = {defVal};");
                    }
                    else
                    {
                        fieldsSb.AppendLine($"        public {csType} {prop.name};");
                    }
                }

                var fieldsCode = fieldsSb.ToString().TrimEnd();

                var templateConstCode = string.IsNullOrEmpty(shader.templateName)
                    ? string.Empty
                    : $"\n        public const string TEMPLATE_NAME = \"{shader.templateName}\";";

                // Emit formatted C# struct using multiline raw string literal
                var code = $$"""
// <auto-generated/>
#nullable enable
using System.Runtime.InteropServices;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.ShaderProperties
{
    [StructLayout(LayoutKind.Explicit, Pack = 4)]
    public partial struct {{structName}}()
    {
{{fieldsCode}}

        public const string SHADER_NAME = "{{shader.shaderName}}";{{templateConstCode}}
    }
}
""";

                context.AddSource($"{structName}.g.cs", SourceText.From(code, Encoding.UTF8));
            }
        }

        private static string FormatAttributeToCSharp(TemplatePropertyAttributeDef attr)
        {
            if (string.IsNullOrWhiteSpace(attr.name))
            {
                return string.Empty;
            }

            var name = attr.name.Trim();
            if (name.EndsWith("Attribute", StringComparison.Ordinal) && name.Length > "Attribute".Length)
            {
                name = name.Substring(0, name.Length - "Attribute".Length);
            }

            switch (name.ToLowerInvariant())
            {
                case "color":
                    return attr.arguments.Length == 0
                        ? "[global::Ghost.Core.Color]"
                        : $"[global::Ghost.Core.Color({FormatBoolArg(attr.arguments[0])})]";

                case "hdrcolor":
                case "hdr_color":
                    return attr.arguments.Length == 0
                        ? "[global::Ghost.Core.HDRColor]"
                        : $"[global::Ghost.Core.HDRColor({FormatBoolArg(attr.arguments[0])})]";

                case "slider":
                    return attr.arguments.Length >= 2
                        ? $"[global::Ghost.Core.Slider({FormatDoubleArg(attr.arguments[0])}, {FormatDoubleArg(attr.arguments[1])})]"
                        : string.Empty;

                case "range":
                    return attr.arguments.Length >= 2
                        ? $"[global::Ghost.Core.Range({FormatDoubleArg(attr.arguments[0])}, {FormatDoubleArg(attr.arguments[1])})]"
                        : string.Empty;

                case "min":
                    return attr.arguments.Length >= 1
                        ? $"[global::Ghost.Core.Min({FormatDoubleArg(attr.arguments[0])})]"
                        : string.Empty;

                case "max":
                    return attr.arguments.Length >= 1
                        ? $"[global::Ghost.Core.Max({FormatDoubleArg(attr.arguments[0])})]"
                        : string.Empty;

                case "tooltip":
                    return attr.arguments.Length >= 1
                        ? $"[global::Ghost.Core.Tooltip({EnsureQuotedLiteral(attr.arguments[0])})]"
                        : string.Empty;

                case "hideininspector":
                    return "[global::Ghost.Core.HideInInspector]";

                case "readonlyininspector":
                    return "[global::Ghost.Core.ReadOnlyInInspector]";

                case "inspectorname":
                    return attr.arguments.Length >= 1
                        ? $"[global::Ghost.Core.InspectorName({EnsureQuotedLiteral(attr.arguments[0])})]"
                        : string.Empty;

                case "inspectorgroup":
                case "header":
                    return attr.arguments.Length >= 1
                        ? $"[global::Ghost.Core.InspectorGroup({EnsureQuotedLiteral(attr.arguments[0])})]"
                        : string.Empty;

                case "space":
                    return attr.arguments.Length == 0
                        ? "[global::Ghost.Core.Space]"
                        : $"[global::Ghost.Core.Space({FormatDoubleArg(attr.arguments[0])})]";

                case "multiline":
                    return attr.arguments.Length == 0
                        ? "[global::Ghost.Core.Multiline]"
                        : $"[global::Ghost.Core.Multiline({FormatIntArg(attr.arguments[0])})]";

                case "delayed":
                    return "[global::Ghost.Core.Delayed]";

                case "toggle":
                    return attr.arguments.Length == 0
                        ? "[global::Ghost.Core.Toggle]"
                        : $"[global::Ghost.Core.Toggle({EnsureQuotedLiteral(attr.arguments[0])})]";

                case "enum":
                case "enumoptions":
                    if (attr.arguments.Length == 0)
                    {
                        return string.Empty;
                    }
                    return $"[global::Ghost.Core.EnumOptions({string.Join(", ", attr.arguments.Select(EnsureQuotedLiteral))})]";

                case "showwhen":
                    if (attr.arguments.Length < 2)
                    {
                        return string.Empty;
                    }
                    return $"[global::Ghost.Core.ShowWhen({EnsureQuotedLiteral(attr.arguments[0])}, {FormatObjectLiteral(attr.arguments[1])})]";

                default:
                    return string.Empty;
            }
        }

        private static string EnsureQuotedLiteral(string raw)
        {
            var t = raw.Trim();
            if (t.Length >= 2 && t.StartsWith("\"", StringComparison.Ordinal) && t.EndsWith("\"", StringComparison.Ordinal))
            {
                return t;
            }

            var escaped = t.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return $"\"{escaped}\"";
        }

        private static string FormatBoolArg(string raw)
        {
            var t = raw.Trim();
            if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase))
            {
                return "true";
            }
            if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase))
            {
                return "false";
            }
            return t;
        }

        private static string FormatDoubleArg(string raw)
        {
            var t = raw.Trim();
            if (t.EndsWith("f", StringComparison.OrdinalIgnoreCase))
            {
                t = t.Substring(0, t.Length - 1);
            }
            if (!t.Contains(".") && !t.Contains("e") && !t.Contains("E"))
            {
                t += ".0";
            }
            return t;
        }

        private static string FormatIntArg(string raw)
        {
            var t = raw.Trim();
            return int.TryParse(t, out var val) ? val.ToString() : "3";
        }

        private static string FormatObjectLiteral(string raw)
        {
            var t = raw.Trim();
            if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase))
            {
                return "true";
            }
            if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase))
            {
                return "false";
            }
            if (t.Length >= 2 && t.StartsWith("\"", StringComparison.Ordinal) && t.EndsWith("\"", StringComparison.Ordinal))
            {
                return t;
            }
            if (double.TryParse(t.TrimEnd('f', 'F'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                if (t.Contains("."))
                {
                    return t.EndsWith("f", StringComparison.OrdinalIgnoreCase) ? t : t + "f";
                }
                return t;
            }
            return EnsureQuotedLiteral(t);
        }

        private static int GetRawHlslTypeSize(string hlslType)
        {
            return hlslType.Trim().ToLowerInvariant() switch
            {
                "float" or "int" or "uint" or "bool" => 4,
                "float2" or "int2" or "uint2" or "bool2" => 8,
                "float3" or "int3" or "uint3" or "bool3" => 12,
                "float4" or "int4" or "uint4" or "bool4" or "quaternion" => 16,

                "float4x4" or "matrix4x4" => 64,
                "float3x4" => 48,
                "float4x3" => 48,
                "float3x3" => 36,
                "float2x2" => 16,
                "int2x4" => 32,

                "texture2d" or "texture3d" or "texturecube" or "texture2darray" or "texturecubearray"
                    or "samplerstate" or "sampler" or "byte_address_buffer" or "struct_buffer" or "structured_buffer"
                    or "texture2dhandle" or "texture3dhandle" or "bufferhandle" => 4,

                _ => 4,
            };
        }

        private static int ComputeRawFieldOffset(string hlslType, ref int currentOffset)
        {
            var offset = currentOffset;
            currentOffset += GetRawHlslTypeSize(hlslType);
            return offset;
        }

        private static int GetHlslTypeSize(string hlslType)
        {
            return hlslType.Trim().ToLowerInvariant() switch
            {
                "float" or "int" or "uint" or "bool" => 4,
                "float2" or "int2" or "uint2" or "bool2" => 8,
                "float3" or "int3" or "uint3" or "bool3" => 12,
                "float4" or "int4" or "uint4" or "bool4" or "quaternion" => 16,

                "float4x4" or "matrix4x4" => 64,
                "float3x4" => 48,
                "float4x3" => 64,
                "float3x3" => 48,
                "float2x2" => 32,
                "int2x4" => 32,

                "texture2d" or "texture3d" or "texturecube" or "texture2darray" or "texturecubearray"
                    or "samplerstate" or "sampler" or "byte_address_buffer" or "struct_buffer" or "structured_buffer"
                    or "texture2dhandle" or "texture3dhandle" or "bufferhandle" => 4,

                _ => 4,
            };
        }

        private static int ComputeFieldOffset(string hlslType, ref int registerIndex, ref int byteOffsetInRegister)
        {
            var typeSize = GetHlslTypeSize(hlslType);

            // Matrix types start on 16-byte boundary and take full 16-byte registers per row/column
            if (typeSize > 16)
            {
                if (byteOffsetInRegister > 0)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }

                var offset = registerIndex * 16;
                registerIndex += typeSize / 16;
                byteOffsetInRegister = 0;
                return offset;
            }

            // 16-byte vector must start on 16-byte boundary
            if (typeSize == 16)
            {
                if (byteOffsetInRegister > 0)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }

                var offset = registerIndex * 16;
                registerIndex++;
                byteOffsetInRegister = 0;
                return offset;
            }

            // 12-byte vector (float3) fits only if byteOffsetInRegister <= 4
            if (typeSize == 12)
            {
                if (byteOffsetInRegister > 4)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }

                var offset = registerIndex * 16 + byteOffsetInRegister;
                byteOffsetInRegister += 12;
                if (byteOffsetInRegister == 16)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }
                return offset;
            }

            // 8-byte vector (float2) fits only if byteOffsetInRegister <= 8
            if (typeSize == 8)
            {
                if (byteOffsetInRegister > 8)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }

                var offset = registerIndex * 16 + byteOffsetInRegister;
                byteOffsetInRegister += 8;
                if (byteOffsetInRegister == 16)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }
                return offset;
            }

            // 4-byte scalar (float, int, uint, bool, handle) fits in any slot in current register
            {
                var offset = registerIndex * 16 + byteOffsetInRegister;
                byteOffsetInRegister += 4;
                if (byteOffsetInRegister == 16)
                {
                    registerIndex++;
                    byteOffsetInRegister = 0;
                }
                return offset;
            }
        }

        private static string MapHlslTypeToCSharp(string hlslType)
        {
            return hlslType.Trim().ToLowerInvariant() switch
            {
                "float" => "float",
                "float2" => "float2",
                "float3" => "float3",
                "float4" => "float4",

                "int" => "int",
                "int2" => "int2",
                "int3" => "int3",
                "int4" => "int4",

                "uint" => "uint",
                "uint2" => "uint2",
                "uint3" => "uint3",
                "uint4" => "uint4",

                "bool" => "uint",
                "bool2" => "uint2",
                "bool3" => "uint3",
                "bool4" => "uint4",

                "float2x2" => "float2x2",
                "float3x3" => "float3x3",
                "float4x4" or "matrix4x4" => "float4x4",
                "float4x3" => "float4x3",
                "float3x4" => "float3x4",
                "int2x4" => "int2x4",

                "texture2d" or "texture3d" or "texturecube" or "texture2darray" or "texturecubearray"
                    or "samplerstate" or "sampler" or "byte_address_buffer" or "struct_buffer" or "structured_buffer"
                    or "texture2dhandle" or "texture3dhandle" or "bufferhandle" => "uint",

                _ => hlslType,
            };
        }

        private static string FormatDefaultValueToCSharp(string hlslType, string csType, string defaultValue)
        {
            if (string.IsNullOrWhiteSpace(defaultValue))
            {
                return string.Empty;
            }

            defaultValue = defaultValue.Trim();
            var hlslLower = hlslType.Trim().ToLowerInvariant();

            if (hlslLower == "bool")
            {
                if (bool.TryParse(defaultValue, out var bVal))
                {
                    return bVal ? "1u" : "0u";
                }
                return defaultValue.Equals("1") ? "1u" : "0u";
            }

            switch (csType)
            {
                case "uint":
                    if (defaultValue.EndsWith("u", StringComparison.OrdinalIgnoreCase))
                    {
                        return defaultValue;
                    }
                    return defaultValue + "u";

                case "int":
                    return defaultValue;

                case "float":
                    if (!defaultValue.EndsWith("f", StringComparison.OrdinalIgnoreCase) &&
                        !defaultValue.EndsWith("F", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!defaultValue.Contains("."))
                        {
                            return defaultValue + ".0f";
                        }
                        return defaultValue + "f";
                    }
                    return defaultValue;

                case "float2" or "float3" or "float4" or "uint2" or "uint3" or "uint4" or "int2" or "int3" or "int4":
                    var parenStart = defaultValue.IndexOf('(');
                    var parenEnd = defaultValue.LastIndexOf(')');
                    if (parenStart >= 0 && parenEnd > parenStart)
                    {
                        var innerArgs = defaultValue.Substring(parenStart + 1, parenEnd - parenStart - 1);
                        var args = innerArgs.Split(',');
                        var formattedArgs = args.Select(a =>
                        {
                            a = a.Trim();
                            if (csType.StartsWith("float") &&
                                !a.EndsWith("f", StringComparison.OrdinalIgnoreCase) &&
                                !a.EndsWith("F", StringComparison.OrdinalIgnoreCase))
                            {
                                return a.Contains(".") ? a + "f" : a + ".0f";
                            }
                            if (csType.StartsWith("uint") && !a.EndsWith("u", StringComparison.OrdinalIgnoreCase))
                            {
                                return a + "u";
                            }
                            return a;
                        });
                        return $"new {csType}({string.Join(", ", formattedArgs)})";
                    }
                    return $"new {csType}()";

                default:
                    return defaultValue;
            }
        }

        private static string SanitizeToIdentifier(string shaderName)
        {
            var parts = shaderName.Split(new[] { '/', '\\', '.', ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                if (part.Length > 0)
                {
                    sb.Append(char.ToUpperInvariant(part[0]));
                    if (part.Length > 1)
                    {
                        sb.Append(part.Substring(1));
                    }
                }
            }

            var result = sb.ToString();
            if (!result.EndsWith("ShaderProperties", StringComparison.OrdinalIgnoreCase) &&
                !result.EndsWith("Properties", StringComparison.OrdinalIgnoreCase))
            {
                result += "ShaderProperties";
            }

            return result;
        }
    }
}

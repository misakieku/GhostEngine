using System.Text;

namespace Ghost.Generator.Templates
{
    public sealed class TemplatePropertyAttributeDef
    {
        public string name;
        public string[] arguments;

        public TemplatePropertyAttributeDef(string name, params string[] arguments)
        {
            this.name = name;
            this.arguments = arguments ?? Array.Empty<string>();
        }
    }

    public sealed class TemplatePropertyDef
    {
        public string type;
        public string name;
        public string? defaultValue;
        public TemplatePropertyAttributeDef[] attributes;

        public TemplatePropertyDef(string type, string name, string? defaultValue = null, params string[] attributeSpecs)
        {
            this.type = type;
            this.name = name;
            this.defaultValue = defaultValue;
            attributes = BuiltInTemplateProperties.ParseAttributeSpecs(attributeSpecs);
        }
    }

    public static class BuiltInTemplateProperties
    {
        public static readonly TemplatePropertyDef[] Lit = new[]
        {
            new TemplatePropertyDef("float4", "doubleSidedConstants", "float4(1.0, 1.0, 1.0, 0.0)"),
            new TemplatePropertyDef("uint", "surfaceType", "0", "Enum(\"Opaque\", \"Alpha Clip\", \"Transparent\", \"Transparent Depth\")"),
            new TemplatePropertyDef("float", "alphaClipThreshold", "0.5", "Slider(0.0, 1.0)", "ShowWhen(\"surfaceType\", 1)"),
            new TemplatePropertyDef("uint", "materialFeatureMask", "0"),
            new TemplatePropertyDef("bool", "chromaticTransmittance", "false", "ShowWhen(\"surfaceType\", 2)"),
        };

        public static readonly TemplatePropertyDef[] Unlit = new[]
        {
            new TemplatePropertyDef("float4", "doubleSidedConstants", "float4(1.0, 1.0, 1.0, 0.0)"),
            new TemplatePropertyDef("uint", "surfaceType", "0", "Enum(\"Opaque\", \"Alpha Clip\", \"Transparent\", \"Transparent Depth\")"),
            new TemplatePropertyDef("float", "alphaClipThreshold", "0.5", "Slider(0.0, 1.0)", "ShowWhen(\"surfaceType\", 1)"),
            new TemplatePropertyDef("uint", "materialFeatureMask", "0"),
            new TemplatePropertyDef("bool", "chromaticTransmittance", "false", "ShowWhen(\"surfaceType\", 2)"),
        };

        public static readonly TemplatePropertyDef[] Sky = new[]
        {
            new TemplatePropertyDef("float4", "skyTint", "float4(1.0, 1.0, 1.0, 1.0)", "Color"),
            new TemplatePropertyDef("float", "exposure", "1.0", "Min(0.0)"),
        };

        public static readonly TemplatePropertyDef[] UI = new[]
        {
            new TemplatePropertyDef("float4", "color", "float4(1.0, 1.0, 1.0, 1.0)", "Color"),
            new TemplatePropertyDef("uint", "mainTex", "0"),
        };

        public static TemplatePropertyAttributeDef[] ParseAttributeSpecs(string[]? specs)
        {
            if (specs == null || specs.Length == 0)
            {
                return Array.Empty<TemplatePropertyAttributeDef>();
            }

            var list = new List<TemplatePropertyAttributeDef>(specs.Length);
            for (var i = 0; i < specs.Length; i++)
            {
                var spec = specs[i];
                if (string.IsNullOrWhiteSpace(spec))
                {
                    continue;
                }

                var trimmed = spec.Trim();
                var parenIdx = trimmed.IndexOf('(');
                if (parenIdx < 0)
                {
                    list.Add(new TemplatePropertyAttributeDef(trimmed));
                    continue;
                }

                var attrName = trimmed.Substring(0, parenIdx).Trim();
                var closeIdx = trimmed.LastIndexOf(')');
                if (closeIdx <= parenIdx)
                {
                    list.Add(new TemplatePropertyAttributeDef(attrName));
                    continue;
                }

                var inner = trimmed.Substring(parenIdx + 1, closeIdx - parenIdx - 1);
                var args = SplitArguments(inner);
                list.Add(new TemplatePropertyAttributeDef(attrName, args));
            }

            return list.ToArray();
        }

        private static string[] SplitArguments(string inner)
        {
            if (string.IsNullOrWhiteSpace(inner))
            {
                return Array.Empty<string>();
            }

            var result = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;

            for (var i = 0; i < inner.Length; i++)
            {
                var ch = inner[i];
                if (ch == '"' && (i == 0 || inner[i - 1] != '\\'))
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }

                if (ch == ',' && !inQuotes)
                {
                    var item = sb.ToString().Trim();
                    if (item.Length > 0)
                    {
                        result.Add(item);
                    }
                    sb.Clear();
                    continue;
                }

                sb.Append(ch);
            }

            var last = sb.ToString().Trim();
            if (last.Length > 0)
            {
                result.Add(last);
            }

            return result.ToArray();
        }

        public static bool TryGetBaseProperties(string templateName, out TemplatePropertyDef[] properties)
        {
            if (string.Equals(templateName, "Lit", StringComparison.OrdinalIgnoreCase))
            {
                properties = Lit;
                return true;
            }

            if (string.Equals(templateName, "Unlit", StringComparison.OrdinalIgnoreCase))
            {
                properties = Unlit;
                return true;
            }

            if (string.Equals(templateName, "Sky", StringComparison.OrdinalIgnoreCase))
            {
                properties = Sky;
                return true;
            }

            if (string.Equals(templateName, "UI", StringComparison.OrdinalIgnoreCase))
            {
                properties = UI;
                return true;
            }

            properties = Array.Empty<TemplatePropertyDef>();
            return false;
        }
    }
}

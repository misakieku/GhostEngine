using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.DSL.ShaderCompiler;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace Ghost.Studio.Controls;

/// <summary>
/// Unified inspector metadata resolved from either C# member attributes or Shader DSL property attributes.
/// </summary>
internal sealed class InspectorPropertyMetadata
{
    public static readonly InspectorPropertyMetadata Empty = new InspectorPropertyMetadata();

    public bool IsColor { get; set; }
    public bool IsHdr { get; set; }
    public bool ShowAlpha { get; set; } = true;
    public double? Min { get; set; }
    public double? Max { get; set; }
    public bool HasSlider { get; set; }
    public string? Tooltip { get; set; }
    public double SpaceHeight { get; set; }
    public int MultilineLines { get; set; }
    public bool IsDelayed { get; set; }
    public bool IsToggle { get; set; }
    public string[]? EnumOptions { get; set; }
    public string? DisplayName { get; set; }
    public string? GroupName { get; set; }
    public bool IsReadOnly { get; set; }
    public bool HideInInspector { get; set; }
    public List<(string PropertyName, object? ExpectedValue)>? ShowWhenConditions { get; set; }

    public static InspectorPropertyMetadata FromMember(MemberInfo? member, Type valueType)
    {
        var meta = new InspectorPropertyMetadata();
        if (valueType == typeof(Color32) || valueType == typeof(Color128))
        {
            meta.IsColor = true;
            meta.ShowAlpha = true;
        }

        if (member == null)
        {
            return meta;
        }

        if (member.GetCustomAttribute<HideInInspectorAttribute>() != null)
        {
            meta.HideInInspector = true;
        }

        if (member.GetCustomAttribute<ReadOnlyInInspectorAttribute>() != null)
        {
            meta.IsReadOnly = true;
        }

        var nameAttr = member.GetCustomAttribute<InspectorNameAttribute>();
        if (nameAttr != null)
        {
            meta.DisplayName = nameAttr.Name;
        }

        var groupAttr = member.GetCustomAttribute<InspectorGroupAttribute>();
        if (groupAttr != null)
        {
            meta.GroupName = groupAttr.GroupName;
        }

        var tooltipAttr = member.GetCustomAttribute<TooltipAttribute>();
        if (tooltipAttr != null)
        {
            meta.Tooltip = tooltipAttr.Tooltip;
        }

        var spaceAttr = member.GetCustomAttribute<SpaceAttribute>();
        if (spaceAttr != null)
        {
            meta.SpaceHeight = spaceAttr.Height;
        }

        var multilineAttr = member.GetCustomAttribute<MultilineAttribute>();
        if (multilineAttr != null)
        {
            meta.MultilineLines = multilineAttr.Lines;
        }

        if (member.GetCustomAttribute<DelayedAttribute>() != null)
        {
            meta.IsDelayed = true;
        }

        if (member.GetCustomAttribute<ToggleAttribute>() != null)
        {
            meta.IsToggle = true;
        }

        var enumAttr = member.GetCustomAttribute<EnumOptionsAttribute>();
        if (enumAttr != null && enumAttr.Options.Length > 0)
        {
            meta.EnumOptions = enumAttr.Options;
        }

        var colorAttr = member.GetCustomAttribute<ColorAttribute>();
        if (colorAttr != null)
        {
            meta.IsColor = true;
            meta.ShowAlpha = colorAttr.ShowAlpha;
        }

        var hdrAttr = member.GetCustomAttribute<HDRColorAttribute>();
        if (hdrAttr != null)
        {
            meta.IsColor = true;
            meta.IsHdr = true;
            meta.ShowAlpha = hdrAttr.ShowAlpha;
        }

        var sliderAttr = member.GetCustomAttribute<SliderAttribute>();
        if (sliderAttr != null && sliderAttr.Max > sliderAttr.Min)
        {
            meta.HasSlider = true;
            meta.Min = sliderAttr.Min;
            meta.Max = sliderAttr.Max;
        }

        var minAttr = member.GetCustomAttribute<MinAttribute>();
        if (minAttr != null)
        {
            meta.Min = meta.Min.HasValue ? Math.Max(meta.Min.Value, minAttr.Min) : minAttr.Min;
        }

        var maxAttr = member.GetCustomAttribute<MaxAttribute>();
        if (maxAttr != null)
        {
            meta.Max = meta.Max.HasValue ? Math.Min(meta.Max.Value, maxAttr.Max) : maxAttr.Max;
        }

        foreach (var showWhen in member.GetCustomAttributes<ShowWhenAttribute>(inherit: true))
        {
            meta.ShowWhenConditions ??= new List<(string PropertyName, object? ExpectedValue)>();
            meta.ShowWhenConditions.Add((showWhen.PropertyName, showWhen.Value));
        }

        return meta;
    }

    public static InspectorPropertyMetadata FromShaderProperty(PropertySemantic prop)
    {
        if (prop.attributes == null || prop.attributes.Count == 0)
        {
            return Empty;
        }

        var meta = new InspectorPropertyMetadata();
        for (var i = 0; i < prop.attributes.Count; i++)
        {
            var attr = prop.attributes[i];
            if (string.IsNullOrWhiteSpace(attr.name))
            {
                continue;
            }

            var attrName = attr.name.Trim();
            if (attrName.EndsWith("Attribute", StringComparison.Ordinal) && attrName.Length > "Attribute".Length)
            {
                attrName = attrName.Substring(0, attrName.Length - "Attribute".Length);
            }

            switch (attrName.ToLowerInvariant())
            {
                case "color":
                    meta.IsColor = true;
                    if (attr.arguments.Count > 0 && TryParseBool(attr.arguments[0], out var showAlpha))
                    {
                        meta.ShowAlpha = showAlpha;
                    }
                    break;

                case "hdrcolor":
                case "hdr_color":
                    meta.IsColor = true;
                    meta.IsHdr = true;
                    if (attr.arguments.Count > 0 && TryParseBool(attr.arguments[0], out var hdrAlpha))
                    {
                        meta.ShowAlpha = hdrAlpha;
                    }
                    break;

                case "slider":
                case "range":
                    if (attr.arguments.Count >= 2 && TryParseDouble(attr.arguments[0], out var minV) && TryParseDouble(attr.arguments[1], out var maxV) && maxV > minV)
                    {
                        meta.HasSlider = true;
                        meta.Min = minV;
                        meta.Max = maxV;
                    }
                    break;

                case "min":
                    if (attr.arguments.Count >= 1 && TryParseDouble(attr.arguments[0], out var minBound))
                    {
                        meta.Min = meta.Min.HasValue ? Math.Max(meta.Min.Value, minBound) : minBound;
                    }
                    break;

                case "max":
                    if (attr.arguments.Count >= 1 && TryParseDouble(attr.arguments[0], out var maxBound))
                    {
                        meta.Max = meta.Max.HasValue ? Math.Min(meta.Max.Value, maxBound) : maxBound;
                    }
                    break;

                case "tooltip":
                    if (attr.arguments.Count >= 1)
                    {
                        meta.Tooltip = UnquoteString(attr.arguments[0]);
                    }
                    break;

                case "hideininspector":
                    meta.HideInInspector = true;
                    break;

                case "readonlyininspector":
                    meta.IsReadOnly = true;
                    break;

                case "inspectorname":
                    if (attr.arguments.Count >= 1)
                    {
                        meta.DisplayName = UnquoteString(attr.arguments[0]);
                    }
                    break;

                case "inspectorgroup":
                case "header":
                    if (attr.arguments.Count >= 1)
                    {
                        meta.GroupName = UnquoteString(attr.arguments[0]);
                    }
                    break;

                case "space":
                    meta.SpaceHeight = attr.arguments.Count >= 1 && TryParseDouble(attr.arguments[0], out var sp) ? Math.Max(0.0, sp) : 8.0;
                    break;

                case "multiline":
                    meta.MultilineLines = attr.arguments.Count >= 1 && int.TryParse(attr.arguments[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lines) ? Math.Max(2, lines) : 3;
                    break;

                case "delayed":
                    meta.IsDelayed = true;
                    break;

                case "toggle":
                    meta.IsToggle = true;
                    break;

                case "enum":
                case "enumoptions":
                    if (attr.arguments.Count > 0)
                    {
                        var opts = new string[attr.arguments.Count];
                        for (var k = 0; k < attr.arguments.Count; k++)
                        {
                            opts[k] = UnquoteString(attr.arguments[k]);
                        }
                        meta.EnumOptions = opts;
                    }
                    break;

                case "showwhen":
                    if (attr.arguments.Count >= 2)
                    {
                        meta.ShowWhenConditions ??= new List<(string PropertyName, object? ExpectedValue)>();
                        meta.ShowWhenConditions.Add((UnquoteString(attr.arguments[0]), ParseRawObject(attr.arguments[1])));
                    }
                    break;
            }
        }

        return meta;
    }

    public static bool EvaluateShowWhen(IReadOnlyList<(string PropertyName, object? ExpectedValue)>? conditions, Func<string, object?> valueLookup)
    {
        if (conditions == null || conditions.Count == 0)
        {
            return true;
        }

        for (var i = 0; i < conditions.Count; i++)
        {
            var (propName, expected) = conditions[i];
            var actual = valueLookup(propName);
            if (!ValuesMatch(actual, expected))
            {
                return false;
            }
        }

        return true;
    }

    public static bool ValuesMatch(object? actual, object? expected)
    {
        if (Equals(actual, expected))
        {
            return true;
        }

        if (actual == null || expected == null)
        {
            return false;
        }

        if (expected is bool expBool)
        {
            if (actual is bool actBool)
            {
                return actBool == expBool;
            }

            if (actual is IConvertible convBool)
            {
                try
                {
                    return (Math.Abs(convBool.ToDouble(CultureInfo.InvariantCulture)) > 0.5) == expBool;
                }
                catch
                {
                    return false;
                }
            }
        }

        if (actual is bool actB && expected is IConvertible expConvB)
        {
            try
            {
                return actB == (Math.Abs(expConvB.ToDouble(CultureInfo.InvariantCulture)) > 0.5);
            }
            catch
            {
                return false;
            }
        }

        if (actual.GetType().IsEnum)
        {
            if (expected is string enumName && string.Equals(actual.ToString(), enumName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (actual is IConvertible convA && expected is IConvertible convB && actual is not string && expected is not string)
        {
            try
            {
                return Math.Abs(convA.ToDouble(CultureInfo.InvariantCulture) - convB.ToDouble(CultureInfo.InvariantCulture)) < 1e-6;
            }
            catch
            {
                return false;
            }
        }

        return string.Equals(actual.ToString(), expected.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static string UnquoteString(string raw)
    {
        var t = raw.Trim();
        if (t.Length >= 2 && t.StartsWith('"') && t.EndsWith('"'))
        {
            return t.Substring(1, t.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return t;
    }

    private static bool TryParseBool(string raw, out bool val)
    {
        var t = raw.Trim();
        return bool.TryParse(t, out val);
    }

    private static bool TryParseDouble(string raw, out double val)
    {
        var t = raw.Trim();
        if (t.EndsWith("f", StringComparison.OrdinalIgnoreCase))
        {
            t = t.Substring(0, t.Length - 1);
        }

        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }

    private static object? ParseRawObject(string raw)
    {
        var t = raw.Trim();
        if (bool.TryParse(t, out var b))
        {
            return b;
        }

        if (t.Length >= 2 && t.StartsWith('"') && t.EndsWith('"'))
        {
            return UnquoteString(t);
        }

        if (TryParseDouble(t, out var d))
        {
            return d;
        }

        return t;
    }
}

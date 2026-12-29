using Ghost.Core;
using Ghost.Core.Graphics;
using Misaki.HighPerformance.Mathematics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Unified wrapper over a public writable property or public mutable field used by reflection-driven settings editors.
/// </summary>
public readonly struct SettingsMember
{
    public MemberInfo Info { get; }
    public string Name => Info.Name;
    public Type MemberType { get; }

    public SettingsMember(PropertyInfo property)
    {
        Info = property;
        MemberType = property.PropertyType;
    }

    public SettingsMember(FieldInfo field)
    {
        Info = field;
        MemberType = field.FieldType;
    }

    public object? GetValue(object target) => Info switch
    {
        PropertyInfo p => p.GetValue(target),
        FieldInfo f => f.GetValue(target),
        _ => null,
    };

    public void SetValue(object target, object? value)
    {
        if (Info is PropertyInfo p)
        {
            p.SetValue(target, value);
        }
        else if (Info is FieldInfo f)
        {
            f.SetValue(target, value);
        }
    }
}

/// <summary>
/// Reflection helpers for discovering, applying, diffing, and code-generating settings objects
/// (classes or structs with properties or fields, including <c>IRenderPipelineSettings</c>, <c>StreamingSettings</c>,
/// <c>PhysicsConfig</c>, <c>AudioConfig</c>, and <c>AnimationConfig</c>).
/// </summary>
public static class SettingsReflectionUtility
{
    public static IReadOnlyDictionary<string, JsonElement>? GetOverrides(IReadOnlyDictionary<string, Dictionary<string, JsonElement>>? settingsMap, Type settingsType)
    {
        var key = settingsType.FullName ?? settingsType.Name;
        return settingsMap != null && settingsMap.TryGetValue(key, out var section) ? section : null;
    }

    public static IReadOnlyDictionary<string, JsonElement>? GetOverrides(IReadOnlyDictionary<string, Dictionary<string, JsonElement>>? settingsMap, string typeFullName)
    {
        return settingsMap != null && settingsMap.TryGetValue(typeFullName, out var section) ? section : null;
    }

    public static void SetOverrides(Dictionary<string, Dictionary<string, JsonElement>> settingsMap, Type settingsType, Dictionary<string, JsonElement> overrides)
    {
        var key = settingsType.FullName ?? settingsType.Name;
        if (overrides.Count == 0)
        {
            settingsMap.Remove(key);
        }
        else
        {
            settingsMap[key] = overrides;
        }
    }

    public static object CreateDefaultInstance(Type settingsType)
    {
        var defaultProp = settingsType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static);
        if (defaultProp != null && defaultProp.CanRead && settingsType.IsAssignableFrom(defaultProp.PropertyType))
        {
            var val = defaultProp.GetValue(null);
            if (val != null)
            {
                return val;
            }
        }

        var defaultField = settingsType.GetField("Default", BindingFlags.Public | BindingFlags.Static);
        if (defaultField != null && settingsType.IsAssignableFrom(defaultField.FieldType))
        {
            var val = defaultField.GetValue(null);
            if (val != null)
            {
                return val;
            }
        }

        return Activator.CreateInstance(settingsType)
            ?? throw new InvalidOperationException($"Unable to create default instance of settings type '{settingsType.FullName}'.");
    }

    public static T CreateDefaultInstance<T>()
    {
        return (T)CreateDefaultInstance(typeof(T));
    }

    public static IReadOnlyList<Type> DiscoverTypesImplementing<TInterface>(IEnumerable<Assembly> assemblies)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<Type>();
        var targetInterface = typeof(TInterface);

        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = Array.FindAll(ex.Types, static t => t != null)!;
            }

            for (var i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if (!t.IsClass || t.IsAbstract || !t.IsPublic || !targetInterface.IsAssignableFrom(t) || t.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                var key = t.FullName ?? t.Name;
                if (seen.Add(key))
                {
                    results.Add(t);
                }
            }
        }

        results.Sort(static (a, b) => string.Compare(a.FullName, b.FullName, StringComparison.Ordinal));
        return results;
    }

    public static IReadOnlyList<SettingsMember> GetEditableMembers(Type settingsType)
    {
        var result = new List<SettingsMember>();

        var props = settingsType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        for (var i = 0; i < props.Length; i++)
        {
            var p = props[i];
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0 || p.GetCustomAttribute<HideInInspectorAttribute>() != null)
            {
                continue;
            }

            if (IsSupportedSettingType(p.PropertyType))
            {
                result.Add(new SettingsMember(p));
            }
        }

        var fields = settingsType.GetFields(BindingFlags.Public | BindingFlags.Instance);
        for (var i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (f.IsInitOnly || f.IsLiteral || f.GetCustomAttribute<HideInInspectorAttribute>() != null)
            {
                continue;
            }

            if (IsSupportedSettingType(f.FieldType))
            {
                result.Add(new SettingsMember(f));
            }
        }

        return result;
    }

    public static bool IsSupportedSettingType(Type type)
    {
        return type == typeof(bool)
            || type == typeof(int)
            || type == typeof(uint)
            || type == typeof(long)
            || type == typeof(ulong)
            || type == typeof(float)
            || type == typeof(double)
            || type == typeof(string)
            || type == typeof(float2)
            || type == typeof(float3)
            || type == typeof(float4)
            || type == typeof(Color32)
            || type == typeof(Color128)
            || type.IsEnum;
    }

    public static void ApplyOverrides(object target, IReadOnlyDictionary<string, JsonElement>? overrides)
    {
        if (overrides == null || overrides.Count == 0)
        {
            return;
        }

        var members = GetEditableMembers(target.GetType());

        // Apply bool members first so dependencies (e.g. EnableRayTracing before DirectLightingMode) succeed.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < members.Count; i++)
            {
                var m = members[i];
                var isBool = m.MemberType == typeof(bool);
                if ((pass == 0 && !isBool) || (pass == 1 && isBool))
                {
                    continue;
                }

                if (!overrides.TryGetValue(m.Name, out var element))
                {
                    continue;
                }

                if (TryDeserializeValue(element, m.MemberType, out var parsed))
                {
                    m.SetValue(target, parsed);
                }
            }
        }
    }

    public static Dictionary<string, JsonElement> ComputeOverrides(object current, object defaults)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var members = GetEditableMembers(current.GetType());
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var curVal = m.GetValue(current);
            var defVal = m.GetValue(defaults);
            if (!AreValuesEqual(curVal, defVal))
            {
                result[m.Name] = SerializeValue(curVal, m.MemberType);
            }
        }

        return result;
    }

    public static List<string> FormatCSharpInitializerLines(Type settingsType, IReadOnlyDictionary<string, JsonElement>? overrides, string indent)
    {
        var lines = new List<string>();
        if (overrides == null || overrides.Count == 0)
        {
            return lines;
        }

        var instance = CreateDefaultInstance(settingsType);
        ApplyOverrides(instance, overrides);

        var members = GetEditableMembers(settingsType);
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < members.Count; i++)
            {
                var m = members[i];
                var isBool = m.MemberType == typeof(bool);
                if ((pass == 0 && !isBool) || (pass == 1 && isBool))
                {
                    continue;
                }

                if (!overrides.ContainsKey(m.Name))
                {
                    continue;
                }

                var val = m.GetValue(instance);
                var literal = FormatCSharpLiteral(val, m.MemberType);
                if (literal != null)
                {
                    lines.Add($"{indent}{m.Name} = {literal},");
                }
            }
        }

        return lines;
    }

    public static bool AreValuesEqual(object? a, object? b)
    {
        if (Equals(a, b))
        {
            return true;
        }

        if (a is float fa && b is float fb)
        {
            return MathF.Abs(fa - fb) < 1e-6f;
        }

        if (a is double da && b is double db)
        {
            return Math.Abs(da - db) < 1e-9;
        }

        if (a is float2 f2a && b is float2 f2b)
        {
            return MathF.Abs(f2a.x - f2b.x) < 1e-6f && MathF.Abs(f2a.y - f2b.y) < 1e-6f;
        }

        if (a is float3 f3a && b is float3 f3b)
        {
            return MathF.Abs(f3a.x - f3b.x) < 1e-6f && MathF.Abs(f3a.y - f3b.y) < 1e-6f && MathF.Abs(f3a.z - f3b.z) < 1e-6f;
        }

        if (a is float4 f4a && b is float4 f4b)
        {
            return MathF.Abs(f4a.x - f4b.x) < 1e-6f && MathF.Abs(f4a.y - f4b.y) < 1e-6f && MathF.Abs(f4a.z - f4b.z) < 1e-6f && MathF.Abs(f4a.w - f4b.w) < 1e-6f;
        }

        if (a is Color32 c32a && b is Color32 c32b)
        {
            return c32a.r == c32b.r && c32a.g == c32b.g && c32a.b == c32b.b && c32a.a == c32b.a;
        }

        if (a is Color128 c128a && b is Color128 c128b)
        {
            return MathF.Abs(c128a.r - c128b.r) < 1e-6f && MathF.Abs(c128a.g - c128b.g) < 1e-6f && MathF.Abs(c128a.b - c128b.b) < 1e-6f && MathF.Abs(c128a.a - c128b.a) < 1e-6f;
        }

        return false;
    }

    private static JsonElement SerializeValue(object? value, Type type)
    {
        if (type.IsEnum && value != null)
        {
            return JsonSerializer.SerializeToElement(value.ToString());
        }

        if (type == typeof(float2) && value is float2 v2)
        {
            return JsonSerializer.SerializeToElement(new[] { v2.x, v2.y });
        }

        if (type == typeof(float3) && value is float3 v3)
        {
            return JsonSerializer.SerializeToElement(new[] { v3.x, v3.y, v3.z });
        }

        if (type == typeof(float4) && value is float4 v4)
        {
            return JsonSerializer.SerializeToElement(new[] { v4.x, v4.y, v4.z, v4.w });
        }

        if (type == typeof(Color32) && value is Color32 c32)
        {
            return JsonSerializer.SerializeToElement(new byte[] { c32.r, c32.g, c32.b, c32.a });
        }

        if (type == typeof(Color128) && value is Color128 c128)
        {
            return JsonSerializer.SerializeToElement(new[] { c128.r, c128.g, c128.b, c128.a });
        }

        return JsonSerializer.SerializeToElement(value, type);
    }

    public static bool TryDeserializeValue(JsonElement element, Type targetType, out object? value)
    {
        value = null;
        try
        {
            if (targetType == typeof(bool))
            {
                if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    value = element.GetBoolean();
                    return true;
                }

                return false;
            }

            if (targetType == typeof(int) && element.TryGetInt32(out var i32))
            {
                value = i32;
                return true;
            }

            if (targetType == typeof(uint) && element.TryGetUInt32(out var u32))
            {
                value = u32;
                return true;
            }

            if (targetType == typeof(long) && element.TryGetInt64(out var i64))
            {
                value = i64;
                return true;
            }

            if (targetType == typeof(ulong) && element.TryGetUInt64(out var u64))
            {
                value = u64;
                return true;
            }

            if (targetType == typeof(float) && element.TryGetSingle(out var f32))
            {
                value = f32;
                return true;
            }

            if (targetType == typeof(double) && element.TryGetDouble(out var f64))
            {
                value = f64;
                return true;
            }

            if (targetType == typeof(string) && element.ValueKind == JsonValueKind.String)
            {
                value = element.GetString() ?? string.Empty;
                return true;
            }

            if (targetType == typeof(float2) && TryReadFloatArray(element, 2, out var arr2))
            {
                value = new float2(arr2[0], arr2[1]);
                return true;
            }

            if (targetType == typeof(float3) && TryReadFloatArray(element, 3, out var arr3))
            {
                value = new float3(arr3[0], arr3[1], arr3[2]);
                return true;
            }

            if (targetType == typeof(float4) && TryReadFloatArray(element, 4, out var arr4))
            {
                value = new float4(arr4[0], arr4[1], arr4[2], arr4[3]);
                return true;
            }

            if (targetType == typeof(Color32) && TryReadByteArray(element, 4, out var b4))
            {
                value = new Color32(b4[0], b4[1], b4[2], b4[3]);
                return true;
            }

            if (targetType == typeof(Color128) && TryReadFloatArray(element, 4, out var c4))
            {
                value = new Color128(c4[0], c4[1], c4[2], c4[3]);
                return true;
            }

            if (targetType.IsEnum)
            {
                if (element.ValueKind == JsonValueKind.String && Enum.TryParse(targetType, element.GetString(), ignoreCase: true, out var enumVal))
                {
                    value = enumVal;
                    return true;
                }

                if (element.ValueKind == JsonValueKind.Number && element.TryGetUInt64(out var rawNum))
                {
                    var underlying = Enum.GetUnderlyingType(targetType);
                    value = Enum.ToObject(targetType, Convert.ChangeType(rawNum, underlying, CultureInfo.InvariantCulture));
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool TryReadFloatArray(JsonElement element, int count, out float[] values)
    {
        values = Array.Empty<float>();
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < count)
        {
            return false;
        }

        values = new float[count];
        for (var i = 0; i < count; i++)
        {
            if (!element[i].TryGetSingle(out values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadByteArray(JsonElement element, int count, out byte[] values)
    {
        values = Array.Empty<byte>();
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < count)
        {
            return false;
        }

        values = new byte[count];
        for (var i = 0; i < count; i++)
        {
            if (!element[i].TryGetByte(out values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatFloat(float v) => v.ToString("0.######", CultureInfo.InvariantCulture) + "f";

    private static string? FormatCSharpLiteral(object? value, Type type)
    {
        if (value == null)
        {
            return type == typeof(string) ? "\"\"" : null;
        }

        if (type == typeof(bool))
        {
            return (bool)value ? "true" : "false";
        }

        if (type == typeof(int))
        {
            return ((int)value).ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(uint))
        {
            return ((uint)value).ToString(CultureInfo.InvariantCulture) + "u";
        }

        if (type == typeof(long))
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture) + "L";
        }

        if (type == typeof(ulong))
        {
            return ((ulong)value).ToString(CultureInfo.InvariantCulture) + "UL";
        }

        if (type == typeof(float))
        {
            return FormatFloat((float)value);
        }

        if (type == typeof(double))
        {
            return ((double)value).ToString("0.########", CultureInfo.InvariantCulture) + "d";
        }

        if (type == typeof(string))
        {
            var escaped = ((string)value).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", string.Empty).Replace("\n", string.Empty);
            return $"\"{escaped}\"";
        }

        if (type == typeof(float2) && value is float2 v2)
        {
            return $"new global::Misaki.HighPerformance.Mathematics.float2({FormatFloat(v2.x)}, {FormatFloat(v2.y)})";
        }

        if (type == typeof(float3) && value is float3 v3)
        {
            return $"new global::Misaki.HighPerformance.Mathematics.float3({FormatFloat(v3.x)}, {FormatFloat(v3.y)}, {FormatFloat(v3.z)})";
        }

        if (type == typeof(float4) && value is float4 v4)
        {
            return $"new global::Misaki.HighPerformance.Mathematics.float4({FormatFloat(v4.x)}, {FormatFloat(v4.y)}, {FormatFloat(v4.z)}, {FormatFloat(v4.w)})";
        }

        if (type == typeof(Color32) && value is Color32 c32)
        {
            return $"new global::Ghost.Core.Graphics.Color32({c32.r}, {c32.g}, {c32.b}, {c32.a})";
        }

        if (type == typeof(Color128) && value is Color128 c128)
        {
            return $"new global::Ghost.Core.Graphics.Color128({FormatFloat(c128.r)}, {FormatFloat(c128.g)}, {FormatFloat(c128.b)}, {FormatFloat(c128.a)})";
        }

        if (type.IsEnum)
        {
            var name = Enum.GetName(type, value);
            if (!string.IsNullOrEmpty(name))
            {
                return $"global::{type.FullName}.{name}";
            }

            return $"(global::{type.FullName}){Convert.ToUInt64(value, CultureInfo.InvariantCulture)}";
        }

        return null;
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.Core.Animation;

/// <summary>
/// Canonical humanoid bone slots used by <see cref="RetargetProfile.AutoMatchHumanoid"/> to bridge
/// Mixamo, Unreal Mannequin, Unity Humanoid, VRM, and Blender Rigify skeletons automatically.
/// </summary>
public enum HumanoidBoneSlot
{
    None = 0,
    Hips,
    Spine,
    Spine1,
    Spine2,
    Neck,
    Head,
    LeftShoulder,
    LeftUpperArm,
    LeftLowerArm,
    LeftHand,
    RightShoulder,
    RightUpperArm,
    RightLowerArm,
    RightHand,
    LeftUpperLeg,
    LeftLowerLeg,
    LeftFoot,
    LeftToe,
    RightUpperLeg,
    RightLowerLeg,
    RightFoot,
    RightToe,
}

/// <summary>
/// Pluggable bone-classification rule for cross-rig retargeting (e.g., humanoid, quadruped, creature, or custom mech rigs).
/// Return a canonical slot key string (case-insensitive) for bones that should match across skeletons, or <c>null</c> to skip.
/// </summary>
public interface IRigClassificationRule
{
    string? ClassifyBoneSlot(string boneName);
}

/// <summary>
/// Default built-in humanoid rig classifier bridging Mixamo, Unreal Mannequin, Unity Humanoid, VRM, and Blender Rigify.
/// </summary>
public sealed class HumanoidRigClassificationRule : IRigClassificationRule
{
    public static readonly HumanoidRigClassificationRule Instance = new();

    public string? ClassifyBoneSlot(string boneName)
    {
        var slot = RetargetProfile.ClassifyHumanoidBone(boneName);
        return slot != HumanoidBoneSlot.None ? slot.ToString() : null;
    }
}

public sealed class RetargetBoneMapping
{
    public string SourceBone { get; set; } = string.Empty;
    public string TargetBone { get; set; } = string.Empty;
    public TranslationRetargetMode? TranslationModeOverride { get; set; }
}

/// <summary>
/// Declarative cross-rig animation retargeting profile mapping bones from a source skeleton onto a target skeleton.
/// Supports both JSON serialization for baker pipelines and code-first fluent construction + automatic humanoid matching.
/// </summary>
public sealed class RetargetProfile
{
    public const string EXTENSION = ".gretarget";

    public string Name { get; set; } = "DefaultRetarget";
    public bool ScalePelvisTranslation { get; set; } = true;
    public List<RetargetBoneMapping> BoneMappings { get; set; } = new();

    public RetargetProfile Map(string sourceBone, string targetBone, TranslationRetargetMode? translationModeOverride = null)
    {
        BoneMappings.Add(new RetargetBoneMapping
        {
            SourceBone = sourceBone,
            TargetBone = targetBone,
            TranslationModeOverride = translationModeOverride,
        });
        return this;
    }

    private static readonly RetargetProfileJsonContext s_indentedContext = new(new JsonSerializerOptions { WriteIndented = true });
    private static readonly RetargetProfileJsonContext s_compactContext = new(new JsonSerializerOptions { WriteIndented = false });

    public string ToJson(bool indented = true)
    {
        var context = indented ? s_indentedContext : s_compactContext;
        return JsonSerializer.Serialize(this, context.RetargetProfile);
    }

    public static RetargetProfile? FromJson(string json)
    {
        return JsonSerializer.Deserialize(json, s_compactContext.RetargetProfile);
    }

    /// <summary>
    /// Automatically builds a <see cref="RetargetProfile"/> by matching exact bone names first,
    /// then classifying remaining bones into canonical <see cref="HumanoidBoneSlot"/>s across Mixamo, UE Mannequin, Unity, VRM, and Rigify.
    /// </summary>
    public static RetargetProfile AutoMatchHumanoid(ReadOnlySpan<string> sourceBoneNames, ReadOnlySpan<string> targetBoneNames, string name = "AutoHumanoid")
    {
        return AutoMatch(sourceBoneNames, targetBoneNames, HumanoidRigClassificationRule.Instance, name);
    }

    /// <summary>
    /// Automatically builds a <see cref="RetargetProfile"/> using exact bone name matches first,
    /// followed by a pluggable <see cref="IRigClassificationRule"/> (humanoid, quadruped, or custom).
    /// </summary>
    public static RetargetProfile AutoMatch(ReadOnlySpan<string> sourceBoneNames, ReadOnlySpan<string> targetBoneNames, IRigClassificationRule? rule, string name = "AutoMatched")
    {
        var profile = new RetargetProfile { Name = name };
        var mappedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mappedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Exact case-insensitive name match takes highest priority.
        var targetByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < targetBoneNames.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(targetBoneNames[i]))
            {
                targetByName.TryAdd(targetBoneNames[i], targetBoneNames[i]);
            }
        }

        for (var i = 0; i < sourceBoneNames.Length; i++)
        {
            var src = sourceBoneNames[i];
            if (targetByName.TryGetValue(src, out var tgt) && mappedTargets.Add(tgt))
            {
                mappedSources.Add(src);
                profile.Map(src, tgt);
            }
        }

        if (rule == null)
        {
            return profile;
        }

        var sourceSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < sourceBoneNames.Length; i++)
        {
            var src = sourceBoneNames[i];
            if (mappedSources.Contains(src))
            {
                continue;
            }
            var slotKey = rule.ClassifyBoneSlot(src);
            if (!string.IsNullOrWhiteSpace(slotKey))
            {
                sourceSlots.TryAdd(slotKey, src);
            }
        }

        for (var i = 0; i < targetBoneNames.Length; i++)
        {
            var tgt = targetBoneNames[i];
            if (mappedTargets.Contains(tgt))
            {
                continue;
            }
            var slotKey = rule.ClassifyBoneSlot(tgt);
            if (!string.IsNullOrWhiteSpace(slotKey) && sourceSlots.TryGetValue(slotKey, out var src) && mappedSources.Add(src))
            {
                mappedTargets.Add(tgt);
                profile.Map(src, tgt);
            }
        }

        return profile;
    }

    public static bool IsPelvisBoneName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return false;
        }

        var name = StripBoneNamespace(rawName);
        return HasWordToken(name, "hips") || HasWordToken(name, "pelvis") || HasWordToken(name, "hip");
    }

    public static HumanoidBoneSlot ClassifyHumanoidBone(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return HumanoidBoneSlot.None;
        }

        var name = StripBoneNamespace(rawName);

        // Token-delimited exclusion so real words like "Bend", "Tendon", or "Spike" are never falsely rejected.
        if (HasWordToken(name, "twist") || HasWordToken(name, "ik") || HasWordToken(name, "end") || HasWordToken(name, "leaf"))
        {
            return HumanoidBoneSlot.None;
        }

        var lower = name.ToLowerInvariant();
        var isLeft = HasSideToken(lower, isLeft: true);
        var isRight = !isLeft && HasSideToken(lower, isLeft: false);

        if (HasWordToken(name, "hips") || HasWordToken(name, "pelvis")) return HumanoidBoneSlot.Hips;
        if (lower.Contains("spine2") || lower.Contains("spine_03") || lower.Contains("upperchest") || lower == "chest") return HumanoidBoneSlot.Spine2;
        if (lower.Contains("spine1") || lower.Contains("spine_02") || lower.Contains("chest")) return HumanoidBoneSlot.Spine1;
        if (lower.Contains("spine")) return HumanoidBoneSlot.Spine;
        if (lower.Contains("neck")) return HumanoidBoneSlot.Neck;
        if (lower.Contains("head")) return HumanoidBoneSlot.Head;

        if (isLeft)
        {
            if (lower.Contains("shoulder") || lower.Contains("clavicle")) return HumanoidBoneSlot.LeftShoulder;
            if (lower.Contains("forearm") || lower.Contains("lowerarm") || lower.Contains("lower_arm") || lower.Contains("elbow")) return HumanoidBoneSlot.LeftLowerArm;
            if (lower.Contains("upperarm") || lower.Contains("upper_arm") || lower.EndsWith("arm") || lower.Contains("arm_l") || lower.Contains("l_arm")) return HumanoidBoneSlot.LeftUpperArm;
            if (lower.Contains("hand") && !ContainsFingerToken(lower)) return HumanoidBoneSlot.LeftHand;
            if (lower.Contains("upleg") || lower.Contains("upperleg") || lower.Contains("upper_leg") || lower.Contains("thigh")) return HumanoidBoneSlot.LeftUpperLeg;
            if (lower.Contains("lowerleg") || lower.Contains("lower_leg") || lower.Contains("calf") || lower.Contains("shin") || lower.EndsWith("leg") || lower.Contains("leg_l")) return HumanoidBoneSlot.LeftLowerLeg;
            if (lower.Contains("toe") || lower.Contains("ball")) return HumanoidBoneSlot.LeftToe;
            if (lower.Contains("foot") || lower.Contains("ankle")) return HumanoidBoneSlot.LeftFoot;
        }
        else if (isRight)
        {
            if (lower.Contains("shoulder") || lower.Contains("clavicle")) return HumanoidBoneSlot.RightShoulder;
            if (lower.Contains("forearm") || lower.Contains("lowerarm") || lower.Contains("lower_arm") || lower.Contains("elbow")) return HumanoidBoneSlot.RightLowerArm;
            if (lower.Contains("upperarm") || lower.Contains("upper_arm") || lower.EndsWith("arm") || lower.Contains("arm_r") || lower.Contains("r_arm")) return HumanoidBoneSlot.RightUpperArm;
            if (lower.Contains("hand") && !ContainsFingerToken(lower)) return HumanoidBoneSlot.RightHand;
            if (lower.Contains("upleg") || lower.Contains("upperleg") || lower.Contains("upper_leg") || lower.Contains("thigh")) return HumanoidBoneSlot.RightUpperLeg;
            if (lower.Contains("lowerleg") || lower.Contains("lower_leg") || lower.Contains("calf") || lower.Contains("shin") || lower.EndsWith("leg") || lower.Contains("leg_r")) return HumanoidBoneSlot.RightLowerLeg;
            if (lower.Contains("toe") || lower.Contains("ball")) return HumanoidBoneSlot.RightToe;
            if (lower.Contains("foot") || lower.Contains("ankle")) return HumanoidBoneSlot.RightFoot;
        }

        return HumanoidBoneSlot.None;
    }

    private static string StripBoneNamespace(string rawName)
    {
        var colon = rawName.LastIndexOf(':');
        return (colon >= 0 && colon + 1 < rawName.Length) ? rawName[(colon + 1)..] : rawName;
    }

    /// <summary>
    /// Matches <paramref name="token"/> as a standalone word split by separators (<c>_ - . : space</c>) or camelCase/digit boundaries.
    /// </summary>
    internal static bool HasWordToken(string name, string token)
    {
        var i = 0;
        var len = name.Length;
        while (i < len)
        {
            while (i < len && IsSeparator(name[i]))
            {
                i++;
            }
            if (i >= len)
            {
                break;
            }

            var start = i;
            i++;
            while (i < len && !IsSeparator(name[i]))
            {
                var prev = name[i - 1];
                var curr = name[i];
                var nextIsLower = (i + 1 < len) && char.IsLower(name[i + 1]);
                // Split on camelCase transitions (e.g. "FootIK" -> "Foot"+"IK", "IKFoot" -> "IK"+"Foot", "Spine2" -> "Spine"+"2").
                var lowerToUpper = char.IsLower(prev) && char.IsUpper(curr);
                var acronymEnd = char.IsUpper(prev) && char.IsUpper(curr) && nextIsLower;
                var letterDigitBoundary = char.IsLetter(prev) != char.IsLetter(curr);
                if (lowerToUpper || acronymEnd || letterDigitBoundary)
                {
                    break;
                }
                i++;
            }

            var slice = name.AsSpan(start, i - start);
            if (slice.Equals(token.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSeparator(char c) => c == '_' || c == '-' || c == '.' || c == ':' || char.IsWhiteSpace(c);

    private static bool HasSideToken(string lower, bool isLeft)
    {
        if (isLeft)
        {
            return lower.Contains("left") || lower.EndsWith("_l") || lower.EndsWith(".l") || lower.StartsWith("l_") || lower.Contains("_l_");
        }
        return lower.Contains("right") || lower.EndsWith("_r") || lower.EndsWith(".r") || lower.StartsWith("r_") || lower.Contains("_r_");
    }

    private static bool ContainsFingerToken(string lower)
    {
        return lower.Contains("thumb") || lower.Contains("index") || lower.Contains("middle") || lower.Contains("ring") || lower.Contains("pinky") || lower.Contains("little");
    }
}

[JsonSerializable(typeof(RetargetProfile))]
internal partial class RetargetProfileJsonContext : JsonSerializerContext
{
}

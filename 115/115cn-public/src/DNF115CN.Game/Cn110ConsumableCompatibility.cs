#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Reviewed native RVAs1296270/1297190/1297290. Effects remain client PVF driven.
public sealed record Cn110ConsumableCompatibility(bool UnlimitedRecovery, bool CooldownMaintenance, bool AutoUse, bool StatPotion)
{
    public bool Handles(string tag) => tag switch
    {
        "[maximum level]" or "[hide stat change]" or "[hide booster info]" or "[expert type]" or
        "[purchase limit]" or "[daily purchase limit]" or "[seria welcome]" or "[mileage item version]" or
        "[action usable condition]" => true,
        "[cooltime maintenance]" => CooldownMaintenance,
        "[inventory quick slot auto use]" => AutoUse,
        "[use custom buy confirm msg]" => StatPotion,
        _ => false
    };

    public static Cn110ConsumableCompatibility Read(PvfContentRecord script, PvfConsumableRules.Rule rule,
        int level, bool statPotion, bool helper, PvfClientUnlimitedBuff.Rule? unlimited)
    {
        bool recovery = rule.Type == "[unlimited waste]" && unlimited == null && !statPotion &&
            (rule.Hp != null || rule.Mp != null || rule.Cure != null);
        int? maximum = Maximum(script, rule.MinimumLevel);
        if (maximum.HasValue && level > maximum.Value) throw new InvalidDataException("Consumable maximum level exceeded");
        var hide = Values(script, "[hide stat change]");
        var booster = Values(script, "[hide booster info]");
        // Stat potions already validated every profession declaration in PvfClientStatPotion.
        var expert = statPotion ? null : Values(script, "[expert type]");
        if (hide is { Length: > 0 } || booster != null && (booster.Length != 1 || !Integer(booster[0], out int flag) || flag is < 0 or > 1) ||
            expert != null && (expert.Length != 1 || expert[0].ValueKind != JsonValueKind.String ||
                expert[0].GetString() != "[alchemist]" && !(helper && expert[0].GetString() == "[doll_controller]")))
            throw new InvalidDataException("Unverified consumable presentation or profession metadata");
        if (statPotion && Values(script, "[use custom buy confirm msg]") is { } confirm &&
            (confirm.Length != 1 || !Integer(confirm[0], out _)))
            throw new InvalidDataException("Invalid consumable purchase-confirmation metadata");
        var cooldown = recovery || statPotion && (rule.Type is "[waste]" or "[town status potion]") ? Values(script, "[cooltime maintenance]") : null;
        bool maintenance = cooldown is { Length: 3 } && cooldown.All(v => Integer(v, out int value) && value == 1);
        bool auto = recovery && Values(script, "[inventory quick slot auto use]") is { Length: 0 };
        return new(recovery, maintenance, auto, statPotion);
    }

    // RVA13d1f90: package maximum is positive; equality is allowed. Minimum is checked by the caller.
    public static void ValidatePackageLevel(PvfContentRecord script, int level)
    {
        int? maximum = Maximum(script, 0);
        if (maximum.HasValue && level > maximum.Value) throw new InvalidDataException("Package maximum level exceeded");
    }

    static int? Maximum(PvfContentRecord script, int minimum)
    {
        var values = Values(script, "[maximum level]");
        if (values == null) return null;
        if (values.Length != 1 || !Integer(values[0], out int maximum) || maximum < 1 || maximum < minimum)
            throw new InvalidDataException("Malformed item maximum level");
        return maximum;
    }

    internal static bool Integer(JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }

    internal static JsonElement[]? Values(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out var groups)) return null;
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Ambiguous item metadata: " + tag);
        return groups[0].EnumerateArray().ToArray();
    }
}

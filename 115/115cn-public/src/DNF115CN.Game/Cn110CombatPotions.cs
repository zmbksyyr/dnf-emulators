#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110CombatPotions
{
    // The misspelling is the PVF tag used by native RVA129d840.
    public const string ElementTag = "[element attack posion]";
    public const string ExceptionalCureTag = "[except status recovery]";

    public const string ApidTag = "[APID string]";

    // The native stat classifier tests every APID across all declarations.
    public static void ValidateApids(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty(ApidTag, out var groups)) return;
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 ||
            groups.EnumerateArray().Any(group => group.ValueKind != JsonValueKind.Array ||
                group.EnumerateArray().Any(value => Text(value) is not
                    ("skill cool time compound" or "strange vaccine" or "strange n powerful vaccine"))))
            throw new InvalidDataException("Unsupported stat potion APID metadata");
    }

    public static JsonElement[] StatProfession(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty("[expert type]", out var groups)) return Array.Empty<JsonElement>();
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 ||
            groups[0].ValueKind != JsonValueKind.Array ||
            groups.EnumerateArray().Any(group => !JsonElement.DeepEquals(group, groups[0])))
            throw new InvalidDataException("Ambiguous stat potion [expert type]");
        return groups[0].EnumerateArray().ToArray();
    }

    public const string SelfStatusTag = "[my status]";

    // RVA129e1e0 permits self-status only alongside a recognised HP or MP recovery.
    public static bool SelfStatus(PvfContentRecord item, PvfConsumableRules.Rule rule)
    {
        var row = Cn110ConsumableCompatibility.Values(item, SelfStatusTag);
        if (row == null) return false;
        if (rule.Type != "[waste]" || rule.Hp == null && rule.Mp == null || row.Length < 4)
            throw new InvalidDataException("Unsupported self-status consumable");
        int fields = Text(row[0]) switch
        {
            "stun" or "sleep" => 4,
            "poison" or "bleeding" or "confuse" => 5,
            _ => 0
        };
        if (row.Length != fields || !Integer(row[1], out int chance) || chance > 100 ||
            row.Skip(1).Any(value => !Integer(value, out int n) || n < 0))
            throw new InvalidDataException("Invalid self-status parameters");
        return true;
    }

    // This client-local effect has no HP/MP declaration. Match the exact resource and subtype.
    public static bool FateCoin(PvfContentRecord item, PvfConsumableRules.Rule rule)
    {
        if (rule.Type != "[waste]" || !string.Equals(item.Path.Replace('\\', '/').Trim('/'),
            "stackable/ftcoin.stk", StringComparison.OrdinalIgnoreCase)) return false;
        var type = Cn110ConsumableCompatibility.Values(item, "[stackable type]");
        return type is { Length: 2 } && Text(type[0]) == "[waste]" && Integer(type[1], out int subtype) && subtype == 1;
    }

    public static bool Elemental(PvfContentRecord item, PvfConsumableRules.Rule rule)
    {
        var values = Cn110ConsumableCompatibility.Values(item, ElementTag);
        if (values == null) return false;
        if (rule.Type != "[waste]" || values.Length != 6 ||
            Text(values[0]) is not ("fire" or "water" or "light" or "dark") ||
            !Integer(values[1], out int strength) || strength < 0 ||
            !Integer(values[2], out int duration) || duration < 1 ||
            Text(values[3]) is not ("myself" or "party") ||
            !Integer(values[4], out int auxiliary) || auxiliary < 0 ||
            !Integer(values[5], out int reserved) || reserved != 0)
            throw new InvalidDataException("Unverified elemental attack potion parameters");
        return true;
    }

    // Native RVA12a3460 iterates section occurrences, not a single flattened row.
    // Preserve a first-Cure view for existing consumers that only classify recovery.
    public static PvfConsumableRules.StatusRecovery[] Cures(JsonElement sections)
    {
        var result = new List<PvfConsumableRules.StatusRecovery>();
        Read("[active status recovery]", false);
        Read(ExceptionalCureTag, true);
        return result.ToArray();

        void Read(string tag, bool exceptional)
        {
            if (!sections.TryGetProperty(tag, out var groups)) return;
            if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
                throw new InvalidDataException("Invalid status recovery list: " + tag);
            foreach (var group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() != 3 ||
                    Text(group[0]) is not { } status || !Integer(group[1], out int level) || level < 0 ||
                    Text(group[2]) is not { } target ||
                    exceptional && status is not ("disease" or "mindcontrol" or "silence"))
                    throw new InvalidDataException("Invalid status recovery rule: " + tag);
                result.Add(new(status, level, target) { Exceptional = exceptional });
            }
        }
    }

    // Reviewed RVA12995c0 string switch. The numeric magnitude is signed in 1.1.0;
    // duration and target retain the existing strict checks in PvfClientStatPotion.
    public static bool IsStat(string? stat) => stat is
        "stuck" or "hp max" or "mp max" or "cast speed" or "immune all" or
        "dark attack" or "fire attack" or "light attack" or "water attack" or
        "separate attack" or "hold resistance" or "fire resistance" or
        "magical defense" or "dark resistance" or "skill cool time" or
        "curse resistance" or "light resistance" or "physical defense" or
        "stuck resistance" or "water resistance" or "freeze resistance" or
        "magical critical hit" or "village moving speed" or "no breath time change" or
        "physical critical hit" or "all elemental resistance" or "equipment magical attack" or
        "skill cool time compound" or "magical critical hit rate" or "equipment magical defense" or
        "equipment physical attack" or "equipment physical defense" or
        "physical critical hit rate" or "physical equipment defense" or
        "physical critical rate" or "magical critical rate" or "hit rate" or "evasion rate";

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool Integer(JsonElement value, out int number) => Cn110ConsumableCompatibility.Integer(value, out number);
}

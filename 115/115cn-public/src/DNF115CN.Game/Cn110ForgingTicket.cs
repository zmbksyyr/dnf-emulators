using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110ForgingTicket
{
    public const string Tag = "[equipment separate reinforcement ticket]";

    public static bool SupportsMetadata(PvfContentRecord source, string tag)
    {
        if (tag is Tag or "[unused rarity]") return true;
        if (tag is not ("[open confirm ui path]" or "[open confirm input message]")) return false;

        var path = PvfUpgradeTicket.Values(source, "[open confirm ui path]");
        var message = PvfUpgradeTicket.Values(source, "[open confirm input message]");
        return path.Length == 1 && path[0].ValueKind == JsonValueKind.String &&
            path[0].GetString() == "UI/BoosterConfirmPopup/JobTypeGenuine.xui" &&
            message.Length == 1 && message[0].ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(message[0].GetString());
    }

    public static bool IsPortable(PvfContentRecord source)
    {
        var action = PvfUpgradeTicket.Values(source, "[action type]");
        return action.Length != 0 && action[0].ValueKind == JsonValueKind.String &&
            action[0].GetString() == PvfPortableForging.Action;
    }

    public static (byte Level, int Weight) Read(PvfContentRecord source, PvfContentRecord target,
        byte current, int maximum)
    {
        var values = PvfUpgradeTicket.Values(source, Tag);
        if (values.Length != 4 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetByte(out var level) ||
            level <= current || level > maximum || values[1].ValueKind != JsonValueKind.Number ||
            !values[1].TryGetInt32(out int percent) || percent is < 0 or > 100 ||
            values[2].ValueKind != JsonValueKind.String || values[2].GetString() != "fixed" ||
            values[3].ValueKind != JsonValueKind.Number || !values[3].TryGetInt32(out int tail) || tail != -1)
            throw new InvalidDataException("Unsupported forging ticket or target level");
        var rarity = PvfUpgradeTicket.Values(target, "[rarity]");
        if (rarity.Length != 1 || rarity[0].ValueKind != JsonValueKind.Number || !rarity[0].TryGetInt32(out int grade) ||
            PvfUpgradeTicket.Values(source, "[unused rarity]").Any(v => v.ValueKind != JsonValueKind.Number ||
                !v.TryGetInt32(out int excluded) || excluded == grade))
            throw new InvalidDataException("Invalid or excluded forging rarity");
        return (level, percent * 100);
    }
}

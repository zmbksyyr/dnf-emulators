using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only explicit, unconditional five-token MapScript NPC placements.</summary>
internal static class TownNpcPlacements
{
    internal const string Quest3162NpcPath = "npc/rothon.npc";
    internal const string HiddenNpcPath = "etc/hiddenNpc.etc";
    // This narrow quest support does not claim to interpret arbitrary NPC
    // upgrade/visibility policies. Changed NPC scripts require new evidence.
    internal const string Quest3162NpcHash = "029A698EA133C1A2328B894A9D7053383EAF72966FAD42730DE73970B4E2E933";
    internal sealed record Placement(uint Id, ushort X, ushort Y);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    internal static ImmutableArray<Placement> Read(string text)
    {
        if (text.Length > 1024 * 1024) throw new InvalidDataException("Town NPC text exceeds its parser budget");
        var tokens = Regex.Matches(text, @"`[^`]*`|\[[^\]\r\n]+\]|[^\s]+", RegexOptions.CultureInvariant, Timeout)
            .Select(row => row.Value).ToArray();
        bool Tag(string token) => token.StartsWith('[') && token.EndsWith(']');
        var closing = tokens.Where(token => token.StartsWith("[/", StringComparison.Ordinal) && Tag(token))
            .Select(token => token[2..^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enclosing = new List<string>();
        var result = ImmutableArray.CreateBuilder<Placement>();
        bool invalidScope = false;
        for (int at = 0; at < tokens.Length; at++)
        {
            string token = tokens[at];
            if (token.Equals("[NPC]", StringComparison.OrdinalIgnoreCase))
            {
                int end = Array.FindIndex(tokens, at + 1, value => value.Equals("[/NPC]", StringComparison.OrdinalIgnoreCase));
                if (end < 0) return [];
                if (enclosing.Count == 0 && !invalidScope)
                {
                    // Conditions or unknown extensions invalidate this block;
                    // they are never stripped to turn a conditional NPC into an unconditional one.
                    var rows = ImmutableArray.CreateBuilder<Placement>();
                    bool valid = (end - at - 1) % 5 == 0;
                    for (int row = at + 1; valid && row < end; row += 5)
                    {
                        ushort x = 0, y = 0;
                        valid = uint.TryParse(tokens[row], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id != 0
                            && tokens[row + 1] is "`[left]`" or "`[right]`"
                            && ushort.TryParse(tokens[row + 2], NumberStyles.None, CultureInfo.InvariantCulture, out x) && x <= short.MaxValue
                            && ushort.TryParse(tokens[row + 3], NumberStyles.None, CultureInfo.InvariantCulture, out y) && y <= short.MaxValue
                            && int.TryParse(tokens[row + 4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
                        if (valid) rows.Add(new(id, x, y));
                    }
                    if (valid) result.AddRange(rows);
                }
                at = end;
                continue;
            }
            if (!Tag(token)) continue;
            string name = token[1..^1];
            if (name.StartsWith('/'))
            {
                if (name.Equals("/NPC", StringComparison.OrdinalIgnoreCase)) return [];
                if (enclosing.Count == 0 || !enclosing[^1].Equals(name[1..], StringComparison.OrdinalIgnoreCase)) invalidScope = true;
                else enclosing.RemoveAt(enclosing.Count - 1);
            }
            else if (closing.Contains(name)) enclosing.Add(name);
        }
        return result.ToImmutable();
    }

    internal static void ValidateQuest3162Visibility(string hiddenText, string npcText, string npcHash)
        => ValidateVisibility(hiddenText, npcText, npcHash, 13, Quest3162NpcHash);

    internal static void ValidateVisibility(string hiddenText, string npcText, string npcHash, uint npcId, string expectedHash)
    {
        if (hiddenText.Length > 1024 * 1024 || npcText.Length > 1024 * 1024)
            throw new InvalidDataException("NPC range visibility text exceeds its parser budget");
        var hidden = Regex.Match(hiddenText,
            @"\A\s*\[hidden npc\]\s*(?<ids>.*?)\s*\[/hidden npc\]\s*\[npc visibility quest sequence\]\s*(?<sequence>.*?)\s*\[/npc visibility quest sequence\]\s*\z",
            RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!hidden.Success) throw new InvalidDataException("NPC range hidden-NPC declarations have unsupported boundaries or fields");
        var ids = LocalGameplayResourceText.Integers(hidden.Groups["ids"].Value);
        var sequence = LocalGameplayResourceText.Integers(hidden.Groups["sequence"].Value);
        if (ids.Any(id => id <= 0) || sequence.Length % 3 != 0
            || sequence.Chunk(3).Any(row => row[0] is <= 0 or >= 30000 || row[1] is <= 0 or >= 30000 || row[2] is <= 0 or > 255))
            throw new InvalidDataException("NPC range hidden-NPC list or visibility sequence is malformed");
        if (ids.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} is hidden by the resource default");
        if (sequence.Contains(checked((int)npcId))) throw new InvalidDataException($"NPC range target {npcId} participates in an unsupported visibility sequence");
        if (!npcHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(npcText)
            || Regex.IsMatch(npcText, @"^[ \t]*\[/?upgrade\]", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout))
            throw new InvalidDataException($"NPC range target {npcId} upgrade/visibility script differs from the confirmed resource");
    }

    internal static LocalQuestNpcRangeTarget FreezeQuest3162Target(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap)
        => FreezeTarget(townText, townHash, readMap, 13, 40, 3);

    internal static LocalQuestNpcRangeTarget FreezeTarget(string townText, string townHash,
        Func<string, (string Text, string Hash)> readMap, uint npcId, ushort town, ushort area)
    {
        if (townText.Length > 1024 * 1024) throw new InvalidDataException("NPC range town text exceeds its parser budget");
        var areas = Regex.Matches(townText, @"^[ \t]*\[area\]\s*(.*?)^[ \t]*\[/area\]",
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        var selected = areas.Select(match => match.Groups[1].Value).Where(body =>
            Regex.IsMatch(body, @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s", RegexOptions.CultureInvariant, Timeout)).ToArray();
        if (selected.Length != 1 || Regex.IsMatch(selected[0], @"^[ \t]*\[/?area\]", RegexOptions.Multiline | RegexOptions.IgnoreCase, Timeout))
            throw new InvalidDataException($"NPC range requires one complete town{town} area{area} declaration");
        var header = Regex.Match(selected[0], @"\A\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s+`([^`]+\.map)`(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        if (!header.Success) throw new InvalidDataException($"NPC range town{town} area{area} has no valid base-map reference");
        string path = LocalGameplayResourceText.Path(header.Groups[1].Value, "map");
        var map = readMap(path);
        var placements = Read(map.Text).Where(npc => npc.Id == npcId).ToArray();
        if (placements.Length != 1) throw new InvalidDataException($"NPC range town{town} area{area} requires one unconditional NPC{npcId} placement");
        var target = placements[0];
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{town}/{area}\n{townHash}\n{path.ToLowerInvariant()}\n{map.Hash}")));
        return new(npcId, town, area, target.X, target.Y, hash);
    }
}

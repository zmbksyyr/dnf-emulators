using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Resolves current-PVF guild-content icons for safe diagnostics only.
/// It does not implement guild purchases, buff persistence, or effect application.</summary>
public static class Cn115GuildContentsUse
{
    private const string GuildPath = "etc/guild.etc";
    private const string ReformPath = "etc/guildreform.etc";

    public static string DescribeCurrent(uint item, PvfContentRecord script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (item == 0 || script.Id != item)
            throw new InvalidDataException("Guild content item/script identity mismatch");
        PvfGameContent current = PvfGameContent.Current
            ?? throw new InvalidDataException("Current PVF content is unavailable");
        if (!string.Equals(current.Source.Fingerprint,
            "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774",
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Guild content semantic resolver is pinned to the audited PVF baseline");

        PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(script);
        if (rule.Type != "[guild contents]" || rule.TypeParameters.Length != 2
            || rule.TypeParameters[0] <= 0 || rule.TypeParameters[1] != 0)
            throw new InvalidDataException("Malformed guild contents stackable parameters");
        bool invisible = script.Sections.TryGetProperty("[invisible stackable type]", out _);

        IReadOnlyList<PvfSection> guild = PvfTokens.Sections(current.Source.Read(GuildPath));
        IReadOnlyList<PvfSection> reform = PvfTokens.Sections(current.Source.Read(ReformPath));
        Dictionary<int, int> contentIcons = ReadPairs(FindUnique(guild, "guild contents item main icon"),
            "guild main icon");
        Dictionary<int, string> benefits = ReadBenefits(FindUnique(reform, "npc benefit info"));
        List<string> matches = new();

        foreach ((int contentIndex, int icon) in contentIcons.OrderBy(x => x.Key))
            if (icon == item) matches.Add($"main-content:{contentIndex}");

        foreach (PvfSection index in FindBuffWindowIndexSections(reform))
        {
            int[] values = Integers(index.Values, "buff-window index");
            if (values.Length < 1 || (values.Length - 1) % 2 != 0)
                throw new InvalidDataException("Malformed guild buff-window icon mapping");
            int npc = values[0];
            for (int i = 1; i < values.Length; i += 2)
            {
                int benefitId = values[i];
                int icon = values[i + 1];
                if (icon != item || benefitId == 0 || icon == 0) continue;
                if (!benefits.TryGetValue(benefitId, out string? kind))
                    throw new InvalidDataException($"Buff icon references unknown benefit {benefitId}");
                matches.Add($"npc-benefit:npc={npc},benefit={benefitId},kind={kind}");
            }
        }

        string role = matches.Count switch
        {
            0 => "unassociated-guild-content-entry",
            1 => matches[0],
            _ => "multiple:" + string.Join('|', matches),
        };
        return string.Create(CultureInfo.InvariantCulture,
            $"item={item};contentIndex={rule.TypeParameters[0]};second={rule.TypeParameters[1]};invisible={invisible};role={role};directUse=unavailable;purchaseEffect=OPEN");
    }

    private static IReadOnlyList<PvfSection> FindBuffWindowIndexSections(IReadOnlyList<PvfSection> sections)
    {
        int header = -1;
        for (int i = 0; i < sections.Count; i++)
            if (string.Equals(sections[i].Name, "buff window item index", StringComparison.OrdinalIgnoreCase))
            {
                if (header >= 0) throw new InvalidDataException("Duplicate guild buff-window index header");
                header = i;
            }
        if (header < 0) return Array.Empty<PvfSection>();

        List<PvfSection> result = new();
        if (sections[header].Values.Count > 0) result.Add(sections[header]);
        for (int i = header + 1; i < sections.Count; i++)
        {
            string name = sections[i].Name;
            if (string.Equals(name, "/buff window item index", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "buff window item index", StringComparison.OrdinalIgnoreCase)) break;
            if (string.Equals(name, "index", StringComparison.OrdinalIgnoreCase)) result.Add(sections[i]);
        }
        return result;
    }    private static PvfSection FindUnique(IReadOnlyList<PvfSection> sections, string name)
    {
        PvfSection[] found = sections.Where(s => s.Name == name).ToArray();
        if (found.Length != 1) throw new InvalidDataException($"Expected exactly one [{name}] section");
        return found[0];
    }

    private static Dictionary<int, int> ReadPairs(PvfSection section, string source)
    {
        int[] values = Integers(section.Values, source);
        if (values.Length == 0 || (values.Length & 1) != 0)
            throw new InvalidDataException($"Malformed {source} mapping");
        Dictionary<int, int> result = new();
        for (int i = 0; i < values.Length; i += 2)
        {
            int key = values[i], value = values[i + 1];
            if (key <= 0 || value < 0 || !result.TryAdd(key, value))
                throw new InvalidDataException($"Invalid or duplicate {source} mapping");
        }
        return result;
    }

    private static Dictionary<int, string> ReadBenefits(PvfSection section)
    {
        IReadOnlyList<PvfToken> values = section.Values;
        Dictionary<int, string> result = new();
        int at = 0;
        while (at < values.Count)
        {
            if (values.Count - at < 11) throw new InvalidDataException("Truncated guild benefit row");
            int id = Integer(values[at++], "benefit id");
            _ = Integer(values[at++], "benefit npc");
            _ = Integer(values[at++], "benefit level");
            _ = Text(values[at++], "benefit scope");
            string kind = Text(values[at++], "benefit kind");
            _ = Text(values[at++], "benefit currency1");
            _ = Integer(values[at++], "benefit cost1");
            _ = Text(values[at++], "benefit currency2");
            _ = Integer(values[at++], "benefit cost2");
            _ = Integer(values[at++], "benefit duration");
            int parameterCount = Integer(values[at++], "benefit parameter count");
            if (id <= 0 || parameterCount < 0 || values.Count - at < parameterCount
                || !result.TryAdd(id, kind))
                throw new InvalidDataException("Invalid or duplicate guild benefit row");
            for (int i = 0; i < parameterCount; i++)
                _ = Integer(values[at++], "benefit parameter");
        }
        return result;
    }

    private static int[] Integers(IReadOnlyList<PvfToken> values, string field)
    {
        int[] result = new int[values.Count];
        for (int i = 0; i < values.Count; i++) result[i] = Integer(values[i], field);
        return result;
    }

    private static int Integer(PvfToken token, string field) => token.IsInteger
        ? token.Bits
        : throw new InvalidDataException($"Expected integer in {field}");

    private static string Text(PvfToken token, string field) => !token.IsInteger && !string.IsNullOrWhiteSpace(token.Text)
        ? token.Text.Trim()
        : throw new InvalidDataException($"Expected text in {field}");
}



using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>CN110 115-level weapon selection: split eligible weights into own/other job pools.</summary>
public sealed partial class Cn110WeaponBias
{
    private static readonly ConditionalWeakTable<PvfGameContent, Cn110WeaponBias> catalogs = new();
    public static Cn110WeaponBias? ForContent(PvfGameContent content) =>
        content.Source.Contains("etc/smartdropjobexpand.etc") ? catalogs.GetValue(content, Create) : null;
    public sealed record Weapon(string Kind, string[] Jobs, int Rarity, bool Legacy);
    public sealed record JobWeapons(HashSet<string> Ordinary, HashSet<string> Legacy);
    private readonly Func<uint, Weapon?> lookup;
    private readonly IReadOnlyDictionary<byte, string> jobs;
    private readonly IReadOnlyDictionary<(string Job, byte Growth), JobWeapons> rules;

    public Cn110WeaponBias(Func<uint, Weapon?> lookup, IReadOnlyDictionary<byte, string> jobs,
        IReadOnlyDictionary<(string Job, byte Growth), JobWeapons> rules)
    {
        this.lookup = lookup; this.jobs = jobs; this.rules = rules;
    }

    public static string NormalizeKind(string value) => value.ToLowerInvariant().Trim('[', ']').Replace(" ", "") switch
    {
        "heavysword" => "hsword",
        "shortsword" => "ssword",
        "lightsword" => "beamsword",
        "handcannon" => "hcannon",
        "blade" => "katana",
        "blunt" => "club",
        "boxingglove" => "boxglove",
        "battleaxe" => "axe",
        var kind => kind
    };

    public static Dictionary<(string Job, byte Growth), JobWeapons> ReadRules(IReadOnlyList<PvfToken> tokens, IEnumerable<string> jobs)
    {
        var known = jobs.ToHashSet(StringComparer.Ordinal);
        var growths = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new Dictionary<(string, byte), JobWeapons>();
        int i = 0;
        string Text() => i < tokens.Count && tokens[i].Kind == 3 && tokens[i++].Text is { Length: > 0 } t ? t.ToLowerInvariant() : throw new InvalidDataException("Invalid smart-drop token");
        while (i < tokens.Count)
        {
            string job = Text(), growth = Text();
            if (!known.Contains(job)) throw new InvalidDataException("Unknown smart-drop job " + job);
            int index = growths.GetValueOrDefault(job, -1) + 1;
            if (index > 5 || (growth == "[none]") != (index == 0) || Text() != "[item]")
                throw new InvalidDataException("Invalid smart-drop growth order");
            var normal = new HashSet<string>(StringComparer.Ordinal);
            var legacy = new HashSet<string>(StringComparer.Ordinal);
            while (i < tokens.Count && !string.Equals(tokens[i].Text, "[/item]", StringComparison.OrdinalIgnoreCase))
            {
                string type = Text(), kind = NormalizeKind(Text());
                while (i < tokens.Count && tokens[i].Kind == 0) i++;
                switch (type)
                {
                    case "[weapon]": normal.Add(kind); break;
                    case "[weapon_legacy]": legacy.Add(kind); break;
                    case "[armor]": break;
                    default: throw new InvalidDataException("Unknown smart-drop equipment kind " + type);
                }
            }
            if (Text() != "[/item]" || normal.Count == 0 || legacy.Count == 0)
                throw new InvalidDataException("Incomplete smart-drop job row");
            result.Add((job, checked((byte)index)), new(normal, legacy));
            growths[job] = index;
        }
        return result;
    }

    public static Cn110WeaponBias Create(PvfGameContent content)
    {
        // Equipment and smart-drop tables use the character's PVF job tag, not its filename.
        var jobs = content.ProfessionSources().ToDictionary(p => checked((byte)p.Job),
            p => p.Character.Length > 1 && p.Character[1] is { Kind: 6, Text: { Length: > 0 } tag }
                ? tag.ToLowerInvariant() : throw new InvalidDataException("Missing PVF job tag in " + p.Path));
        var rules = ReadRules(content.Source.Read("etc/smartdropjobexpand.etc"), jobs.Values);
        var legacy = new HashSet<uint>();
        foreach (var table in PvfSpecialFields.Blocks(content.Source.Read("etc/dungeondroptablebygroup.etc"), "table"))
        {
            var target = PvfSpecialFields.Field(table, "target");
            if (target.Count != 1 || target[0].Text != "weapon legacy") continue;
            foreach (var section in PvfTokens.Sections(table, quotedLabels: false).Where(s => s.Name == "smart drop item"))
            {
                if (section.Values.Count % 2 != 0 || section.Values.Any(t => !t.IsInteger))
                    throw new InvalidDataException("Invalid legacy weapon pairs");
                for (int i = 0; i < section.Values.Count; i += 2)
                    if (section.Values[i].Bits > 0) legacy.Add(checked((uint)section.Values[i].Bits));
            }
        }
        var missing = new Weapon("", [], -1, false);
        var cache = new ConcurrentDictionary<uint, Weapon>();
        return new(id =>
        {
            var weapon = cache.GetOrAdd(id, key =>
            {
                var item = content.Items.FindEquipment(key);
                var rule = item == null ? null : PvfEquipmentRules.Read(item);
                if (rule?.Type != "[weapon]" || rule.MinimumLevel != 115) return missing;
                var parts = item!.Path.Replace('\\', '/').ToLowerInvariant().Split('/');
                int at = Array.IndexOf(parts, "weapon");
                if (at < 0 || at + 2 >= parts.Length) throw new InvalidDataException("Invalid weapon path " + item.Path);
                int rarity = checked((int)PvfNpcShopCatalog.Scalar(item, "[rarity]"));
                return new(parts[at + 1], rule.Jobs, rarity, legacy.Contains(key));
            });
            return ReferenceEquals(weapon, missing) ? null : weapon;
        }, jobs, rules);
    }

    public bool IsOwn(uint item, CharacterRecord player)
    {
        var weapon = lookup(item);
        return weapon != null && jobs.TryGetValue(player.Job, out var job) &&
            rules.TryGetValue((job, player.Growth), out var rule) && weapon.Jobs.Contains(job) &&
            (weapon.Legacy ? rule.Legacy : rule.Ordinary).Contains(weapon.Kind);
    }

    public uint Rebalance(uint selected, long[][] pool, Random random, CharacterRecord? player)
    {
        if (player == null || lookup(selected) is not { Rarity: >= 0 } original ||
            !jobs.TryGetValue(player.Job, out var job) || !rules.ContainsKey((job, player.Growth))) return selected;
        var eligible = pool.Where(r => r.Length == 2 && r[0] > 0 && r[0] <= uint.MaxValue && r[1] > 0 &&
            lookup((uint)r[0]) is { } w && w.Rarity == original.Rarity && w.Legacy == original.Legacy).ToArray();
        var own = eligible.Where(r => IsOwn((uint)r[0], player)).ToArray();
        var other = eligible.Where(r => !IsOwn((uint)r[0], player)).ToArray();
        if (own.Length == 0 || other.Length == 0) return selected;
        // Both categories must exist. Rarity and ordinary/legacy identity never change.
        return PvfMonsterDrops.Choose(random.Next(2) == 0 ? own : other, random);
    }
}

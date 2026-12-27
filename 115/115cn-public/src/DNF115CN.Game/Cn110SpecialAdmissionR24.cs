using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SpecialAdmissionR24
{
    public sealed record Rule(int Town, int Level, int Fame, int Growth, int PartyQuest, int MaxMembers, int Recruiting, int Waiting, IReadOnlySet<int> Dungeons);
    private sealed record Route(string Token, string Name, int Members = 0, string? PartyPath = null);

    private static readonly Dictionary<int, Route> Routes = new()
    {
        [101] = new("[moonlake]", "沉月湖", PartyPath: "contents/2025/moonlake/etc/moonlake.cos"),
        [103] = new("[temple_of_death]", "幽冥之女神殿", PartyPath: "contents/2025/templeofdeath/etc/templeofdeath.cos"),
        [106] = new("[bleeding_mine]", "赤红铁矿"),
        [108] = new("[u_nightmare]", "噩梦循环", 4),
        [109] = new("[u_nightmare_c]", "噩梦循环挑战", 1),
        [113] = new("[world_boss]", "世界领主感染地"),
        [116] = new("[grand_turtle_lib]", "星座灵龟大书库"),
        [117] = new("[castle_of_apostate]", "叛教者城堡"),
        [122] = new("[the_final_trial]", "最后的试炼"),
        [130] = new("[defOfAfterGlow]", "余烬之抵抗")
    };

    private readonly Lazy<IReadOnlyDictionary<int, Rule>> rules;
    private readonly Func<CharacterRecord, uint> fame;
    private readonly Func<CharacterRecord, int, bool> completed;

    public Cn110SpecialAdmissionR24(Func<string, IReadOnlyList<PvfToken>> read, Func<CharacterRecord, uint> fame,
        Func<CharacterRecord, int, bool> completed)
    {
        rules = new(() => Read(read));
        this.fame = fame;
        this.completed = completed;
    }

    public static IReadOnlyDictionary<int, Rule> Read(Func<string, IReadOnlyList<PvfToken>> read)
    {
        // Several world bosses share the same authored channel threshold.
        var fameRows = new Dictionary<int, int>();
        var dungeons = new Dictionary<int, HashSet<int>>();
        foreach (var row in PvfSpecialFields.Blocks(read("etc/dungeonetc/antievilinfo.etc"), "specific info"))
        {
            if (PvfSpecialFields.OptionalInteger(row, "channel kind") is not int type || !Routes.ContainsKey(type)) continue;
            int value = PvfSpecialFields.Integer(row, "channel enter min fame");
            if (value <= 0 || fameRows.TryGetValue(type, out int previous) && previous != value)
                throw new InvalidDataException($"Conflicting channel fame for {type}");
            fameRows[type] = value;
            if (!dungeons.TryGetValue(type, out var set)) dungeons[type] = set = new();
            set.Add(PvfSpecialFields.Integer(row, "dungeon index"));
        }
        var result = new Dictionary<int, Rule>();
        foreach (var row in PvfSpecialFields.Blocks(read("etc/cs_channeldetails.cos"), "channel info"))
        {
            int type = PvfSpecialFields.Integer(row, "type");
            if (!Routes.TryGetValue(type, out var route)) continue;
            var condition = PvfSpecialFields.Blocks(row, "enterable condition").Single();
            int town = PvfSpecialFields.Integer(row, "town index");
            int level = PvfSpecialFields.Integer(condition, "level");
            int growth = PvfSpecialFields.OptionalInteger(condition, "grow") ?? 0;
            int quest = 0, max = route.Members, recruiting = -1, waiting = -1;
            if (route.PartyPath != null)
            {
                var party = read(route.PartyPath);
                var start = PvfSpecialFields.Integers(party, "recruiting area");
                var lobby = PvfSpecialFields.Integers(party, "party waiting area");
                if (start.Length != 4 || lobby.Length != 4 || start[0] != town || lobby[0] != town)
                    throw new InvalidDataException($"Inconsistent recruitment town for {type}");
                recruiting = start[1];
                waiting = lobby[1];
                // Moon Lake lists only its first floor against channel 101 in antievilinfo.
                // Its own recruitment table names the second floor as the instance counter.
                dungeons[type].Add(PvfSpecialFields.Integer(party, "incount dungeon index"));
                quest = PvfSpecialFields.Integer(party, "need quest party join");
                max = PvfSpecialFields.Integer(party, "member limit for client");
            }
            if (!fameRows.TryGetValue(type, out int required) || town <= 0 || level <= 0 || growth < 0 ||
                !result.TryAdd(type, new(town, level, required, growth, quest, max, recruiting, waiting, dungeons[type])))
                throw new InvalidDataException($"Invalid special channel rule for {type}");
        }
        return result;
    }

    public bool Applies(ChannelScriptCatalog.Entry? entry) => entry != null && Routes.TryGetValue(entry.Type, out var route)
        && string.Equals(entry.Dungeon, route.Token, StringComparison.OrdinalIgnoreCase);

    // Inspect only the real Mine channel and an explicitly registered dungeon.
    public bool IsMine(ChannelScriptCatalog.Entry? entry, uint? dungeon)
        => entry?.Type == 106 && Applies(entry) && (!dungeon.HasValue ||
            rules.Value.TryGetValue(106,out var mine) && mine.Dungeons.Contains(unchecked((int)dungeon.Value)));

    public int? WorldBossDungeon(ChannelScriptCatalog.Entry? entry, DateOnly day, uint? requested=null)
    {
        if (entry?.Type!=113 || !Applies(entry)) return null;
        try
        {
            if (!rules.Value.TryGetValue(113,out var rule)) throw new InvalidDataException("Missing world boss channel rules");
            if (requested.HasValue && !rule.Dungeons.Contains(unchecked((int)requested.Value))) return null;
            return Cn110WorldBossDayR29.Select(day,rule.Dungeons);
        }
        catch (Exception ex) when (ex is IOException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("Cannot resolve the world boss dungeon list",ex); }
    }

    public int? SharedRuntime(ChannelScriptCatalog.Entry? entry, uint dungeon, DateOnly day)
    {
        if (entry?.Type is not (101 or 113 or 122 or 130) || !Applies(entry)) return null;
        if (!rules.Value.TryGetValue(entry.Type, out var rule) ||
            !rule.Dungeons.Contains(unchecked((int)dungeon))) return null;
        if (entry.Type == 113 && Cn110WorldBossDayR29.Select(day, rule.Dungeons) != unchecked((int)dungeon))
            throw new InvalidDataException("请选择今日感染地目标副本。");
        return entry.Type;
    }

    public bool IsMoonLake(ChannelScriptCatalog.Entry? entry, uint? dungeon = null)
    {
        if (entry?.Type != 101 || !Applies(entry)) return false;
        if (!dungeon.HasValue) return true;
        try { return rules.Value.TryGetValue(101, out var row) && row.Dungeons.Contains(unchecked((int)dungeon.Value)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException)
        { return false; }
    }

    public bool IsNightmare(ChannelScriptCatalog.Entry? entry, uint dungeon)
    {
        if (entry?.Type is not (108 or 109) || !Applies(entry)) return false;
        try { return rules.Value.TryGetValue(entry.Type,out var row) && row.Dungeons.Contains(unchecked((int)dungeon)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException)
        { return false; }
    }

    public Cn110MineRelayR29.Result CheckMine(byte[] title,CharacterRecord leader,Func<long,CharacterRecord?> find)
        => Cn110MineRelayR29.Check(title,leader,find,fame);

    // A null capacity checks channel-town access only. Party quests are not channel unlocks.
    public string? Refusal(ChannelScriptCatalog.Entry? entry, CharacterRecord player, int? capacity = null, uint town = 0, uint area = 0, uint? requestedDungeon = null)
    {
        if (!Applies(entry)) return null;
        int type = entry!.Type;
        string name = Routes[type].Name;
        Rule? rule;
        try { rules.Value.TryGetValue(type, out rule); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return $"{name}频道数据无法读取。";
        }
        if (requestedDungeon.HasValue && (rule == null || !rule.Dungeons.Contains(unchecked((int)requestedDungeon.Value)))) return null;
        if (rule == null) return $"{name}频道数据不完整。";
        if (player.Level < rule.Level || player.Growth < rule.Growth)
            return $"{name}需要等级 {rule.Level} 并满足频道转职要求。";
        uint actual = fame(player);
        if (actual < rule.Fame)
            return $"{name}需要名望 {rule.Fame}，当前 {actual}。";
        if (capacity is not int count) return null;
        if (town != rule.Town || rule.Recruiting >= 0 && area != rule.Recruiting && area != rule.Waiting)
            return $"请前往{name}招募区。";
        if (type == 106 && player.Awakening < 3) return "赤红铁矿接力角色需要完成三次觉醒。";
        if (rule.MaxMembers > 0 && (count < 1 || count > rule.MaxMembers)) return $"{name}队伍人数不符合要求，上限 {rule.MaxMembers} 人。";
        if (rule.PartyQuest > 0 && !completed(player, rule.PartyQuest))
            return $"{name}需要完成前置任务 {rule.PartyQuest}。";
        return null;
    }
}

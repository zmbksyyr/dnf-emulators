using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110AzureRecruitment
{
    public sealed record Rule(int Dungeon, int Counter, int Level, int Fame, int Capacity,
        int Town, int Recruiting, int Waiting, int Entries, int Rewards, PvfSingleDungeonCatalog.Group Group)
    {
        public int Fatigue { get; init; }
        public int LimitSeconds { get; init; }
        public int DisconnectSeconds { get; init; }
        public int SoloRevives { get; init; }
    }

    private readonly Lazy<Rule> rules;
    private readonly SqliteSpecialDungeonStore usage;
    private readonly SqliteSpecialDungeonBindings bindings;
    private readonly TimeSpan offset;
    private readonly TimeSpan reset;
    private readonly Cn115GmDropRules? gm;

    public Cn110AzureRecruitment(Func<Rule> read, SqliteSpecialDungeonStore usage,
        SqliteSpecialDungeonBindings bindings, Cn115FatigueOptions clock, Cn115GmDropRules? gm)
    {
        rules = new(() =>
        {
            try { return read(); }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or IOException or FormatException)
            {
                throw new InvalidDataException("Unsupported Azure recruitment resource", ex);
            }
        });
        this.usage = usage;
        this.bindings = bindings;
        this.gm = gm;
        offset = TimeSpan.FromMinutes(clock.UtcOffsetMinutes);
        reset = TimeSpan.FromHours(clock.ResetHour);
    }

    public static Rule Read(Func<string, IReadOnlyList<PvfToken>> read, PvfSingleDungeonCatalog quotas)
    {
        var main = read(PvfAzureMainCatalog.Path);
        int I(string name) => PvfSpecialFields.Integer(main, name);
        int dungeon = I("dungeon index");
        var group = quotas.Find(dungeon) ?? throw new InvalidDataException("Missing Azure weekly character roster");
        var fameRow = PvfSpecialFields.Blocks(read("etc/dungeonetc/antievilinfo.etc"), "specific info")
            .Single(row => PvfSpecialFields.OptionalInteger(row, "dungeon index") == dungeon);
        var fame = PvfSpecialFields.Blocks(fameRow, "difficult").Single();
        var recruiting = PvfSpecialFields.Integers(main, "recruiting area");
        var waiting = PvfSpecialFields.Integers(main, "party waiting area");
        if (fame.Count != 2 || fame[0].Text != "all" || !fame[1].IsInteger || fame[1].Bits <= 0 ||
            recruiting.Length != 4 || waiting.Length != 4 || recruiting[0] != waiting[0] ||
            group.ClearDungeon != dungeon || !group.HigherDungeon)
            throw new InvalidDataException("Unsupported Azure recruitment rules");
        int fatigue = I("need fatigue");
        int limit = I("dungeon clear limit time");
        int reconnect = I("disconnect wait time");
        var coins = PvfSpecialFields.Integers(main, "start coin");
        if (fatigue is <= 0 or > ushort.MaxValue || limit <= 0 || reconnect <= 0 || coins.Length != 2 || coins.Any(x => x <= 0))
            throw new InvalidDataException("Unsupported Azure entry cost, timer or revive settings");
        return new(dungeon, I("incount dungeon index"), I("need level"), fame[1].Bits, I("member limit for client"),
            recruiting[0], recruiting[1], waiting[1], I("weekly max dungeon incount"), I("weekly max reward count"), group)
            { Fatigue = fatigue, LimitSeconds = limit, DisconnectSeconds = reconnect, SoloRevives = coins[0] };
    }

    public string Describe(Quote quote)
    {
        var rule = rules.Value;
        return $"蔚蓝号本周剩余入场 {quote.Entries} 次，奖励 {quote.Rewards} 次。"
            + $"资源规则：入场 {rule.Fatigue} 疲劳，限时 {rule.LimitSeconds} 秒，断线保留 {rule.DisconnectSeconds} 秒，单人复活 {rule.SoloRevives} 次。当前开放招募。";
    }

    public sealed record Quote(string? Refusal, int Entries, int Rewards);

    public Quote Check(PartyCn115.CreateRequest request, uint town, uint area, CharacterRecord character,
        uint fame, DateTimeOffset now)
    {
        var rule = rules.Value;
        string week = PvfSingleDungeonCatalog.Period(rule.Group, now, offset, reset);
        var access = gm?.Access ?? new DungeonAccessSettings();
        int Entries(string counter, int limit) => Math.Max(0, limit -
            usage.Usage(character.AccountId, character.Id, "azure-main", week, counter, rule.Counter));
        var entries = Entries("entry", access.WeeklyLimit(rule.Entries));
        var rewards = Entries("reward", access.RewardLimit(rule.Rewards));
        string? reason = null;
        if (town != rule.Town || (area != rule.Recruiting && area != rule.Waiting))
            reason = "请前往蔚蓝号招募区。";
        else if (request.Capacity < 1 || request.Capacity > rule.Capacity)
            reason = $"蔚蓝号队伍最多 {rule.Capacity} 人。";
        else if (character.Level < rule.Level || fame < rule.Fame)
            reason = $"蔚蓝号需要角色等级 {rule.Level}、名望 {rule.Fame}。";
        else
        {
            var bound = bindings.Read(character.AccountId, rule.Group.Id, week);
            if (!bound.Contains(character.Id) && bound.Length >= access.WeeklyLimit(rule.Group.MaximumCharacters))
                reason = $"蔚蓝号本账号本周已登记 {bound.Length} 个角色。";
            else if (entries == 0)
                reason = "蔚蓝号本角色本周入场次数已用完。";
        }
        return new(reason, entries, rewards);
    }
}

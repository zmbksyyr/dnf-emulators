#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;
using DNF115CN.Persistence;
using Candidate = DNF115CN.Game.Protocol.PvfBoosterTable.Candidate;
using Group = DNF115CN.Game.Protocol.PvfBoosterTable.Group;
using Reward = DNF115CN.Game.Protocol.PvfOrdinaryRewards.Reward;

namespace DNF115CN.Game.Protocol;

/// <summary>Single-player epic tuning boundary. Never treat an intermediate booster or virtual item as equipment.</summary>
public sealed class PvfTuningBoundary
{
    public const uint Epic = 100005068, Boss = 109008634, EventTicket = 490720109, RegularTicket = 10419203, Material = 10362429;
    public const int TicketCount = 3, MaterialCount = 750;
    public const byte EpicDifficulty = 2;
    private const string DungeonPath = "contents/2026/skyofathousandseasofborder/dungeon/orderoftheborder_epic.dgn";
    private const string DropPath = "etc/rewardboostinfo/skyofathousandseasofborder/epic.ctp";
    private readonly Group fixedPool;
    private readonly (int Effect, int Weight, Group Pool)[] bonus;
    private readonly PvfRewardExpansion carriers;
    public sealed record Draw(uint FixedCarrier, int Effect, uint[] ExtraCarriers, Reward[] Rewards);

    public static bool Matches(QuestAdventureProfile profile) =>
        profile.Id == Epic && profile.Difficulty == EpicDifficulty && profile.Ordinary && profile.DungeonType == "boundary of attunement" &&
        profile.MinimumLevel == 115 && !profile.NoFatigue && profile.StartFatigue == 8 && profile.MinimumStartFatigue == 1 &&
        !profile.DisableDrop && profile.Rooms.Length == 1 && profile.Rooms[0].Map.MapId == 100001016 &&
        profile.Rooms[0].Map.Records.Count(actor => actor.Length >= 14 && BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8)) == Boss) == 1;

    public PvfTuningBoundary(PvfGameContent game, Cn115Inventory inventory)
    {
        var source = game.Source;
        Require(source.Fingerprint == PvfEndkeeperEntryCatalog.RequiredFingerprint, "baseline");
        var dungeon = source.Read(DungeonPath);
        var prices = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(dungeon,"required item with trans").Single(),"cost")
            .Select(x => PvfSpecialFields.Integers(x,"default")).ToArray();
        Require(prices.Length == 2 && prices[0].SequenceEqual(new[] { (int)RegularTicket, TicketCount }) &&
            prices[1].SequenceEqual(new[] { (int)Material, MaterialCount }) &&
            PvfSpecialFields.Integers(dungeon,"difficulty another dungeon").ElementAtOrDefault(EpicDifficulty) == Epic &&
            PvfSpecialFields.Integer(dungeon,"minimum required level") == 115 && PvfSpecialFields.Integer(dungeon,"limit party count") == 1 &&
            PvfSpecialFields.Integer(dungeon,"prohibit practice") == 1 && dungeon.Any(t => t.Label == "reward boost dungeon"), "entry");
        foreach (var item in new[] { RegularTicket, EventTicket, Material })
            Require(PvfStackableInventoryRules.Read(inventory.Stackable(item) ?? throw Bad("ticket")).Type == "[material]", "material type");
        var table = source.ReadCompiledTable(DropPath);
        var records = table.Records;
        Require(table.Sha256 == "52810da52a566db5e43acf9e50f84a1083b54eaf557e371ba62ff47265821d59" &&
            Number(records.Single(r => r.Name == "[dungeon index]").Cells.Single()) == Epic, "reward table identity");
        PvfCompiledCell[] Field(PvfCompiledRecord parent, string field) => records.Single(r => r.Parent == parent.Index && r.Name == field).Cells;
        int Value(PvfCompiledRecord parent, string field) => Number(Field(parent,field).Single());
        Group Pool(PvfCompiledRecord parent, int count)
        {
            var cells = Field(parent,"[drop list]");
            Require(cells.Length > 0 && cells.Length % 3 == 0 && count is >= 1 and <= 10, "drop shape");
            var pool = cells.Chunk(3).Select(t => new Candidate((uint)Number(t[2]), Number(t[1]), 1)).ToArray();
            Require(pool.All(i => i.Item != 0 && i.Weight > 0) && pool.Sum(i => i.Weight) == 1_000_000, "drop weights");
            return new Group(count,pool);
        }
        var fixedRows = records.Where(r => r.Name == "[fixed drop table]").OrderBy(r => Value(r,"[maze]")).ToArray();
        Require(fixedRows.Select(r => Value(r,"[maze]")).SequenceEqual(new[] { 0,1,2 }), "mazes");
        fixedPool = Pool(fixedRows[0],1);
        Require(fixedRows.All(r => Pool(r,1).Candidates.SequenceEqual(fixedPool.Candidates)), "fixed maze mismatch");
        bonus = records.Where(r => r.Name == "[additional drop table]").Select(r =>
            (Value(r,"[effect index]"),Value(r,"[select prob]"),Pool(r,Value(r,"[drop count]")))).ToArray();
        Require(bonus.Length == 14 && bonus.Select(r => r.Effect).Distinct().Count() == 12 && bonus.All(r => r.Weight > 0) &&
            bonus.Sum(r => r.Weight) == 1_000_000, "additional weights");
        var ids = bonus.SelectMany(r => r.Pool.Candidates).Concat(fixedPool.Candidates).Select(x => x.Item).Distinct().ToArray();
        Require(ids.Length == 24,"carrier coverage");
        var tables = ids.ToDictionary(id => id, id => PvfBoosterTable.Read(inventory.Stackable(id) ?? throw Bad("box"), allowEmpty:true));
        var virtualGroups = new Dictionary<uint,int>();
        foreach (uint id in tables.Values.SelectMany(groups => groups).SelectMany(g => g.Candidates).Select(i => i.Item).Distinct())
        {
            if (id == 0 || inventory.Rule(id) != null) continue;
            var item = inventory.Stackable(id) ?? throw Bad($"missing item {id}");
            if (PvfStackableInventoryRules.Read(item).Type != "[virtual]") continue;
            var idField = item.Sections.GetProperty("[smart drop group id]");
            virtualGroups.Add(id,idField[0][0].GetInt32());
        }
        Require(virtualGroups.Count == 21, "virtual coverage");
        var groupTables = PvfSpecialFields.Blocks(source.Read(PvfContentRewardPools.Path),"table")
            .Where(t => virtualGroups.ContainsValue(PvfSpecialFields.Integer(t,"group"))).ToDictionary(t => PvfSpecialFields.Integer(t,"group"));
        foreach (var (token,number) in virtualGroups)
        {
            var entries = PvfSpecialFields.Integers(groupTables[number],"smart drop item");
            Require(entries.Length > 0 && entries.Length % 2 == 0,"smart drop pairs");
            // [SERVER_POLICY] These four verified weapon groups contain 43 authored IDs, all weights zero.
            // Only here use equal weights. Never emit the virtual carrier or its placeholder booster.
            bool uniform = number is >= 21377 and <= 21380 && entries.Length == 86 && entries.Chunk(2).All(x => x[1] == 0);
            Require(entries.Chunk(2).All(x => x[0] > 0 && x[1] >= 0), "smart drop domain");
            var pool = entries.Chunk(2).Where(x => uniform || x[1] > 0).Select(x => new Candidate((uint)x[0], uniform ? 1 : x[1],1)).ToArray();
            Require(pool.Length > 0 && pool.All(x => inventory.Rule(x.Item) != null), $"equipment group {number}");
            tables.Add(token,new[] { new Group(1,pool) });
        }
        carriers = new PvfRewardExpansion(tables);
    }

    public static TuningEntry Payment(Cn115Inventory inventory)
    {
        var rules = new[] {EventTicket,RegularTicket,Material}.ToDictionary(id => id,
            id => PvfStackableInventoryRules.Read(inventory.Stackable(id) ?? throw Bad("missing material")));
        return new TuningEntry(EventTicket,RegularTicket,Material,TicketCount,MaterialCount,121,176,
            row => row.State.Length == 212 && rules.TryGetValue(row.Item,out var rule) &&
                Cn115MaterialInventory.CanConsume(row,rule) && !Cn115ItemExpiration.IsExpired(row.State,rule.ExpirationLocal,
                    DateTimeOffset.UtcNow,inventory.ItemsNeverExpire));
    }

    public Draw Roll(Random random)
    {
        uint Pick(Group pool) => PvfBoosterTable.Pick(pool,random.Next(1_000_000)).Item;
        uint fixedBox = Pick(fixedPool);
        int cursor = random.Next(1_000_000);
        foreach (var extra in bonus)
        {
            cursor -= extra.Weight;
            if (cursor >= 0) continue;
            var additional = Enumerable.Range(0,extra.Pool.Draws).Select(_ => Pick(extra.Pool)).ToArray();
            var loot = additional.Prepend(fixedBox).SelectMany(box => carriers.Roll(box,1,random))
                .GroupBy(row => row.Item).Select(g => new Reward(g.Key,checked((uint)g.Sum(row => (long)row.Count)))).ToArray();
            return new Draw(fixedBox,extra.Effect,additional,loot);
        }
        throw Bad("unmapped select probability");
    }

    private static int Number(PvfCompiledCell cell) => cell.Number is double v && v >= 0 && v <= int.MaxValue && v == Math.Truncate(v)
        ? (int)v : throw Bad("integral CTP value");
    private static InvalidDataException Bad(string message) => new("Tuning boundary: " + message);
    private static void Require(bool valid, string message) { if (!valid) throw Bad(message); }
}

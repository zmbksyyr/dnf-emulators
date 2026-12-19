using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace FreshRoot;

public sealed class MiangCatalog
{
    public sealed record CompassDef(int ItemId, int DungeonId, int Floor, bool Party, bool Damaged, int DamagedItemId, bool Special, bool Trade, int MinLevel, byte Difficulty, int EntryFatigue, int MinFatigue);
    public sealed record FloorDef(int Floor, int OptionCount, int AlterCount, int RequiredPower, byte NormalCount, byte FollowerCount, CompassDef[] Compasses);
    public sealed record OddDef(int ItemId, bool Real, int Rarity, int Grade, string[] Mounts, string Attach);
    public sealed record OddOptionDef(byte Id, string Name, string Mount, int Minimum, int Maximum, int MinimumPower, int MaximumPower);
    public sealed record OptionWeight(byte Option, int Weight);
    public sealed record CompassOptionGroup(int Weight, OptionWeight[] Options);
    public sealed record WeightedOddOption(byte Type, int Minimum, int Maximum, int Weight);
    public sealed record EffectComponent(string Type, int Value);
    public sealed record InstanceEffect(byte Id, string Type, int Value, EffectComponent[] Components);
    public sealed record DropItemEntry(int Item, int Weight);
    public sealed record DropGroup(DropItemEntry[] Items);
    public sealed record CraftCost(int Material, int Count, int Gold);
    public sealed record DisjointCost(int Material, int Count);
    public sealed record OddTemplate(int ItemId, string Attach, int Rank, string[] Mounts);
    public sealed record VirtualAlgorithm(int Weight, string Grade, string Options);
    public sealed record SealTable(int Material, Dictionary<int, int> Grades, Dictionary<string, int> Exceptions);
    public sealed record ShopMaterial(uint Item, long Amount, bool AccountCommon);
    public sealed record ShopLimit(string Owner, string Period, int Maximum);
    public sealed record ShopOffer(uint NpcId, uint ShopId, long ItemId, string DisplayName, long Gold, ShopMaterial[] Materials, ShopLimit[] Limits, bool SinglePurchase, int MinimumPurchaseLevel);

    public sealed record CatalogData(
        int ChannelTown,
        int Gate,
        int PowerSeparation,
        uint[] DisassemblyNpcs,
        FloorDef[] Floors,
        Dictionary<long, OddDef> OddDefinitions,
        OddOptionDef[] RealOddOptions,
        OddOptionDef[] VirtualOddOptions,
        Dictionary<int, CompassOptionGroup[]> OptionGroupsByFloor,
        Dictionary<string, WeightedOddOption[]> OddPools,
        Dictionary<byte, InstanceEffect> Effects,
        Dictionary<string, DropGroup[]> Drops,
        Dictionary<string, CraftCost> CompoundCosts,
        Dictionary<string, int[]> CompoundRates,
        OddTemplate[] RealOddTemplates,
        OddTemplate[] VirtualOddTemplates,
        VirtualAlgorithm[] VirtualAlgorithms,
        SealTable SealReal,
        SealTable SealVirtual,
        Dictionary<string, DisjointCost> DisjointCosts,
        int[] CompassUpgradeRates,
        byte[] FusionOptionsSingle,
        byte[] FusionOptionsParty,
        Dictionary<int, int> RealFusionRates,
        ShopOffer[] ShopOffers
    );

    public sealed record DungeonMonster(int Code, int Level, int X, int Y, int Type, bool Boss);
    public sealed record MapTemplate(int MapId, DungeonMonster[] Monsters, int[][] EventPos);
    public sealed record DungeonRoomRef(int Index, int X, int Y, int MapId, int Gates);
    public sealed record Maze(int Weight, int[] Maps);
    public sealed record DungeonTemplate(int DungeonId, int BasisLevel, int Width, int Height, int StartX, int StartY, int BossX, int BossY, int[] Common, int[] Follower, int[] Villain, int[] Boss, DungeonRoomRef[] Rooms, int BaseNormal, int BaseFollower, int[] Altars, Maze[] Layouts)
    {
        public DungeonTemplate SelectMaze(int roll)
        {
            foreach (var layout in Layouts)
            {
                if ((roll -= layout.Weight) >= 0) continue;
                return this with { Rooms = Rooms.Select(r => r with { MapId = layout.Maps[r.Index] }).ToArray() };
            }
            throw new InvalidDataException($"Invalid Miang maze weights {DungeonId}");
        }
    }
    public sealed record DungeonData(Dictionary<int, DungeonTemplate> Dungeons, Dictionary<int, MapTemplate> Maps);

    public static readonly Lazy<MiangCatalog> Instance = new(() => new MiangCatalog());
    public static MiangCatalog Current => Instance.Value;

    public CatalogData Data { get; }
    public DungeonData Dungeons { get; }
    public Dictionary<int, FloorDef> FloorsById { get; }
    public Dictionary<long, CompassDef> CompassesByItemId { get; }
    public Dictionary<int, CompassDef> CompassesByDungeonId { get; }
    public Dictionary<(uint Npc, uint Shop, long Item), ShopOffer> ShopOffersByKey { get; }

    // Official 1~18重未央幻境宝箱 item IDs (account-bound clear chests, from PVF)
    // We also fall back to drop tables if needed.
    public const uint MaterialRealSoul = 490015887u; // 辟邪玉魂
    public const uint MaterialVirtualEssence = 490015886u; // 玉荣精华

    private MiangCatalog()
    {
        using (var s = typeof(MiangCatalog).Assembly.GetManifestResourceStream("FreshRoot.miang-catalog.json.gz")!)
        using (var gz = new GZipStream(s, CompressionMode.Decompress))
            Data = JsonSerializer.Deserialize<CatalogData>(gz)!;

        using (var s = typeof(MiangCatalog).Assembly.GetManifestResourceStream("FreshRoot.miang-dungeons.json.gz")!)
        using (var gz = new GZipStream(s, CompressionMode.Decompress))
            Dungeons = JsonSerializer.Deserialize<DungeonData>(gz)!;

        FloorsById = Data.Floors.ToDictionary(f => f.Floor);
        CompassesByItemId = Data.Floors.SelectMany(f => f.Compasses).ToDictionary(c => (long)c.ItemId);
        CompassesByDungeonId = Data.Floors.SelectMany(f => f.Compasses).GroupBy(c => c.DungeonId).ToDictionary(g => g.Key, g => g.First());
        ShopOffersByKey = Data.ShopOffers.ToDictionary(o => (o.NpcId, o.ShopId, o.ItemId));
    }

    public bool IsOdd(long itemId) => Data.OddDefinitions.ContainsKey(itemId);
    public OddDef? FindOdd(long itemId) => Data.OddDefinitions.GetValueOrDefault(itemId);
    public bool IsCompass(long itemId) => CompassesByItemId.ContainsKey(itemId);
    public CompassDef? FindCompass(long itemId) => CompassesByItemId.GetValueOrDefault(itemId);
    public bool IsMiangDungeon(uint dungeonId) => Dungeons.Dungeons.ContainsKey((int)dungeonId);
    public DungeonTemplate? FindDungeon(uint dungeonId) => Dungeons.Dungeons.GetValueOrDefault((int)dungeonId);
    public MapTemplate? FindMap(int mapId) => Dungeons.Maps.GetValueOrDefault(mapId);

    public static int RarityRank(int rarity) => rarity switch
    {
        2 => 1, // rare
        3 => 2, // unique
        6 => 3, // legendary
        4 => 4, // epic
        _ => 1
    };

    public static string RarityName(int rarity) => rarity switch
    {
        2 => "rare",
        3 => "unique",
        6 => "legendary",
        4 => "epic",
        _ => "rare"
    };

    public static int PickWeight(IReadOnlyList<int> weights, Random? rng = null)
    {
        int total = 0;
        for (int i = 0; i < weights.Count; i++) total += weights[i];
        if (total <= 0) return 0;
        int roll = rng?.Next(total) ?? RandomNumberGenerator.GetInt32(total);
        for (int i = 0; i < weights.Count; i++)
        {
            if ((roll -= weights[i]) < 0) return i;
        }
        return weights.Count - 1;
    }

    public int VirtualOddPower(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 153) return 0;
        var opts = Data.VirtualOddOptions;
        int sum = 0;
        for (int i = 0; i < 4; i++)
        {
            int id = raw[128 + i];
            if (id == 0 || id > opts.Length) continue;
            var opt = opts[id - 1];
            int val = raw[132 + i];
            int denom = val > 0 ? opt.Maximum : Math.Abs(opt.Minimum);
            int maxPow = val > 0 ? opt.MaximumPower : opt.MinimumPower;
            int p = val >= denom ? maxPow : (denom != 0 ? (int)((float)maxPow * val / denom) : 0);
            sum += Math.Max(1, p);
        }
        return sum;
    }

    public int OddGrade(OddOptionDef option, int value)
    {
        int result = 0;
        int cur = option.Minimum;
        int sep = Data.PowerSeparation;
        for (int i = 1; i <= sep; i++)
        {
            int lo, hi;
            if (option.Minimum >= 0)
            {
                lo = option.Minimum == option.Maximum ? option.Minimum : (option.Maximum * (i - 1) / sep + option.Minimum);
                hi = option.Minimum == option.Maximum ? option.Maximum : (option.Maximum * i / sep);
            }
            else
            {
                lo = cur == 0 ? 1 : cur;
                hi = lo + (option.Maximum - option.Minimum) / sep - 1;
                cur = hi + 1;
            }
            if (value >= lo && value <= hi) result = i;
        }
        return result;
    }

    public CraftCost SealCost(OddDef odd, ReadOnlySpan<byte> raw)
    {
        var table = odd.Real ? Data.SealReal : Data.SealVirtual;
        var opts = odd.Real ? Data.RealOddOptions : Data.VirtualOddOptions;
        int total = 0;
        for (int i = 0; i < 4; i++)
        {
            int id = raw[128 + i];
            if (id == 0 || id > opts.Length) continue;
            var opt = opts[id - 1];
            int val = odd.Real ? (sbyte)raw[132 + i] : raw[132 + i];
            int grade = OddGrade(opt, val);
            total += table.Exceptions.TryGetValue(opt.Name, out int exc) ? exc : table.Grades.GetValueOrDefault(grade);
        }
        return new CraftCost(table.Material, total, 0);
    }

    public CraftCost? GetCompoundCost(OddDef odd, bool materialOnly)
        => Data.CompoundCosts.GetValueOrDefault($"{(odd.Real ? 1 : 0)}:{odd.Rarity}:{(materialOnly ? 1 : 0)}");

    public DisjointCost? GetDisjointCost(OddDef odd)
        => Data.DisjointCosts.GetValueOrDefault($"{(odd.Real ? 1 : 0)}:{odd.Rarity}");

    public int[] GetCompoundRates(bool real, string type, string a, string b)
    {
        if (Data.CompoundRates.TryGetValue($"{(real ? 1 : 0)}:{type}:{a}:{b}", out var r)) return r;
        if (Data.CompoundRates.TryGetValue($"{(real ? 1 : 0)}:{type}:{b}:{a}", out r)) return r;
        return new[] { 0, 0, 100 };
    }

    public byte[] CreateOddRaw(long itemId, int floor = 1, Random? rng = null)
    {
        var odd = FindOdd(itemId) ?? throw new ArgumentOutOfRangeException(nameof(itemId));
        var raw = new byte[153];
        BitConverter.GetBytes((uint)itemId).CopyTo(raw, 2);
        BitConverter.GetBytes(999999998u).CopyTo(raw, 6);
        raw[13] = (byte)(odd.Attach == "sealing" ? 1 : 0);

        int count = RarityRank(odd.Rarity);
        var used = new HashSet<byte>();
        int power = 0;
        int f = Math.Clamp(floor, 1, 18);
        for (int i = 0; i < count; i++)
        {
            string mount = odd.Mounts[Math.Min(i, odd.Mounts.Length - 1)];
            if (!Data.OddPools.TryGetValue($"{(odd.Real ? 1 : 0)}:{mount}:{f}", out var pool)) continue;
            var filtered = pool.Where(o => o.Weight > 0 && (odd.Real || !used.Contains(o.Type))).ToArray();
            if (filtered.Length == 0) continue;
            var chosen = filtered[PickWeight(filtered.Select(o => o.Weight).ToArray(), rng)];
            int lo = Math.Min(chosen.Minimum, chosen.Maximum);
            int hi = Math.Max(chosen.Minimum, chosen.Maximum);
            int val = rng?.Next(lo, hi + 1) ?? RandomNumberGenerator.GetInt32(lo, hi + 1);
            raw[128 + i] = chosen.Type;
            raw[132 + i] = odd.Real ? unchecked((byte)(sbyte)Math.Clamp(val, -128, 127)) : (byte)Math.Clamp(val, 0, 255);
            if (!odd.Real) used.Add(chosen.Type);
            power += Math.Abs(val) * Data.PowerSeparation;
        }
        if (!odd.Real) power = VirtualOddPower(raw);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(136), (ushort)Math.Min(power, 65535));
        return raw;
    }

    public static int VillainCode(string type) => type switch
    {
        "AddVillainFirst" => 407000676, "AddVillainSecond" => 407000677,
        "AddVillainThrid" or "AddVillainThird" => 407000678, "AddVillainFourth" => 407000683,
        _ => 0
    };

    public int[] Villains(byte[] raw) => raw.Skip(128).Take(8)
        .Select(o => VillainCode(Data.Effects.GetValueOrDefault(o)?.Type ?? ""))
        .Where(id => id != 0).ToArray();

    // Only newly issued tickets receive the default follower count. An empty
    // altar after a reroll is intentional, even when the floor allows more.
    private void InitializeCounts(CompassDef c, byte[] raw)
    {
        if (!c.Damaged && !c.Special)
            raw[137] = checked((byte)Dungeons.Dungeons[c.DungeonId].BaseFollower);
        NormalizeCounts(c,raw);
    }

    public void NormalizeCounts(CompassDef c, byte[] raw)
    {
        var t = Dungeons.Dungeons[c.DungeonId];
        var f = FloorsById[c.Floor];
        if (c.Special) { raw[136] = raw[137] = 0; return; }
        int power = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(138));
        int extra = Math.Min((int)f.NormalCount, power / Math.Max(1,(int)f.FollowerCount));
        int capacity = t.Rooms.Where(r => r.Index != 0 && !t.Altars.Contains(r.Index)
            && (r.X != t.BossX || r.Y != t.BossY)).Sum(r => Dungeons.Maps[r.MapId].EventPos.Length);
        int normal = Math.Min(capacity, t.BaseNormal + extra);
        int free = Math.Max(0, t.Altars.Length - Villains(raw).Length);
        // A pre-fix ticket copied BOTH upgrade fields. That pair could never fit
        // the altar count. Never infer followers from a stored zero or a damaged pass.
        bool legacy = !c.Damaged && raw[137] > t.Altars.Length &&
            raw[136] == f.NormalCount && raw[137] == f.FollowerCount;
        int stored = legacy ? t.BaseFollower : raw[137];
        raw[136] = checked((byte)(c.Damaged ? Math.Min(raw[136],normal) : normal));
        raw[137] = checked((byte)Math.Min(stored,free));
    }

    public byte[] CreateCompassRaw(long itemId, Random? rng = null)
    {
        var compass = FindCompass(itemId) ?? throw new ArgumentOutOfRangeException(nameof(itemId));
        var floor = FloorsById[compass.Floor];
        var raw = new byte[153];
        BitConverter.GetBytes((uint)itemId).CopyTo(raw, 2);
        BitConverter.GetBytes(1u).CopyTo(raw, 6);
        var groups = Data.OptionGroupsByFloor[compass.Floor].Where(g => g.Weight > 0).ToList();
        for (int i = 0; i < floor.OptionCount && groups.Count > 0; i++)
        {
            if (Villains(raw).Length >= floor.AlterCount)
                groups.RemoveAll(g => g.Options.All(o => VillainCode(Data.Effects[o.Option].Type) != 0));
            if (groups.Count == 0) break;
            int gIdx = PickWeight(groups.Select(g => g.Weight).ToArray(), rng);
            var opts = groups[gIdx].Options;
            raw[128 + i] = opts[PickWeight(opts.Select(o => o.Weight).ToArray(), rng)].Option;
            groups.RemoveAt(gIdx);
        }
        InitializeCounts(compass, raw);
        return raw;
    }

    public int DropBonus(ReadOnlySpan<byte> options, long itemId)
    {
        string target;
        if (CompassesByItemId.TryGetValue(itemId, out var c))
            target = c.Party ? "PartyCompassAdditionalDrop" : "CompassAdditionalDrop";
        else if (IsOdd(itemId))
            target = "OddAdditionalDrop";
        else
            return 0;

        int bonus = 0;
        for (int i = 0; i < options.Length; i++)
        {
            byte opt = options[i];
            if (opt == 0 || !Data.Effects.TryGetValue(opt, out var eff)) continue;
            if (eff.Type == target) bonus += eff.Value;
            foreach (var comp in eff.Components)
                if (comp.Type == target) bonus += comp.Value;
        }
        return bonus;
    }

    public List<int> RollDropItems(int floor, string role, bool party, ReadOnlySpan<byte> options, Random rng)
    {
        var result = new List<int>();
        if (!Data.Drops.TryGetValue($"{Math.Clamp(floor, 1, 18)}:{role}:{(party ? 1 : 0)}", out var groups))
            return result;

        const int scale = 100000;
        foreach (var g in groups)
        {
            var weighted = new (int Item, int Weight)[g.Items.Length];
            int total = 0;
            for (int i = 0; i < g.Items.Length; i++)
            {
                int bonus = DropBonus(options, g.Items[i].Item);
                int w = (int)((long)g.Items[i].Weight * (100 + bonus) / 100);
                if (w < 0) w = 0;
                weighted[i] = (g.Items[i].Item, w);
                total += w;
            }
            if (total <= 0) continue;
            int count = total / scale;
            if (rng.Next(scale) < total % scale) count++;
            for (int draw = 0; draw < count; draw++)
            {
                int roll = rng.Next(total);
                for (int i = 0; i < weighted.Length; i++)
                {
                    if ((roll -= weighted[i].Weight) < 0)
                    {
                        result.Add(weighted[i].Item);
                        break;
                    }
                }
            }
        }
        return result;
    }
}

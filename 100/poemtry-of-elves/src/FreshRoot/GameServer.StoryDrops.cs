using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // PVF itemdropinfo_monseter, itemdropinfo_common, equipment and stackable creation tables.
    private sealed record StoryRules(int[][] Rates, int[] Rarity, double[] Type, double[] Difficulty,
        double[] Party, int[][] Gold, int[][] Ranges, int[][] Gear, int[][] Stacks);
    private static readonly Lazy<StoryRules> Story = new(() =>
    {
        using var input = PvfAssetCache.Open("FreshRoot.story-drops.json.gz");
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<StoryRules>(gzip)!;
    });

    // worlddrop.etc, monster [item], and direct monster rows in independent_drop.etc.
    // Source, level/monster, material, ppm, count. Independent rows use five
    // difficulty rates followed by five counts. Conditional lists stay separate.
    private static readonly Lazy<ILookup<(int Source,int Key),int[]>> MaterialRules = new(() =>
    {
        using var input = PvfAssetCache.Open("FreshRoot.story-materials.json");
        return JsonSerializer.Deserialize<int[][]>(input)!.ToLookup(r => (r[0],r[1]));
    });

    private static readonly Lazy<HashSet<long>> StoryMaterialIds = new(() =>
        MaterialRules.Value.SelectMany(group => group).Select(r => (long)r[2]).ToHashSet());

    // PVF world, monster [item], independent and monster-card tables, in that order.
    // Each row contains source, level/monster, item, inventory start, then either
    // rate in ppm and count or five difficulty rates followed by five counts.
    private static readonly Lazy<ILookup<(int Source,int Key),int[]>> ExtraRules = new(() =>
    {
        using var input = PvfAssetCache.Open("FreshRoot.story-extra-drops.json");
        var rows = JsonSerializer.Deserialize<int[][]>(input)!;
        if (rows.Any(r => r.Length != (r[0] >= 2 ? 14 : 6) || r[0] is <0 or >3 ||
                          r[3] is not (9 or 65 or 233 or 289)) ||
            rows.DistinctBy(r => (r[0],r[1],r[2])).Count() != rows.Length)
            throw new System.IO.InvalidDataException("Invalid story drop table");
        return rows.ToLookup(r => (r[0],r[1]));
    });

    // independent_drop.etc [list] entries: one selection per successful group.
    // Monster, five difficulty rates, then (page ID, relative weight) pairs.
    private static readonly Lazy<ILookup<int,int[]>> StoryBooks = new(() =>
    {
        using var input=PvfAssetCache.Open("FreshRoot.story-book-drops.json");
        var groups=JsonSerializer.Deserialize<int[][]>(input)!;
        if(groups.Any(g=>g.Length<8 || g.Length%2!=0 || g.Skip(6).Any(x=>x<=0)))
            throw new System.IO.InvalidDataException("Invalid story book group");
        return groups.ToLookup(g=>g[0]);
    });

    private static readonly Lazy<Dictionary<long,int>> ExtraTabs = new(() =>
        ExtraRules.Value.SelectMany(g => g).GroupBy(r => (long)r[2])
            .ToDictionary(g => g.Key, g => g.Select(r => r[3]).Distinct().Single()));

    public static int StoryDropTab(long item) => ExtraTabs.Value.GetValueOrDefault(item);

    internal static int StoryStackLimit(long item) => item switch
    {
        >=1107 and <=1111 or >=1113 and <=1117 or 2683441 => 1000,
        _ => StoryDropTab(item) == 289 ? 100 : int.MaxValue
    };

    public static IEnumerable<(long Item,long Count)> StoryExtras(int level,uint monster,int difficulty,Random rng)
    {
        if (level <= 0 || monster == 0) yield break;
        int tier = Math.Clamp(difficulty,0,4);
        var rules = ExtraRules.Value;
        for (int source = 0; source <= 3; source++)
        {
            int key = source == 0 ? level : (int)monster;
            foreach (var rule in rules[(source,key)])
            {
                int rate = rule[source < 2 ? 4 : 4+tier];
                int count = rule[source < 2 ? 5 : 9+tier];
                if (rate > 0 && count > 0 && rng.Next(1_000_000) < rate)
                    yield return (rule[2], count);
            }
        }
        foreach (var group in StoryBooks.Value[(int)monster])
        {
            if (rng.Next(1_000_000) >= group[1+tier]) continue;
            int total = 0;
            for (int j=7; j<group.Length; j+=2) total=checked(total+group[j]);
            int draw = rng.Next(total);
            for (int j=6; j<group.Length; j+=2)
            {
                draw -= group[j+1];
                if (draw >= 0) continue;
                yield return (group[j],1L);
                break;
            }
        }
    }

    public static bool IsStoryMaterial(long id) => StoryMaterialIds.Value.Contains(id);

    public static IEnumerable<(long Item,long Count)> StoryMaterials(int level, uint monster, int difficulty, Random rng)
    {
        if (level <= 0 || monster == 0) yield break;
        var rules = MaterialRules.Value;
        int tier = Math.Clamp(difficulty,0,4);
        for (int source = 0; source <= 2; source++)
        {
            int key = source == 0 ? level : (int)monster;
            foreach (var rule in rules[(source,key)])
            {
                int rate = source == 2 ? rule[3+tier] : rule[3];
                int count = source == 2 ? rule[8+tier] : rule[4];
                if (rate > 0 && count > 0 && rng.Next(1_000_000) < rate)
                    yield return (rule[2],count);
            }
        }
    }

    public static List<(long Item,long Count)> StoryLoot(int level, int kind, int difficulty, int members, Random rng)
    {
        var result = new List<(long,long)>();
        var rules = Story.Value;
        level = Math.Clamp(level, 1, rules.Gold.Length);
        var rates = rules.Rates.First(r => level >= r[0] && level <= r[1]);
        var range = rules.Ranges[level - 1];
        int min = Math.Max(1,level - range[1]), end = level + range[2];
        bool Roll(int category)
        {
            double p = rates[category + 2] * rules.Type[category * 4 + Math.Clamp(kind,0,3)]
                * rules.Difficulty[category * 5 + Math.Clamp(difficulty,0,4)]
                * rules.Party[category * 4 + Math.Clamp(members,1,4) - 1];
            return rng.Next(10000) < Math.Floor(p);
        }
        int RarityRoll()
        {
            int value = rng.Next(1,1000001);
            return Array.FindIndex(rules.Rarity, limit => value <= limit);
        }
        if (Roll(0))
        {
            var gold = rules.Gold[level - 1];
            result.Add((0, Math.Max(1, gold[1] * (100 + rng.Next(-gold[2], gold[2]+1)) / 100)));
        }
        if (Roll(1))
        {
            int rarity = RarityRoll();
            var pool = rules.Stacks.Where(r => r[1] >= min && r[1] < end).ToArray();
            var matches = pool.Where(r => r[2] == rarity).ToArray();
            if (matches.Length == 0) matches = pool.Where(r => r[2] == 0).ToArray();
            if (matches.Length > 0) result.Add((matches[rng.Next(matches.Length)][0],1));
        }
        if (Roll(2))
        {
            int rarity = RarityRoll();
            var pool = rules.Gear.Where(r => r[3] == rarity && r[1] >= min && r[1] < end && r[2] <= level + 2).ToArray();
            long weight = pool.Sum(r => (long)r[4]);
            if (weight > 0)
            {
                long draw = rng.NextInt64(weight);
                foreach (var gear in pool)
                    if ((draw -= gear[4]) < 0) { result.Add((gear[0],1)); break; }
            }
        }
        return result;
    }
}

public sealed partial class GameServer
{
    private static readonly Lazy<HashSet<uint>> StoryDungeonIds = new(() =>
        SirocoQuestChain.Layouts.Value.Select(l => l.Dungeon).ToHashSet());

    // 普通副本/剧情副本/自动生成副本统一使用 PVF 怪物掉落表；
    // 仅排除专用玩法（智慧引导/风暴航路/特殊战役/教程/修炼场/PVF 标记禁掉落的副本）。
    private static bool IsStoryDropRoom(GameSession s) =>
        s.Selected != null && s.DungeonId != 0 && s.SpecialRunKind == 0
        && s.MiangRun == null && s.SiroccoChallenge == null
        && s.DungeonId is not (100000151u or 100000003u)
        && !TutorialCatalog.IsTutorial(s.DungeonId) && !Packets.IsTrainingRoom(s.DungeonId)
        && !DungeonDropRules.IsNoDrop(s.DungeonId)
        && !ExileRun.IsExileDungeon(s.DungeonId) && (!BlackCrowRun.IsBlackCrowDungeon(s.DungeonId) || BlackCrowRun.IsDailyDungeon(s.DungeonId))
        && !CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId) && !OzmaRun.IsOzmaDungeon(s.DungeonId)
        && !PreyRun.IsPreyDungeon(s.DungeonId) && !SiroccoDungeons.IsRaidDungeon(s.DungeonId)
        && !AntonRaidCatalog.IsAntonRaidDungeon((int)s.DungeonId)
        && (SpecialDungeons.Find(s.DungeonId) == null || GuildDungeon.Find(s.DungeonId) != null);

    // Called only after the current room and duplicate death checks in op39.
    private List<DungeonGroundDrop> RollStoryDrops(GameSession s, ushort actor) =>
        RollStoryDropsWithRandom(s, actor, Random.Shared);

    private List<DungeonGroundDrop> RollStoryDropsWithRandom(GameSession s, ushort actor, Random rng)
    {
        var drops = new List<DungeonGroundDrop>();
        if (!IsStoryDropRoom(s) || s.Selected == null || Packets.IsExtendedFriend(s.MapId,actor)) return drops;
        var mob = RoomMonstersFor(s).FirstOrDefault(m => m.Item1 == actor);
        if (mob.Item2 == 0 || mob.Item5 == 1) return drops;
        int members = s.PartyId == 0 ? 1 : _parties.Members(s.PartyId).Count;
        var run = s.StoryParty?.Party == s.PartyId ? s.StoryParty : null;
        var loot = DungeonRewards.StoryLoot(mob.Item3,mob.Item4,s.DungeonDifficulty,members,rng);
        if (mob.Item4 is 3 or 8)
        {
            foreach (var (item, count) in BossDropCatalog.RollIndependent(mob.Item2, s.DungeonDifficulty, rng))
            {
                loot.Add((item, count));
                _log.Write($"DIAG story-independent-drop dungeon={s.DungeonId} map={s.MapId} monster={mob.Item2} item={item} count={count}");
            }
            if (SpecialRewardCatalog.TryRollSmartDrop(s.DungeonId, s.Selected?.Job ?? -1, rng, out uint smartItem))
            {
                loot.Add((smartItem, 1));
                _log.Write($"DIAG story-smart-drop dungeon={s.DungeonId} map={s.MapId} monster={mob.Item2} item={smartItem}");
            }
        }
        if (run != null)
        {
            // One gold roll per actor, including a miss. Gear and materials stay personal.
            var key = (s.MapId,actor);
            if (!run.Coins.TryGetValue(key,out var coin))
            {
                long amount = loot.FirstOrDefault(r=>r.Item==0).Count;
                coin = amount>0 ? new DungeonGroundDrop((uint)System.Threading.Interlocked.Increment(ref partyDropSequence),
                    run.NextScene(),0,amount,s.MapId) : null;
                run.Coins.Add(key,coin);
                if (coin!=null) run.GoldKeys.Add(coin.Key);
            }
            if (coin!=null && !run.Winners.ContainsKey(coin.Key) && s.GroundDrops.TryAdd(coin.Key,coin))
                drops.Add(coin);
            loot.RemoveAll(r=>r.Item==0);
        }
        foreach (var (item,count) in loot.Concat(DungeonRewards.StoryMaterials(mob.Item3,mob.Item2,s.DungeonDifficulty,rng))
            .Concat(DungeonRewards.StoryExtras(mob.Item3,mob.Item2,s.DungeonDifficulty,rng)))
        {
            ushort scene = run?.NextScene() ?? checked((ushort)(2000 + (s.GroundDropCounter % 60000)));
            uint key = run==null ? 200000u + (uint)(++s.GroundDropCounter) : (uint)System.Threading.Interlocked.Increment(ref partyDropSequence);
            var drop = new DungeonGroundDrop(key,scene,StormMaterials.Material(s.DungeonId,item),count,s.MapId);
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        if (drops.Count != 0)
            _log.Write($"DIAG story-ground38 dungeon={s.DungeonId} map={s.MapId} actor={actor} monster={mob.Item2} drops={string.Join(",",drops.Select(d=>$"{d.Key}:{d.Item}x{d.Count}"))}");
        return drops;
    }
}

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
        using var input = typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-drops.json.gz")!;
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<StoryRules>(gzip)!;
    });

    // worlddrop.etc, monster [item], and direct monster rows in independent_drop.etc.
    // Source, level/monster, material, ppm, count. Independent rows use five
    // difficulty rates followed by five counts. Conditional lists stay separate.
    private static readonly Lazy<ILookup<(int Source,int Key),int[]>> MaterialRules = new(() =>
    {
        using var input = typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-materials.json")!;
        return JsonSerializer.Deserialize<int[][]>(input)!.ToLookup(r => (r[0],r[1]));
    });

    private static readonly Lazy<HashSet<long>> StoryMaterialIds = new(() =>
        MaterialRules.Value.SelectMany(group => group).Select(r => (long)r[2]).ToHashSet());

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

    private static bool IsStoryDropRoom(GameSession s) =>
        s.SpecialRunKind == 0 && s.MiangRun == null && s.SiroccoChallenge == null
        && s.DungeonId is not (100000151u or 100000003u) && !TutorialCatalog.IsTutorial(s.DungeonId)
        && (StoryDungeonIds.Value.Contains(s.DungeonId) || s.SirocoChainQuest != 0);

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
        foreach (var (item,count) in loot.Concat(DungeonRewards.StoryMaterials(mob.Item3,mob.Item2,s.DungeonDifficulty,rng)))
        {
            ushort scene = run?.NextScene() ?? checked((ushort)(2000 + s.GroundDrops.Count));
            uint key = run==null ? 200000u + scene : (uint)System.Threading.Interlocked.Increment(ref partyDropSequence);
            var drop = new DungeonGroundDrop(key,scene,item,count,s.MapId);
            s.GroundDrops.Add(key,drop);
            drops.Add(drop);
        }
        if (drops.Count != 0)
            _log.Write($"DIAG story-ground38 dungeon={s.DungeonId} map={s.MapId} actor={actor} monster={mob.Item2} drops={string.Join(",",drops.Select(d=>$"{d.Key}:{d.Item}x{d.Count}"))}");
        return drops;
    }
}

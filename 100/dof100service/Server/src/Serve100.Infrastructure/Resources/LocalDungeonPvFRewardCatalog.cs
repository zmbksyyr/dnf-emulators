using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Reads the PVF completion-item source instead of inventing another dungeon
/// reward table. The dungeon's [difficulty dropitem list] selects the item
/// identities for the active map and difficulty; etc/secretshop.etc supplies
/// native weighted pools. The pool header selects the number of weighted draws,
/// and each six-field row stores quantity before weight. The final Boss owner
/// draws from the filtered PVF pool without replacement; unsupported rows retain
/// their weight and produce no ground object when selected. Existing ordinary,
/// card, awakening and Oculus reward owners remain intact.
/// </summary>
public sealed class LocalDungeonPvFRewardCatalog : ILocalDungeonCompletionRewardCatalog
{
    public const string Policy="LocalDungeonPvFCompletion/v6;difficulty-allow-list;secretshop-cash-rows;native-six-field-pool;weighted-without-replacement;final-boss-only";
    private const string ResourcePath="etc/secretshop.etc";
    private const int Budget=1024*1024;
    // The premium-card material remains owned by its existing settlement
    // catalog. It is retained in the PVF snapshot but not emitted by this
    // ground-reward owner, which prevents a settlement item from being issued
    // twice. All other supported stackable PVF rows are eligible here.
    private static readonly ImmutableHashSet<uint> SettlementOwnedItems=[10312873];

    private readonly record struct RewardKey(uint Dungeon,byte Maze,byte Difficulty,ushort ChallengeStage);
    internal sealed record Row(uint Item,uint Price,uint Quantity,uint Weight);
    internal sealed record NativePool(byte SelectionCount,ImmutableArray<Row> Rows);
    private sealed record Candidate(Row Row,LocalItemTemplate? Template);
    private sealed record PreparedPool(byte SelectionCount,ImmutableArray<Candidate> Candidates,uint TotalWeight);
    private readonly ImmutableDictionary<RewardKey,PreparedPool> _groups;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> _definitions;

    public string Hash {get;}
    public int DungeonCount=>_groups.Count;
    public int GroupCount=>_groups.Values.Sum(pool=>pool.Candidates.Length);
    public int CompletionDungeonCount=>_groups.Count;

    private LocalDungeonPvFRewardCatalog(string hash,
        ImmutableDictionary<RewardKey,PreparedPool> groups,
        ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> definitions)
    {_groups=groups;_definitions=definitions;Hash=hash;}

    public static LocalDungeonPvFRewardCatalog Prepare(PvfResourceProvider resources,
        LocalPvfItemTemplates items,IEnumerable<LocalDungeonDefinition> definitions)
    {
        var prepared=definitions.Where(definition=>definition.UsesOrdinaryRewards&&!definition.DisableDrops
                &&!LocalOculusRewardRules.Supported(definition.Id)
                &&definition.DifficultyDropItems.Length==5
                &&definition.Difficulty<5)
            .GroupBy(definition=>(definition.Id,definition.MazeIndex))
            .Select(group=>group.First()).ToArray();
        string source=resources.ReadText(ResourcePath,Budget);
        string sourceHash=resources.Probe(ResourcePath).Sha256;
        var tables=Parse(source);
        var needed=new HashSet<uint>();
        var selected=new Dictionary<RewardKey,NativePool>();
        foreach(var definition in prepared)
        {
            // The catalog holds the base PVF row. GetForCharacter later
            // materializes an ordinary difficulty or a challenge stage. Build
            // one frozen entry for each native variant now, so two enabled
            // [difficulty dropitem list] rows can never be merged into one
            // broader pool.
            foreach(var variant in Variants(definition))
            {
                var allow=AllowList(definition,variant);
                if(allow.IsEmpty)continue;
                // The second header field is the native selection count, not a
                // difficulty/mode flag. Prefer the two-draw pool used by the
                // supported farming rows, then fall back to a one-draw pool
                // when the PVF has no two-draw entry for this dungeon.
                if(!tables.TryGetValue((definition.Id,2),out var pool)
                    &&!tables.TryGetValue((definition.Id,1),out pool))continue;
                var filtered=pool.Rows.Where(row=>allow.Contains(row.Item)
                    &&row.Weight>0&&row.Quantity>0).ToImmutableArray();
                if(filtered.IsEmpty)continue;
                selected[Key(variant)]=pool with {Rows=filtered};
                foreach(var row in filtered)needed.Add(row.Item);
            }
        }
        items.Prepare(needed);
        var groups=ImmutableDictionary.CreateBuilder<RewardKey,PreparedPool>();
        foreach(var pair in selected)
        {
            var candidates=pair.Value.Rows.Select(row=>new Candidate(row,items.Get(row.Item))).ToImmutableArray();
            ulong total=0;foreach(var candidate in candidates)total=checked(total+candidate.Row.Weight);
            if(candidates.IsEmpty||total==0||total>int.MaxValue)continue;
            groups[pair.Key]=new(pair.Value.SelectionCount,candidates,checked((uint)total));
        }
        var frozen=prepared.Where(definition=>groups.Keys.Any(key=>key.Dungeon==definition.Id&&key.Maze==definition.MazeIndex))
            .ToImmutableDictionary(definition=>(definition.Id,definition.MazeIndex));
        var identity=new StringBuilder().Append(Policy).Append('\n').Append(ResourcePath).Append('|')
            .Append(sourceHash.ToUpperInvariant()).Append('\n');
        foreach(var pair in groups.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze)
            .ThenBy(pair=>pair.Key.Difficulty).ThenBy(pair=>pair.Key.ChallengeStage))
        {
            identity.Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze)
                .Append('|').Append(pair.Key.Difficulty).Append('|').Append(pair.Key.ChallengeStage).Append('\n');
            identity.Append("draws=").Append(pair.Value.SelectionCount).Append('|');
            foreach(var candidate in pair.Value.Candidates)
                identity.Append(candidate.Row.Item).Append(',').Append(candidate.Row.Price).Append(',').Append(candidate.Row.Quantity).Append(',').Append(candidate.Row.Weight).Append(';');
            identity.Append('\n');
        }
        // Freeze the complete PVF-selected source rows as well. Unsupported
        // equipment/package instances are not emitted by this stackable ground
        // owner, but a later resource change must still invalidate its rule
        // identity instead of silently reusing an old snapshot.
        foreach(var pair in selected.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze)
            .ThenBy(pair=>pair.Key.Difficulty).ThenBy(pair=>pair.Key.ChallengeStage))
        {
            identity.Append("source|").Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze)
                .Append('|').Append(pair.Key.Difficulty).Append('|').Append(pair.Key.ChallengeStage).Append('|');
            identity.Append("draws=").Append(pair.Value.SelectionCount).Append('|');
            foreach(var row in pair.Value.Rows)identity.Append(row.Item).Append(',').Append(row.Price).Append(',').Append(row.Quantity).Append(',').Append(row.Weight).Append(';');
            identity.Append('\n');
        }
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString()))),groups.ToImmutable(),frozen);
    }

    private static RewardKey Key(LocalDungeonDefinition definition)
        =>new(definition.Id,definition.MazeIndex,definition.Difficulty,definition.ChallengeStage);

    private static IEnumerable<LocalDungeonDefinition> Variants(LocalDungeonDefinition definition)
    {
        if(!definition.ChallengeStages.IsEmpty)
        {
            var slots=definition.DifficultyDropItems.Select((items,index)=>(items,index))
                .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
            if(slots.Length!=definition.ChallengeStages.Length)yield break;
            for(int index=0;index<slots.Length;index++)
                yield return definition with {Difficulty=4,ChallengeStage=definition.ChallengeStages[index]};
            yield break;
        }
        var difficulties=definition.SelectableDifficulties.IsEmpty
            ?ImmutableArray.Create(definition.Difficulty):definition.SelectableDifficulties;
        foreach(byte difficulty in difficulties.Distinct().Order())
            if(difficulty<5)yield return definition with {Difficulty=difficulty,ChallengeStage=0};
    }

    private static ImmutableHashSet<uint> AllowList(LocalDungeonDefinition prepared,LocalDungeonDefinition variant)
    {
        int slot;
        if(prepared.ChallengeStages.IsEmpty)slot=variant.Difficulty;
        else
        {
            var enabled=prepared.DifficultyDropItems.Select((items,index)=>(items,index))
                .Where(row=>!row.items.IsEmpty).Select(row=>row.index).ToArray();
            int stage=Array.IndexOf(prepared.ChallengeStages.ToArray(),variant.ChallengeStage);
            if(stage<0||stage>=enabled.Length)return ImmutableHashSet<uint>.Empty;
            slot=enabled[stage];
        }
        return slot<0||slot>=prepared.DifficultyDropItems.Length
            ?ImmutableHashSet<uint>.Empty:prepared.DifficultyDropItems[slot].ToImmutableHashSet();
    }

    internal static Dictionary<(uint Dungeon,byte SelectionCount),NativePool> Parse(string source)
    {
        if(source.Length>Budget)throw new InvalidDataException("PVF dungeon completion source exceeds the preparation budget");
        var result=new Dictionary<(uint Dungeon,byte SelectionCount),NativePool>();
        foreach(string block in LocalGameplayResourceText.Blocks(source,"dungeon cash item"))
        {
            var values=LocalGameplayResourceText.Integers(block);
            if(values.Length<2||values.Length>4096||(values.Length-2)%6!=0)
                throw new InvalidDataException("PVF dungeon completion row has an invalid shape");
            uint dungeon=checked((uint)values[0]);
            byte selectionCount=values[1] is >=0 and <=255
                ?(byte)values[1]
                :throw new InvalidDataException("PVF dungeon completion selection count is invalid");
            if(dungeon==0||selectionCount==0)
                throw new InvalidDataException("PVF dungeon completion identity is invalid");
            var rows=ImmutableArray.CreateBuilder<Row>();
            for(int at=2;at<values.Length;at+=6)
            {
                int item=values[at],price=values[at+2],quantity=values[at+4],weight=values[at+5];
                if(item<=0||price<0||quantity<=0||weight<=0)
                    throw new InvalidDataException("PVF dungeon completion row contains an invalid value");
                rows.Add(new((uint)item,checked((uint)price),checked((uint)quantity),checked((uint)weight)));
            }
            var key=(dungeon,selectionCount);
            // Preserve repeated native rows. An exact duplicate is an
            // additional weighted entry, not a reason to collapse probability.
            result[key]=result.TryGetValue(key,out var existing)
                ?existing with {Rows=existing.Rows.AddRange(rows)}
                :new(selectionCount,rows.ToImmutable());
        }
        return result;
    }

    // PVF completion rows are ground rewards. Returning a settlement plan here
    // would make LocalDungeonSettlement write them directly into the inventory,
    // which is not the native flow.
    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight)=>null;

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,
        Func<uint,uint>? random=null)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||definition.Difficulty>=5
            ||!_groups.TryGetValue(Key(definition),out var groups)
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))return [];
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("PVF dungeon completion actor is not in the loaded room");
        if(definition.DisableDrops||room.X!=definition.BossX||room.Y!=definition.BossY||monster.Type!=3||monster.Dummy||monster.AiScriptIndex is not null)return [];
        var stable=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        uint Next(uint upper)
        {
            uint value=random is null?(uint)stable.Next(upper):random(upper);
            return value<upper?value:throw new InvalidDataException("PVF dungeon completion draw exceeds its bound");
        }
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        var remaining=groups.Candidates.ToList();
        for(int pick=0;pick<groups.SelectionCount&&remaining.Count>0;pick++)
        {
            ulong total=0;foreach(var candidate in remaining)total=checked(total+candidate.Row.Weight);
            if(total==0||total>int.MaxValue)
                throw new InvalidDataException("PVF dungeon completion weights are inconsistent");
            uint draw=Next(checked((uint)total));Candidate? selected=null;
            for(int candidateIndex=0;candidateIndex<remaining.Count;candidateIndex++)
            {
                var candidate=remaining[candidateIndex];
                if(draw<candidate.Row.Weight)
                {
                    selected=candidate;remaining.RemoveAt(candidateIndex);break;
                }
                draw-=candidate.Row.Weight;
            }
            if(selected is null)
                throw new InvalidDataException("PVF dungeon completion weights are inconsistent");
            if(selected.Template is {Kind:LocalItemKind.Stackable} template
                &&!SettlementOwnedItems.Contains(selected.Row.Item)
                &&LocalItemRules.ValidTemplate(template)
                &&selected.Row.Quantity<=template.StackLimit)
                rewards.Add(new(0,template){StackCount=selected.Row.Quantity,PvfDungeonReward=true});
        }
        return rewards.ToImmutable();
    }
}

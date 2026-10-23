using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
    // The premium-card material and the dedicated clear material are owned by
    // their settlement owners. The rows remain in the frozen PVF pool, but are
    // not emitted as a second Boss ground object.
    private static readonly ImmutableHashSet<uint> SettlementOwnedItems=[10312873,LocalDungeonCompletionRewardRules.TimeGuideStone];

    private readonly record struct RewardKey(uint Dungeon,byte Maze,byte Difficulty,ushort ChallengeStage);
    internal sealed record Row(uint Item,uint Price,uint Quantity,uint Weight);
    internal sealed record NativePool(byte SelectionCount,ImmutableArray<Row> Rows);
    internal sealed record NativeNpcChoice(uint Dungeon,uint Npc,ImmutableArray<uint> Weights);
    internal sealed record NativeDifficultyPool(uint Dungeon,byte Difficulty,byte SelectionCount,byte Variant,ImmutableArray<Row> Rows);
    internal sealed record NativeSecretShopSnapshot(string Hash,ImmutableArray<NativeNpcChoice> NpcChoices,
        ImmutableDictionary<(uint Npc,uint Dungeon),NativePool> DungeonItems,
        ImmutableDictionary<(uint Npc,uint Dungeon),NativePool> CashItems,
        ImmutableArray<NativeDifficultyPool> DifficultyItems);
    private sealed record Candidate(Row Row,LocalItemTemplate? Template);
    private sealed record PreparedPool(byte SelectionCount,ImmutableArray<Candidate> Candidates,uint TotalWeight);
    private readonly ImmutableDictionary<RewardKey,PreparedPool> _groups;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> _definitions;

    public string Hash {get;}
    public int DungeonCount=>_groups.Count;
    public int GroupCount=>_groups.Values.Sum(pool=>pool.Candidates.Length);
    public int CompletionDungeonCount=>_groups.Values.Count(pool=>pool.Candidates.Any(IsCompletionCandidate));
    public int CompletionGroupCount=>_groups.Values.Sum(pool=>pool.Candidates.Count(IsCompletionCandidate));

    private static bool IsCompletionCandidate(Candidate candidate)
        =>candidate.Row.Item==LocalDungeonCompletionRewardRules.TimeGuideStone;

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

    /// <summary>
    /// Read the complete native selection graph for offline verification. The
    /// first stage is <c>[dungeon npc]</c>: each dungeon row has five weights
    /// whose columns are the PVF difficulty indices and whose column total is
    /// 10000. The selected NPC then owns its dungeon, cash, or difficulty pool.
    /// This snapshot is intentionally audit-only until the wire trigger and
    /// draw count are matched to a native settlement capture.
    /// </summary>
    internal static NativeSecretShopSnapshot ParseNative(string source)
    {
        if(source.Length>Budget)throw new InvalidDataException("PVF secret-shop source exceeds the preparation budget");
        var npcSection=LocalGameplayResourceText.Section(source,"dungeon npc");
        var numbers=LocalGameplayResourceText.Integers(npcSection).ToArray();
        if(numbers.Length<1||numbers[0]<0)throw new InvalidDataException("PVF dungeon NPC table is truncated");
        var choices=ImmutableArray.CreateBuilder<NativeNpcChoice>();int at=1;
        // The table begins with one global NPC row containing only NPC plus
        // five weights. All following rows are dungeon,NPC,five weights.
        if(at+5<numbers.Length&&numbers[at]==1000)at+=6;
        while(at<numbers.Length)
        {
            if(at+6>=numbers.Length)throw new InvalidDataException("PVF dungeon NPC row is truncated");
            uint dungeon=checked((uint)numbers[at++]);uint npc=checked((uint)numbers[at++]);
            var weights=numbers[at..(at+5)].Select(value=>checked((uint)value)).ToImmutableArray();at+=5;
            if(dungeon==0||npc==0||weights.Any(value=>value>10_000))throw new InvalidDataException("PVF dungeon NPC row is invalid");
            choices.Add(new(dungeon,npc,weights));
        }
        var item=ImmutableDictionary.CreateBuilder<(uint,uint),NativePool>();
        var cash=ImmutableDictionary.CreateBuilder<(uint,uint),NativePool>();
        var difficulties=ImmutableArray.CreateBuilder<NativeDifficultyPool>();
        foreach(string raw in LocalGameplayResourceText.Blocks(source,"npc"))
        {
            int firstTag=Regex.Match(raw,@"(?m)^\s*\[/?[^\]\r\n]+\]").Index;
            string headerText=firstTag==0?"":raw[..firstTag];
            var header=LocalGameplayResourceText.Integers(headerText);if(header.Length!=1||header[0]<=0)throw new InvalidDataException("PVF secret-shop NPC header is invalid");
            uint npc=checked((uint)header[0]);
            foreach(string block in ItemBlocks(raw))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<2||(values.Length-2)%6!=0)throw new InvalidDataException("PVF dungeon item row is malformed");
                uint dungeon=checked((uint)values[0]);byte draws=CheckedByte(values[1],"dungeon item draw count");
                var rows=Rows(values,2);item[(npc,dungeon)]=Merge(item.TryGetValue((npc,dungeon),out var old)?old:null,new(draws,rows));
            }
            foreach(string block in LocalGameplayResourceText.Blocks(raw,"dungeon cash item"))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<2||(values.Length-2)%6!=0)throw new InvalidDataException("PVF dungeon cash row is malformed");
                uint dungeon=checked((uint)values[0]);byte draws=CheckedByte(values[1],"dungeon cash draw count");
                var rows=Rows(values,2);cash[(npc,dungeon)]=Merge(cash.TryGetValue((npc,dungeon),out var old)?old:null,new(draws,rows));
            }
            foreach(string block in LocalGameplayResourceText.Blocks(raw,"dungeon item difficulty"))
            {
                var values=LocalGameplayResourceText.Integers(block).ToArray();
                if(values.Length<4||(values.Length-4)%6!=0)throw new InvalidDataException("PVF dungeon difficulty row is malformed");
                difficulties.Add(new(checked((uint)values[0]),CheckedByte(values[1],"dungeon difficulty"),
                    CheckedByte(values[2],"dungeon difficulty draw count"),CheckedByte(values[3],"dungeon difficulty variant"),Rows(values,4)));
            }
        }
        foreach(var group in choices.GroupBy(row=>row.Dungeon))
            for(int index=0;index<5;index++)
                if(group.Sum(row=>(long)row.Weights[index])!=10_000)
                    throw new InvalidDataException("PVF dungeon NPC weights do not use the native 10000 column total");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        return new(hash,choices.ToImmutable(),item.ToImmutable(),cash.ToImmutable(),difficulties.ToImmutable());

        static byte CheckedByte(int value,string name)=>value is >=0 and <=255?(byte)value:throw new InvalidDataException("PVF "+name+" is outside one-byte range");
        static ImmutableArray<Row> Rows(int[] values,int start)
        {
            var rows=ImmutableArray.CreateBuilder<Row>();
            for(int index=start;index<values.Length;index+=6)
            {
                int item=values[index],price=values[index+2],quantity=values[index+4],weight=values[index+5];
                if(item<=0||price<0||quantity<=0||weight<=0)throw new InvalidDataException("PVF secret-shop row has an invalid value");
                rows.Add(new(checked((uint)item),checked((uint)price),checked((uint)quantity),checked((uint)weight)));
            }
            return rows.ToImmutable();
        }
        static NativePool Merge(NativePool? old,NativePool current)
            =>old is null?current:old.SelectionCount!=current.SelectionCount
                ?throw new InvalidDataException("PVF secret-shop duplicate pool changes its draw count")
                :old with {Rows=old.Rows.AddRange(current.Rows)};
        static IEnumerable<string> ItemBlocks(string text)
        {
            foreach(Match match in Regex.Matches(text,@"(?ims)^\[dungeon\]\s*(.*?)^\[/dungeon item\]",RegexOptions.CultureInvariant))
                yield return match.Groups[1].Value;
        }
    }

    /// <summary>
    /// Free-card settlement owns the time-guide rows from the same PVF cash
    /// pool as the final Boss. The pool header is the native draw count and
    /// each selected row keeps its PVF quantity; the server does not invent a
    /// 23..28 range or a second probability denominator. A stable draw makes
    /// the result replayable before the free-card claim commits the grant.
    /// </summary>
    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready
            ||!run.DungeonCleared||run.Death is not null||definition.DisableClearReward
            ||!definition.UsesOrdinaryRewards||definition.Difficulty>=5
            ||!_groups.TryGetValue(Key(definition),out var pool)
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))return null;
        _=rewardWeight; // The PVF clear row is independent of the daily card entitlement.
        var guide=pool.Candidates.Where(candidate=>candidate.Row.Item==LocalDungeonCompletionRewardRules.TimeGuideStone)
            .ToImmutableArray();
        if(guide.IsEmpty)return null;
        var draw=new CompletionDraw(run,definition,Hash);
        var remaining=pool.Candidates.ToList();
        var items=ImmutableArray.CreateBuilder<LocalDungeonCompletionItemReward>();
        for(int pick=0;pick<pool.SelectionCount&&remaining.Count>0;pick++)
        {
            ulong total=0;foreach(var candidate in remaining)total=checked(total+candidate.Row.Weight);
            if(total==0||total>uint.MaxValue)throw new InvalidDataException("PVF completion weights are inconsistent");
            uint value=draw.Next(checked((uint)total));Candidate? selected=null;
            for(int index=0;index<remaining.Count;index++)
            {
                var candidate=remaining[index];
                if(value<candidate.Row.Weight){selected=candidate;remaining.RemoveAt(index);break;}
                value-=candidate.Row.Weight;
            }
            if(selected is null)throw new InvalidDataException("PVF completion weights are inconsistent");
            if(selected.Row.Item!=LocalDungeonCompletionRewardRules.TimeGuideStone)continue;
            if(selected.Template is not {Kind:LocalItemKind.Stackable} template
                ||!LocalItemRules.ValidTemplate(template)||selected.Row.Quantity>template.StackLimit)
                throw new InvalidDataException("PVF time-guide row has no valid stackable template");
            var grant=LocalGiftBoxRules.Grant(template,selected.Row.Quantity,DateTimeOffset.UnixEpoch);
            items.Add(new(template,selected.Row.Quantity,grant.Attributes,grant.Raw119,ImmutableArray<byte>.Empty));
        }
        if(items.Count==0)return null;
        ulong totalValue=items.Aggregate(0UL,(sum,item)=>checked(sum+item.Count));
        if(totalValue==0||totalValue>uint.MaxValue)throw new OverflowException("PVF completion total exceeds native width");
        uint totalCount=(uint)totalValue;
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,Hash,definition.Id,
            definition.MazeIndex,definition.Difficulty,totalCount,items.ToImmutable());
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private sealed class CompletionDraw
    {
        private readonly byte[] _seed;private uint _counter;
        public CompletionDraw(LocalDungeonState run,LocalDungeonDefinition definition,string hash)
        {
            _seed=SHA256.HashData(Encoding.UTF8.GetBytes($"{Policy}|completion|{run.Seed}|{run.RunId:N}|{definition.Id}|{definition.MazeIndex}|{definition.Difficulty}|{definition.ChallengeStage}|{hash}"));
        }
        public uint Next(uint upper)
        {
            if(upper==0)throw new InvalidDataException("PVF completion draw range is empty");
            ulong threshold=unchecked(0UL-upper)%upper;
            Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);
                ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return checked((uint)(sample%upper));
            }
            throw new InvalidDataException("PVF completion draw exhausted its bounded rejection budget");
        }
    }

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

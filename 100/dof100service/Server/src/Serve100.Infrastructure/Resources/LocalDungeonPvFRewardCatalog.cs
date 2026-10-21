using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Reads the PVF completion-item source instead of inventing another dungeon
/// reward table.  The dungeon's [difficulty dropitem list] is the allow-list;
/// etc/secretshop.etc supplies the weighted quantity rows.  This owner only
/// contributes ordinary stackable PVF materials to the final boss ground result;
/// the time-guide item is retained for the separate clear-settlement owner.
/// Existing ordinary, card, awakening and Oculus reward owners remain intact.
/// </summary>
public sealed class LocalDungeonPvFRewardCatalog : ILocalDungeonCompletionRewardCatalog
{
    public const string Policy="LocalDungeonPvFCompletion/v2;difficulty-allow-list;secretshop-cash-rows;settlement-owned-guide-stones;final-boss-only";
    private const string ResourcePath="etc/secretshop.etc";
    private const int Budget=1024*1024;
    private const uint ProbabilityDenominator=1_000_000;
    // These two items belong to the native settlement/premium-card owner.  The
    // [dungeon cash item] rows describe their quantity choices, but do not make
    // them independent final-boss ground triggers.
    private static readonly ImmutableHashSet<uint> SettlementOwnedItems=[10312873,LocalOculusBossDropRules.TimeGuideStone];

    private sealed record Row(uint Item,uint Weight,uint Quantity,uint Tail);
    private sealed record Group(uint Item,ImmutableArray<Row> Rows,uint Total,LocalItemTemplate Template);
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),ImmutableArray<Group>> _groups;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> _definitions;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),ImmutableArray<Row>> _completionRows;
    private readonly ImmutableDictionary<(uint Dungeon,byte Maze),LocalItemTemplate> _completionTemplates;

    public string Hash {get;}
    public int DungeonCount=>_groups.Count;
    public int GroupCount=>_groups.Values.Sum(rows=>rows.Length);
    public int CompletionDungeonCount=>_completionRows.Count;

    private LocalDungeonPvFRewardCatalog(string hash,
        ImmutableDictionary<(uint Dungeon,byte Maze),ImmutableArray<Group>> groups,
        ImmutableDictionary<(uint Dungeon,byte Maze),LocalDungeonDefinition> definitions,
        ImmutableDictionary<(uint Dungeon,byte Maze),ImmutableArray<Row>> completionRows,
        ImmutableDictionary<(uint Dungeon,byte Maze),LocalItemTemplate> completionTemplates)
    {_groups=groups;_definitions=definitions;_completionRows=completionRows;_completionTemplates=completionTemplates;Hash=hash;}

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
        var selected=new Dictionary<(uint Dungeon,byte Maze),ImmutableArray<Row>>();
        foreach(var definition in prepared)
        {
            // PreparedDefinitions contains the base PVF row for farming dungeons;
            // the selected run difficulty is applied later by GetForCharacter.
            // When that base row has no value in slot 0, keep the native enabled
            // slots as the allow-list.  The farming rows use the same item list
            // for these dungeons, and this avoids silently disabling completion
            // rewards before a difficulty-specific variant is materialized.
            var selectedSlot=definition.DifficultyDropItems[(int)definition.Difficulty];
            var allow=(selectedSlot.IsEmpty
                ?definition.DifficultyDropItems.SelectMany(slot=>slot)
                :selectedSlot).ToHashSet();
            if(allow.Count==0)continue;
            byte preferred=PreferredMode(definition);
            if(!tables.TryGetValue((definition.Id,preferred),out var rows)
                &&!tables.TryGetValue((definition.Id,preferred==1?(byte)2:(byte)1),out rows))continue;
            var filtered=rows.Where(row=>allow.Contains(row.Item)&&row.Weight>0&&row.Quantity>0).ToImmutableArray();
            if(filtered.IsEmpty)continue;
            selected[(definition.Id,definition.MazeIndex)]=filtered;
            foreach(var row in filtered)needed.Add(row.Item);
        }
        items.Prepare(needed);
        var completionRows=selected.ToImmutableDictionary(pair=>pair.Key,
            pair=>pair.Value.Where(row=>row.Item==LocalDungeonCompletionRewardRules.TimeGuideStone).ToImmutableArray());
        var completionTemplates=completionRows
            .Where(pair=>!pair.Value.IsEmpty)
            .ToImmutableDictionary(pair=>pair.Key,_=>items.Get(LocalDungeonCompletionRewardRules.TimeGuideStone)
                ??throw new InvalidDataException("PVF time-guide stone template is unavailable"));
        var groups=ImmutableDictionary.CreateBuilder<(uint Dungeon,byte Maze),ImmutableArray<Group>>();
        foreach(var pair in selected)
        {
            var result=ImmutableArray.CreateBuilder<Group>();
            foreach(var itemRows in pair.Value.GroupBy(row=>row.Item).OrderBy(group=>group.Key))
            {
                var template=items.Get(itemRows.Key);
                if(SettlementOwnedItems.Contains(itemRows.Key))continue;
                // Equipment and unsupported instance-detail rows are owned by
                // the existing equipment/special catalogs.  They remain in
                // the PVF hash but are not silently emitted as stack rewards.
                if(template is not {Kind:LocalItemKind.Stackable} || !LocalItemRules.ValidTemplate(template))continue;
                var rows=itemRows.Distinct().ToImmutableArray();
                ulong total=0;foreach(var row in rows)total=checked(total+row.Weight);
                if(total==0||total>ProbabilityDenominator||rows.Any(row=>row.Quantity>template.StackLimit))continue;
                result.Add(new(itemRows.Key,rows,checked((uint)total),template));
            }
            if(result.Count>0)groups[pair.Key]=result.ToImmutable();
        }
        var frozen=prepared.Where(definition=>groups.ContainsKey((definition.Id,definition.MazeIndex))
                ||completionRows.TryGetValue((definition.Id,definition.MazeIndex),out var completion)
                    &&!completion.IsEmpty)
            .ToImmutableDictionary(definition=>(definition.Id,definition.MazeIndex));
        var identity=new StringBuilder().Append(Policy).Append('\n').Append(ResourcePath).Append('|')
            .Append(sourceHash.ToUpperInvariant()).Append('\n');
        foreach(var pair in groups.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze))
        {
            identity.Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze).Append('\n');
            foreach(var group in pair.Value)
            {
                identity.Append(group.Item).Append('|').Append(group.Template.ResourceHash).Append('|');
                foreach(var row in group.Rows)identity.Append(row.Item).Append(',').Append(row.Weight).Append(',').Append(row.Quantity).Append(',').Append(row.Tail).Append(';');
                identity.Append('\n');
            }
        }
        foreach(var pair in completionRows.OrderBy(pair=>pair.Key.Dungeon).ThenBy(pair=>pair.Key.Maze))
        {
            identity.Append("completion|").Append(pair.Key.Dungeon.ToString(CultureInfo.InvariantCulture)).Append('|').Append(pair.Key.Maze).Append('|');
            foreach(var row in pair.Value)identity.Append(row.Item).Append(',').Append(row.Weight).Append(',').Append(row.Quantity).Append(',').Append(row.Tail).Append(';');
            identity.Append('\n');
        }
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString()))),groups.ToImmutable(),frozen,
            completionRows.Where(pair=>!pair.Value.IsEmpty).ToImmutableDictionary(),completionTemplates);
    }

    private static byte PreferredMode(LocalDungeonDefinition definition)
        =>definition.Difficulty==4||!definition.ChallengeStages.IsEmpty?(byte)2:(byte)1;

    private static Dictionary<(uint Dungeon,byte Mode),ImmutableArray<Row>> Parse(string source)
    {
        if(source.Length>Budget)throw new InvalidDataException("PVF dungeon completion source exceeds the preparation budget");
        var result=new Dictionary<(uint Dungeon,byte Mode),ImmutableArray<Row>>();
        foreach(string block in LocalGameplayResourceText.Blocks(source,"dungeon cash item"))
        {
            var values=LocalGameplayResourceText.Integers(block);
            if(values.Length<2||values.Length>4096||(values.Length-2)%6!=0)
                throw new InvalidDataException("PVF dungeon completion row has an invalid shape");
            uint dungeon=checked((uint)values[0]);byte mode=values[1] is >=0 and <=255?(byte)values[1]:throw new InvalidDataException("PVF dungeon completion mode is invalid");
            if(dungeon==0||mode==0)throw new InvalidDataException("PVF dungeon completion identity is invalid");
            var rows=ImmutableArray.CreateBuilder<Row>();
            for(int at=2;at<values.Length;at+=6)
            {
                int item=values[at],weight=values[at+2],quantity=values[at+4],tail=values[at+5];
                if(item<=0||weight<=0||quantity<=0||tail<0)throw new InvalidDataException("PVF dungeon completion row contains an invalid value");
                rows.Add(new((uint)item,checked((uint)weight),checked((uint)quantity),checked((uint)tail)));
            }
            var key=(dungeon,mode);
            result[key]=result.TryGetValue(key,out var existing)
                ?existing.AddRange(rows).Distinct().ToImmutableArray():rows.ToImmutable();
        }
        return result;
    }

    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready
            ||!run.DungeonCleared||run.Death is not null||rewardWeight==0||definition.DisableClearReward
            ||!definition.UsesOrdinaryRewards||definition.Difficulty>=5
            ||!_completionRows.TryGetValue((definition.Id,definition.MazeIndex),out var rows)
            ||rows.IsEmpty||!_completionTemplates.TryGetValue((definition.Id,definition.MazeIndex),out var template)
            ||!_definitions.TryGetValue((definition.Id,definition.MazeIndex),out var prepared)
            ||!prepared.MatchesPreparedVariant(definition))return null;
        if(template.TemplateId!=LocalDungeonCompletionRewardRules.TimeGuideStone
            ||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))
            throw new InvalidDataException("PVF time-guide stone template is not a valid stack material");
        byte tier=PreferredMode(definition);
        // The current PVF exposes the eligible settlement tier through the
        // mode column; the approved clear range is fixed for both native tiers.
        uint total=checked(LocalDungeonCompletionRewardRules.MinimumTotal+StableRange(run,definition,tier)%
            (LocalDungeonCompletionRewardRules.MaximumTotal-LocalDungeonCompletionRewardRules.MinimumTotal+1));
        var grants=ImmutableArray.CreateBuilder<LocalDungeonCompletionItemReward>();
        var gift=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch);
        for(uint remaining=total;remaining>0;)
        {
            uint count=Math.Min(LocalDungeonCompletionRewardRules.MaximumStack,remaining);
            grants.Add(new(template,count,gift.Attributes,gift.Raw119,[]));remaining-=count;
        }
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,Hash,definition.Id,
            definition.MazeIndex,tier,total,grants.ToImmutable());
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private uint StableRange(LocalDungeonState run,LocalDungeonDefinition definition,byte tier)
    {
        var bytes=SHA256.HashData(Encoding.UTF8.GetBytes($"{Policy}|{Hash}|{run.Seed}|{run.RunId:N}|{definition.Id}|{definition.MazeIndex}|{tier}"));
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan());
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,
        Func<uint,uint>? random=null)
    {
        if(run.Definition is not {} definition||run.RunId==Guid.Empty||definition.Difficulty>=5
            ||!_groups.TryGetValue((definition.Id,definition.MazeIndex),out var groups)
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
        foreach(var group in groups)
        {
            if(Next(ProbabilityDenominator)>=group.Total)continue;
            uint draw=Next(group.Total);Row? selected=null;
            foreach(var row in group.Rows){if(draw<row.Weight){selected=row;break;}draw-=row.Weight;}
            if(selected is null)throw new InvalidDataException("PVF dungeon completion weights are inconsistent");
            rewards.Add(new(0,group.Template){StackCount=selected.Quantity,PvfDungeonReward=true});
        }
        return rewards.ToImmutable();
    }
}

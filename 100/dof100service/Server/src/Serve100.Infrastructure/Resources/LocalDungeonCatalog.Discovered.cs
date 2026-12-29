using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private LocalDungeonDefinition? _couple;
    /// <summary>爱之摩伽陀：已婚角色从大司祭处直接进入，没有选图入口。</summary>
    public LocalDungeonDefinition Couple
    {
        get
        {
            if(_couple is not null)return _couple;
            var dungeons=resources.ReadIndex("dungeon",Budget);var maps=resources.ReadIndex("map",Budget);
            var monsters=resources.ReadIndex("monster",Budget);var aics=resources.ReadIndex("aicharacter",Budget);
            // DGN 没有写地图布局，房间由 MAP 的 [dungeon] 反向指定。
            string text=resources.ReadText(dungeons.Entries[LocalWeddingRules.Dungeon],Budget)
                .Replace("[start map]",$"[map specification]\n`boss` 0 0 {LocalWeddingRules.Room}\n[/map specification]\n[start map]",StringComparison.Ordinal);
            return _couple=ParseDiscovered(LocalWeddingRules.Dungeon,text,
                map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),code=>aics.Entries.ContainsKey(code),
                new LocalMonsterObjectTypes(resources,monsters.Entries).Lookup);
        }
    }
    // A world-map row grants eligibility only. Its maze must support ordinary
    // room movement, a killable boss and the ordinary entry transaction.
    internal static LocalDungeonDefinition ParseDiscovered(uint id,string text,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,Func<uint,bool> knownAic,Func<uint,string?>? objectTypes=null)
        =>ParseDiscoveredVariants(id,text,readMap,knownMonster,knownAic,objectTypes)[0].Dungeon;

    internal static LocalDungeonDefinition SelectDiscoveredVariant(
        ImmutableArray<(LocalDungeonDefinition Dungeon,int Weight)> rows,uint seed)
    {
        if(rows.IsDefaultOrEmpty||rows.Any(r=>r.Weight<=0||r.Dungeon.Id!=rows[0].Dungeon.Id))
            throw new InvalidDataException("Invalid ordinary dungeon variant pool");
        long at=seed%rows.Sum(row=>(long)row.Weight);
        foreach(var row in rows)
        {
            if(at<row.Weight)return row.Dungeon;
            at-=row.Weight;
        }
        throw new InvalidDataException("Ordinary maze weight overflow");
    }

    internal static ImmutableArray<(LocalDungeonDefinition Dungeon,int Weight)> ParseDiscoveredVariants(
        uint id,string text,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,
        Func<uint,string?>? objectTypes=null)
    {
        try
        {
            if(id is 0 or >int.MaxValue||text.Length>Budget)
                throw new InvalidDataException("Dungeon identity or size exceeds the ordinary parser budget");
            string type=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"dungeon type"));
            bool common=Match(text,@"^\[black purgatory common dungeon\]").Success;
            if(type is not ("" or "dungeon" or "crackofdaybreak dungeon" or "wedding couple")
                &&!(common&&type is "paradise of ruin" or "outskirt of los chest" or "cemetery of fear" or "cradle of despair"))
                throw new InvalidDataException("Dungeon requires a dedicated mode: "+type);
            var special=Match(text,@"^\[(raid dungeon|guild dungeon|tag tournament dungeon|blood dungeon|evildom war dungeon|"
                +@"ilrustrea dungeon|event dungeon chn|remain dungeon count|inferno dungeon|continuous dungeon|"
                +@"operation hope dungeon|ignore default dungeon clear|select dungeon normal disable|quest npc dungeon|"
                +@"enter random dungeon list|linked dungeon|dungeon key|dungeon clear result|limit time|"
                +@"challenge dungeon|shared difficult dungeon index|disable to play clear quest|enter limit anti evil|"
                +@"tower of grief|curse of bloodyfruit dungeon|storm lane dungeon|raid normal dungeon)\]");
            if(special.Success)throw new InvalidDataException("Ordinary admission cannot own "+special.Value);
            // The display roots of the daily Assault pool omit [dungeon type].
            // They still reference the same mode-specific monster table.
            if(Match(text,@"^\[monsterapc diff table\]\s*`(?:Dungeon[/\\])?Harlem_Assault[/\\]").Success)
                throw new InvalidDataException("Assault display dungeons require the daily mission selection");
            string warriors=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"warriors dungeon"));
            if(warriors is not ("" or "normalfiend" or "duel"))
                throw new InvalidDataException("Dungeon requires shared warrior admission");

            var ticket=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"required item"));
            if(Match(text,@"^\[required item\]").Success&&
                (!Match(text,@"^\[/required item\]").Success||ticket is not [>0,>0,1]))
                throw new InvalidDataException("Ordinary entry requires one consumable item declaration");

            int? start=DiscoveredInteger(text,"use fatigue only start dungeon");
            int? first=DiscoveredInteger(text,"use fatigue only first enter");
            bool free=Match(text,@"^\[no fatigue\]").Success;
            int? cost=start??first;
            if(cost is <0 or >ushort.MaxValue||start!=null&&first!=null&&start!=first||free&&cost>0
                ||DiscoveredInteger(text,"minimum enter fatigue") is <0 or >1)
                throw new InvalidDataException("Unsupported ordinary fatigue declaration");
            var slots=DiscoveredDifficulties(text);
            int party=DiscoveredInteger(text,"limit party count")??0;
            if(party is <0 or >4||DiscoveredInteger(text,"min party count")>1)
                throw new InvalidDataException("Unsupported ordinary party size");
            var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
            if(mazes.Length is 0 or >256)throw new InvalidDataException("Missing or oversized ordinary maze table");
            var rows=ImmutableArray.CreateBuilder<(LocalDungeonDefinition Dungeon,int Weight)>();
            bool? weighted=null;
            for(int index=0;index<mazes.Length;index++)
            {
                if(Match(mazes[index],@"^\[quest connection\]").Success)continue;
                int? rate=DiscoveredInteger(mazes[index],"maze chance rate");
                weighted??=rate.HasValue;
                if(rate is <0 or >10000||weighted!=rate.HasValue)
                    throw new InvalidDataException("Missing or invalid ordinary maze weight");
                if(rate==0)continue;
                var definition=ParseDefinition(id,text,readMap,knownMonster,index,true,knownAic,objectTypes)
                    ??throw new InvalidDataException("Missing ordinary maze");
                LocalMainlineDungeonCatalog.RequireReachable(definition);
                if(!definition.QuestConnections.IsEmpty||definition.MinimumLevel is 0 or >100
                    ||!definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY
                        &&room.Monsters.Any(m=>m.BlocksRoom&&!m.Dummy)))
                    throw new InvalidDataException("Ordinary maze requires a supported level and a reachable boss");
                // 怪物使用地图声明的绝对等级或基准等级加偏移，角色准入等级只作用于上面的 MinimumLevel。
                if(definition.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.Level==0))
                    throw new InvalidDataException("Ordinary monster level must be positive");
                rows.Add((definition with
                {
                    DiscoveredOrdinary=true,PartyLimit=(byte)party,Difficulty=slots[0],SelectableDifficulties=slots,
                    EntryMaterialId=ticket.IsEmpty?0U:(uint)ticket[0],EntryMaterialCount=ticket.IsEmpty?0U:(uint)ticket[1],
                    EntryFatigueCost=free?(ushort)0:(ushort)(cost??1),RoomFatigueCost=free||cost.HasValue?(ushort)0:(ushort)1,
                    DisableExperience=definition.DisableExperience||Match(text,@"^\[(disable exp|no experience monster)\]").Success,
                    UsesOrdinaryRewards=slots[0]==0,UsesOrdinaryMonsterDrops=!definition.DisableDrops
                },rate??1));
            }
            if(rows.Count==0)throw new InvalidDataException("No eligible ordinary maze");
            return rows.ToImmutable();
        }
        catch(Exception error) when(error is OverflowException or FormatException or KeyNotFoundException or FileNotFoundException or RegexMatchTimeoutException)
        {
            throw new InvalidDataException($"Invalid ordinary dungeon {id}: {error.Message}",error);
        }
    }

    private static int? DiscoveredInteger(string text,string field)
    {
        int? result=null;
        foreach(var row in LocalGameplayResourceText.Blocks(text,field))
        {
            var values=LocalGameplayResourceText.Integers(row);
            if(values.Length!=1||result!=null&&result!=values[0])
                throw new InvalidDataException("Conflicting ordinary dungeon field: "+field);
            result=values[0];
        }
        return result;
    }

    private static ImmutableArray<byte> DiscoveredDifficulties(string text)
    {
        var fixedSlot=DiscoveredInteger(text,"designate dungeon difficulty");
        var fallback=DiscoveredInteger(text,"difficulty");
        if(fixedSlot is <0 or >4||fallback is <0 or >4)throw new InvalidDataException("Invalid native difficulty");
        ImmutableArray<int> flags=[];
        foreach(string declaration in LocalGameplayResourceText.Blocks(text,"difficulty level"))
        {
            var values=LocalGameplayResourceText.Integers(declaration);
            if(values.Length!=5||values.Any(v=>v is not (0 or 1))||!values.Contains(1)
                ||!flags.IsEmpty&&!flags.SequenceEqual(values))
                throw new InvalidDataException("Missing or conflicting native difficulty slots");
            flags=values;
        }
        if(flags.IsEmpty)
        {
            if(fixedSlot.HasValue)return [(byte)fixedSlot.Value];
            // A scalar difficulty alone is not a fixed selector. Older ordinary
            // maps retain their default option alongside the declared slot.
            return fallback is >0?[0,(byte)fallback.Value]:[0];
        }
        return Enumerable.Range(0,flags.Length).Where(slot=>flags[slot]==1||slot==fixedSlot)
            .Select(slot=>(byte)slot).ToImmutableArray();
    }
}

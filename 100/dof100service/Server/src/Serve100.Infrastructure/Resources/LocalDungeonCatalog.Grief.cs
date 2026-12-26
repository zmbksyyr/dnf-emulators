using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal static IReadOnlyDictionary<string,ImmutableArray<LocalGriefSlot>> PrepareGriefRewards(
        PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        const string path="etc/itemdropinfo_togclearreward.etc";
        var tables=LocalDungeonClearRewardSource.Parse(resources.ReadText(path,Budget),resources.Probe(path).Sha256,
            allowZeroTail:true).Native.CardSlotRewardTables;
        // 10303266 是限时一天的自选袖珍罐，不是普通材料。
        const uint pot=10303266;
        string potPath=resources.ReadCommerceIndex("stackable").Entries[pot];
        items.RegisterGiftTemplates([LocalPvfGiftItemTemplates.Parse(pot,false,resources.ReadText(potPath,Budget),resources.Probe(potPath).Sha256)]);
        items.Prepare(tables.SelectMany(t=>t.Rewards).Select(row=>row.Item).Distinct());
        return tables.ToDictionary(table=>table.Name,table=>table.Rewards.GroupBy(r=>r.Slot)
            .Select(group=>new LocalGriefSlot(group.Key,group.Select(row=>new LocalGriefOption(
                items.Get(row.Item)??throw new InvalidDataException($"Missing Grief reward item {row.Item}"),
                row.Weight,row.Quantity)).ToImmutableArray())).ToImmutableArray());
    }
    /// <summary>Retail Grief tower: 100 single-room floor dungeons selected through one
    /// world100 tower entry. Only the tower entry itself is a selector permission;
    /// later floors are resolved from permanent clear receipts at entry time.</summary>
    internal static ImmutableArray<LocalDungeonDefinition> BuildGrief(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,IReadOnlyDictionary<long,string> mapIndex,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,
        Func<uint,LocalItemTemplate?>? item=null,IReadOnlyDictionary<string,ImmutableArray<LocalGriefSlot>>? rewards=null)
    {
        var selector=ParseSkySelector(world);
        if(selector.Count(row=>row.Dungeon==LocalGriefRules.FirstDungeon&&row.Quest==-1&&!row.InProgress)!=1)
            throw new InvalidDataException("Grief selector lost its world100 tower entry");
        if(Scalar(parameters,"enterable count",-1)!=LocalGriefRules.EnterableCount
            ||Scalar(parameters,"top layer",-1)!=LocalGriefRules.TopFloor
            ||Scalar(parameters,"min Level",-1)!=LocalGriefRules.MinimumLevel
            ||Scalar(parameters,"account enterable max count",0)<=0)
            throw new InvalidDataException("Grief tower parameters changed");
        var floors=Numbers(Block(parameters,"each layer matching dungeon"));
        var antiEvil=Numbers(Block(parameters,"each layer dungeon anti evil value"));
        if(floors.Length!=LocalGriefRules.TopFloor*3||antiEvil.Length!=LocalGriefRules.TopFloor*2)
            throw new InvalidDataException("Grief tower floor table is incomplete");
        for(int floor=1;floor<=LocalGriefRules.TopFloor;floor++)
        {
            if(floors[(floor-1)*3]!=floor||floors[(floor-1)*3+1]!=LocalGriefRules.Dungeon(floor)||floors[(floor-1)*3+2]!=-1
                ||antiEvil[(floor-1)*2+1]<=0)
                throw new InvalidDataException("Grief tower floor binding changed");
        }
        // The floor DGNs omit [map specification]; their single map is bound in
        // the reverse direction by the map resource [dungeon] field.
        var reverse=new Dictionary<uint,uint>();
        foreach(var (map,path) in mapIndex)
        {
            if(!path.Replace('\\','/').Contains("towerofgrief_",StringComparison.OrdinalIgnoreCase))continue;
            if(map is <=0 or >uint.MaxValue)throw new InvalidDataException("Grief tower map identity exceeds U32");
            var owners=Numbers(Block(readMap((uint)map),"dungeon"));
            if(owners.Length!=1||!LocalGriefRules.Supported((uint)owners[0]))
                throw new InvalidDataException("Grief tower map must declare one supported floor dungeon");
            if(!reverse.TryAdd((uint)owners[0],(uint)map))
                throw new InvalidDataException("Grief tower floor has more than one registered map");
        }
        if(reverse.Count!=LocalGriefRules.TopFloor)
            throw new InvalidDataException("Grief tower map registration is incomplete");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(LocalGriefRules.TopFloor);
        for(int floor=LocalGriefRules.FirstFloor;floor<=LocalGriefRules.TopFloor;floor++)
        {
            uint id=LocalGriefRules.Dungeon(floor);uint map=reverse[id];string text=readDungeon(id);
            if(!Match(text,@"^\[map specification\]").Success)
            {
                int at=text.IndexOf("[start map]",StringComparison.Ordinal);
                if(at<0||text.IndexOf("[start map]",at+1,StringComparison.Ordinal)>=0)
                    throw new InvalidDataException("Grief tower floor has no unique native start map placement");
                text=text[..at]+$"[map specification]\n`map` 0 0 {map}\n[/map specification]\n"+text[at..];
            }
            var definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true,knownAic:knownAic)
                ??throw new InvalidDataException("Grief tower floor maze is absent");
            if(!definition.TowerOfGrief||!Match(text,@"^\[no fatigue\]").Success||Scalar(text,"limit party count",-1)!=1
                ||Scalar(text,"coin limit",-1)!=0||definition.MinimumLevel!=LocalGriefRules.MinimumLevel
                ||definition.BasisLevel!=LocalGriefRules.MinimumLevel||Scalar(text,"designate dungeon difficulty",0)!=0
                ||definition.Rooms.Length!=1||definition.Start.X!=0||definition.Start.Y!=0
                ||definition.BossX!=0||definition.BossY!=0
                ||definition.Start.MapId!=map
                ||definition.Rooms.Any(room=>room.Monsters.Length==0||!room.Monsters.Any(monster=>monster.Type==3))
                ||definition.QuestConnections.Count!=0)
                throw new InvalidDataException("Grief tower floor lacks its single-room solo resource");
            var tickets=ImmutableArray.CreateBuilder<LocalGriefTicket>();
            foreach(var row in Numbers(Block(text,"required item")).Chunk(3))
            {
                if(row.Length!=3||row[0] is <=0 or >uint.MaxValue||row[1] is <=0 or >ushort.MaxValue||row[2]!=1)
                    throw new InvalidDataException("Grief tower required item row is unsupported");
                uint code=(uint)row[0];var template=item?.Invoke(code)
                    ??throw new InvalidDataException("Grief tower invitation template is unavailable");
                if(template.Kind!=LocalItemKind.Stackable)
                    throw new InvalidDataException("Grief tower invitation is not a stackable item");
                tickets.Add(new(code,(uint)row[1],(byte)row[2]));
            }
            if(tickets.Count==0||tickets.Select(ticket=>ticket.Item).Distinct().Count()!=tickets.Count)
                throw new InvalidDataException("Grief tower floor has no paid re-entry invitation");
            string table=GriefRewardTable(parameters,floor);
            var slots=rewards?[table]??[];
            string frozenSource=LocalGriefRules.Policy+world+parameters+definition.ResourceHash
                +string.Join('|',slots.SelectMany(s=>s.Options.Select(o=>$"{s.Name}:{o.Template.TemplateId}:{o.Template.ResourceHash}:{o.Weight}:{o.Quantity}")))
                +string.Join('|',tickets.Select(ticket=>$"{ticket.Item}:{ticket.Count}:{ticket.Mode}"));
            var bound=definition with {GriefFloor=floor,GriefTickets=tickets.ToImmutable(),GriefRewardTable=table,GriefRewards=slots,
                TowerOfGrief=true,DisableDrops=true,DisableExperience=true,UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,
                DisableClearReward=true,EntryFatigueCost=0,RoomFatigueCost=0,SelectableDifficulties=[0],
                ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(frozenSource)))};
            LocalMainlineDungeonCatalog.RequireReachable(bound);result.Add(bound);
        }
        return result.MoveToImmutable();
    }
    /// <summary>The layer table determines the profile; slots are drawn only on C46.</summary>
    private static string GriefRewardTable(string parameters,int floor)
    {
        var ranges=System.Text.RegularExpressions.Regex.Matches(Block(parameters,"each layer dungeon clear reward"),
            @"(\d+)\s+(\d+)\s+`([^`]+)`").Select(match=>(From:int.Parse(match.Groups[1].Value),To:int.Parse(match.Groups[2].Value),
                Name:match.Groups[3].Value)).ToArray();
        if(ranges.Length==0||ranges.Any(row=>row.From is <1 or >LocalGriefRules.TopFloor||row.To>LocalGriefRules.TopFloor
            ||row.To<row.From||string.IsNullOrWhiteSpace(row.Name)))
            throw new InvalidDataException("Grief tower clear reward range is invalid");
        int last=0;
        foreach(var row in ranges)
        {
            if(row.From!=last+1)throw new InvalidDataException("Grief tower clear reward ranges are not contiguous");
            last=row.To;
        }
        if(last!=LocalGriefRules.TopFloor)throw new InvalidDataException("Grief tower clear reward ranges are incomplete");
        return ranges.Single(row=>floor>=row.From&&floor<=row.To).Name;
    }
    internal static LocalDungeonCatalog ParseGriefResources(string world,string parameters,Func<uint,string> readDungeon,
        Func<uint,string> readMap,IReadOnlyDictionary<long,string> mapIndex,Func<uint,bool> knownMonster,Func<uint,bool> knownAic,
        Func<uint,LocalItemTemplate?>? item=null,IReadOnlyDictionary<string,ImmutableArray<LocalGriefSlot>>? rewards=null)=>new(null!)
        {_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,ImmutableDictionary<ushort,SkyBranch>.Empty)
            {Grief=BuildGrief(world,parameters,readDungeon,readMap,mapIndex,knownMonster,knownAic,item,rewards)}};
}

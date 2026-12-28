using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private readonly Lazy<LocalAeternaWorld> _expedition=new(()=>new LocalAeternaWorld(resources));
    public LocalAeternaWorld Expedition=>_expedition.Value;
}

// 只读本版 PVF。城镇刷怪组决定实际怪物，WDM/DGN 决定可选目标及房间布局。
public sealed partial class LocalAeternaWorld
{
    private readonly PvfResourceProvider _source;
    private readonly ResourceIndex _dungeons;
    private readonly Lazy<ResourceIndex> _stackables;
    private readonly Dictionary<int,string> _areas,_monsters;
    private readonly string _levels;
    private readonly Lazy<LocalAeternaRules> _rules;
    public ImmutableArray<int> Required {get;}
    public LocalAeternaRules Rules=>_rules.Value;
    private static IEnumerable<string> Blocks(string text,string key)
        =>Regex.Matches(text,@"\["+key+@"\]\s*([\s\S]*?)\[/"+key+@"\]").Select(m=>m.Groups[1].Value);
    private static int[] Numbers(string value)=>Regex.Matches(value,@"-?\d+").Select(m=>int.Parse(m.Value)).ToArray();
    private static int Value(string text,string key,int fallback=0)
        =>Regex.Match(text,@"\["+key+@"\]\s+(-?\d+)") is {Success:true} m?int.Parse(m.Groups[1].Value):fallback;
    private static int Key(string row)=>int.Parse(Regex.Match(row,@"^\d+").Value);
    public LocalAeternaWorld(PvfResourceProvider source)
    {
        _source=source;
        _dungeons=source.ReadIndex("dungeon",1048576);
        _stackables=new(()=>source.ReadCommerceIndex("stackable"));
        string Table(string name)=>source.ReadText($"etc/chn_ilrustrea/ilrustrea_{name}.etc",1048576);
        _areas=Blocks(Table("world"),"area").ToDictionary(Key);
        _monsters=Blocks(Table("monster"),"monster").ToDictionary(Key);
        _levels=Table("level");
        var levels=Blocks(_levels,"level").ToDictionary(Key,x=>Value(x,"required exp"));
        Required=[0,..Enumerable.Range(1,levels.Count).Select(i=>levels[i])];
        _rules=new(LoadRules);
    }
    public bool CanMove(byte from,byte to,byte level)
        =>_areas.TryGetValue(from,out var area)&&_areas.TryGetValue(to,out var target)
        &&Numbers(Blocks(area,"moveable area").Single()).Contains(to)&&level>=Value(target,"enterable expedition level");

    public byte AreaLevel(byte area)=>_areas.TryGetValue(area,out var row)?(byte)Value(row,"enterable expedition level"):byte.MaxValue;

    public LocalAeternaField Field(byte area)
    {
        var zone=_areas[area];
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var points=new List<LocalAeternaPoint>();
        foreach(var section in Blocks(zone,"spawn point"))
        foreach(Match m in Regex.Matches(section,@"(\d+)\s+(\d+)\s+(\d+)\s+\x60([^\x60]+)\x60\s+(-?\d+)"))
        {
            int N(int i)=>int.Parse(m.Groups[i].Value);
            points.Add(new(N(1),N(2),N(3),m.Groups[4].Value,N(5)));
        }
        var spawns=ImmutableArray.CreateBuilder<LocalAeternaSpawn>();
        foreach(var spawn in Blocks(zone,"spawn group"))
        {
            string type=Regex.Match(spawn,@"\[spawn point type\]\s+\x60([^\x60]+)").Groups[1].Value;
            if(Blocks(spawn,"monster group").FirstOrDefault() is not {} groups)
            {
                // 对话 NPC 常驻，不按星期轮换。
                int stand=points.FindIndex(p=>p.Type==type);
                if(stand>=0&&Blocks(spawn,"npc group").FirstOrDefault() is {} npcs)points[stand]=points[stand] with {Npc=Numbers(npcs)[0]};
                continue;
            }
            int window=Value(spawn,"duration")==1200?Numbers(Blocks(spawn,"time").Single())[1]*60:-1;
            var period=Regex.Match(spawn,@"\[period\]\s+(\d+)\s+(\d+)");
            var pool=Numbers(groups).Select(group=>
            {
                var row=_monsters[group];
                var ticket=Regex.Match(row,@"\[enter ticket\]\s+(\d+)\s+(\d+)");
                var actors=Blocks(row,"default").Take(1).SelectMany(line=>
                    Regex.Matches(line,@"\d+\s+\x60[^\x60]+\x60\s+(\d+)").Select(m=>uint.Parse(m.Groups[1].Value))).ToImmutableArray();
                return new LocalAeternaTarget(group,Math.Max(Value(zone,"enterable expedition level"),Value(row,"min ilrustrea level",1)),
                    (uint)Value(row,"link dungeon",Value(zone,"normal monster dungeon")),Value(row,"exp"),
                    ticket.Success?uint.Parse(ticket.Groups[1].Value):0,ticket.Success?uint.Parse(ticket.Groups[2].Value):0,actors);
            }).ToImmutableArray();
            spawns.Add(new(type,Value(spawn,"spawn point max count"),period.Success?int.Parse(period.Groups[1].Value):30,
                period.Success?int.Parse(period.Groups[2].Value):60,window,pool));
        }
        var field=new LocalAeternaField(area,points.ToImmutableArray(),spawns.ToImmutable());
        for(int i=0;i<spawns.Count;i++)
            for(int n=0;n<spawns[i].Limit;n++)field=field.Place(i,now);
        return field;
    }

    public LocalDungeonDefinition Arena(byte area,LocalAeternaPoint spot)
    {
        var point=spot.Target??throw new InvalidDataException("Expedition point is empty");
        var id=point.Dungeon;
        string wdm=_source.ReadText($"worldmap/chn_ilrustrea_{area}.wdm",1048576);
        if(!Blocks(wdm,"dungeon").Any(x=>Numbers(x).Contains((int)id)))
            throw new InvalidDataException("Expedition target not linked to current area");
        string text=_source.ReadText(_dungeons.Entries[id],1048576);
        var mazes=text.Split("[maze info]",StringSplitOptions.None);
        int index=Random.Shared.Next(1,mazes.Length);
        string maze=mazes[index];
        int[] start=Numbers(Blocks(maze,"start map").Single()),end=Numbers(Blocks(maze,"boss map").Single());
        int width=Value(maze,"size");
        var tiles=Regex.Replace(Regex.Match(maze,@"\[greed\]\s+\x60([^\x60]+)").Groups[1].Value,@"\s+","");
        int boss=Value(text,"hunt boss");
        if(boss<=0&&point.Monsters.IsEmpty)throw new InvalidDataException("Expedition target has no monster list");
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        foreach(Match m in Regex.Matches(Blocks(maze,"map specification").Single(),@"\x60(?:map|boss)\x60\s+(\d+)\s+(\d+)\s+(\d+)"))
        {
            byte x=byte.Parse(m.Groups[1].Value),y=byte.Parse(m.Groups[2].Value);
            ImmutableArray<LocalDungeonMonster> actors=[];
            if(x==end[0]&&y==end[1])
                actors=boss>0?[new((uint)boss,100,3)]:point.Monsters.Select(code=>new LocalDungeonMonster(code,100,0)).ToImmutableArray();
            rooms.Add(new(x,y,uint.Parse(m.Groups[3].Value),actors,(byte)(tiles[2*(y*width+x)]-'A')));
        }
        bool noCard=text.Contains("[disable clear reward]",StringComparison.Ordinal);
        return new(id,100,(byte)(index-1),(byte)end[0],(byte)end[1],rooms.Single(x=>x.X==start[0]&&x.Y==start[1]))
        {
            Rooms=rooms.ToImmutable(),Difficulty=(byte)Value(text,"designate dungeon difficulty"),BasisLevel=100,PartyLimit=1,
            // 普通首领图没有 [disable clear reward]，通关发免费牌；野怪和困难首领图由 PVF 关闭。
            DisableClearReward=noCard,DisableExperience=true,UsesOrdinaryRewards=!noCard,UsesOrdinaryMonsterDrops=true,
            SelectableDifficulties=[(byte)Value(text,"designate dungeon difficulty")],
            EntryFatigueCost=(ushort)Value(text,"use fatigue only start dungeon"),RoomFatigueCost=0,
            EntryMaterialId=point.Ticket,EntryMaterialCount=point.Cost,
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text+"|"+point.Group))),
            Aeterna=new(area,spot.Id,point.Group,id,point.Experience,Value(text,"dungeon timeout"))
        };
    }
}

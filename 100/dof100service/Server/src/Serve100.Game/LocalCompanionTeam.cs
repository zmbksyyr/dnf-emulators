using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalCompanionPlayer(ushort Id,byte Job,byte Grow,int Level,LocalCompanionSettings Settings);
public sealed record LocalCompanionMap(uint Alias,byte First)
{
    // 已发布的配套地图使用 follow。显式非随行的地图只在本房保留实例。
    public bool Follow {get;init;}=true;
}
public sealed record LocalCompanionActor(int Id,ushort Actor,uint Template,byte Level,byte ScriptIndex)
{
    public bool Follow {get;init;}=true;
}
public sealed record LocalCompanionRoom(Guid RunId,byte X,byte Y,uint Map,uint Alias,ImmutableArray<LocalCompanionActor> Actors)
{
    // Actors 是本房全部可归属成员，N29 只写本次新派出的成员。
    public ImmutableArray<LocalCompanionActor> Joined {get;init;}=Actors;
}

// FreshRoot f1a95c5e CompanionRoster / GameServer.CompanionRooms. Bots are
// friendly map actors. Never insert them into a real party, a raid or a save roster.
public sealed record LocalCompanionTeam(ImmutableDictionary<(byte X,byte Y,uint Map),LocalCompanionRoom> Rooms)
{
    // 阵亡队友没有怪物击杀收据，不能写入结算校验用的 run.DeadActors。
    public ImmutableHashSet<ushort> Fallen { get; init; }=ImmutableHashSet<ushort>.Empty;
    // FreshRoot 843e8162：只有 C37 确认过的在场成员才会随主人过房。
    public LocalCompanionRoom? Current {get;init;}
    private static FrozenDictionary<uint,LocalCompanionMap> _maps=FrozenDictionary<uint,LocalCompanionMap>.Empty;
    // 副本出战需要 N29 地图别名和 AIC 槽位；城镇随行不依赖这些资源。
    public static bool Available=>_maps.Count!=0;
    public static string? Configure(string path,string? pvfHash=null)
    {
        _maps=FrozenDictionary<uint,LocalCompanionMap>.Empty;
        if(!File.Exists(path))return "智能队友仅在城镇随行，未找到副本映射 CompanionMaps.json。";
        if(pvfHash!=null)
        {
            if(!File.Exists(path+".sha256"))return "智能队友仅在城镇随行，缺少副本映射指纹 CompanionMaps.json.sha256。";
            string expected=File.ReadAllText(path+".sha256").Trim();
            if(!pvfHash.Equals(expected,StringComparison.OrdinalIgnoreCase))
                return $"智能队友仅在城镇随行，副本映射与 Script.pvf 不匹配。映射对应 {expected}，当前为 {pvfHash}。";
        }
        var rows=JsonSerializer.Deserialize<Dictionary<uint,LocalCompanionMap>>(File.ReadAllBytes(path))!;
        if(rows.Any(r=>r.Key==0||r.Value.Alias<460000000||r.Value.First>61)||
            rows.Values.Select(r=>r.Alias).Distinct().Count()!=rows.Count)
            throw new InvalidDataException("智能队友地图编号或位置无效");
        _maps=rows.ToFrozenDictionary();
        return Available?null:"智能队友仅在城镇随行，CompanionMaps.json 没有副本地图记录。";
    }

    public static bool Healer(byte job,byte grow)=>(job,grow&15) is (14,1) or (4,1) or (3,5);
    public static ImmutableArray<int> Choose(ImmutableArray<LocalCompanionPlayer> players)
    {
        if(players.IsDefaultOrEmpty||players.Length>=4||!players[0].Settings.Enabled)return [];
        var leader=players[0];
        int count=Math.Min(4-players.Length,LocalCompanionRoster.Capacity(leader.Level));
        if(count==0)return [];
        var result=ImmutableArray.CreateBuilder<int>(count);
        bool needHeal=!players.Any(p=>Healer(p.Job,p.Grow));
        foreach(int id in leader.Settings.Members.AsSpan())
        {
            if(result.Count==count)break;
            if(result.Contains(id))continue;
            var chosen=LocalCompanionRoster.Profile(id);
            result.Add(id);
            if(Healer(chosen.Job,chosen.Grow))needHeal=false;
        }
        if(!leader.Settings.IsAutomatic||result.Count==count)return result.ToImmutable();
        if(needHeal)result.Add(6);
        foreach(int id in new[]{1,3,4,7,10,9})
        {
            if(result.Count==count)break;
            if(result.Contains(id))continue;
            var p=LocalCompanionRoster.Profile(id);
            if(!players.Any(c=>c.Job==p.Job&&(c.Grow&15)==p.Grow))result.Add(id);
        }
        return result.MoveToImmutable();
    }

    public static LocalCompanionRoom? Plan(LocalDungeonState run,ImmutableArray<LocalCompanionPlayer> players,bool createRoom=true)
    {
        if(!Available||run.Definition is not {} d||run.InCinematicLayer||run.InCinematicPrelude||
            run.Gate==LocalTutorialRules.Gate||run.MockBattle!=null||run.SoloLesson!=null||d.Tournament!=null||
            run.RunId==Guid.Empty||run.Death!=null||run.DungeonCleared)return null;
        var room=run.Room??d.Start;
        return Plan(run,room,players,_maps.GetValueOrDefault(room.MapId),createRoom);
    }

    public static LocalCompanionRoom? Plan(LocalDungeonState run,LocalDungeonRoom room,
        ImmutableArray<LocalCompanionPlayer> players,LocalCompanionMap? map,bool createRoom=true)
    {
        var team=run.Companions;
        var key=(room.X,room.Y,room.MapId);
        var present=new List<LocalCompanionActor>(3);
        if(team?.Current is {} current&&current.RunId==run.RunId)
        {
            if((current.X,current.Y,current.Map)==key&&createRoom)return current with {Joined=[]};
            present.AddRange(current.Actors.Where(c=>c.Follow&&!team.Fallen.Contains(c.Actor)));
            if(!createRoom&&team.Rooms.TryGetValue(key,out var cached))
                foreach(var actor in cached.Actors)
                {
                    if(present.Count==3)break;
                    if(!actor.Follow&&!team.Fallen.Contains(actor.Actor)&&present.All(c=>c.Id!=actor.Id))
                        present.Add(actor);
                }
        }
        LocalCompanionRoom? Carry()=>present.Count==0?null:
            new(run.RunId,room.X,room.Y,room.MapId,room.MapId,[..present]){Joined=[]};
        if(!createRoom||map is null||room.PresentationOnly||room.MovieTerminal!=null||room.Monsters.Any(m=>m.EndGuideGuest))
            return Carry();
        var lineup=Choose(players);
        if(present.Count>=lineup.Length)return Carry();
        var missing=lineup.Select((id,index)=>(id,index)).Where(slot=>present.All(c=>c.Id!=slot.id))
            .Take(lineup.Length-present.Count).ToArray();
        if(room.Monsters.Length+room.Companions.Length+missing.Length>255||map.First+lineup.Length>64||
            room.Companions.Any(c=>c.ScriptIndex>=map.First)||room.Monsters.Any(m=>m.AiScriptIndex>=map.First))return Carry();

        // Reserve at the other end of the U16 space. Native enemies and narrative
        // actors keep their contiguous per-run numbering, including previous rooms.
        var scenes=LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Definition!)).ToArray();
        int floor=run.ActorFirst+scenes.Sum(s=>s.Monsters.Length+s.Companions.Length);
        var occupied=new HashSet<uint>(players.Select(p=>(uint)p.Id));
        foreach(var s in scenes)
        {
            occupied.UnionWith(s.PassiveObjectCodes);
            foreach(var m in s.SpecialMaterials)occupied.Add(m.Code);
        }
        foreach(var gm in run.GmApcs)occupied.Add(gm.Actor);
        if(run.Companions!=null)
            foreach(var previous in run.Companions.Rooms.Values)
                foreach(var c in previous.Actors)occupied.Add(c.Actor);
        var actors=ImmutableArray.CreateBuilder<LocalCompanionActor>(missing.Length);
        int next=ushort.MaxValue-1;
        byte level=(byte)LocalCompanionRoster.LevelFor(players[0].Level);
        foreach(var (id,index) in missing)
        {
            while(next>=floor&&occupied.Contains((uint)next))next--;
            if(next<floor)return Carry();
            uint template=LocalCompanionRoster.Template(id,level);
            if(template==0)return Carry();
            actors.Add(new(id,(ushort)next--,template,level,(byte)(map.First+index)){Follow=map.Follow});
        }
        var joined=actors.MoveToImmutable();
        return new(run.RunId,room.X,room.Y,room.MapId,map.Alias,[..present,..joined]){Joined=joined};
    }

    public static LocalDungeonState Load(LocalDungeonState run,LocalCompanionRoom? projection)
    {
        if(run.Room is not {} room||projection is null||run.RunId!=projection.RunId||
            (room.X,room.Y,room.MapId)!=(projection.X,projection.Y,projection.Map))return run;
        var key=(room.X,room.Y,room.MapId);
        var team=run.Companions??new LocalCompanionTeam(ImmutableDictionary<(byte,byte,uint),LocalCompanionRoom>.Empty);
        // 返回旧房时，当前随行组和该房以往击杀的参与者可能不同。保留回放所需的实例。
        var history=team.Rooms.TryGetValue(key,out var previous)
            ?projection with {Actors=[..previous.Actors.Concat(projection.Actors).DistinctBy(c=>c.Actor)]}:projection;
        return run with {Companions=team with {Current=projection,Rooms=team.Rooms.SetItem(key,history)}};
    }

    public ImmutableArray<LocalCompanionActor> Here(LocalDungeonState run)=>
        !run.InCinematicLayer&&run.Room is {} room&&Current is {} entry&&entry.RunId==run.RunId
        &&(room.X,room.Y,room.MapId)==(entry.X,entry.Y,entry.Map)?entry.Actors:[];
}

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalCompanionPlayer(ushort Id,byte Job,byte Grow,int Level,LocalCompanionSettings Settings);
public sealed record LocalCompanionMap(uint Alias,byte First);
public sealed record LocalCompanionActor(int Id,ushort Actor,uint Template,byte Level,byte ScriptIndex);
public sealed record LocalCompanionRoom(Guid RunId,byte X,byte Y,uint Map,uint Alias,ImmutableArray<LocalCompanionActor> Actors);

// FreshRoot f1a95c5e CompanionRoster / GameServer.CompanionRooms. Bots are
// friendly map actors. Never insert them into a real party, a raid or a save roster.
public sealed record LocalCompanionTeam(ImmutableDictionary<(byte X,byte Y,uint Map),LocalCompanionRoom> Rooms)
{
    // 阵亡队友没有怪物击杀收据，不能写入结算校验用的 run.DeadActors。
    public ImmutableHashSet<ushort> Fallen { get; init; }=ImmutableHashSet<ushort>.Empty;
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

    public static LocalCompanionRoom? Plan(LocalDungeonState run,ImmutableArray<LocalCompanionPlayer> players)
    {
        if(!Available||run.Definition is not {} d||run.InCinematicLayer||run.InCinematicPrelude||
            run.Gate==LocalTutorialRules.Gate||run.MockBattle!=null||run.SoloLesson!=null||d.Tournament!=null||
            run.RunId==Guid.Empty||run.Death!=null||run.DungeonCleared)return null;
        var room=run.Room??d.Start;
        return _maps.TryGetValue(room.MapId,out var map)?Plan(run,room,players,map):null;
    }

    public static LocalCompanionRoom? Plan(LocalDungeonState run,LocalDungeonRoom room,
        ImmutableArray<LocalCompanionPlayer> players,LocalCompanionMap map)
    {
        if(run.Companions?.Rooms.TryGetValue((room.X,room.Y,room.MapId),out var old)==true)return old;
        var lineup=Choose(players);
        if(lineup.IsEmpty||room.PresentationOnly||room.MovieTerminal!=null||room.Monsters.Any(m=>m.EndGuideGuest)||
            room.Monsters.Length+room.Companions.Length+lineup.Length>255||map.First+lineup.Length>64||
            room.Companions.Any(c=>c.ScriptIndex>=map.First)||room.Monsters.Any(m=>m.AiScriptIndex>=map.First))return null;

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
        var actors=ImmutableArray.CreateBuilder<LocalCompanionActor>(lineup.Length);
        int next=ushort.MaxValue-1;
        byte level=(byte)LocalCompanionRoster.LevelFor(players[0].Level);
        foreach(int id in lineup)
        {
            while(next>=floor&&occupied.Contains((uint)next))next--;
            if(next<floor)return null;
            uint template=LocalCompanionRoster.Template(id,level);
            if(template==0)return null;
            actors.Add(new(id,(ushort)next--,template,level,(byte)(map.First+actors.Count)));
        }
        return new(run.RunId,room.X,room.Y,room.MapId,map.Alias,actors.MoveToImmutable());
    }

    public static LocalDungeonState Load(LocalDungeonState run,LocalCompanionRoom? projection)
    {
        if(run.Room is not {} room||projection is null||run.RunId!=projection.RunId||
            (room.X,room.Y,room.MapId)!=(projection.X,projection.Y,projection.Map))return run;
        var key=(room.X,room.Y,room.MapId);
        var team=run.Companions??new LocalCompanionTeam(ImmutableDictionary<(byte,byte,uint),LocalCompanionRoom>.Empty);
        return run with {Companions=team with {Rooms=team.Rooms.SetItem(key,projection)}};
    }

    public ImmutableArray<LocalCompanionActor> Here(LocalDungeonState run)=>
        !run.InCinematicLayer&&run.Room is {} room&&Rooms.TryGetValue((room.X,room.Y,room.MapId),out var entry)
        &&entry.RunId==run.RunId?entry.Actors:[];
}

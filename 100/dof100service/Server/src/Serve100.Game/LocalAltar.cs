using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

// 怪物索引指向本房已冻结的 Monsters；同一 PVF 行多次出现时必须分配不同 actor。
public readonly record struct LocalAltarSpawn(byte Round,byte Choice,byte Index,ushort Delay,ushort X,ushort Y,ushort Z);
public enum LocalAltarPhase { Loading, Interval, Fighting, Door, Cleared, Ranking, Reward, Returning }
public sealed record LocalAltarStage(int Completed,LocalAltarPhase Phase,DateTimeOffset Due,byte Choice=0)
{
    public static readonly LocalAltarStage Initial=new(0,LocalAltarPhase.Loading,default);
    public bool Choose=>Completed is >=1 and <=5;
    public bool Timed=>Phase is LocalAltarPhase.Interval or LocalAltarPhase.Ranking or LocalAltarPhase.Reward or LocalAltarPhase.Returning;
}
public sealed record LocalAltarCommand(Guid RunId,LocalAltarStage Expected,DateTimeOffset Now,byte Choice=0):SessionCommand;

public static class LocalAltarRules
{
    public static bool Supported(uint id)=>id is LocalValleyTowerRules.EndlessAltar or LocalValleyTowerRules.UltimateAltar;
    public static string EntryKey(uint id,long day,Guid run)=>$"altar-entry:{id}:{day}:{run:N}";
    public static int Remaining(LocalAssetsSnapshot assets,uint id,long day)
    {
        string prefix=$"altar-entry:{id}:{day}:";
        return Math.Max(0,3-assets.Receipts.Keys.Count(k=>k.StartsWith(prefix,StringComparison.Ordinal)));
    }
    public static LocalDungeonDefinition Bind(LocalDungeonDefinition definition,uint seed)
    {
        if(definition.Id!=LocalValleyTowerRules.EndlessAltar)return definition;
        var maps=definition.AltarMaps;
        ImmutableArray<LocalDungeonRoom> rooms=[maps[(int)(seed%3)],maps[3+(int)(seed/3%3)],maps[6]];
        return definition with {Start=rooms[0],Rooms=rooms};
    }
    public static LocalAltarStage Interval(int completed,DateTimeOffset now,bool ultimate=false)=>
        new(completed,LocalAltarPhase.Interval,now.AddSeconds(ultimate&&completed is >=1 and <=5?5:3));
    public static LocalDungeonState? Advance(LocalDungeonState run,LocalAltarCommand command)
    {
        if(run.RunId!=command.RunId||run.Altar is not {} stage||stage!=command.Expected||
            run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||run.Definition is not {} dungeon)return null;
        bool choose=dungeon.Id==LocalValleyTowerRules.UltimateAltar&&stage.Choose;
        if(command.Choice>2||command.Choice!=0&&(!choose||stage.Phase!=LocalAltarPhase.Interval))return null;
        LocalAltarStage? next=stage.Phase switch
        {
            LocalAltarPhase.Interval when !run.DungeonCleared=>
                new(stage.Completed,LocalAltarPhase.Fighting,default,choose&&command.Choice==0?(byte)1:command.Choice),
            LocalAltarPhase.Cleared when run.DungeonCleared=>new(stage.Completed,LocalAltarPhase.Ranking,command.Now.AddSeconds(8)),
            LocalAltarPhase.Ranking when command.Now>=stage.Due=>new(stage.Completed,LocalAltarPhase.Reward,command.Now.AddSeconds(8)),
            LocalAltarPhase.Reward when command.Now>=stage.Due=>new(stage.Completed,LocalAltarPhase.Returning,command.Now.AddSeconds(6)),
            _=>null
        };
        return next is null?null:run with {Altar=next};
    }
    public static bool Active(LocalAltarStage stage,LocalAltarSpawn spawn)=>
        stage.Phase==LocalAltarPhase.Fighting&&spawn.Round==stage.Completed&&(spawn.Choice==0||spawn.Choice==stage.Choice);
    public static bool WaveDead(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Altar is not {Phase:LocalAltarPhase.Fighting} stage)return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        for(int i=0;i<room.AltarSpawns.Length;i++)
            if(Active(stage,room.AltarSpawns[i])&&!run.DeadActors.Contains((ushort)(first+i)))return false;
        return true;
    }
    public static bool RoomCleared(LocalDungeonState run,LocalDungeonRoom room)=>
        run.ClearedRooms.Contains((room.X,room.Y))||
        run.Altar!.Completed==room.AltarSpawns[^1].Round&&WaveDead(run,room);
    public static LocalDungeonState AfterKill(LocalDungeonState run,LocalDungeonRoom room,DateTimeOffset now)
    {
        if(!WaveDead(run,room))return run;
        int done=run.Altar!.Completed+1;
        return run with {Altar=run.DungeonCleared?new(done,LocalAltarPhase.Cleared,default):
            run.ClearedRooms.Contains((room.X,room.Y))?new(done,LocalAltarPhase.Door,default):
            Interval(done,now,run.Definition!.Id==LocalValleyTowerRules.UltimateAltar)};
    }
    public static LocalAssetsSnapshot RecordClear(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        string key=$"altar-clear:{run.Definition!.Id}:{run.RunId:N}";
        return assets with {Receipts=assets.Receipts.Add(key,new(key,run.Definition.ResourceHash,
            run.ClearElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)))};
    }
    public static uint BestTime(LocalAssetsSnapshot assets,uint id)=>assets.Receipts
        .Where(r=>r.Key.StartsWith($"altar-clear:{id}:",StringComparison.Ordinal))
        .Select(r=>uint.Parse(r.Value.Result,CultureInfo.InvariantCulture)).DefaultIfEmpty().Min();
}

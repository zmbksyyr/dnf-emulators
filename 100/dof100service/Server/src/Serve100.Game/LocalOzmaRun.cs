using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// The local guide follows SINGLE RAID TYPE 1. A dungeon clear and its stage mail share the death commit.
public sealed record LocalOzmaRun
{
    public const uint Fork=400001551,Terror=400001552,Tower=400001554,Throne=400001555;
    public ImmutableHashSet<uint> Cleared {get;init;}=ImmutableHashSet<uint>.Empty;
    public byte Phase=>Cleared.Contains(Terror)?(byte)1:(byte)0;
    public bool Finished=>Cleared.Contains(Throne);
    public int AuxiliaryReset {get;init;}
    public Guid LastRun {get;init;}
    public static string Key(Guid run)=>$"ozma-guide:clear:v1:{run:N}";
    public bool Open(uint id,int elapsed)=>elapsed is >=0 and <LocalRaidTimer.Duration&&!Finished&&id switch
    {
        Fork=>Phase==0&&!Cleared.Contains(Fork),
        Terror=>Phase==0&&Cleared.Contains(Fork),
        Tower=>Phase==0&&elapsed-AuxiliaryReset>=300,
        Throne=>Phase==1&&Cleared.Contains(Fork),
        _=>false
    };

    public static uint Boss(uint dungeon)=>dungeon switch
    {
        Fork=>109012547,Terror=>109012541,Tower=>109012561,Throne=>109010898,_=>0
    };
    public static bool DeadBoss(LocalDungeonState run,LocalDungeonRoom room)
    {
        if(run.Definition is not {} map||map.BossX!=room.X||map.BossY!=room.Y||Boss(map.Id)==0)return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        return room.Monsters.Select((m,i)=>(m,i)).Any(row=>row.m.Type==3&&!row.m.Dummy&&row.m.Code==Boss(map.Id)
            &&run.DeadActors.Contains(checked((ushort)(first+row.i))));
    }

    public static (LocalRaidState Raid,LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail) Complete(
        LocalRaidState? raid,LocalDungeonState run,LocalCharacter character,LocalAssetsSnapshot assets,
        string death,TimeProvider time)
    {
        if(raid is not {Timer:{Running:true} timer,Options:{Raid:7,Option0:1,Option1:0,Option2:0,Filter:7}}
            ||raid.Key>>16!=78||run.Gate!=LocalOzmaGuide.Gate||run.Phase!=LocalDungeonPhase.Ready||run.CharacterId!=character.Id
            ||run.RunId==Guid.Empty||run.Death!=null||!run.DungeonCleared||run.Definition is not {} map
            ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!DeadBoss(run,room)||!LocalDungeonCombatRules.RoomCleared(run,room)||!assets.Receipts.ContainsKey(death))
            throw new InvalidDataException("Ozma guide requires a committed terminal room");
        var elapsed=timer.Elapsed(time);
        var key=Key(run.RunId);
        if(!raid.Guide.Open(map.Id,elapsed)||assets.Receipts.ContainsKey(key)
            ||raid.Guide.LastRun!=Guid.Empty&&!assets.Receipts.ContainsKey(Key(raid.Guide.LastRun)))
            throw new InvalidDataException("Ozma guide stage unavailable or already cleared");
        var progress=raid.Guide with {Cleared=raid.Guide.Cleared.Add(map.Id),LastRun=run.RunId,
            AuxiliaryReset=map.Id==Tower?elapsed:raid.Guide.AuxiliaryReset};
        long mail=0;
        if(map.Id is Terror or Throne)
        {
            if(map.OzmaRewards is not {} rewards||rewards.Dungeon!=map.Id||rewards.ResourceHash.Length!=64)
                throw new InvalidDataException("Missing confirmed Ozma stage reward");
            var delivery=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,
                rewards.Plan(run.RunId),checked((uint)time.GetUtcNow().ToUnixTimeSeconds()));
            if(!delivery.Created)throw new InvalidDataException("Duplicate Ozma reward");
            mail=delivery.MailId;
            character=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        }
        var input=JsonSerializer.Serialize(new{run.Owner,run.Epoch,run.CharacterId,run.RunId,Dungeon=map.Id,map.ResourceHash,
            Raid=raid.Key,Previous=raid.Guide.LastRun,Death=death,RewardHash=map.OzmaRewards?.ResourceHash});
        var result=JsonSerializer.Serialize(new{progress.Phase,progress.Finished,Elapsed=elapsed,MailId=mail});
        return (raid with {Guide=progress},character,assets with {Receipts=assets.Receipts.Add(key,new(key,input,result))},mail);
    }
}

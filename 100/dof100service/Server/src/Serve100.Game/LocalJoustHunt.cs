using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

internal sealed record LocalJoustPlacement(LocalDungeonRoom NativeStart,ImmutableArray<LocalDungeonRoom> NativeRooms,
    LocalDungeonRoom Start,ImmutableArray<LocalDungeonRoom> Rooms);

public sealed record LocalJoustHuntDay(long Day,ImmutableHashSet<Guid> Runs)
{
    public LocalJoustHuntDay Kill(Guid run)
        =>run==Guid.Empty||Runs.Contains(run)||Runs.Count>=LocalJoustHunt.Limit
            ?throw new InvalidDataException("本局土罐骑士已击败或今日次数已满。")
            :this with {Runs=Runs.Add(run)};
}

public interface ILocalJoustHuntStore
{
    bool JoustRecommended(uint dungeon,byte level);
    Task<LocalJoustHuntDay> ReadJoustHuntAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareJoustHuntAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,Guid run,CancellationToken token);
}

// FreshRoot fe7b0a06 GameServer.KnightEncounter + Activities03/GameServer.JoustHunt03.
public static class LocalJoustHunt
{
    public const uint Monster=110410,Fragment=490009183,Bundle=10;
    public const int Limit=30;

    // Draw from the whole route, exactly once. A boss, scripted room or missing
    // ordinary placement consumes the draw without substituting another room.
    public static LocalDungeonDefinition Place(LocalDungeonDefinition dungeon,uint seed)
    {
        if(dungeon.JoustPlacement!=null||!dungeon.QuestConnections.IsEmpty||dungeon is not {AllowsOrdinaryMonsterDrops:true,UsesOrdinaryRewards:true,
            DedicatedDropsOnly:false,EventDungeon:false,Abaddon:false,Tournament:null,RubyFloor:null,WeiyangDrops:null,
            ClassicReward:null,OzmaRewards:null,Aeterna:null,SirocoRewards:null,Hope:null,LegacyStage:null,SpiritHeaven:null,
            WisdomReward:null,StoryExperience:null,GriefFloor:0,GraveFloor:0}||LocalOculusRewardRules.Supported(dungeon.Id))
            return dungeon;
        var random=new Random(HashCode.Combine(2365,seed,dungeon.Id));
        var rooms=LocalDungeonNavigation.OrderedRooms(dungeon).DistinctBy(room=>room.MapId).ToArray();
        var room=rooms[random.Next(rooms.Length)];
        if(room.Monsters.Length is 0 or >=254||!room.Companions.IsEmpty||room.PresentationOnly||room.CinematicLayer!=null
            ||room.ScriptTransfer!=null||room.StormCleanup!=null||room.StormArrival!=null||!room.CinematicDestroys.IsEmpty
            ||room.Monsters.Any(m=>m.Type==3||m.Code==Monster||m.HellPhase!=0||m.ElevatorController))return dungeon;
        var placements=Enumerable.Range(0,room.Monsters.Length).Where(i=>room.Monsters[i] is
            {Code:not (0 or 56718 or 109011603),Type:0,Dummy:false,StoryFriend:false,BlocksRoom:true,
                NativeSpawnIndex:null,AiScriptIndex:null,RidableTeam:null}).ToArray();
        if(placements.Length==0)return dungeon;
        int anchor=placements[random.Next(placements.Length)];
        var knight=new LocalDungeonMonster(Monster,(byte)Math.Clamp((int)room.Monsters[anchor].Level,30,50),0,false)
            {JoustAnchor=(byte)anchor};
        var modified=room with {Monsters=room.Monsters.Add(knight)};
        var start=room==dungeon.Start?modified:dungeon.Start;
        var updated=dungeon.Rooms.Select(r=>r==room?modified:r).ToImmutableArray();
        return dungeon with {Start=start,Rooms=updated,JoustPlacement=new(dungeon.Start,dungeon.Rooms,start,updated)};
    }

    public static async ValueTask<LocalDungeonDefinition> EnterAsync(ILocalJoustHuntStore store,LocalAccountSnapshot account,
        LocalDungeonDefinition dungeon,uint seed,CancellationToken token)
    {
        if(!LocalFestivalCalendar.Active(2365)||account.Selected is not {Level:>=50} owner
            ||!store.JoustRecommended(dungeon.Id,owner.Level))return dungeon;
        try
        {
            var modified=Place(dungeon,seed);
            if(modified!=dungeon&&(await store.ReadJoustHuntAsync(account,token)).Runs.Count<Limit)return modified;
        }
        catch(Exception ex) when(ex is InvalidDataException or JsonException or LocalEntryPersistenceException)
        {
            // Missing optional event data must not block a regular dungeon.
        }
        return dungeon;
    }

    // Called only after the normal C39 owner, active scene and replay checks.
    // The visitor never participates in room clearance, quests or combat EXP.
    internal static async ValueTask<CommandEffect> DefeatAsync(ILocalAssetsStore store,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,ushort actor,string key,string input,
        Func<uint,LocalItemTemplate?>? items,bool credited,DateTimeOffset now,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonCombat",
            new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,actor,Reason:reason));
        try
        {
            var character=account.Selected!;
            ImmutableArray<LocalDungeonGroundDrop> ground=[];
            if(credited&&run.RewardLevel>=50&&LocalFestivalCalendar.Active(2365)&&store is ILocalJoustHuntStore hunt
                &&items?.Invoke(Fragment) is {Kind:LocalItemKind.Stackable,TemplateId:Fragment} fragment
                &&(await hunt.ReadJoustHuntAsync(account,token)).Runs.Count<Limit)
                ground=LocalDungeonDropRules.Freeze(run,room,actor,character.Id,
                    [new LocalDungeonDropReward(0,fragment){StackCount=Bundle,PvfDungeonReward=true}],now);
            string hash=ground.IsEmpty?"":ground[0].Reward.Template!.ResourceHash;
            var receipt=new LocalDungeonDeathReceiptResult(actor,0,false,false,LocalDungeonCombatRules.RoomMaps(room),
                run.ClearElapsedMilliseconds,run.MonsterExperienceTotals){Drops=ground,DropRuleHash=hash};
            var after=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(key,input,JsonSerializer.Serialize(receipt)),character);
            var next=run with {DeadActors=run.DeadActors.Add(actor),
                GroundDrops=ground.IsEmpty?run.GroundDrops:run.GroundDrops.Add(ground[0].ObjectKey,ground[0]),
                NextGroundSlot=run.NextGroundSlot+ground.Length};
            var write=ground.IsEmpty?await store.PrepareGameplayChangeAsync(account,assets,character,after,token)
                :await ((ILocalJoustHuntStore)store).PrepareJoustHuntAsync(account,assets,character,after,run.RunId,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,after);
                var accepted=new CommandEffect("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted,
                    write.ProposedAccount,write.ProposedAssets,next,actor,Apply:true){Drops=ground,DropRuleHash=hash});
                return new("LocalDungeonCombat",Prepared:new LocalDungeonPreparedEffect(write,accepted,Reject("土罐骑士击败提交失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(Exception ex) when(ex is InvalidDataException or JsonException or LocalEntryPersistenceException)
        {return Reject(ex.Message);}
    }
}

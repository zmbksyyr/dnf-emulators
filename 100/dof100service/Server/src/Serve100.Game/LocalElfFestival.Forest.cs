using System.Collections.Immutable;
using System.Text.Json;
using static Serve100.Game.LocalElfFestival;

namespace Serve100.Game;

public sealed record LocalElfForestCommand(ushort Op,ushort Sequence,uint Dungeon=0,byte X=0,byte Y=0,
    LocalDungeonDeathCommand? Kill=null,ushort SpiceSlot=0):SessionCommand;
public sealed record LocalElfForestRun(Guid Id,long Revision,int Index,long? Started=null,ushort? LastLoad=null,
    int Taken=0,uint ThrowMap=0,long NextThrow=0,bool Published=false):IModuleState;
public sealed record LocalElfForestOutcome(string Status,LocalDungeonState? Scene=null,LocalElfForestRun? Run=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,int Seconds=0,string? Error=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Scene==null?[]:Assets==null?[Scene,Run!]:[Scene,Run!,Account!,Assets];
}

public static partial class LocalElfFestival
{
    public const uint Spice=490025760,SpiceObject=500000798,SpiceMonster=500000256;
    public static bool IsForest(uint id)=>ElfForest.Find(id)!=null;
    // 30secdungeon.evt 引用的 DGN [special passive object item] 序号。第 20 关有两处宝罐。
    internal static int SpiceIndex(uint dungeon,uint map)=>(dungeon,map) switch
    {
        (500000012,500000263) or (500000013,500000284) or (500000014,500000308)
            or (500000018,500000416) or (500000021,500000544)=>0,
        (500000021,500000519)=>1,_=>-1
    };
    internal static long ForestEntry(string? raw,ElfForest.Stage stage,DateTimeOffset now)
    {
        var p=Load(raw).Forest;
        if(p.Day>FestivalDay(now)||!stage.Unlocked(p.Cleared))throw Invalid("请先通过精灵之森的前置关卡。");
        return p.Revision;
    }
    internal static (string State,uint Reward) ForestReward(string? raw,ElfForest.Stage stage,LocalElfForestRun run,
        DateTimeOffset now,bool tree)
    {
        var old=Load(raw);
        var result=old.FinishForest(new(stage,run.Id,run.Revision,true),FestivalDay(now),tree)??throw Invalid();
        return(JsonSerializer.Serialize(result.Next),result.Box);
    }
}

// C37 首次读图后计时，C45 按地图门和单向传送校验。森林不进入普通打怪、经验和翻牌流程。
public sealed class LocalElfForestExecutor(ILocalElfFestivalStore store,Func<uint,LocalItemTemplate?> items,TimeProvider time)
{
    public async ValueTask<CommandEffect> ExecuteAsync(LocalElfForestCommand r,CommandContext context,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("ElfForest",new LocalElfForestOutcome("Rejected",Error:reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var now=time.GetUtcNow();
        var events=LocalElfEvents.At(now.ToUnixTimeSeconds());
        if(!events.Forest||account is not {Phase:LocalEntryPhase.TownReady,Selected:{Town:156,Area:0} actor}
            ||!LocalEntryRules.Owns(account,context.SessionId)||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Reject("请从精灵城镇单人进入精灵之森。");
        var scene=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        try
        {
            if(!scene.Current(account))
            {
                if(r.Op is not (15 or 16)||ElfForest.Find(r.Dungeon) is not {} stage)return Reject("请选择精灵之森关卡。");
                long revision=ForestEntry(await store.ReadElfFestivalAsync(account,token),stage,now);
                if(r.Op==15)return new("ElfForest",new LocalElfForestOutcome("Selected"));
                LocalDungeonRoom Room(ElfForest.Room m)=>new(m.X,m.Y,m.Map,m.Monster==0?[]:
                    [new(m.Monster,stage.Level,m.Goal?(byte)3:(byte)0)],m.Doors);
                var rooms=stage.Rooms.Select(Room).ToImmutableArray();
                var goal=stage.Rooms.Single(m=>m.Goal&&m.Map==stage.Finish);
                var maze=new LocalDungeonDefinition(stage.Dungeon,1,0,goal.X,goal.Y,rooms[stage.StartRoom])
                {
                    Rooms=rooms,DisableDrops=true,DisableExperience=true,DisableClearReward=true,EventDungeon=true,
                    UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0
                };
                var initial=new LocalDungeonState(account.OwnerGuid,account.Epoch,actor.Id,LocalDungeonPhase.Loading,-1,
                    [r.Dungeon],maze,(uint)Random.Shared.Next(1,int.MaxValue))
                {
                    Room=maze.Start,RunId=Guid.NewGuid(),ActorFirst=ElfForest.Actor(stage.StartRoom),
                    Visited=[(maze.Start.X,maze.Start.Y)],RequestedDungeon=r.Dungeon
                };
                return new("ElfForest",new LocalElfForestOutcome("Entered",initial,new(initial.RunId,revision,stage.StartRoom),account));
            }
            if(context.Snapshot.Get<LocalElfForestRun>() is not {} run||run.Id!=scene.RunId||
                scene.Definition is not {} def||ElfForest.Find(def.Id) is not {} level||scene.Death!=null||
                scene.Room?.MapId!=level.Rooms[run.Index].Map)return Reject("森林关卡状态已变化，请返回城镇。");
            var room=level.Rooms[run.Index];
            CommandEffect Publish(string status,int seconds=0)=>new("ElfForest",new LocalElfForestOutcome(status,scene,run,account,Seconds:seconds));
            if(scene.DungeonCleared)
            {
                if(r.Op!=46||run.Published)return Reject("本关已经结束。");
                run=run with {Published=true};
                return Publish("Result");
            }
            long elapsed=run.Started is {} stamp?(long)time.GetElapsedTime(stamp).TotalMilliseconds:0;
            if(elapsed>=level.Seconds*1000)return Reject("精灵之森关卡已超时。");
            if(r.Op==37&&scene.Phase==LocalDungeonPhase.Loading&&run.LastLoad!=r.Sequence)
            {
                bool first=run.Started==null;
                run=run with {Started=run.Started??time.GetTimestamp(),LastLoad=r.Sequence};
                scene=scene with {Phase=LocalDungeonPhase.Ready,InitializedRooms=scene.InitializedRooms.Add((room.X,room.Y))};
                return Publish("Loaded",first?level.Seconds:0);
            }
            if(scene.Phase!=LocalDungeonPhase.Ready||run.Started==null)return Reject("请等待房间加载。");
            ushort key=ElfForest.Actor(run.Index);
            bool done=room.Monster==0||scene.DeadActors.Contains(key);
            if(r.Op==45)
            {
                int destination=level.Destination(run.Index,r.X,r.Y);
                if(!done||destination<0)return Reject("房间尚未清理或出口不相连。");
                run=run with {Index=destination,ThrowMap=0};
                scene=scene with {Room=def.Rooms[destination],ActorFirst=ElfForest.Actor(destination),Phase=LocalDungeonPhase.Loading,
                    Seed=(uint)Random.Shared.Next(1,int.MaxValue),ClearedRooms=scene.ClearedRooms.Add((room.X,room.Y)),
                    Visited=scene.Visited.Add((r.X,r.Y))};
                return Publish("Moved");
            }
            if(r.Op==44&&room.Monster==SpiceMonster&&!done&&elapsed>=run.NextThrow)
            {
                run=run with {ThrowMap=room.Map,NextThrow=elapsed+1500};
                return await Commit("Throw",0,true);
            }
            if(r.Op!=39||r.Kill is not {} report||!LocalDungeonCombatRules.BodyMatches(report))return Reject("请选择当前房间目标。");
            bool passive=report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody[37]==1&&
                report.CompleteBody.AsSpan(6,30).IndexOfAnyExcept((byte)0)<0;
            if(report.ActorKey==SpiceObject&&passive)
            {
                int index=SpiceIndex(def.Id,room.Map);
                if(index<0||(run.Taken&(1<<index))!=0)return Reject("本处香料已领取或当前房间没有宝罐。");
                run=run with {Taken=run.Taken|(1<<index)};
                return await Commit("Spice",Spice,false);
            }
            if(passive||done||report.ActorKey!=key||room.Monster==SpiceMonster&&run.ThrowMap!=room.Map||
                report.CompleteBody[68+14*report.CompleteBody[30]]!=0)return Reject("当前房间目标或香料状态不符。");
            scene=scene with {DeadActors=scene.DeadActors.Add(key)};
            if(!room.Goal||room.Map!=level.Finish)return Publish("Killed");
            scene=scene with {DungeonCleared=true,ClearElapsedMilliseconds=(uint)elapsed};
            return await Commit("Cleared",0,false);

            async ValueTask<CommandEffect> Commit(string status,uint item,bool consume)
            {
                if(context.Snapshot.Get<LocalAssetsSnapshot>() is not {} before||!before.Current(account))
                    return Reject("请等待背包加载。");
                var raw=await store.ReadElfFestivalAsync(account,token);
                string state=raw??"{}";
                var character=actor;
                string receipt=$"forest:{run.Id:N}:{status}:{room.Map}:{r.Sequence}";
                if(before.Receipts.ContainsKey(receipt))return Reject("该操作已经处理。");
                LocalAssetGrant Grant(uint id)=>LocalGiftBoxRules.Grant(items(id)??throw new InvalidDataException("缺少森林活动物品。"),1,now);
                if(status=="Cleared")
                {
                    var award=ForestReward(raw,level,run,now,events.Tree);
                    state=award.State;
                    if(award.Reward!=0)
                    {
                        var delivery=LocalMailboxRules.DeliverSideEvent(actor.Id,actor.Gameplay.Mailbox,receipt,
                            new("格鲁芬","精灵之森大冒险","精灵之森关卡奖励已送达。",0,[Grant(award.Reward)]),now);
                        if(!delivery.Created)return Reject("该关卡奖励已发放。");
                        character=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}};
                    }
                }
                ImmutableArray<LocalAssetDebit> debits=[];
                if(consume)
                {
                    var source=LocalUseItemRules.Source(before,r.SpiceSlot,Spice,now.ToUnixTimeMilliseconds());
                    debits=[new(source.InstanceId,1,source)];
                }
                var next=LocalAssetMutations.PlanChange(account,before,debits,item==0?[]:[Grant(item)],new(),
                    new(receipt,$"{level.Dungeon}:{room.Map}",status),character);
                var write=await store.PrepareElfFestivalAsync(account,before,character,next,raw,state,token);
                try
                {
                    LocalCommerceExecutor.ValidatePrepared(account,before,character,next,write.ProposedAccount,write.ProposedAssets);
                    var success=new LocalElfForestOutcome(status,scene,run,write.ProposedAccount,write.ProposedAssets);
                    return new("ElfForest",Prepared:new LocalDungeonPreparedEffect(write,new("ElfForest",success),Reject("森林活动保存失败。")));
                }
                catch{write.Dispose();throw;}
            }
        }
        catch(InvalidDataException e){return Reject(e.Message);}
        catch(Exception e) when(e is LocalEntryPersistenceException or LocalEntryLeaseException){return Reject("精灵之森进度已变化，请重新入场。");}
    }
}

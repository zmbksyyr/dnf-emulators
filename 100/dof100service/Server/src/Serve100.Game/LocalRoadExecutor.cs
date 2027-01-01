using System.Diagnostics;
using static Serve100.Game.LocalRoad;

namespace Serve100.Game;

public static partial class LocalMailboxRules
{
    internal static LocalMailboxState Road(ushort actor,LocalMailboxState mailbox,string key,LocalAssetGrant grant,DateTimeOffset now)
    {
        var result=DeliverCore(actor,mailbox,key,new("艾伦·格兰德","强者之路","挑战奖励已送达，请查收。",0,[grant]),
            checked((uint)now.ToUnixTimeSeconds()),false,true);
        return result.Created?result.Next:throw new InvalidDataException("Duplicate road mail");
    }
}

public sealed class LocalRoadExecutor(ILocalRoadStore store,ILocalItemTemplates items,ILocalTalismanCatalog talismans,
    ICommandExecutor inner,TimeProvider? clock=null):ICommandExecutor
{
    private readonly TimeProvider time=clock??TimeProvider.System;
    private readonly LocalRoadPreset preset=new(talismans);
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRoadCommand req)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("Road",new LocalRoadOutcome("Rejected",account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true||!Unlocked(actor))
            return Reject("请用满级角色完成赛丽亚旅馆艾伦的引导任务。");
        var now=time.GetUtcNow();
        if(!LocalFestivalCalendar.Active(Event,now.ToUnixTimeSeconds()))return Reject("强者之路活动未开放。");
        int week=Week(now);
        var scene=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var previous=context.Snapshot.Get<LocalRoadView>();
        if(previous is null||previous.Owner!=account.OwnerGuid||previous.Epoch!=account.Epoch
            ||previous.Actor!=actor.Id||previous.Week!=week)previous=null;
        LocalRoadView View(LocalRoadBook book,LocalRoadDraft? draft=null)=>new(account.OwnerGuid,account.Epoch,actor.Id,
            week,book.Medal,book.Available(),draft);
        CommandEffect Step(string status,LocalDungeonState next,LocalRoadRun run)=>new("Road",new LocalRoadOutcome(status,account,next,run));
        try
        {
            if(scene.Current(account))
            {
                var run=context.Snapshot.Get<LocalRoadRun>();
                if(run==null||run.Id!=scene.RunId||run.Week!=week||scene.Definition is not {} def||!Is(def.Id)
                    ||scene.Room is not {} room||scene.Death!=null)return Reject("本局无法继续，请回城重新选择。");
                long elapsed=run.Started is {} start?(long)time.GetElapsedTime(start).TotalMilliseconds:0;
                if(scene.DungeonCleared)
                    return req.Op==46&&!run.Published?Step("Result",scene,run with {Published=true}):Reject("本局挑战已结束。");
                if(Limit(def.Id)>0&&elapsed>=Limit(def.Id))return Reject("本局超时，请回城重新挑战。");
                if(req.Op==37&&scene.Phase==LocalDungeonPhase.Loading&&req.Sequence!=run.LastLoad)
                    return Step("Loaded",scene with {Phase=LocalDungeonPhase.Ready,InitializedRooms=scene.InitializedRooms.Add((room.X,0))},
                        run with {Started=run.Started??time.GetTimestamp(),LastLoad=req.Sequence});
                if(scene.Phase!=LocalDungeonPhase.Ready||run.Started==null||!scene.InitializedRooms.Contains((room.X,0)))
                    return Reject("请等待当前房间加载。");
                if(req.Op==1517&&req.Payload is {Length:12} sync)
                {
                    int team=BitConverter.ToInt32(sync),action=BitConverter.ToInt32(sync,4),value=BitConverter.ToInt32(sync,8);
                    if(team!=0&&(team!=255||Race(def.Id)))return Reject("队伍无效。");
                    if(room.X==0&&Race(def.Id)&&action==7&&(run.Ready,value) is (0,3) or (3,4))
                        return Step("Sync",scene,run with {Ready=value});
                    if(room.X>0)
                    {
                        if(action==5&&value==room.X)return Step("Sync",scene,run with {Shown=value});
                        if(action==9&&value==room.Monsters[0].Code||run.Shown==room.X&&
                            (action is >=0 and <=4||action==6&&value is >=0 and <=100))return Step("Sync",scene,run);
                    }
                    return Reject("请确认当前战斗房间。");
                }
                LocalDungeonState Next(LocalDungeonState current)
                {
                    var next=def.Rooms[room.X+1];
                    return current with {Room=next,Phase=LocalDungeonPhase.Loading,Visited=current.Visited.Add((next.X,0)),
                        ClearedRooms=current.ClearedRooms.Add((room.X,0)),Seed=(uint)Random.Shared.Next(1,int.MaxValue)};
                }
                if(req.Op==45&&room.X==0&&req.Position==1)
                    return elapsed<8000?Reject("准备时间为 8 秒。"):Step("Moved",Next(scene),run);
                if(req.Op!=39||room.X==0||req.Kill is not {} kill||!LocalDungeonCombatRules.BodyMatches(kill)
                    ||kill.ActorKey>ushort.MaxValue||kill.CompleteBody[68+14*kill.CompleteBody[30]]!=0
                    ||scene.DeadActors.Contains((ushort)kill.ActorKey))
                    return Reject("请先击败本房间目标。");
                int index=(int)kill.ActorKey-FirstActor(room.X);
                if((uint)index>=room.Monsters.Length||kill.ReportedOwnerKey!=actor.Id&&
                    !LocalDungeonCombatRules.PlayerAssistedKill(kill,room.Monsters[index],actor.Id))
                    return Reject("击杀归属或目标不符。");
                scene=scene with {DeadActors=scene.DeadActors.Add((ushort)kill.ActorKey)};
                if(index!=0)return Step("Support",scene,run);
                if(room.X<9)return Step("Advanced",Next(scene),run);
                if(room.Monsters[0].Code!=RoadRooms.Ozma||!Enumerable.Range(1,8).All(i=>scene.ClearedRooms.Contains(((byte)i,0))))
                    return Reject("当前首领不满足结算条件。");
                var (old,scores)=await store.ReadRoadAsync(account,week,token);
                uint duration=(uint)Math.Min(uint.MaxValue,elapsed);
                scores=scores.Finish(def.Id,run.Id,duration,run.Target);
                scene=scene with {DungeonCleared=true,ClearElapsedMilliseconds=duration,ClearedRooms=scene.ClearedRooms.Add((9,0))};
                return await Save("Cleared",old,scores,$"road:finish:{run.Id:N}",0,scene,run);
            }
            var (raw,book)=await store.ReadRoadAsync(account,week,token);
            if(req.Op==0)return new("Road",new LocalRoadOutcome("View",account,View:View(book,previous?.Draft),Book:book));
            var draft=previous?.Draft is {} pending&&pending.Until>now?pending:null;
            if(req.Op==1946&&previous!=null&&draft==null)
            {
                var (next,item)=book.Claim(previous,req.Payload??[]);
                return await Save("Claimed",raw,next,$"road:claim:{week}:{item}:{next.Claimed}",item);
            }
            if(req.Op is 1943 or 1944 or 1945&&req.Channel==TrialChannel&&actor is {Town:129,Area:0 or 1}&&draft==null)
            {
                preset.Apply(book,actor,req.Op,req.Payload??[]);
                return await Save("Saved",raw,book,$"road:preset:{account.OwnerGuid:N}:{account.Epoch}:{req.Op}:{req.Sequence}",0);
            }
            uint id=req.Op==1779?draft?.Dungeon??0:req.Id;
            if(!Is(id)||req.Channel!=(Trial(id)?TrialChannel:NormalChannel)||actor.Town!=(Trial(id)?129:65)||actor.Area!=1
                ||actor.Gameplay.Quests.Cleared.GetValueOrDefault(Invitation)==0)
                return Reject("请完成艾伦的第二段任务，再到对应频道等候区入场。");
            if(req.Op==513&&draft?.Dungeon==id)return new("Road",new LocalRoadOutcome("Cancelled",account,View:View(book)));
            if(req.Op==15&&!Race(id)&&draft==null)return new("Road",new LocalRoadOutcome("Selected",account,View:View(book)));
            if(Trial(id))
            {
                if(!preset.Complete(book,actor))return Reject("请选好本职业试炼武器、3 枚护石和 9 枚符文。");
            }
            else if(LocalFarmingDungeonRules.Fame(actor)<(id==Easy?5000:7743))return Reject("当前冒险家名望不足。");
            if(req.Op==512&&Race(id)&&draft==null)
            {
                draft=LocalRoadDraft.New(id,now);
                return new("Road",new LocalRoadOutcome("Matching",account,View:View(book,draft),Draft:draft));
            }
            if(req.Op==1779&&draft!=null)
            {
                draft=draft.Pick(req.Id,req.Position,now);
                if(draft.Turn<8)return new("Road",new LocalRoadOutcome("Picked",account,View:View(book,draft),Draft:draft));
            }
            else if(req.Op!=16||Race(id)||draft!=null)return Reject("请完成本次选怪再开始。");
            var maze=Maze(id,week,draft?.Slots??[]);
            var result=new LocalDungeonState(account.OwnerGuid,account.Epoch,actor.Id,LocalDungeonPhase.Loading,-1,[id],
                maze,(uint)Random.Shared.Next(1,int.MaxValue)){RunId=Guid.NewGuid(),Room=maze.Start,RequestedDungeon=id,
                StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=[(0,0)]};
            uint best=Trial(id)?book.BestSolo:book.BestNormal;
            int target=Race(id)?best>8000?(int)Math.Min(908000u,best):608000:0;
            return new("Road",new LocalRoadOutcome("Entered",account,result,new(result.RunId,week,target),View(book),Draft:draft));
        }
        catch(LocalEntryLeaseException){return Reject("活动或账号状态已变化，请重试。");}
        catch(LocalEntryPersistenceException){return Reject("战绩保存失败。");}
        catch(InvalidDataException e){return Reject(LocalGiftBoxRules.PlayerMessage(e)??"请检查战绩、邮箱或活动资源。");}

        async ValueTask<CommandEffect> Save(string status,string? raw,LocalRoadBook book,string key,uint gift,
            LocalDungeonState? next=null,LocalRoadRun? run=null)
        {
            var before=await store.ReadAssetsAsync(account,token);
            if(before.Receipts.ContainsKey(key))return Reject("本次操作已经处理。");
            var character=actor;
            if(gift!=0)
            {
                var grant=LocalGiftBoxRules.Grant(items.Get(gift)??throw new InvalidDataException("Missing road prize"),1,now);
                var mailbox=LocalMailboxRules.Road(actor.Id,actor.Gameplay.Mailbox,key,grant,now);
                character=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            }
            var receipt=new LocalRewardReceipt(key,$"{req.Op}:{actor.Id}:{next?.Definition?.Id}",$"{gift}:{next?.ClearElapsedMilliseconds}");
            var after=LocalAssetsRules.PlanChange(account,before,[],[],new(),receipt,character);
            var write=await store.PrepareRoadAsync(account,before,character,after,raw,book,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,before,character,after,write.ProposedAccount,write.ProposedAssets);
                var outcome=new LocalRoadOutcome(status,write.ProposedAccount,next,run,View(book),book,write.ProposedAssets);
                return new("Road",Prepared:new LocalDungeonPreparedEffect(write,new("Road",outcome),Reject("战绩保存失败。")));
            }
            catch{write.Dispose();throw;}
        }
    }
}

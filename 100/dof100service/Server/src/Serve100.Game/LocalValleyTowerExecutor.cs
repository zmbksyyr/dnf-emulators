using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalValleyRequest(SessionCommand Action,Guid Run=default):SessionCommand;
/// <summary>刷新次数、名册和贮藏箱。在城镇里同时补寄没寄出的冥灵之塔奖励。</summary>
public sealed record LocalValleyViewCommand:SessionCommand;
/// <summary>开始本轮。Timed 表示间歇到时由服务端发起，没有选择的轮次默认取第一项。</summary>
public sealed record LocalValleyWaveCommand(bool Timed=false):SessionCommand;
public sealed record LocalValleyChoiceCommand(byte Choice):SessionCommand;
public sealed record LocalValleyAltarKillCommand(ushort Actor):SessionCommand;
/// <summary>到点下发祭坛奖励页。</summary>
public sealed record LocalValleyPrizeCommand:SessionCommand;
public sealed record LocalValleyScoreCommand:SessionCommand;
public sealed record LocalValleyClaimCommand(ImmutableArray<(int Index,int Item)> Slots):SessionCommand;
public sealed record LocalValleyOutcome(string Status,LocalAccountSnapshot Account,LocalValleySession? Session=null,
    LocalDungeonState? Dungeon=null,LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges {get;init;}=[];
    public LocalAssetsSnapshot? Before {get;init;}
    public LocalValleyView? View {get;init;}
    public ImmutableArray<LocalAltarEnemy> Wave {get;init;}=[];
    public LocalGraveRunFloor? Floor {get;init;}
    public int Best {get;init;}
    public int Total {get;init;}
    public long MailId {get;init;}
    public bool QuestsChanged {get;init;}
}

/// <summary>
/// 亡者峡谷各塔的进场、推进和结算。祭坛、冥灵之塔和眩惑之塔整局归这里；
/// 悲叹之塔沿用普通选图入场，从 APC 倒下开始归这里。奖励总是先入账，再下发结算页。
/// </summary>
public sealed class LocalValleyTowerExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> templates,
    ICommandExecutor inner,TimeProvider? time=null,Random? rng=null,ILocalAltarPrizeCatalog? altarPrizes=null):ICommandExecutor
{
    private readonly TimeProvider clock=time??TimeProvider.System;
    private readonly Random random=rng??Random.Shared;

    private static LocalDungeonDefinition Definition(LocalValleySession run)
    {
        if(run.Kind==LocalValleyTowerKind.Dazzlement)return LocalDazzlementRules.Definition(LocalDazzlementRules.Floor(run.Dungeon));
        bool grave=run.Kind==LocalValleyTowerKind.Grave;
        var room=grave?LocalGraveRunRules.Room(run.Floor,run.Monster):new LocalDungeonRoom((byte)run.Room,0,run.Maps[run.Room],[]);
        return new(run.Dungeon,grave?(byte)LocalGraveRules.MinimumLevel:LocalValleyTowerRules.MinimumLevel(run.Dungeon),0,
            run.Kind==LocalValleyTowerKind.EndlessAltar?(byte)2:(byte)0,0,room)
        {
            Difficulty=grave?(byte)LocalGraveRules.Difficulty:(byte)0,BasisLevel=grave?(byte)135:run.Ultimate?(byte)70:(byte)60,
            DisableDrops=true,DisableExperience=true,DisableClearReward=true,UsesOrdinaryRewards=false
        };
    }
    private static LocalDungeonState Scene(LocalAccountSnapshot a,LocalValleySession run,uint requested,LocalDungeonState? prior=null)
    {
        var definition=Definition(run);
        return new(a.OwnerGuid,a.Epoch,a.Selected!.Id,LocalDungeonPhase.Loading,-1,[requested],definition,
            prior?.Seed??(uint)Random.Shared.Next(1,int.MaxValue))
        {
            // 每层都是新的怪物，编号不能与上一层重复，否则迟到的死亡报告会误伤。
            Room=definition.Start,ActorFirst=(ushort)(402+run.Floor),RunId=run.Run,RequestedDungeon=requested,RewardLevel=a.Selected.Level,
            StartedAtTimestamp=run.StartedAt,DeathCycle=prior?.DeathCycle??0
        };
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var snapshot=context.Snapshot;
        var a=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var dungeon=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var run=LocalValleySession.Of(snapshot);
        if(command is not LocalValleyRequest request)
            return await Outside(command,context,a,dungeon,run,token)??await inner.ExecuteAsync(command,context,token);

        CommandEffect Reject(string why)=>new("LocalValley",new LocalValleyOutcome("Rejected",a,run,dungeon,Reason:why));
        if(!LocalEntryRules.Owns(a,context.SessionId)||a.Selected is not {Gameplay.Initialized:true} c)return Reject("No selected owner");
        bool grief=run is null&&dungeon.Current(a)&&dungeon.Definition?.GriefFloor>0;
        if(request.Run!=(run?.Run??(grief?dungeon.RunId:Guid.Empty)))return Reject("Stale valley run");
        var now=clock.GetUtcNow();
        var channel=snapshot.Get<LocalChannelState>();
        bool town=channel is null or {Kind:LocalChannelKind.Town}&&a.Phase==LocalEntryPhase.TownReady
            &&(!dungeon.Current(a)||dungeon.Phase==LocalDungeonPhase.Selecting);
        bool alive=dungeon.Death is null&&c.Gameplay.Progression.Hp>0;
        bool playing=run is {Loaded:true}&&dungeon.Phase==LocalDungeonPhase.Ready;

        CommandEffect Publish(LocalValleyOutcome result)
        {
            ImmutableArray<IModuleState> changes=result.Assets is {} items?[result.Account,items]:[];
            if(result.Session is {} next)changes=changes.Add(next);
            if(result.Dungeon is {} scene)changes=changes.Add(scene);
            if(result.Status=="Entered")changes=changes.Add(LocalDungeonSettlementState.Empty).Add(LocalDungeonPendingConfirmationState.Empty);
            return new("LocalValley",result with {StateChanges=changes});
        }
        uint Elapsed(long since)=>(uint)Math.Clamp(clock.GetElapsedTime(since).TotalMilliseconds,1,uint.MaxValue);
        try
        {
            var before=snapshot.Get<LocalAssetsSnapshot>();
            async ValueTask Assets(){if(before is null||!before.Current(a))before=await store.ReadAssetsAsync(a,token);}
            async ValueTask<ImmutableArray<LocalAbaddonHistory>> Histories()=>(await store.ReadAbaddonHistoryAsync(a,token)).ToImmutableArray();
            async ValueTask<CommandEffect> Save(LocalValleyOutcome result,LocalCharacter character,LocalAssetsSnapshot plan)
            {
                var write=await store.PrepareGameplayChangeAsync(a,before!,character,plan,token);
                try
                {
                    // 邮件附件的实例编号由存储层生成，背包规划里没有。
                    if(result.MailId>0)LocalCommerceExecutor.ValidatePrepared(a,before!,character,
                        LocalBattlePassGameplayProgress.Normalize(write,a,before!,character,plan),write.ProposedAccount,write.ProposedAssets);
                    else LocalPreparedGameplayProof.Validate(write,a,before!,character,plan);
                    var success=Publish(result with {Account=write.ProposedAccount,Assets=write.ProposedAssets,Before=before,
                        QuestsChanged=character.Gameplay.Quests!=c.Gameplay.Quests});
                    return new("LocalValley",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Valley transaction rolled back")));
                }
                catch{write.Dispose();throw;}
            }
            LocalAssetsSnapshot Plan(LocalCharacter character,string key,object input,string result,ImmutableArray<LocalAssetGrant> grants=default)
                =>LocalAssetMutations.PlanChange(a,before!,[],grants.IsDefault?[]:grants,new(),new(key,JsonSerializer.Serialize(input),result),character);
            LocalCharacter Advance(LocalCharacter character,string key,LocalQuestDungeonEventKind kind,uint code=0,int monsterKind=1)
            {
                var definition=dungeon.Definition!;
                return LocalQuestsRules.AdvanceDungeon(character,before!,new(key,checked((int)(grief||run?.Kind==LocalValleyTowerKind.Dazzlement?definition.Id:dungeon.RequestedDungeon)),kind,checked((int)code),
                    monsterKind,(dungeon.Room??definition.Start).MapId,definition.Difficulty),quests);
            }
            // 通关标记同时决定回城时不带虚弱、不计入中途放弃。
            LocalDungeonState Won(uint elapsed,ushort? actor=null)=>dungeon with
            {
                DungeonCleared=true,ClearElapsedMilliseconds=elapsed,
                DeadActors=actor is {} id?dungeon.DeadActors.Add(id):dungeon.DeadActors
            };
            LocalCharacter ClearCredit(LocalCharacter character,LocalDungeonState cleared)
                =>LocalTitleDungeon.Cleared(Advance(character,$"dungeon-clear:{cleared.RunId:N}",LocalQuestDungeonEventKind.DungeonCleared),cleared,before!);

            switch(request.Action)
            {
                case LocalValleyViewCommand:
                {
                    var all=await store.ReadValleyViewHistoryAsync(a,token);
                    var view=LocalValleyView.Read(all,c,now);
                    if(town&&LocalGraveRunRules.Unpaid(all.Single(h=>h.Character==c.Id)) is {} due)
                    {
                        await Assets();
                        var paid=GraveMail(a,before!,c,due.Run,due.Prizes,now);
                        return await Save(new("View",a){View=view,MailId=paid.MailId},paid.Character,paid.Assets);
                    }
                    return Publish(new("View",a){View=view});
                }
                case LocalDungeonEnterCommand enter when run is not null&&dungeon.Phase==LocalDungeonPhase.Loading
                    &&enter.Dungeon==dungeon.RequestedDungeon:
                    return Publish(new("EntryReplay",a));
                case LocalDungeonEnterCommand enter:
                {
                    if(run is not null||!town||!dungeon.Current(a)||dungeon.Gate!=LocalValleyTowerRules.Gate
                        ||!dungeon.Permissions.Contains(enter.Dungeon)||!LocalValleyTowerRules.Owned(enter.Dungeon))
                        return Reject("请从亡者峡谷的选图界面进入。");
                    await Assets();
                    var id=Guid.NewGuid();
                    LocalValleySession Start(LocalValleyTowerKind kind,uint map)=>new(kind,map,a.OwnerGuid,a.Epoch,c.Id,id){StartedAt=clock.GetTimestamp()};
                    if(LocalValleyTowerRules.Altar(enter.Dungeon))
                    {
                        string key=LocalValleyRewards.NextAltarKey(before!.Receipts,enter.Dungeon,now);
                        bool ultimate=enter.Dungeon==LocalValleyTowerRules.UltimateAltar;
                        var altar=Start(ultimate?LocalValleyTowerKind.UltimateAltar:LocalValleyTowerKind.EndlessAltar,enter.Dungeon) with
                        {
                            Maps=ultimate?[17030u]:[(uint)random.Next(16348,16351),(uint)random.Next(16351,16354),16354u]
                        };
                        return await Save(new("Entered",a,altar,Scene(a,altar,enter.Dungeon)),c,Plan(c,key,new {Run=id,Character=c.Id},"entered"));
                    }
                    var all=await Histories();
                    if(enter.Dungeon==LocalGraveRules.Dungeon)
                    {
                        long week=LocalOculusEntryRules.Periods(now).Week;
                        LocalGraveRunRules.RequireSeat(LocalGraveRunRules.Roster(all,c.Id,week),c.Id);
                        var grave=Start(LocalValleyTowerKind.Grave,enter.Dungeon) with {Week=week};
                        return await Save(new("Entered",a,grave,Scene(a,grave,enter.Dungeon)),c,
                            Plan(c,LocalGraveRunRules.EntryKey(id),new LocalGraveRunEntry(id,c.Id,week),"entered"));
                    }
                    var (entry,fresh)=LocalDazzlementRules.Enter(all,c.Id,now,random);
                    var dazzle=Start(LocalValleyTowerKind.Dazzlement,entry.Dungeon) with
                        {Week=entry.Week,Day=LocalOculusEntryRules.Periods(now).Day,Depth=entry.Depth};
                    var entered=new LocalValleyOutcome("Entered",a,dazzle,Scene(a,dazzle,enter.Dungeon));
                    return fresh?await Save(entered,c,Plan(c,LocalDazzlementRules.EntryKey(entry.Week,entry.Depth),entry,"entered")):Publish(entered);
                }
                case LocalDungeonLoadedCommand when run is not null:
                    if(run.Loaded)return Publish(new("LoadReplay",a));
                    return Publish(new("Loaded",a,run with {Loaded=true,LoadedAt=clock.GetTimestamp(),IntervalAt=clock.GetTimestamp()},dungeon with
                        {Phase=LocalDungeonPhase.Ready,InitializedRooms=dungeon.InitializedRooms.Add((dungeon.Room!.X,dungeon.Room.Y))}));
                case LocalDungeonMoveCommand move when run is not null:
                    return Publish(Move(a,run,dungeon,move,playing&&alive));
                case LocalValleyWaveCommand or LocalValleyChoiceCommand when run is not null:
                {
                    if(!playing||!alive||!run.Waiting)return Reject("Altar round is not waiting");
                    if(request.Action is LocalValleyChoiceCommand pick)
                    {
                        if(!run.NeedChoice||run.Choice!=0||pick.Choice is not (1 or 2))return Reject("Altar round has no such choice");
                        run=run with {Choice=pick.Choice};
                    }
                    else
                    {
                        bool timed=request.Action is LocalValleyWaveCommand {Timed:true};
                        if(timed&&!run.WaveDue(clock))return Reject("Altar interval has not elapsed");
                        run=run with {Prepared=true,Choice=timed&&run.NeedChoice&&run.Choice==0?(byte)1:run.Choice};
                    }
                    return run.StartRound() is {} round?Publish(new("Wave",a,round.Next){Wave=round.Wave}):Publish(new("Prepared",a,run));
                }
                case LocalValleyAltarKillCommand kill when run is not null:
                {
                    // 尸体残留时客户端会重发，只确认移除，不再入账。
                    if(kill.Actor is >401&&kill.Actor<=run.LastActor&&!run.Living.ContainsKey(kill.Actor))return Publish(new("KillReplay",a));
                    if(!playing||run.Finished||!run.Living.TryGetValue(kill.Actor,out var enemy))return Reject("Unknown altar enemy");
                    await Assets();
                    string key=$"valley-altar-kill:{run.Run:N}:{kill.Actor}";
                    var character=Advance(c,key,LocalQuestDungeonEventKind.MonsterKilled,enemy.Code);
                    var drop=QuestDrops(a,before!,run,dungeon.Room!,key,enemy.Code);
                    var next=run.Kill(kill.Actor) with {IntervalAt=clock.GetTimestamp()};
                    if(next.Round<next.MaxRounds)
                    {
                        var round=new LocalValleyOutcome(next.RoomDone&&!run.RoomDone?"RoomDone":next.Living.IsEmpty?"RoundDone":"Killed",a,next);
                        return character==c&&drop.Grants.IsEmpty?Publish(round):await Save(round,character,Plan(character,key,new {enemy.Code},"killed",drop.Grants));
                    }
                    uint elapsed=Elapsed(run.StartedAt);
                    var own=(await Histories()).Single(h=>h.Character==c.Id);
                    var won=Won(elapsed);
                    next=next with {Finished=true,FinishedAt=clock.GetTimestamp(),Shown=true,ElapsedMs=elapsed,
                        BestMs=LocalValleyRewards.AltarBest(own,run.Dungeon,elapsed)};
                    character=ClearCredit(character,won);
                    var receipt=new LocalRewardReceipt(LocalValleyRewards.AltarClearKey(run.Run),
                        JsonSerializer.Serialize(new LocalAltarClear(c.Id,run.Dungeon,run.Run,elapsed)),"cleared");
                    if(altarPrizes?.Draw(dungeon.Definition!.BasisLevel,next.Round,next.MaxRounds,next.KillWeight,now,random) is not {} prize)
                        return await Save(new("AltarWon",a,next,won),character,LocalAssetMutations.PlanChange(a,before!,[],drop.Grants,new(),receipt,character));
                    var paid=LocalValleyRewards.PayAltar(a,before!,character,prize,drop.Grants,receipt,
                        run.Ultimate?"极限的祭坛":"无尽的祭坛",now);
                    return await Save(new("AltarWon",a,next with {Prizes=prize.Cards},won){MailId=paid.MailId},paid.Character,paid.Assets);
                }
                case LocalValleyPrizeCommand:
                    if(run?.PrizeDue(clock)!=true)return Reject("Altar prize page is not due");
                    return Publish(new("AltarPrize",a,run with {PrizeShown=true}));
                case LocalDungeonDeathCommand death:
                    await Assets();
                    return await Defeat(death);
                case LocalValleyScoreCommand when run is {Kind:LocalValleyTowerKind.Grave}:
                {
                    if(!run.Loaded)return Reject("Grave room is not loaded");
                    if(run.Shown)return Publish(new("Score",a,run));
                    await Assets();
                    var scored=run with {Finished=true,Shown=true,FinishedAt=clock.GetTimestamp()};
                    var result=new LocalValleyOutcome("Score",a,scored,Won(Elapsed(run.StartedAt)));
                    if(LocalGraveRunRules.Unpaid(new(c.Id,c.Name,before!.Receipts)) is not {} due||due.Run!=run.Run)return Publish(result);
                    var paid=GraveMail(a,before,c,due.Run,due.Prizes,now);
                    return await Save(result with {MailId=paid.MailId},paid.Character,paid.Assets);
                }
                case LocalDungeonPlayResultCommand:
                {
                    if(run is null&&grief&&dungeon.DungeonCleared)
                        // GM 清图走普通战斗，没有抽过奖，只显示结算页。
                        run=new(LocalValleyTowerKind.Grief,dungeon.Definition!.Id,a.OwnerGuid,a.Epoch,c.Id,dungeon.RunId)
                            {Loaded=true,Finished=true,Floor=dungeon.Definition.GriefFloor,ElapsedMs=dungeon.ClearElapsedMilliseconds};
                    if(run is not {Finished:true})return Reject("Valley run is not finished");
                    if(run.Shown)return Publish(new("ResultReplay",a));
                    return Publish(new("Result",a,run with {Shown=true,FinishedAt=clock.GetTimestamp()}));
                }
                case LocalValleyClaimCommand claim:
                {
                    if(!town)return Reject("请在城镇中领取眩惑之塔贮藏箱。");
                    if(!LocalValleyTowerRules.Allowed(c,LocalValleyTowerRules.Dazzlement))return Reject("等级不足。");
                    await Assets();
                    long week=LocalOculusEntryRules.Periods(now).Week;
                    var box=LocalDazzlementRules.View(await Histories(),c.Id,now).Box;
                    var (record,rewards)=LocalDazzlementRules.Take(box,week,c.Id,claim.Slots);
                    var paid=LocalValleyRewards.Pay(a,before!,c,rewards,new(LocalDazzlementRules.ClaimKey(box.Week,box.Claims),
                        JsonSerializer.Serialize(record),"claimed"),"眩惑之塔",templates,now);
                    var claimed=LocalQuestsRules.DazzlementObjective(paid.Character,quests,6403,LocalDazzlementRules.ClaimKey(box.Week,box.Claims));
                    return await Save(new("Claimed",a){MailId=paid.MailId},claimed,paid.Assets);
                }
                default:return Reject("Invalid valley operation");
            }

            async ValueTask<CommandEffect> Defeat(LocalDungeonDeathCommand death)
            {
                if(death.GmAuthorized)return Reject("Invalid valley death source");
                if(run is {Kind:LocalValleyTowerKind.Grave,Floor:0}&&death.ActorKey==LocalGraveRunRules.QuestObject&&ObjectReport(death.CompleteBody.AsSpan()))
                {
                    string objectKey=$"valley-grave-object:{run.Run:N}";
                    var talked=Advance(c,objectKey,LocalQuestDungeonEventKind.MonsterKilled,LocalGraveRunRules.QuestObject,3);
                    return talked==c?Publish(new("Object",a)):await Save(new("Object",a),talked,Plan(talked,objectKey,new {Object=death.ActorKey},"destroyed"));
                }
                if(dungeon.Phase!=LocalDungeonPhase.Ready||death.ActorKey>ushort.MaxValue||!LocalDungeonCombatRules.BodyMatches(death)
                    ||death.ReportedOwnerKey!=c.Id&&death.ReportedOwnerKey!=ushort.MaxValue)return Reject("Invalid valley death report");
                ushort actor=(ushort)death.ActorKey;
                var room=dungeon.Room??dungeon.Definition!.Start;
                int index=actor-LocalDungeonNavigation.ActorBase(dungeon);
                if(index<0||index>=room.Monsters.Length)return Reject("Unknown valley actor");
                // 尸体残留时客户端会重发，只确认移除，不再入账。
                if(dungeon.DeadActors.Contains(actor))return Publish(new("KillReplay",a));
                if(!alive)return Reject("Player is down");
                var monster=room.Monsters[index];
                var hit=dungeon with {DeadActors=dungeon.DeadActors.Add(actor)};
                string key=$"valley-kill:{dungeon.RunId:N}:{actor}";
                var character=Advance(c,key,LocalQuestDungeonEventKind.MonsterKilled,monster.Code,monster.AiScriptIndex is null?1:2);
                if(run is {Kind:LocalValleyTowerKind.Grave})
                {
                    // 限时由客户端执行：归零后放毒雾，怪物全灭毒雾就停，所以超时后的击杀照样算过层。
                    var roster=LocalGraveRunRules.Roster(await Histories(),c.Id,run.Week);
                    var floor=LocalGraveRunRules.Clear(run,roster,random);
                    int tier=run.Floor/10-1;
                    var grave=run with {Cleared=run.Floor,Finished=run.Floor==LocalGraveRunRules.TopFloor,FinishedAt=clock.GetTimestamp(),
                        Rank=floor.RankCoins>0?run.Rank.SetItem(tier,floor.RankCoins):run.Rank};
                    if(run.Floor%10==0)character=LocalTitleQuestRules.Credit(character,7016u+(uint)run.Floor/10);
                    if(grave.Finished)
                    {
                        hit=Won(Elapsed(run.StartedAt),actor);
                        character=Advance(character,$"dungeon-clear:{hit.RunId:N}",LocalQuestDungeonEventKind.DungeonCleared);
                    }
                    return await Save(new("GraveFloor",a,grave,hit)
                    {
                        Floor=floor,Total=roster.Total+floor.Coins+floor.BonusCoins+floor.RankCoins,
                        Best=Math.Max(run.Floor,roster.Rows.FirstOrDefault(r=>r.Character==c.Id)?.Best??0)
                    },character,Plan(character,LocalGraveRunRules.FloorKey(run.Run,run.Floor),floor,"cleared"));
                }
                ushort first=LocalDungeonNavigation.ActorBase(dungeon);
                bool Dead(int i)=>hit.DeadActors.Contains((ushort)(first+i));
                var rows=room.Monsters.Select((m,i)=>(Monster:m,Index:i)).ToArray();
                if(run is {Kind:LocalValleyTowerKind.Dazzlement})
                {
                    bool last=room.X==dungeon.Definition!.BossX;
                    if(!last||rows.Any(r=>r.Monster.Type==3&&!Dead(r.Index)))
                    {
                        var step=new LocalValleyOutcome("Killed",a,Dungeon:hit);
                        return character==c?Publish(step):await Save(step,character,Plan(character,key,new {monster.Code},"killed"));
                    }
                    uint elapsed=Elapsed(run.StartedAt);
                    var (count,items)=LocalDazzlementRules.Draw(LocalDazzlementRules.Floor(run.Dungeon),random);
                    var prizes=items.Insert(0,new(LocalDazzlementRules.FixedItem,count));
                    if(LocalDazzlementRules.OpensSlot(run.Depth))prizes=prizes.Add(new(LocalDazzlementRules.KeyItem,1));
                    if(LocalDazzlementRules.OpensSlot(run.Depth))
                        character=LocalQuestsRules.DazzlementObjective(character,quests,6402,LocalDazzlementRules.ClearKey(run.Week,run.Depth));
                    hit=Won(elapsed,actor);
                    character=ClearCredit(character,hit);
                    return await Save(new("DazzlementWon",a,run with {Finished=true,FinishedAt=clock.GetTimestamp(),ElapsedMs=elapsed,Prizes=prizes},hit),
                        character,Plan(character,LocalDazzlementRules.ClearKey(run.Week,run.Depth),
                            new LocalDazzlementClear(c.Id,run.Week,run.Day,run.Depth,run.Dungeon,count,items),"cleared"));
                }
                if(!grief||dungeon.DungeonCleared)return Reject("Valley run has already finished");
                if(rows.Any(r=>r.Monster.BlocksRoom&&!r.Monster.Dummy&&!Dead(r.Index)))
                {
                    var step=new LocalValleyOutcome("Killed",a,Dungeon:hit);
                    return character==c?Publish(step):await Save(step,character,Plan(character,key,new {monster.Code},"killed"));
                }
                var admitted=LocalGriefRules.RequireEntry(before!,dungeon);
                uint spent=dungeon.StartedAtTimestamp>0?(uint)Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(dungeon.StartedAtTimestamp).TotalMilliseconds,1,uint.MaxValue):1;
                hit=Won(spent,actor) with {ClearedRooms=dungeon.ClearedRooms.Add((room.X,room.Y))};
                character=ClearCredit(LocalDungeonCombatRules.AdvanceRoom(character,before!,hit,room,quests),hit);
                var won=LocalValleyRewards.GriefPrizes(dungeon.Definition!,random);
                var paid=LocalValleyRewards.Pay(a,before!,character,won,LocalGriefRules.Rewarded(admitted),"悲叹之塔",templates,now);
                return await Save(new("GriefWon",a,new(LocalValleyTowerKind.Grief,admitted.Dungeon,a.OwnerGuid,a.Epoch,c.Id,dungeon.RunId)
                    {Loaded=true,Finished=true,FinishedAt=clock.GetTimestamp(),Floor=admitted.Floor,ElapsedMs=spent,Prizes=won},hit){MailId=paid.MailId},
                    paid.Character,paid.Assets);
            }
        }
        catch(LocalEntryLeaseException){return Reject("Valley owner changed");}
        catch(LocalEntryPersistenceException error){return Reject(error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Valley value out of range");}
    }

    /// <summary>普通命令落在本模块的局里时的例外；返回 null 表示照常交给下一层。</summary>
    private async ValueTask<CommandEffect?> Outside(SessionCommand command,CommandContext context,LocalAccountSnapshot a,
        LocalDungeonState dungeon,LocalValleySession? run,CancellationToken token)
    {
        CommandEffect Revival(LocalRevivalStatus status,string why)
            =>new("LocalRevival",new LocalRevivalOutcome(status,a,context.Snapshot.Get<LocalAssetsSnapshot>(),dungeon,Reason:why));
        switch(command)
        {
            case LocalPlayerDeathCommand when run is {Finished:true}:
                return Revival(LocalRevivalStatus.Ignored,"Late player death after a committed valley clear");
            case LocalCoinRevivalCommand when run is {Kind:LocalValleyTowerKind.Grave}:
                return Revival(LocalRevivalStatus.Rejected,"Grave tower prohibits coin revival");
            case LocalCoinRevivalCommand when run is {Altar:true}&&dungeon.DeathCycle>(run.Ultimate?7:5):
                return Revival(LocalRevivalStatus.Rejected,"Altar revival limit reached");
            // 普通击杀结算不认识这些局，GM 清怪会留下没有收据的通关标记。
            case LocalGmKillActorCommand or LocalDungeonDeathCommand {GmAuthorized:true} when run is not null:
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Rejected,a,context.Snapshot.Get<LocalAssetsSnapshot>(),
                    LocalGmOperation.Kill,0,0,"亡者峡谷的塔和祭坛不支持 GM 清怪"));
            case LocalDungeonEnterCommand enter when LocalGriefRules.Supported(enter.Dungeon)&&dungeon.Current(a)
                &&dungeon.Phase==LocalDungeonPhase.Selecting&&LocalEntryRules.Owns(a,context.SessionId)&&a.Selected is {} c:
                try
                {
                    var own=(await store.ReadAbaddonHistoryAsync(a,token)).Single(h=>h.Character==c.Id);
                    if(!LocalValleyRewards.GriefClearedToday(own,clock.GetUtcNow()))return null;
                }
                catch(InvalidDataException){return null;}
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,a,dungeon,Reason:"Grief tower was already cleared today")
                    {Rejection=LocalDungeonRejection.DailyEntriesExhausted});
            default:return null;
        }
    }

    private LocalValleyOutcome Move(LocalAccountSnapshot a,LocalValleySession run,LocalDungeonState dungeon,LocalDungeonMoveCommand move,bool ready)
    {
        LocalValleyOutcome Refuse(string why)=>new("Rejected",a,Reason:why);
        if(!ready||run.Finished||move.Layer)return Refuse("Valley room is not ready");
        if(run.Altar)
        {
            if(!run.RoomDone||run.Room+1>=run.Maps.Length||move.X!=run.Room+1||move.Y!=0)return Refuse("Altar room is not finished");
            run=run with {Room=run.Room+1,RoomDone=false,Loaded=false,Prepared=false,Choice=0};
        }
        else if(run.Kind==LocalValleyTowerKind.Grave)
        {
            // 出口总在当前房间上方一格；十层一循环时由服务端换回下方的房间。
            if(run.Floor!=run.Cleared||run.Floor>=LocalGraveRunRules.TopFloor||move.X!=0||move.Y!=dungeon.Room!.Y-1)
                return Refuse("Grave floor is not cleared");
            bool bonus=!run.BonusSeen&&LocalGraveRunRules.RollBonus(random);
            run=run with {Floor=run.Floor+1,Loaded=false,Bonus=bonus,BonusSeen=run.BonusSeen||bonus,Monster=LocalGraveRunRules.RollMonster(bonus,random)};
        }
        else
        {
            var target=dungeon.Definition!.Rooms.FirstOrDefault(r=>r.X==move.X&&r.Y==move.Y);
            ushort first=LocalDungeonNavigation.ActorBase(dungeon);
            if(target is null||target.X!=dungeon.Room!.X+1
                ||dungeon.Room.Monsters.Where((_,i)=>!dungeon.DeadActors.Contains((ushort)(first+i))).Any())return Refuse("Dazzlement room is not cleared");
            return new("Moved",a,run with {Loaded=false},dungeon with {Room=target,Phase=LocalDungeonPhase.Loading});
        }
        return new("Moved",a,run,Scene(a,run,dungeon.RequestedDungeon,dungeon));
    }

    private (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) GraveMail(LocalAccountSnapshot a,LocalAssetsSnapshot before,
        LocalCharacter c,Guid run,ImmutableArray<LocalValleyPrize> prizes,DateTimeOffset now)
        =>LocalValleyRewards.Mail(a,before,c,prizes,new(LocalGraveRunRules.MailKey(run),JsonSerializer.Serialize(prizes),"mailed"),
            "希莫娜","冥灵之塔","冥灵之塔通关奖励已送达， 请查收~",templates,now);

    // 任务材料按普通怪物的规则抽取。副本本身不产出其他掉落，所以另用一份不关闭掉落的定义。
    private LocalQuestDropPlan QuestDrops(LocalAccountSnapshot a,LocalAssetsSnapshot assets,LocalValleySession run,LocalDungeonRoom room,string key,uint code)
        =>LocalQuestDrops.Plan(a,assets,new(a.OwnerGuid,a.Epoch,assets.CharacterId,LocalDungeonPhase.Ready,-1,[],
            new(run.Dungeon,LocalValleyTowerRules.MinimumLevel(run.Dungeon),0,0,0,room)){RunId=run.Run},key,code,1,quests,templates);

    public static bool ObjectReport(ReadOnlySpan<byte> body)=>body.Length>=70&&BinaryPrimitives.ReadUInt32LittleEndian(body)>ushort.MaxValue
        &&BinaryPrimitives.ReadUInt16LittleEndian(body[4..])==ushort.MaxValue&&body.Slice(6,30).IndexOfAnyExcept((byte)0)<0&&body[37]==1;
}

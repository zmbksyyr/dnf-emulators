using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>LocalRevivalModule wraps these routes in its shared projection gate.</summary>
public static class LocalDungeonCombatModule
{
    private sealed record EarlyPassiveReport(Guid RunId,LocalDungeonDeathCommand Report);
    private sealed record EarlyDeathReport(Guid RunId,uint MapId,LocalDungeonDeathCommand Report,ushort Sequence);
    // An early passive C39 is held only for the live session until its C37
    // load confirmation. It is never a claim of progress or a synthesized kill.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,System.Collections.Immutable.ImmutableArray<EarlyPassiveReport>> EarlyPassives=new();
    // 跳过动画或一击秒杀时，本场生成位的 C39 会早于 C37。参考台湾版 GameServer.StoryDummy.cs：
    // 加载前不应答也不记功，C37 后按原序号走同一条死亡流程。首领、小怪和占位怪共用。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,System.Collections.Immutable.ImmutableArray<EarlyDeathReport>> EarlyDeaths=new();
    internal static bool IsEarlyDeathReport(LocalDungeonState? run,LocalDungeonDeathCommand report)
    {
        if(run is not {Phase:LocalDungeonPhase.Loading,InCinematicPrelude:false,Definition:not null,Scene:{} scene}||run.RunId==Guid.Empty
            ||report.ActorKey is 0 or >=ushort.MaxValue||!LocalDungeonCombatRules.BodyMatches(report))return false;
        long index=(long)report.ActorKey-LocalDungeonNavigation.SceneActorBase(run);
        return index>=0&&index<scene.Monsters.Length&&!run.DeadActors.Contains((ushort)report.ActorKey);
    }
    private static void HoldEarlyDeath(GameSession session,LocalDungeonState run,LocalDungeonDeathCommand report,ushort sequence)
    {
        var item=new EarlyDeathReport(run.RunId,run.Scene!.MapId,report,sequence);
        EarlyDeaths.AddOrUpdate(session.Id,System.Collections.Immutable.ImmutableArray.Create(item),(_,held)=>
        {
            held=held.RemoveAll(row=>row.RunId!=item.RunId||row.MapId!=item.MapId);
            return held.Any(row=>row.Report.ActorKey==report.ActorKey)?held:held.Add(item);
        });
    }
    private static async ValueTask ReplayEarlyDeathsAsync(RouteContext context,ILocalQuestCatalog quests,CancellationToken token)
    {
        if(!EarlyDeaths.TryRemove(context.Session.Id,out var held))return;
        foreach(var item in held)
            if(context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready} run
                &&run.RunId==item.RunId&&run.Scene?.MapId==item.MapId)
                await SubmitDeathAsync(item.Report,quests,context,item.Sequence,token);
    }
    internal static bool IsEarlyPassiveReport(LocalDungeonState? run,LocalDungeonDeathCommand report)
    {
        if(run is not {Phase:LocalDungeonPhase.Loading,InCinematicLayer:false,Definition:{} definition}||run.RunId==Guid.Empty)return false;
        var room=run.Room??definition.Start;
        return room is not null&&report.ReportedOwnerKey==ushort.MaxValue&&report.ActorKey>0
            &&room.PassiveObjectCodes.Contains(report.ActorKey)
            &&LocalDungeonCombatRules.PassiveBodyMatches(report);
    }
    internal static void HoldEarlyPassive(GameSession session,LocalDungeonState run,LocalDungeonDeathCommand report)
    {
        EarlyPassives.AddOrUpdate(session.Id,System.Collections.Immutable.ImmutableArray.Create(new EarlyPassiveReport(run.RunId,report)),
            (_,held)=>held.Any(row=>row.RunId==run.RunId&&row.Report.ActorKey==report.ActorKey
                    &&row.Report.CompleteBody.SequenceEqual(report.CompleteBody))
                ?held:held.Add(new(run.RunId,report)));
    }
    internal static async ValueTask<bool> ReplayEarlyPassiveAsync(RouteContext context,ILocalQuestCatalog quests,ushort sequence,CancellationToken token)
    {
        var run=context.Session.Snapshot.Get<LocalDungeonState>();
        if(run is not {Phase:LocalDungeonPhase.Ready}||run.RunId==Guid.Empty
            ||!EarlyPassives.TryRemove(context.Session.Id,out var held))return false;
        bool replayed=false;
        foreach(var item in held)
        {
            if(item.RunId!=run.RunId)continue;
            var effect=await context.Session.SubmitAsync(item.Report,token);
            var outcome=effect.Outcome as LocalDungeonCombatOutcome;
            await context.RecordResultAsync("LocalDungeonEarlyPassive"+(outcome?.Result.ToString()??"Missing"),
                $"run={run.RunId}; actor={item.Report.ActorKey}; reason={outcome?.Reason}; UI=NOT_OBSERVED");
            if(outcome is {Result:LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay})
            {
                await ProjectDeathAsync(outcome,quests,context,sequence,token);
                replayed|=outcome.Result==LocalDungeonCombatStatus.Accepted;
            }
        }
        return replayed;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalQuestCatalog quests)
    {
        BodyProbes.Register(LocalRaidPackets.SirocoDamageOpcode,new ParseBodyProbe(body=>LocalRaidPackets.ReadRaidDamage(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalRaidPackets.SirocoDamageOpcode),new DamageHandler(quests));
        bool found=false;
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39})
            {found=true;yield return new(route.Key,new Handler(quests));}
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:37})
                yield return new(route.Key,new LoadProjection(route.Value,quests));
            else yield return route;
        }
        if(!found)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,39),new Handler(quests));
    }
    private sealed class LoadProjection(IFrameHandler inner,ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay")
            {
                await ReplayEarlyPassiveAsync(context,quests,packet.Sequence,token);
                await ReplayEarlyDeathsAsync(context,quests,token);
            }
            var run=context.Session.Snapshot.Get<LocalDungeonState>();var room=run?.Room??run?.Definition?.Start;
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay"&&run?.Phase==LocalDungeonPhase.Ready
                &&room is not null&&room.Monsters.All(m=>!m.BlocksRoom)&&run.ClearedRooms.Contains((room.X,room.Y))
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests,inDungeon:true))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,
                        projection.Body,compressed:projection.Opcode==356),token);
            // 空房、末层加载和提前上报的 C39 都可能在这里首次具备结算条件。
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay")
                await TryScriptedSettlementAsync(context,packet.Sequence,quests,token,37);
            return result;
        }
    }
    internal static bool HasPendingStoryMovie(LocalCharacter character,ILocalQuestCatalog quests,
        LocalDungeonDefinition definition,LocalDungeonRoom room)
        =>LocalQuestRoute.HasPendingMovie(character,quests,definition,room);
    internal static bool WaitingForStoryObjective(LocalCharacter character,ILocalQuestCatalog quests,LocalDungeonState run)
        =>run.AwaitingEndingLoad||run.InCinematicPrelude||run.Definition is not {} definition||run.Room is not {} room
            ||HasPendingStoryMovie(character,quests,definition,room)
            ||LocalQuestsRules.HasPendingRoomObjective(character,quests,run,LocalWisdomStory.Room(run));

    // 清场证据、客户端 C117 和最后一个任务回调的先后顺序不固定。每次重新读取本局已提交状态，
    // 优先消费原始 C117。合成确认仍交给同一个结算事务验证死亡、房间、人物和奖励收据。
    internal static async ValueTask<bool> TryScriptedSettlementAsync(RouteContext context,ushort sequence,
        ILocalQuestCatalog quests,CancellationToken token,ushort source,LocalDungeonCombatOutcome? death=null)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,Death:null,
                Definition:{} definition,Room:{} room} run
            ||death is not null&&death.Run.RunId!=run.RunId
            ||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account||!run.Current(account)
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets
            ||snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)==true)return false;
        bool story=LocalStoryDungeonRules.IsStory(run);
        if(!story&&source is 33 or 34 or 46)return false;
        bool pending=snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true;
        bool hidden=source==39&&LocalDungeonSettlementRules.CinematicClearSupported(run);
        ushort? victim=null;
        try
        {
            // 遗忘之森的剧情层仍要求专属清场凭证。普通副本仅在死亡提交后消费已有确认。
            if(source==37&&run.InCinematicLayer)
                victim=LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run);
            if(!story&&pending&&source!=39&&victim is null)return false;
            if((story||!pending&&!hidden&&victim is null)&&WaitingForStoryObjective(character,quests,run))return false;
            SessionCommand command;
            if(pending)command=new LocalDungeonTryConfirmPendingCommand();
            else if(hidden)command=new LocalDungeonCinematicClearCommand();
            else
            {
                victim??=LocalDungeonSettlementRules.ScriptedSettlementActor(run);
                if(death is {Result:LocalDungeonCombatStatus.Accepted})
                {
                    // 智慧剧情的战斗层及整房电影销毁的 dummy 沿用专有死亡来源。
                    if(LocalWisdomStory.FinishedBy(run,death.Actor)
                        ||!run.InCinematicLayer&&death.ProvenanceVersion==LocalDungeonCinematicDestroy.Version
                        &&room.X==definition.BossX&&room.Y==definition.BossY&&room.Monsters.Any(m=>m.BlocksRoom)
                        &&room.Monsters.Where(m=>m.BlocksRoom).All(m=>m.Dummy))
                        victim??=death.Actor;
                    if(await ProjectMixedBossAsync(context,sequence,account,assets,run,room,definition,death,token))
                        victim=death.Actor;
                }
                if(victim is not {} target)return false;
                command=new LocalDungeonBossConfirmationCommand(target,character.Id,LocalWeiyangStory.Confirmation(character.Id,target));
            }
            var entry=await context.Session.SubmitAsync(command,token);
            var settlement=entry.Outcome as LocalDungeonSettlementOutcome
                ??throw new ProtocolException("Unexpected dungeon settlement owner result");
            string category=pending?"LocalDungeonPendingConfirmation":hidden?"LocalDungeonCinematicClear":"LocalDungeonScriptedSettlement";
            await context.RecordResultAsync(category+settlement.Result,
                $"run={run.RunId}; source={source}; victim={victim??settlement.ConfirmationActor}; reason={settlement.Reason}; UI=NOT_OBSERVED");
            if(settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay)
            {
                // 已收到有效 C46 时直接投影本次评分，避免用 N31 再开启一次评分请求。
                if(source!=46)await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
                return true;
            }
            if(pending)
            {
                var current=context.Session.Snapshot;
                if(settlement.Result==LocalDungeonSettlementStatus.PersistenceFailure&&current.Active
                    &&current.Get<LocalAccountSnapshot>() is {} owner&&current.Get<LocalDungeonState>() is {} retry
                    &&current.Get<LocalDungeonPendingConfirmationState>()?.Current(owner,retry)==true)
                    // 已知写入失败时保留原始 C117，后续同一 C39 可重试。未知提交结果由会话所有者终止。
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,115,sequence,
                        LocalDungeonSettlementPackets.ConfirmationRejected()),token);
                else if(settlement.Result is LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure
                    or LocalDungeonSettlementStatus.Rejected)
                    await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
            }
            else if(hidden)await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
            return false;
        }
        catch(InvalidDataException error)
        {
            await context.RecordResultAsync("LocalDungeonScriptedSettlementRejected",
                $"run={run.RunId}; source={source}; victim={victim}; reason={error.Message}; UI=NOT_OBSERVED");
            return false;
        }
    }

    // 绿都格罗兹尼一类真首领与 dummy 控制器的混合房。真首领清图后，先让客户端移除控制器再发 N31。
    private static async ValueTask<bool> ProjectMixedBossAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,LocalDungeonDefinition definition,
        LocalDungeonCombatOutcome death,CancellationToken token)
    {
        if(death.ProvenanceVersion!=LocalDungeonCombatRules.Version||definition.Id is 100000194 or 100000325 or 239
            ||room.X!=definition.BossX||room.Y!=definition.BossY||!room.Monsters.Any(m=>m is {Type:3,Dummy:true}))return false;
        int first=LocalDungeonNavigation.ActorBase(run);
        int index=death.Actor-first;
        if(index<0||index>=room.Monsters.Length||room.Monsters[index] is not {Type:3,Dummy:false}
            ||!LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,death.Actor).DungeonCleared)return false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(room.Monsters[i] is not {Type:3,Dummy:true})continue;
            ushort actor=checked((ushort)(first+i));
            if(run.DeadActors.Contains(actor))continue;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,38,sequence,
                LocalDungeonDropPackets.DeathNotice(actor,[],run.CharacterId)),token);
        }
        return true;
    }
    private sealed class DamageHandler(ILocalQuestCatalog quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (uint symbol,uint damage) report;
            try{report=LocalRaidPackets.ReadRaidDamage(packet.Body);}
            catch(ProtocolException){return new("SirocoDamageMalformed");}
            if(report.symbol is >=234 and <=236 or >=250 and <=252 or 257)
                return new(await LocalRaidModule.ReportThroneAsync(context,report.symbol,report.damage,token)
                    ?"OzmaDamageAccepted":"OzmaDamageRejected");
            var result=await context.Session.SubmitAsync(new LocalSirocoDamageCommand(report.symbol,report.damage),token);
            if(LocalRaidPackets.SirocoGuardian(report.symbol))
            {
                if(result.Outcome is not LocalSirocoDamageOutcome {Status:"Guardian"})return new("SirocoGuardianRejected");
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,570,packet.Sequence,
                    LocalRaidPackets.SirocoGuardianDefeated(report.symbol)),token);
                return new("SirocoGuardianDefeated");
            }
            if(result.Outcome is not LocalSirocoDamageOutcome {Next:{} run})return new("SirocoDamageRejected");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,570,packet.Sequence,
                LocalRaidPackets.SirocoDamage(report.symbol,run.SirocoDamage)),token);
            if(run.SirocoDamage==LocalSirocoDamage.Lethal&&run.PendingSirocoDeath is not null)
            {
                var commit=await context.Session.SubmitAsync(new LocalSirocoDrainCommand(run.RunId,LocalRaidModule.CurrentOfficers(context)),token);
                if(commit.Outcome is LocalDungeonCombatOutcome kill)await ProjectDeathAsync(kill,quests,context,packet.Sequence,token);
            }
            return new("SirocoDamageAccepted");
        }
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var report=LocalDungeonPackets.ReadDeathReport(packet.Body);
            var command=new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody)
                {TitleOfficers=LocalRaidModule.CurrentOfficers(context)};
            var before=context.Session.Snapshot.Get<LocalDungeonState>();
            if(IsEarlyDeathReport(before,command))
            {
                HoldEarlyDeath(context.Session,before!,command,packet.Sequence);
                return new("LocalDungeonEarlyDeathHeld",$"run={before!.RunId}; map={before.Scene!.MapId}; actor={command.ActorKey}");
            }
            if(IsEarlyPassiveReport(before,command))HoldEarlyPassive(context.Session,before!,command);
            return await SubmitDeathAsync(command,quests,context,packet.Sequence,token);
        }
    }
    private static async ValueTask<RouteResult> SubmitDeathAsync(LocalDungeonDeathCommand command,ILocalQuestCatalog quests,
        RouteContext context,ushort sequence,CancellationToken token)
    {
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected delegated combat owner result");
            await context.RecordResultAsync("LocalDungeonCombat"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {Source=LocalDungeonCombatRules.Source,Version=outcome.ProvenanceVersion,outcome.Run.RunId,outcome.Actor,outcome.PassiveObjectCode,
                    Dungeon=outcome.Run.Definition?.Id,Map=outcome.Run.Scene?.MapId,ReportedActor=command.ActorKey,
                    command.ReportedOwnerKey,outcome.ExperienceAward,outcome.QuestChanged,outcome.Run.DungeonCleared,outcome.Reason,
                    DropRuleHash=outcome.DropRuleHash,Drops=outcome.Drops.Select(d=>new
                    {d.ObjectKey,d.SceneSlot,Template=d.Reward.Template?.TemplateId??d.Reward.Artifact?.TemplateId,Count=d.Reward.ItemCount,d.Reward.Gold,d.Reward.QualitySeed,d.Reward.Durability}),
                    ProjectedDropCount=outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Length:0,
                    Revision=outcome.Account.Selected?.Revision,UI="NOT_OBSERVED"}));
            if(outcome.Result==LocalDungeonCombatStatus.Rejected)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,39,sequence,
                    LocalDungeonPackets.DeathRejected(command.ActorKey)),token);
            else
            {
                // 原生客户端：先回 1/39 成功回执（8 字节，首字节 1），再推 0/38、0/37。
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&(outcome.Result is LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay
                    ||outcome.Result==LocalDungeonCombatStatus.Deferred&&(outcome.Run.PendingSirocoDeath is not null
                        ||outcome.Run.FiendPlanet?.PendingDeath is not null)))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,39,sequence,
                        [1,0,0,0,0,0,0,0]),token);
                await ProjectDeathAsync(outcome,quests,context,sequence,token);
            }
            return new("LocalDungeonCombat"+outcome.Result,outcome.Reason);
    }
    public static async ValueTask ProjectDeathAsync(LocalDungeonCombatOutcome outcome,ILocalQuestCatalog quests,RouteContext context,ushort sequence,CancellationToken token,bool drainPending=true)
    {
                if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))return;
                // C39 reports a U32 object template. Even a numerically small code
                // does not identify a U16 monster for NOTI38.
                if(outcome.MaterialDelivery is {} material)
                {
                    if(outcome.Result==LocalDungeonCombatStatus.Replay)return;
                    if(material==LocalMaterialDelivery.Bag)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,
                            LocalAssetsModule.BagPacket(outcome.Assets!)),token);
                    else if(material==LocalMaterialDelivery.Mail)
                        await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
                    else if(material==LocalMaterialDelivery.Full)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            sequence,LocalServerNoticePackets.SystemLine("材料栏和邮箱已满，未能获得本次地下城材料。")),token);
                    return;
                }
                // Quest3205/3210/3258 scripts already emitted C39 followed by C33.
                // Their U32 templates are not U16 instance keys;
                // never truncate it into NOTI38 and delete an unrelated actor.
                // 宽被动对象（U32 模板码，没有 U16 实例 actor）不产生 N38 死亡通知：
                // 3425 的 109001851、3446 的 80454、3682 的 109000551、5947 的 109034854
                // 与旧 3205/3210/3258 同样只走任务投影，硬发 N38 会把无关 actor 删掉并断线。
                // Actor 0 是"无原生 actor 的脚本移除"（如剧情同伴移除）：N38 会要求
                // 活的 native actor key，硬发会协议异常并断线（同宽被动处理）。
                bool widePassive=outcome.Actor==0||LocalDungeonCombatRules.IsWidePassiveWire(outcome);
                var bodies=new List<(ushort Opcode,byte[] Body)>();
                if(!widePassive)
                {
                    // N254 必须先于 N38 让原生电梯停稳，重复 C39 不重发。
                    if(outcome.ElevatorStopped)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,254,sequence,new byte[]{0,1}),token);
                    // The session has committed the death. Its notice needs only
                    // those frozen drops, not a second read of adventure progress.
                    var notice=LocalDungeonDropPackets.DeathNotice(outcome.Actor,
                        outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Select(LocalDungeonDropsModule.Wire).ToArray():[],
                        outcome.Account.Selected!.Id);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,38,sequence,notice),token);
                }
                else if(outcome.Result==LocalDungeonCombatStatus.Replay)
                    bodies.AddRange(LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                if(LocalOculusModule.NamedDeathRooms(outcome,context.Session.Snapshot.Get<LocalOculusState>()) is {} namedRooms)
                    bodies.Add((1770,namedRooms));
                if(outcome.Result==LocalDungeonCombatStatus.Accepted)
                {
                    var character=outcome.Account.Selected!;
                    if(outcome.Run.Definition?.WisdomReward?.BuffDropped(outcome.Drops)==true)
                        await LocalWiseDnfLifeModule.ProjectAsync(context,sequence,token);
                    if(outcome.WatcherGaugeChanged)
                        bodies.Add((2087,LocalFissureWatcherPackets.MemberBalance(character.Id,character.Gameplay.Progression.WatcherGauge)));
                    if(outcome.Run is {Gate:37,DungeonCleared:true}&&context.Guilds is {} guilds)
                    {
                        await guilds.DungeonClearedAsync(character.Id,outcome.Run,token);
                        bodies.Add((731,guilds.DungeonProgress(character.Id)));
                    }
                    if(outcome.ExperienceAward>0||outcome.LeveledUp)
                    {
                        bodies.Add((37,LocalActorProjection.Experience(context,character)));
                        if(outcome.ExperienceAward>0&&await LocalAdventureModule.AfterRewardAsync(context,character,token) is {} progress)
                            bodies.Add((LocalAdventurePackets.ProgressOpcode,progress));
                    }
                    // Native NOTI37 applies the new level, SP/TP and fixed-skill
                    // refresh. Keep the matched in-room upgrade delta-only;
                    // full actor/skill projection belongs to town/bootstrap.
                    if(outcome.QuestChanged)bodies.AddRange(LocalQuestsModule.ProjectionPackets(character,outcome.Assets!,quests,inDungeon:true));
                    if(outcome.Run.DungeonCleared&&outcome.Run.SoloLesson!=null)
                    {
                        bodies.Add((374,new byte[]{4,0,0,0,0,0,0,0}));
                        bodies.Add((261,new byte[]{1}));
                    }
                    else if(outcome.Run.DungeonCleared&&outcome.Run.Definition?.Tournament is {} tournament)
                        bodies.Add((374,LocalTournamentPackets.ClearReward(tournament.RewardItem)));
                    if(outcome.Oculus is {Phase:LocalOculusPhase.Running,Coins:not null} party)
                        bodies.Add((1771,LocalOculusModule.RunningState(party)));
                    // Wisdom disables the result board, but native NOTI31 still
                    // advances the cleared scene. Only the new clear COMMIT
                    // projects this transition; a death replay cannot reopen it.
                    if(outcome.DungeonClearCommitted&&LocalRubyCurse.Supported(outcome.Run.Definition!.Id))
                        bodies.AddRange(LocalRubyProjection.Packets(outcome.Assets!,outcome.Run));
                    if(outcome.DungeonClearCommitted&&(LocalWisdomRules.Supported(outcome.Run.Definition?.Id)
                        ||LocalDarkDimension.Courtyard(outcome.Run.Definition?.Id??0)
                        ||LocalRubyCurse.Supported(outcome.Run.Definition?.Id??0)||outcome.Run.Gate==LocalSirocoChallenge.Gate))
                        bodies.Add((31,LocalDungeonSettlementPackets.Entry()));
                }
                if(outcome.QuestItemsChanged)
                {
                    bodies.Add((13,LocalAssetsModule.BagPacket(outcome.Assets!)));
                    if(outcome.Result==LocalDungeonCombatStatus.Replay)
                        bodies.AddRange(LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.PetGrowth is {} petGrowth)
                    bodies.Add((102,LocalPetGrowthPackets.Experience(petGrowth.Level,petGrowth.Mode,petGrowth.Experience)));
                foreach(var p in bodies)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,p.Opcode,sequence,p.Body,compressed:p.Opcode==356),token);
                // 引导图没有普通翻牌结算，推荐图进度与首次通关同事务提交。
                if(outcome.DungeonClearCommitted&&LocalWisdomRules.Supported(outcome.Run.Definition?.Id)
                    &&await LocalProperDungeonModule.BootstrapAsync(context.Session,token) is {Length:>0} progress374)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1616,sequence,progress374),token);
                if(outcome.DungeonClearCommitted&&outcome.DarkBoard is {} dark)
                {
                    await LocalSemiRaidLobbyModule.SendDarkBoard(context,sequence,dark,token);
                    if(outcome.DarkMailId!=0||outcome.FestivalMailId!=0)await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.AbaddonMailId!=0)
                    await LocalAbaddonModule.ProjectMailAsync(outcome.Account,outcome.AbaddonMailId,context,sequence,token);
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.OzmaMailId!=0
                    &&outcome.Run.Definition?.Id==LocalCountedDungeon.Revelation)
                {
                    await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
                    await LocalDungeonSpecialRewardsModule.ProjectAsync(context,sequence,token,revelation:true);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,707,sequence,[]),token);
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.OzmaMailId!=0
                    &&outcome.Run.Gate==LocalSirocoChallenge.Gate)
                {
                    await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                        sequence,LocalServerNoticePackets.SystemLine("希洛克征战模式 · 九关已通关，奖励已寄往邮箱。")),token);
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.Ozma is {} raid)
                {
                    await LocalRaidModule.SyncDirectoryAsync(context,raid,outcome.Run);
                    if(!raid.Finished&&outcome.Run.Definition?.Id is 291100364 or 291100339)
                    {
                        string hint=outcome.Run.Definition.Id==291100364
                            ?"黑暗超时空已通关。回到兵营，进入纯白超时空击败罗什，双界通关后奖励发至邮箱。"
                            :"纯白超时空已通关。回到兵营，进入黑暗超时空击败罗什，双界通关后奖励发至邮箱。";
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            sequence,LocalServerNoticePackets.SystemLine(hint)),token);
                    }
                    if(outcome.OzmaMailId!=0)
                    {
                        await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
                        var message=raid.Classic is {} classic?LocalClassicRewards.Name(classic)+"攻坚成功，奖励已发至邮箱。":raid.ValidSiroco
                            ?raid.Finished?"希洛克攻坚成功，二阶段奖励已发至邮箱。":"追击希洛克成功，一阶段奖励已发至邮箱。讨伐阶段已开放。"
                            :raid.Finished?"奥兹玛攻坚成功，二阶段奖励已发至邮箱。":"一阶段攻坚成功，奖励已发至邮箱。混沌王座已开放。";
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            sequence,LocalServerNoticePackets.SystemLine(message)),token);
                        if(raid.Classic is not {Prey:true})await LocalRaidCardsModule.StageAsync(context,sequence,outcome.OzmaMailId,token);
                        else if(raid.Finished)await LocalRaidTrophyModule.RefreshAsync(context,sequence,token);
                    }
                    if(outcome.Run is {Gate:LocalSirocoRun.Gate or LocalClassicRaidRun.FiendGate or LocalClassicRaidRun.PreyGate,DungeonCleared:true})
                    {
                        // 成品服希洛克：S39 后立即 N115(01 01 0001) 与 N31，客户端随后发 C117/C46 结算，
                        // C46 之后服务端才推结算与回图。此处不能提前刷新地图或回营。
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,115,sequence,
                            LocalDungeonSettlementPackets.BossConfirmed(1)),token);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,31,sequence,
                            LocalDungeonSettlementPackets.Entry()),token);
                        return;
                    }
                    await LocalRaidModule.BoardAsync(context,sequence,token,changed:true);
                    return;
                }
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {} queued&&queued.RunId==outcome.Run.RunId)
                    foreach(ushort actor in LocalDungeonCombatRules.PendingCleanupOrder(queued))
                    {
                        var drained=await context.Session.SubmitAsync(new LocalDungeonDrainCleanupCommand(queued.RunId,actor,LocalRaidModule.CurrentOfficers(context)),token);
                        var cleanup=drained.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected deferred cleanup result");
                        await context.RecordResultAsync("LocalDungeonDeferredCleanup"+cleanup.Result,
                            $"run={cleanup.Run.RunId}; actor={actor}; reason={cleanup.Reason}; UI=NOT_OBSERVED");
                        if(cleanup.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))break;
                        await ProjectDeathAsync(cleanup,quests,context,sequence,token,drainPending:false);
                    }
                // Wisdom's native dying movie can request its layer before C39.
                // Re-enter the same serial owner after the committed death and
                // its projection; preserve the original C45 response sequence.
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {PendingWisdomLayer:{} pending} layerRun
                    &&layerRun.RunId==outcome.Run.RunId)
                {
                    var drained=await context.Session.SubmitAsync(new LocalDungeonDrainWisdomLayerCommand(layerRun.RunId,pending.Sequence),token);
                    var layer=drained.Outcome as LocalDungeonOutcome??throw new ProtocolException("Unexpected deferred Wisdom layer result");
                    await context.RecordResultAsync("LocalDungeonDeferredWisdomLayer"+layer.Result,
                        $"run={layer.Run.RunId}; sequence={pending.Sequence}; reason={layer.Reason}; UI=NOT_OBSERVED");
                    if(layer.Result==LocalDungeonStatus.RoomStarted)
                        await LocalDungeonFlow.SendRoomAsync(layer,context,pending.Sequence,token);
                }
                if(outcome.Run.DungeonCleared)
                    await TryScriptedSettlementAsync(context,sequence,quests,token,39,outcome);
    }
}

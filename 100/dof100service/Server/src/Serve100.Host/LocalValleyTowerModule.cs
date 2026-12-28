using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>亡者峡谷各塔和祭坛的收发。安装在 LocalRevivalModule 的投影锁之内。</summary>
public static class LocalValleyTowerModule
{
    private static readonly ushort[] Own=[LocalValleyTowerPackets.AltarKill,LocalValleyTowerPackets.AltarReady,LocalValleyTowerPackets.AltarChoice,
        LocalValleyTowerPackets.DazzlementClaim,LocalValleyTowerPackets.GraveExit,LocalValleyTowerPackets.GraveScore];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalQuestCatalog quests,LocalPartyWorld? world=null,LocalGmOperatorService? announcements=null)
    {
        BodyProbes.Register(LocalValleyTowerPackets.AltarKill,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadKills(body)));
        BodyProbes.Register(LocalValleyTowerPackets.AltarReady,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadEmpty(body)));
        BodyProbes.Register(LocalValleyTowerPackets.AltarChoice,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadChoice(body)));
        BodyProbes.Register(LocalValleyTowerPackets.DazzlementClaim,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadClaim(body)));
        BodyProbes.Register(LocalValleyTowerPackets.GraveExit,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadEmpty(body)));
        BodyProbes.Register(LocalValleyTowerPackets.GraveScore,new ParseBodyProbe(body=>LocalValleyTowerPackets.ReadScore(body)));
        var installed=new HashSet<ushort>();
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                &&(route.Key.Opcode is 4 or 16 or 35 or 37 or 39 or 45 or 46 or 69 or 70 or 71 or 72 or 117||Own.Contains(route.Key.Opcode)))
            {
                installed.Add(route.Key.Opcode);
                yield return new(route.Key,new Handler(route.Value,quests,world,announcements));
            }
            else yield return route;
        }
        foreach(ushort op in Own.Where(op=>!installed.Contains(op)))
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null,quests,world,announcements));
    }

    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    private static ValueTask Say(RouteContext context,ushort sequence,string text,CancellationToken token)
        =>Notice(context,sequence,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(text),token);

    /// <summary>下发次数、名册和贮藏箱，返回选图包要用的悲叹之塔层数。绑定名单会清掉客户端里其他副本的名单，只在打开塔的选图时下发。</summary>
    public static async ValueTask<ushort> ProjectViewAsync(RouteContext context,ushort sequence,CancellationToken token,bool selector=false)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {Gameplay.Initialized:true,Level:>=60} c)return 0;
        var run=LocalValleySession.Of(context.Session.Snapshot);
        var result=await context.Session.SubmitAsync(new LocalValleyRequest(new LocalValleyViewCommand(),run?.Run??GriefRun(context.Session.Snapshot)),token);
        if(result.Outcome is not LocalValleyOutcome {View:{} view} outcome)
        {
            if(result.Outcome is LocalValleyOutcome failed)await context.RecordResultAsync("LocalValleyViewRejected",failed.Reason);
            return 0;
        }
        ValueTask Send(ushort opcode,byte[] body)=>Notice(context,sequence,opcode,body,token);
        await Send(LocalValleyTowerPackets.DailyCount,LocalValleyTowerPackets.Count(LocalValleyTowerRules.EndlessAltar,(byte)view.EndlessLeft));
        await Send(LocalValleyTowerPackets.DailyCount,LocalValleyTowerPackets.Count(LocalValleyTowerRules.UltimateAltar,(byte)view.UltimateLeft));
        if(c.Level>=LocalGriefRules.MinimumLevel)
        {
            // 账号名额不限制，按客户端四个一档的上限显示。
            await Send(LocalValleyTowerPackets.AccountCount,LocalValleyTowerPackets.GriefAccount(4,4));
            await Send(LocalValleyTowerPackets.ClearFlag,LocalValleyTowerPackets.GriefCleared(view.GriefCleared));
            foreach(uint id in new[]{LocalGriefRules.FirstDungeon,LocalGriefRules.Dungeon(view.GriefFloor)}.Distinct())
                await Send(LocalValleyTowerPackets.DailyCount,LocalValleyTowerPackets.Count(id,(byte)view.GriefLeft));
        }
        if(view.Grave is {} grave)
        {
            if(selector)await Send(LocalValleyTowerPackets.CharacterBinding,LocalValleyTowerPackets.GraveBinding(
                grave.Rows.Take(LocalGraveRunRules.Seats).Select(r=>(r.Character,r.Name)).ToArray()));
            await Send(LocalValleyTowerPackets.GraveRoster,LocalValleyTowerPackets.GraveMembers(
                grave.Rows.Take(LocalGraveRunRules.Seats).Select(r=>(r.Name,(byte)r.Best)).ToArray(),(ushort)Math.Min(ushort.MaxValue,grave.Total),(byte)grave.PreviousBest));
        }
        if(view.Dazzlement is {} dazzle)await SendBoxAsync(context,sequence,dazzle,token);
        if(outcome.MailId>0)await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
        return (ushort)view.GriefFloor;
    }
    private static async ValueTask SendBoxAsync(RouteContext context,ushort sequence,LocalDazzlementView view,CancellationToken token)
    {
        await Notice(context,sequence,LocalValleyTowerPackets.DazzlementRoster,LocalValleyTowerPackets.DazzlementMembers(view.Roster),token);
        var box=view.Box;
        var slots=new List<LocalValleyWireSlot>{new(box.Depth>0&&box.Fixed==0,true,LocalDazzlementRules.FixedItem,box.Fixed)};
        for(int slot=1;slot<=3;slot++)
        {
            var pick=box.Picks.FirstOrDefault(p=>p.Slot==slot);
            slots.Add(new(pick is not null,slot<=box.Keys,pick?.Item??0,pick?.Count??0));
        }
        await Notice(context,sequence,LocalValleyTowerPackets.DazzlementBox,LocalValleyTowerPackets.DazzlementWindow((uint)view.Depth,
            box.Pending&&view.Collectible,view.ClearedToday,view.PreviousWeek,slots,
            box.Items.Select((item,i)=>(item.Item,item.Count,box.Picks.Any(p=>p.Index==i))).ToArray()),token);
    }

    private static Guid GriefRun(SessionSnapshot snapshot)=>snapshot.Get<LocalAccountSnapshot>() is {} account
        &&snapshot.Get<LocalDungeonState>() is {Definition.GriefFloor:>0} run&&run.Current(account)?run.RunId:Guid.Empty;

    /// <summary>结算页之后客户端不会自己离场。由服务端按时回城，玩家先离开则 RunId 已经失效。</summary>
    public static async ValueTask PulseAsync(RouteContext context,TimeProvider clock,CancellationToken token)
    {
        if(LocalValleySession.Of(context.Session.Snapshot) is not {} run)return;
        if(WaveDue(context.Session.Snapshot,clock))await WaveAsync(context,run.Run,token);
        else if(run.PrizeDue(clock))await PrizeAsync(context,run.Run,token);
        else if(run.ResultDue(clock))await ResultAsync(context,0,run.Run,new(0,[]),token);
        else if(run.ReturnDue(clock))await ReturnAsync(context,0,token);
    }
    public static bool Due(SessionSnapshot snapshot,TimeProvider clock)
        =>WaveDue(snapshot,clock)||LocalValleySession.Of(snapshot) is {Finished:true} run&&(run.PrizeDue(clock)||run.ResultDue(clock)||run.ReturnDue(clock));
    // 玩家倒地时不刷下一轮，复活后再继续。
    private static bool WaveDue(SessionSnapshot snapshot,TimeProvider clock)
        =>LocalValleySession.Of(snapshot) is {Altar:true} run&&run.WaveDue(clock)
            &&snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready,Death:null}
            &&snapshot.Get<LocalAccountSnapshot>()?.Selected is {Gameplay.Progression.Hp:>0};
    private static async ValueTask PrizeAsync(RouteContext context,Guid run,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalValleyRequest(new LocalValleyPrizeCommand(),run),token);
        if(result.Outcome is not LocalValleyOutcome outcome)throw new ProtocolException("Valley owner is absent");
        await context.RecordResultAsync("LocalValley"+outcome.Status,outcome.Reason);
        if(outcome is {Status:"AltarPrize",Session:{Prizes.IsEmpty:false} done})
            await Notice(context,0,LocalValleyTowerPackets.AltarPrize,LocalValleyTowerPackets.Prize((byte)done.Round,(byte)done.MaxRounds,
                done.Prizes.Select(p=>(p.Item,p.Count)).ToArray()),token);
    }
    private static async ValueTask WaveAsync(RouteContext context,Guid run,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalValleyRequest(new LocalValleyWaveCommand(true),run),token);
        if(result.Outcome is not LocalValleyOutcome outcome)throw new ProtocolException("Valley owner is absent");
        await context.RecordResultAsync("LocalValley"+outcome.Status,outcome.Reason);
        if(outcome.Status=="Wave")await SendWaveAsync(context,0,outcome,token);
    }
    private static async ValueTask SendWaveAsync(RouteContext context,ushort sequence,LocalValleyOutcome state,CancellationToken token)
    {
        await Notice(context,sequence,LocalValleyTowerPackets.AltarRound,LocalValleyTowerPackets.Round((byte)(state.Session!.Round+1)),token);
        await Notice(context,sequence,LocalValleyTowerPackets.AltarWave,LocalValleyTowerPackets.Wave(state.Wave
            .Select(e=>new LocalValleyWireEnemy(e.Index,e.Actor,e.Code,e.Rank,e.Level,e.Time,e.X,e.Y,e.Z)).ToArray(),state.Session.LastWave),token);
    }

    private static async ValueTask ReturnAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalDungeonReturnCommand(),token);
        if(result.Outcome is LocalRevivalOutcome {Result:not LocalRevivalStatus.Rejected} outcome)
            await LocalRevivalModule.SendAsync(outcome,context,sequence,42,token);
        else await context.RecordResultAsync("LocalValleyReturnRejected",(result.Outcome as LocalRevivalOutcome)?.Reason);
    }
    private static async ValueTask<RouteResult> ResultAsync(RouteContext context,ushort sequence,Guid run,LocalDungeonPlayResultCommand command,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalValleyRequest(command,run),token);
        if(result.Outcome is not LocalValleyOutcome outcome)throw new ProtocolException("Valley owner is absent");
        await context.RecordResultAsync("LocalValley"+outcome.Status,outcome.Reason);
        if(outcome is {Status:"Result",Session:{} done})
        {
            var prizes=done.Prizes.Select(p=>(p.Item,p.Count)).ToArray();
            // 悲叹之塔不能再发 0/34、0/35 或 0/261，客户端会切进普通翻牌或黑屏。
            if(done.Kind==LocalValleyTowerKind.Grief)
                await Notice(context,sequence,LocalValleyTowerPackets.GriefResult,LocalValleyTowerPackets.Grief(done.ElapsedMs,(ushort)done.Floor,prizes),token);
            else if(done.Kind==LocalValleyTowerKind.Dazzlement)
                await Notice(context,sequence,LocalValleyTowerPackets.DazzlementResult,LocalValleyTowerPackets.DazzlementCleared(done.ElapsedMs,prizes),token);
        }
        return new("LocalValley"+outcome.Status,outcome.Reason);
    }

    private sealed class Handler(IFrameHandler? inner,ILocalQuestCatalog quests,LocalPartyWorld? world,LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var snapshot=session.Snapshot;
            ushort op=packet.Opcode,seq=packet.Sequence;
            var run=LocalValleySession.Of(snapshot);
            var grief=run is null?GriefRun(snapshot):Guid.Empty;
            Guid id=run?.Run??grief;
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,seq,body),token);
            ValueTask Send(ushort opcode,byte[] body)=>Notice(context,seq,opcode,body,token);
            async ValueTask<LocalValleyOutcome> Submit(SessionCommand action)
            {
                var execution=await session.SubmitAsync(new LocalValleyRequest(action,id),token);
                var outcome=execution.Outcome as LocalValleyOutcome??throw new ProtocolException("Valley owner is absent");
                await context.RecordResultAsync("LocalValley"+outcome.Status,outcome.Reason);
                return outcome;
            }
            SessionCommand? action;
            try{action=Parse(packet,run,grief);}
            catch(ProtocolException error)
            {
                if(id==Guid.Empty&&inner is not null)return await inner.HandleAsync(packet,context,token);
                if(op is not (39 or 46 or 117 or LocalValleyTowerPackets.AltarKill))await Reply(LocalEntryPackets.Failure(20));
                return new("LocalValleyRejected",error.Message);
            }
            if(action is null)
            {
                if(id!=Guid.Empty)switch(op)
                {
                    case 117:
                        // 悲叹之塔的确认只回执；是否通关由 C39 决定。
                        if(grief!=Guid.Empty||run!.Kind==LocalValleyTowerKind.Grief)
                            await Send(115,LocalDungeonSettlementPackets.BossConfirmed(LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body).Actor));
                        return new("LocalValleyConfirmed");
                    case 69 or 70 or 71:return new("LocalValleyNoCards");
                    case 72 when run is not null:
                        var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                        if(!run.Finished&&run.Kind!=LocalValleyTowerKind.Grave)break;
                        await Reply(LocalDungeonSettlementPackets.Exit(exit.Action,exit.Option));
                        if(exit.Action==1)await ReturnAsync(context,seq,token);
                        return new("LocalValleyExit");
                    case LocalValleyTowerPackets.GraveExit:
                        // 死亡或放弃。客户端收到回执后停在原地，必须由服务端发起回城；奖励在回城后寄出。
                        await Reply(LocalEntryPackets.Ack());
                        await ReturnAsync(context,seq,token);
                        return new("LocalValleyGraveExit");
                }
                if(inner is null)return new("LocalValleyIgnored");
                var previous=snapshot.Get<LocalAccountSnapshot>();
                var result=await inner.HandleAsync(packet,context,token);
                var after=session.Snapshot.Get<LocalAccountSnapshot>();
                if(op==4&&after?.Selected is not null
                    ||op==35&&after?.Phase==LocalEntryPhase.TownReady&&session.Snapshot.Get<LocalTownRecovery>()?.Current(after)==true
                    ||op==16&&result.Outcome=="LocalDungeonRejected"&&RequestParser.Enter(packet.Body).Dungeon is var asked&&LocalGriefRules.Supported(asked))
                    await ProjectViewAsync(context,seq,token);
                return result;
            }
            if(action is LocalDungeonPlayResultCommand play)return await ResultAsync(context,seq,id,play,token);
            if(action is LocalDungeonEnterCommand&&world is not null&&(await world.DungeonRoleAsync(session,token)).Role!=PartyDungeonRole.Solo)
            {
                await Reply(LocalDungeonPackets.EntryRejected());
                await Say(context,seq,"亡者峡谷的塔和祭坛只能单人进入。",token);
                return new("LocalValleySoloOnly");
            }
            if(op==LocalValleyTowerPackets.AltarKill)
            {
                RouteResult last=new("LocalValleyKilled");
                foreach(ushort actor in LocalValleyTowerPackets.ReadKills(packet.Body))
                {
                    var killed=await Submit(new LocalValleyAltarKillCommand(actor));
                    if(killed.Status=="Rejected"){last=new("LocalValleyRejected",killed.Reason);continue;}
                    await AltarProgressAsync(killed);
                    last=new("LocalValley"+killed.Status);
                }
                return last;
            }
            if(action is LocalValleyAltarKillCommand slain)
            {
                var killed=await Submit(slain);
                if(killed.Status=="Rejected")return new("LocalValleyRejected",killed.Reason);
                // 不回 0/38 时怪物停在倒地状态，客户端每 5 秒重报一次。
                await Send(38,LocalDungeonDropPackets.DeathNotice(slain.Actor,[],killed.Account.Selected!.Id));
                await AltarProgressAsync(killed);
                return new("LocalValley"+killed.Status);
            }
            var state=await Submit(action);
            string status="LocalValley"+state.Status;
            if(state.Status=="Rejected")
            {
                if(op==16)
                {
                    await Reply(LocalDungeonPackets.EntryRejected());
                    if(state.Reason is {} why&&why.Any(ch=>ch>127))await Say(context,seq,why,token);
                    await ProjectViewAsync(context,seq,token);
                }
                else if(op is 39 or LocalValleyTowerPackets.DazzlementClaim&&state.Reason is {} text&&text.Any(ch=>ch>127))
                {
                    if(op!=39)await Reply(LocalEntryPackets.Failure(20));
                    await Say(context,seq,text,token);
                }
                else if(op is not (39 or LocalValleyTowerPackets.AltarReady))await Reply(LocalEntryPackets.Failure(20));
                return new(status,state.Reason);
            }
            var character=state.Account.Selected!;
            switch(state.Status)
            {
                case "Entered" or "EntryReplay" or "Loaded" or "LoadReplay":
                    var phase=state.Status switch {"Entered"=>LocalDungeonStatus.EntryStarted,"EntryReplay"=>LocalDungeonStatus.EntryReplay,
                        "Loaded"=>LocalDungeonStatus.Loaded,_=>LocalDungeonStatus.LoadReplay};
                    if(state.Status=="Entered"&&world is not null)await world.SetInDungeonAsync(session,true,token);
                    await LocalDungeonFlow.SendAsync(packet,new(phase,state.Account,state.Dungeon??session.Snapshot.Get<LocalDungeonState>()!)
                        {Assets=state.Assets},context,token);
                    if(state.Status=="Entered")await ProjectViewAsync(context,seq,token);
                    if(state is {Status:"Loaded",Session.Altar:true})await IntervalAsync(state.Session);
                    break;
                case "Moved":
                    if(state.Session!.Altar)
                    {
                        await Reply(LocalEntryPackets.Ack());
                        await Send(LocalValleyTowerPackets.AltarRoom,LocalValleyTowerPackets.Room((byte)state.Session.Room,state.Dungeon!.Room!.MapId,state.Dungeon.Seed));
                    }
                    else await LocalDungeonFlow.SendRoomAsync(new(LocalDungeonStatus.RoomStarted,state.Account,state.Dungeon!),context,seq,token);
                    break;
                case "Prepared" or "Wave":
                    if(action is LocalValleyChoiceCommand choice)await Reply([1,choice.Choice]);
                    if(state.Status=="Wave")await SendWaveAsync(context,seq,state,token);
                    break;
                case "Killed" or "KillReplay" or "GraveFloor" or "DazzlementWon" or "GriefWon":
                    await Send(38,LocalDungeonDropPackets.DeathNotice((ushort)((LocalDungeonDeathCommand)action).ActorKey,[],character.Id));
                    if(state.Floor is {} floor)
                        await Send(LocalValleyTowerPackets.GraveFloor,LocalValleyTowerPackets.GraveCleared(character.Name,(byte)floor.Floor,(byte)state.Best,
                            (ushort)Math.Min(ushort.MaxValue,state.Total),
                            [(LocalGraveRunRules.Coin,(ushort)floor.Coins),(LocalGraveRunRules.Coin,(ushort)floor.BonusCoins),(floor.Jar,1)]));
                    if(state.Status is "DazzlementWon" or "GriefWon")await Send(31,LocalDungeonSettlementPackets.Entry());
                    if(state.Status=="DazzlementWon")
                    {
                        await ProjectViewAsync(context,seq,token);
                        await Send(707,[]);
                    }
                    if(state.Status=="GriefWon")
                    {
                        await Send(LocalValleyTowerPackets.ClearFlag,LocalValleyTowerPackets.GriefCleared(!LocalPlayPolicy.Current.UnlimitedEntries));
                        if(state.MailId>0)await Say(context,seq,"背包空间不足，悲叹之塔奖励已寄往邮箱。",token);
                    }
                    break;
                case "Score":
                    await Reply(LocalValleyTowerPackets.GraveResult(LocalGraveRunRules.Coin,state.Session!.Rank));
                    if(state.MailId>0)await Say(context,seq,"冥灵之塔通关奖励已寄往邮箱。",token);
                    break;
                case "Claimed":
                    await Reply(LocalEntryPackets.Ack());
                    await Say(context,seq,state.MailId>0?"背包空间不足，眩惑之塔奖励已寄往邮箱。":"眩惑之塔奖励已放入背包。",token);
                    await ProjectViewAsync(context,seq,token);
                    break;
            }
            await AssetsAsync(state);
            // GriefWon 仅在通关和奖励一起提交后发布。重传击杀、确认结算和超时补结算均不播。
            if(announcements is not null&&state is {Status:"GriefWon",Session:{Kind:LocalValleyTowerKind.Grief,Finished:true} cleared,
                Dungeon:{DungeonCleared:true,Definition:{GriefMasterName:{} master} definition} scene}
                &&scene.RunId==cleared.Run&&definition.GriefFloor==cleared.Floor&&definition.Id==cleared.Dungeon)
                await announcements.BroadcastNativeNoticeAsync(state.Account,
                    LocalEntryPackets.GriefNotice((ushort)cleared.Floor,master,character.Name),needsActor:false,token);
            return new(status,state.Reason);

            ValueTask IntervalAsync(LocalValleySession altar)=>Send(LocalValleyTowerPackets.AltarInterval,
                LocalValleyTowerPackets.Interval((byte)(altar.Round+1),altar.IntervalMs));
            async ValueTask AltarProgressAsync(LocalValleyOutcome killed)
            {
                if(killed.Status=="RoundDone")await IntervalAsync(killed.Session!);
                else if(killed.Status=="AltarWon")
                {
                    var won=killed.Session!;
                    await Send(31,LocalDungeonSettlementPackets.Entry());
                    await Send(LocalValleyTowerPackets.AltarBest,LocalValleyTowerPackets.Best(won.ElapsedMs,(uint)won.Round,won.BestMs,(uint)won.MaxRounds));
                    if(killed.MailId>0)await Say(context,seq,"背包空间不足，祭坛奖励已寄往邮箱。",token);
                }
                await AssetsAsync(killed);
            }
            async ValueTask AssetsAsync(LocalValleyOutcome changed)
            {
                if(changed.MailId>0)await LocalCommerceModule.ProjectMailAlarmAsync(context,seq,changed.Account,token);
                if(changed.Assets is not {} assets)return;
                if(changed.Before is {} old&&!LocalItemRules.SameAssets(old,assets))await Send(13,LocalAssetsModule.BagPacket(assets));
                if(!changed.QuestsChanged&&(changed.Before is null||LocalItemRules.SameAssets(changed.Before,assets)))return;
                var who=changed.Account.Selected!;
                await Send(561,LocalQuestsPackets.Active(who.Gameplay.Quests.Active.Keys.Order().Select(q=>new LocalActiveQuestWire(q,
                    LocalQuestsRules.Remaining(who,assets,quests.Get(q)!,quests,true))).ToArray()));
            }
        }

        private static SessionCommand? Parse(WirePacket packet,LocalValleySession? run,Guid grief)
        {
            var body=packet.Body;
            switch(packet.Opcode)
            {
                case 16:
                    var entry=RequestParser.Enter(body);
                    return LocalValleyTowerRules.Owned(entry.Dungeon)
                        ?new LocalDungeonEnterCommand(entry.Dungeon,true,entry.QuestHint){Difficulty=entry.Difficulty}:null;
                case LocalValleyTowerPackets.DazzlementClaim:
                    return new LocalValleyClaimCommand(LocalValleyTowerPackets.ReadClaim(body).ToImmutableArray());
                case 39 when run is not null||grief!=Guid.Empty:
                    if(LocalValleyTowerExecutor.ObjectReport(body))
                        return new LocalDungeonDeathCommand(BitConverter.ToUInt32(body,0),ushort.MaxValue,body.ToImmutableArray());
                    var death=LocalDungeonPackets.ReadDeathReport(body);
                    if(run is {Altar:true}&&death.ActorKey<=ushort.MaxValue)return new LocalValleyAltarKillCommand((ushort)death.ActorKey);
                    return new LocalDungeonDeathCommand(death.ActorKey,death.ReportedOwnerKey,death.CompleteBody);
                case 46 when run is {Kind:not LocalValleyTowerKind.Grave}||grief!=Guid.Empty:
                    var play=LocalDungeonSettlementPackets.ReadPlayResult(body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                    return new LocalDungeonPlayResultCommand(play.RankPoint,play.CompleteBody);
                case 37 when run is not null&&run.Kind!=LocalValleyTowerKind.Grief:
                    LocalDungeonPackets.ReadLoaded(body);return new LocalDungeonLoadedCommand();
                case 45 when run is not null:
                    var move=LocalDungeonPackets.ReadMove(body);
                    return new LocalDungeonMoveCommand(move.X,move.Y){Layer=move.Layer,Sequence=packet.Sequence};
                case LocalValleyTowerPackets.AltarKill when run is {Altar:true}:
                    LocalValleyTowerPackets.ReadKills(body);return new LocalValleyWaveCommand();
                case LocalValleyTowerPackets.AltarReady when run is {Altar:true}:return new LocalValleyWaveCommand();
                case LocalValleyTowerPackets.AltarChoice when run is {Altar:true}:
                    return new LocalValleyChoiceCommand(LocalValleyTowerPackets.ReadChoice(body));
                case LocalValleyTowerPackets.GraveScore when run is {Kind:LocalValleyTowerKind.Grave}:
                    LocalValleyTowerPackets.ReadScore(body);return new LocalValleyScoreCommand();
                default:return null;
            }
        }
    }
}

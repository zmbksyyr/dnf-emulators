using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDungeonSettlementModule
{
    // 每个单人会话最多保留一份已解析的评分。它没有通关权限，只有 entry 提交后才能消费。
    private readonly record struct ScoreScope(Guid Owner,long Epoch,ushort Player,Guid Run,uint DeathCycle,
        byte X,byte Y,uint Map,string Hash);
    private sealed record EarlyScore(ScoreScope Scope,WirePacket Frame);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,EarlyScore> EarlyScores=new();
    private static ScoreScope? Scope(LocalDungeonState run)
    {
        if(run is not {Phase:LocalDungeonPhase.Ready,Death:null,PartyMemberCount:<=1,Definition:{} dungeon,Scene:{} room}
            ||run.RunId==Guid.Empty||run.InCinematicPrelude||run.AwaitingEndingLoad||!LocalStoryDungeonRules.IsStory(run)
            ||!dungeon.IsBossRoom(room)||run.CreateCurrentRoom)return null;
        return new(run.Owner,run.Epoch,run.CharacterId,run.RunId,run.DeathCycle,room.X,room.Y,room.MapId,dungeon.ResourceHash);
    }
    private static void DeferScore(RouteContext context,LocalDungeonState run,WirePacket frame)
    {
        if(Scope(run) is not {} scope)return;
        if(EarlyScores.TryGetValue(context.Session,out var old)&&old.Scope==scope)return;
        EarlyScores.AddOrUpdate(context.Session,new(scope,frame with {Body=[..frame.Body],Raw=[]}));
    }
    private static async ValueTask<bool> ConsumeScoreAsync(RouteContext context,LocalDungeonSettlementOutcome entry,CancellationToken token)
    {
        if(!EarlyScores.TryGetValue(context.Session,out var saved)||!EarlyScores.Remove(context.Session)
            ||Scope(entry.Run)!=saved.Scope||entry.Settlement?.Current(entry.Account,entry.Run)!=true)return false;
        // 已提交的同一局，复用 C46 的校验、奖励事务和 N34/N35 投影。不能转发触发本次清场的 C39。
        await new Handler(null).HandleAsync(saved.Frame,context with {ForwardPartyTransitionAsync=null},token);
        return context.Session.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} current
            &&current.Current(entry.Account,entry.Run);
    }
    // Oculus mode 0 freezes all four world actors in N9 slot order at start.
    // A teammate may already have left by the time this owner claims its card.
    internal static byte CardMember(RouteContext context,LocalDungeonState? run)
    {
        if(run?.Definition?.Id!=LocalOculusRewardRules.Normal)return 0;
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {} account||!LocalEntryRules.Owns(account,context.Session.Id)
            ||!run.Current(account)||snapshot.Get<LocalDungeonState>()?.RunId!=run.RunId
            ||snapshot.Get<LocalOculusState>() is not {Mode:0,Phase:LocalOculusPhase.Cleared} party
            ||!party.Current(account,snapshot.Get<LocalChannelState>())||party.PartyId!=run.RunId
            ||party.Members.IsDefaultOrEmpty)
            throw new ProtocolException("Oculus card does not match its current challenge");
        if(run.PartyMemberCount==1&&run.PartyActors.IsEmpty&&party.Members.Length==1&&party.Members[0]==run.CharacterId)return 0;
        if(party.Members.Length!=4||run.PartyMemberCount!=4
            ||run.PartyActors.Count!=4||!run.PartyActors.Contains(run.CharacterId)||!run.PartyActors.SetEquals(party.Members))
            throw new ProtocolException("Oculus card requires the current admitted four-member roster");
        return checked((byte)party.Members.IndexOf(run.CharacterId));
    }
    // Wrap with LocalRevivalModule.Routes so its one existing scene projection
    // gate serializes combat, settlement and town recovery exactly once.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalQuestCatalog? quests=null)
    {
        foreach(var route in inner)
            if(route.Key.Transport!=TransportKind.Game || route.Key.Direction!=PacketDirection.ClientToServer
                || route.Key.Class!=1 || route.Key.Opcode is not (117 or 46 or 69 or 70 or 71 or 72 or 1645))yield return route;
        foreach(ushort opcode in new ushort[]{117,46,69,70,71,72,1645})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(quests));
    }
    public static async ValueTask ProjectConfirmationAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        switch(outcome.Result)
        {
            case LocalDungeonSettlementStatus.ObjectConfirmed:
            case LocalDungeonSettlementStatus.PendingConfirmation:
                await Notice(115,LocalDungeonSettlementPackets.ObjectConfirmed(outcome.ConfirmationActor));break;
            case LocalDungeonSettlementStatus.Entered:
                if(outcome.Oculus is {} oculus)
                {
                    var coins=oculus.Coins??throw new ProtocolException("Oculus completion omitted its committed shared coins");
                    await Notice(1771,LocalOculusPackets.State(3,1,oculus.PrayerProgress,coins.Total,coins.Used,outcome.Run.ClearElapsedMilliseconds));
                }
                await Notice(115,LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor));
                if(outcome.Oculus is null&&!await ConsumeScoreAsync(context,outcome,token))
                    await Notice(31,LocalDungeonSettlementPackets.Entry());
                break;
            case LocalDungeonSettlementStatus.EntryReplay:
                await Notice(115,LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor));break;
            case LocalDungeonSettlementStatus.Rejected:
                await Notice(115,LocalDungeonSettlementPackets.ConfirmationRejected());break;
            case LocalDungeonSettlementStatus.ConfirmationSkipped:break;
            default:throw new ProtocolException(outcome.Reason??"Object confirmation owner failed");
        }
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    internal static async ValueTask ProjectFreeCardAsync(LocalDungeonSettlementOutcome outcome,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        LocalOculusState? exitParty=null;
        if(outcome.Receipt?.OculusReward is not null)
        {
            var snapshot=context.Session.Snapshot;
            exitParty=snapshot.Get<LocalOculusState>();
            if(outcome.Result!=LocalDungeonSettlementStatus.FreeCard || outcome.Settlement is not {EmptyCardRevealed:true,ExitOption:null} claimed
                || !claimed.Current(outcome.Account,outcome.Run) || !outcome.Run.DungeonCleared
                || outcome.Run.Phase!=LocalDungeonPhase.Ready || exitParty is not {Phase:LocalOculusPhase.Cleared,Coins:not null}
                || exitParty.PartyId!=outcome.Run.RunId || !exitParty.Current(outcome.Account,snapshot.Get<LocalChannelState>()))
                throw new ProtocolException("Oculus exit selection lost its committed current clear and free card");
        }
        await Reply(71,outcome.Settlement!.PaidCardRevealed && outcome.Receipt?.PaidCardReward is {} paidAfterFree
            ? LocalDungeonSettlementPackets.PaidCard(true,PaidRewards(paidAfterFree))
            : LocalDungeonSettlementPackets.FreeCard(outcome.Settlement.PaidCardRevealed,CardMember(context,outcome.Run)));
        if(outcome.Receipt?.FreeCardReward is not null||outcome.Receipt?.OculusReward is {Ordinal:>0})
        {
            var freeAssets=outcome.Assets??throw new ProtocolException("Free-card reply omitted its committed assets");
            if(!LocalDungeonSettlementRules.HasFreeCardClaim(freeAssets,outcome.Run,outcome.Receipt))
                throw new ProtocolException("Free-card reply has no committed entitlement");
            var freeIds=freeAssets.Receipts[LocalDungeonSettlementRules.FreeCardKey(outcome.Run)].Grants.Select(row=>row.InstanceId).ToHashSet();
            var freeUpdates=LocalItemRules.All(freeAssets).Where(row=>row.Location==0&&freeIds.Contains(row.InstanceId))
                .Select(LocalAssetsModule.ItemView).ToArray();
            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)freeAssets.Gold),freeUpdates));
            if(outcome.FreeCardMailed)await LocalCommerceModule.ProjectMailAlarmAsync(context,sequence,outcome.Account,token);
            if(outcome.Receipt.FreeCardReward?.Artifact is not null)
                await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,freeAssets));
            if(outcome.Receipt.SpecialReward is not null||outcome.Receipt.CompletionReward is not null||outcome.Receipt.OculusReward is not null)
                await Notice(13,LocalAssetsModule.BagPacket(freeAssets));
            if(outcome.Receipt.SpecialReward is {} special)
                await context.RecordResultAsync("LocalDungeonSpecialRewardClaim",
                    $"Dungeon={LocalDungeonSpecialRewardRules.Dungeon(special)}; Day={special.Day}; Used={LocalDungeonSpecialRewardRules.Used(freeAssets,special.Day,LocalDungeonSpecialRewardRules.Dungeon(special))}; Limit={special.Limit}; Items={special.Items.Length}; UI=NOT_OBSERVED");
        }
        // Native N1771 state5/subtype1 opens Oculus UI275, whose own input
        // sends C72; subtype2 is the distinct failure presentation. Publish
        // after the actual card/asset reply, including a legitimately empty card.
        // This changes presentation only: the owner's party stays Cleared.
        if(exitParty is {Coins:{} coins})
            await Notice(1771,LocalOculusPackets.State(5,1,exitParty.PrayerProgress,coins.Total,coins.Used,outcome.Run.ClearElapsedMilliseconds));
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        ValueTask Reply(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
        static LocalDungeonCardRewardView[] PaidRewards(LocalDungeonPaidCardRewardPlan reward)
            =>(reward.Gold==0?Enumerable.Empty<LocalDungeonCardRewardView>():[new LocalDungeonCardRewardView(0,reward.Gold)])
                .Concat(reward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count)))
                .Concat(reward.Artifact is {} paidArtifact?[new LocalDungeonCardRewardView(paidArtifact.Template.TemplateId,1)]:[]).ToArray();
    }
    // 回城在 C70 前也尝试补领。钱包或邮箱也满时允许回城，再战和选图仍须先完成发奖。
    internal static async ValueTask<bool> ClaimStormExitAsync(RouteContext context,ushort sequence,CancellationToken token,bool returningToTown)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Gate:LocalStormLaneRules.Gate,DungeonCleared:true,Definition:{} dungeon} run
            ||!LocalStormLaneRules.Supported(dungeon.Id)
            ||snapshot.Get<LocalDungeonSettlementState>() is not {ResultSent:true,EmptyCardRevealed:false,ExitOption:null} state
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account||!state.Current(account,run))return true;
        var result=await context.Session.SubmitAsync(new LocalDungeonFreeCardCommand(0,true,[0]){StormExitRun=run.RunId},token);
        var outcome=result.Outcome as LocalDungeonSettlementOutcome??throw new ProtocolException("Missing Storm Lane card result");
        await context.RecordResultAsync("LocalStormLaneExitCard"+outcome.Result,$"run={run.RunId}; reason={outcome.Reason}");
        if(outcome.Result!=LocalDungeonSettlementStatus.FreeCard)return returningToTown&&outcome.CardCapacityBlocked;
        await ProjectFreeCardAsync(outcome,context,sequence,token);
        return true;
    }
    private sealed class Handler(ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
                SessionCommand command;
                byte localMember=0;
                switch(packet.Opcode)
                {
                    case 117:
                        var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);
                        // C117 records the local reporter in each player's own settlement.
                        // Only an already accepted event replayed inside the same party can
                        // be attributed to this receiver. Never change the sender's packet.
                        if(LocalPartyWorld.Forwarding&&context.Session.Snapshot.Get<LocalDungeonState>() is {} run
                            &&run.PartyActors.Contains(boss.ReportedOwnerKey)&&run.PartyActors.Contains(run.CharacterId))
                        {
                            var body=boss.CompleteBody.ToArray();
                            BinaryPrimitives.WriteUInt16LittleEndian(body,run.CharacterId);
                            command=new LocalDungeonBossConfirmationCommand(boss.Actor,run.CharacterId,[..body]);
                        }
                        else command=new LocalDungeonBossConfirmationCommand(boss.Actor,boss.ReportedOwnerKey,boss.CompleteBody);
                        break;
                    case 46:var play=LocalDungeonSettlementPackets.ReadPlayResult(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);command=new LocalDungeonPlayResultCommand(play.RankPoint,play.CompleteBody);break;
                    case 1645:LocalOculusPackets.ReadMovieCompleted(packet.Body);command=new LocalOculusMovieCompletedCommand();break;
                    case 69:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);command=new LocalDungeonCardScrollCommand();break;
                    case 70:LocalDungeonSettlementPackets.ReadEmpty(packet.Body);command=new LocalDungeonCardLayoutCommand();break;
                    case 71:
                        var cardRun=context.Session.Snapshot.Get<LocalDungeonState>();
                        localMember=CardMember(context,cardRun);
                        if(cardRun?.Definition?.Id==LocalOculusRewardRules.Normal&&
                            (packet.Body is not ([0,_] or [_])||packet.Body[^1]!=localMember))
                        {
                            var revealed=context.Session.Snapshot.Get<LocalDungeonSettlementState>();
                            await Reply(71,LocalDungeonSettlementPackets.PaidCardRejected(
                                revealed is {EmptyCardRevealed:true}&&revealed.RunId==cardRun.RunId,localMember));
                            return new("LocalDungeonSettlementRejected","Oculus card does not match the admitted member");
                        }
                        // The native zero-padded 00 00 manual draw may arrive as a one-byte 00.
                        // Only a committed Oculus board can be opened before the optional C70 layout.
                        bool manualZero=Serve100.Protocol.Native.NativeGameCodec.Enabled&&localMember==0&&packet.Body is [0]
                            &&cardRun is {DungeonCleared:true,Definition:{} board}&&LocalOculusRewardRules.Supported(board.Id)
                            &&context.Session.Snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true,LayoutSent:false} frozen
                            &&frozen.RunId==cardRun.RunId;
                        var card=LocalDungeonSettlementPackets.ReadCard(manualZero?new byte[]{0,0}:packet.Body,localMember);
                        // Receipts are local to one character, never indexed by the mutable world party.
                        command=card.Paid?new LocalDungeonPaidCardCommand(card.Member,card.CompleteBody)
                            :new LocalDungeonFreeCardCommand(0,card.Automatic,localMember==0?card.CompleteBody:card.CompleteBody.SetItem(card.CompleteBody.Length-1,0));
                        break;
                    case 72:var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);command=new LocalDungeonSettlementExitCommand(exit.Action,exit.Option,exit.CompleteBody);break;
                    default:throw new ProtocolException("Unexpected settlement request");
                }
                byte difficulty=context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Difficulty??0;
                // 只缺 C117 时按已提交的清场事实补齐 entry。末房先到的 C46 留待清场完成。
                if(quests is not null&&command is LocalDungeonPlayResultCommand or LocalDungeonBossConfirmationCommand
                    &&context.Session.Snapshot.Get<LocalDungeonState>() is {} story&&LocalStoryDungeonRules.IsStory(story)
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} player} owner&&story.Current(owner)
                    &&context.Session.Snapshot.Get<LocalDungeonSettlementState>()?.Current(owner,story)!=true)
                {
                    if(command is LocalDungeonPlayResultCommand
                        &&!await LocalDungeonCombatModule.TryScriptedSettlementAsync(context,packet.Sequence,quests,token,46))
                    {
                        DeferScore(context,story,packet);
                        await context.RecordResultAsync("LocalDungeonStoryResultDeferred",
                            $"run={story.RunId}; phase={story.Phase}; cleared={story.DungeonCleared}; map={story.Scene?.MapId}");
                        return new("LocalDungeonStoryResultDeferred");
                    }
                    if(command is LocalDungeonBossConfirmationCommand confirm&&story is {Phase:LocalDungeonPhase.Ready,DungeonCleared:true}
                        &&LocalDungeonCombatModule.WaitingForStoryObjective(player,quests,story)
                        &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                    {
                        // 已击败首领但电影尚未提交时，只确认客户端报告的本房对象，不触发结算窗口。
                        try{LocalDungeonSettlementRules.ConfirmationTarget(owner,assets,story,confirm);}
                        catch(InvalidDataException error)
                        {
                            await Notice(115,LocalDungeonSettlementPackets.ConfirmationRejected());
                            return new("LocalDungeonSettlementRejected",error.Message);
                        }
                        await Notice(115,LocalDungeonSettlementPackets.ObjectConfirmed(confirm.Actor));
                        return new("LocalDungeonStoryConfirmationDeferred");
                    }
                }
                if(command is LocalDungeonSettlementExitCommand leaving
                    &&(leaving.Action==1||leaving.Option<=1&&context.Session.Snapshot.Get<LocalDungeonSettlementState>()?.LayoutSent==true)
                    &&!await ClaimStormExitAsync(context,packet.Sequence,token,returningToTown:leaving.Option>=2))
                {
                    await Reply(72,LocalDungeonSettlementPackets.ExitRejected(leaving.Option,22));
                    return new("LocalStormLaneExitCardPending");
                }
                if(command is LocalDungeonSettlementExitCommand raidExit
                    &&context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Ready} raidActive
                    &&LocalRaid.IsGate(raidActive.Gate)
                    &&(!raidActive.DungeonCleared||raidActive.Gate==LocalOzmaGuide.Gate))
                {
                    if(raidExit.Action==2)
                    {
                        await Reply(72,LocalDungeonSettlementPackets.Exit(2,raidExit.Option));
                        return new("LocalRaidExitPreview");
                    }
                    if(raidExit.Action==1&&raidExit.Option is 2 or 3)
                    {
                        var backCmd=raidActive.DungeonCleared
                            ?new LocalDungeonReturnCommand {OzmaRun=raidActive.RunId}
                            :new LocalDungeonReturnCommand();
                        var back=await context.Session.SubmitAsync(backCmd,token);
                        if(back.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} returned)
                        {
                            if(context.ForwardPartyTransitionAsync is {} forwardRaid)await forwardRaid();
                            await Reply(72,LocalDungeonSettlementPackets.Exit(1,raidExit.Option));
                            await LocalRevivalModule.SendAsync(returned,context,packet.Sequence,72,token,quests);
                            await LocalRaidModule.PositionsAsync(context);
                            await LocalRaidModule.BoardAsync(context,packet.Sequence,token,changed:true);
                            return new("LocalRaidRetreated");
                        }
                    }
                    await Reply(72,LocalDungeonSettlementPackets.ExitRejected(raidExit.Option,4));
                    return new("LocalRaidExitRejected","NoSettlement");
                }
                var response=await context.Session.SubmitAsync(command,token);
                if(command is LocalOculusMovieCompletedCommand)
                {
                    var movie=response.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected Oculus movie owner result");
                    if(movie.Result==LocalDungeonSettlementStatus.MovieCompleted)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,31,packet.Sequence,
                            LocalDungeonSettlementPackets.Entry()),token);
                    return new("LocalOculusMovie"+movie.Result,movie.Reason);
                }
                if(response.Outcome is LocalOculusOutcome oculus&&command is LocalDungeonSettlementExitCommand retreat)
                {
                    await LocalOculusModule.SendRetreatAsync(oculus,context,packet.Sequence,retreat.Option,token);
                    return new("LocalOculus"+oculus.Result,oculus.Reason);
                }
                var outcome=response.Outcome as LocalDungeonSettlementOutcome??throw new ProtocolException("Settlement owner returned an unexpected result");
                if(context.ForwardPartyTransitionAsync is {} forwardSettlement
                    &&(packet.Opcode==117&&outcome.Result==LocalDungeonSettlementStatus.Entered
                        ||packet.Opcode==46&&outcome.Result==LocalDungeonSettlementStatus.Completed))
                    await forwardSettlement();
                string confirmation=command is LocalDungeonBossConfirmationCommand report
                    ?$"; victim={report.Actor}; reportedOwner={report.ReportedOwnerKey}; clearDecision={(outcome.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay?"Committed":outcome.Result==LocalDungeonSettlementStatus.PendingConfirmation?"Pending":outcome.Result==LocalDungeonSettlementStatus.ObjectConfirmed?"None":"Rejected")}" : "";
                await context.RecordResultAsync("LocalDungeonSettlement"+outcome.Result,$"run={outcome.Run.RunId}; reason={outcome.Reason}; freeGold={outcome.Receipt?.FreeCardReward?.Gold ?? 0}; paidCost={outcome.Receipt?.PaidCardReward?.Cost ?? 0}; paidGold={outcome.Receipt?.PaidCardReward?.Gold ?? 0}; paidItems={outcome.Receipt?.PaidCardReward?.Items.Length ?? 0}; paidUnavailable={outcome.Receipt?.PaidCardReward?.UnavailableReason}{confirmation}; UI=NOT_OBSERVED");
                if(packet.Opcode==117)
                {
                    if(quests!=null&&outcome.Result==LocalDungeonSettlementStatus.ObjectConfirmed
                        &&command is LocalDungeonBossConfirmationCommand fiend
                        &&outcome.Run is {Gate:LocalClassicRaidRun.FiendGate,PartyMemberCount:1,FiendPlanet.PendingDeath:{} held}
                        &&held.ActorKey==fiend.Actor
                        &&await LocalRaidModule.FinishFiendDeathAsync(context,outcome.Run,fiend,quests,packet.Sequence,token))
                        return new("LocalFiendDeathConfirmed");
                    await ProjectConfirmationAsync(outcome,context,packet.Sequence,token);
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                if(packet.Opcode==71 && outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
                {
                    // Native status0/error0 is a failure; its reader still
                    // consumes eight groups. Never reveal an unpaid card.
                    await Reply(71,LocalDungeonSettlementPackets.PaidCardRejected(outcome.Settlement?.EmptyCardRevealed==true,localMember));
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                if(outcome.Result==LocalDungeonSettlementStatus.Rejected&&LocalWisdomRules.Supported(outcome.Run.Definition?.Id)
                    &&command is LocalDungeonSettlementExitCommand {Option:0})
                {
                    await Reply(72,LocalDungeonSettlementPackets.ExitRejected(0,22));
                    return new("LocalDungeonSettlementRejected",outcome.Reason);
                }
                if(outcome.Result==LocalDungeonSettlementStatus.Rejected
                    &&outcome.Run.Current(outcome.Account)&&LocalStoryDungeonRules.IsStory(outcome.Run)
                    &&packet.Opcode is 46 or 69 or 70 or 72)
                {
                    // 评分冲突、过早翻牌或回城只拒绝本次请求。写入失败与租约失效仍走原有保护。
                    if(command is LocalDungeonSettlementExitCommand exit)
                        await Reply(72,LocalDungeonSettlementPackets.ExitRejected(exit.Option,22));
                    return new("LocalDungeonSettlementRejected",outcome.Reason);
                }
                if(outcome.Result==LocalDungeonSettlementStatus.Rejected
                    &&(LocalWeiyangRules.IsEntrance(outcome.Run.Definition?.Id)
                        ||LocalRubyCurse.Supported(outcome.Run.Definition?.Id??0)
                        ||LocalDarkDimension.Courtyard(outcome.Run.Definition?.Id??0)
                        ||outcome.Run.Gate==LocalSirocoChallenge.Gate
                        ||packet.Opcode==72&&outcome.Settlement?.ExitGate==LocalSirocoChallenge.Gate
                        ||packet.Opcode==72&&LocalRubyCurse.Supported(outcome.Settlement?.ExitDungeon??0)))
                {
                    // Ruby has no generic reward board. A premature play
                    // result or a late card request grants no state and must
                    // not tear down the connection while a floor is active.
                    if(command is LocalDungeonSettlementExitCommand choice)
                        await Reply(72,LocalDungeonSettlementPackets.ExitRejected(choice.Option,4));
                    if(packet.Opcode is 46 or 69 or 70 or 72)return new("LocalDungeonSettlementRejected",outcome.Reason);
                }
                if(packet.Opcode==72&&(outcome.Run.Definition?.Tournament is not null||outcome.Settlement?.TournamentExit==true
                        ||LocalWisdomRules.Supported(outcome.Run.Definition?.Id))
                    &&outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
                {
                    await Reply(72,[0,4,0,0]);
                    return new("LocalDungeonSettlement"+outcome.Result,outcome.Reason);
                }
                if(outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure)
                    throw new ProtocolException(outcome.Reason??"Settlement rejected without a confirmed failure packet");
                if(outcome.Result==LocalDungeonSettlementStatus.RetiredWindow)
                    return new("LocalDungeonSettlementRetiredWindow",outcome.Reason);
                var character=outcome.Account.Selected??throw new ProtocolException("Settlement has no selected character");
                var profile=character.Gameplay.Progression;
                switch(outcome.Result)
                {
                    case LocalDungeonSettlementStatus.NoResult:
                        if(outcome.Apply&&LocalWisdomRules.Supported(outcome.Run.Definition?.Id))
                        {
                            await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,outcome.Run.ClearElapsedMilliseconds,outcome.NoResultRankPoint));
                            await Notice(37,LocalActorProjection.Experience(context,character));
                            await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                            await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                        }
                        if(outcome.Apply&&(outcome.Run.Gate==LocalSirocoRun.Gate||LocalRaid.IsClassicGate(outcome.Run.Gate)))
                        {
                            await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,outcome.Run.ClearElapsedMilliseconds,outcome.NoResultRankPoint));
                            await Notice(37,LocalActorProjection.Experience(context,character));
                            // 成品服每扇门结算后 N573(地图, 阶段, 类别)：类别照抄抓包，侧门 1，238/239/261/268 为 2，其余 3。
                            uint door=outcome.Run.Definition!.Id;
                            byte kind=LocalRaidPackets.SirocoNormalMap(door) switch{100000241 or 100000242 or 100000265 or 100000266=>1,100000238 or 100000239 or 100000261 or 100000268=>2,_=>3};
                            byte phase=LocalSirocoRun.SecondPhase(door)?(byte)1:(byte)0;
                            await Notice(573,new PacketWriter(6).U32(door).U8(phase).U8(kind).Bytes());
                            await LocalRaidModule.ReturnClearedSirocoAsync(context,token);
                        }
                        break;
                    case LocalDungeonSettlementStatus.Completed:
                    case LocalDungeonSettlementStatus.ResultReplay:
                        // A late replay must not reset an already revealed card window.
                        if(outcome.Result==LocalDungeonSettlementStatus.ResultReplay
                            && (outcome.Settlement?.EmptyCardRevealed==true || outcome.Settlement?.PaidCardRevealed==true))break;
                        var receipt=outcome.Receipt??throw new ProtocolException("Settlement has no committed result");
                        await Notice(34,LocalDungeonSettlementPackets.PlayResult(character.Id,receipt.ElapsedMilliseconds,receipt.RankPoint));
                        await Notice(37,LocalActorProjection.Experience(context,character));
                        if(outcome.Result==LocalDungeonSettlementStatus.Completed&&quests is not null&&outcome.Assets is {} bag
                            &&character.Gameplay.Quests.Active.GetValueOrDefault(LocalWeddingTrial.Clear)?.Receipts
                                .Contains($"dungeon-clear:{outcome.Run.RunId:N}")==true)
                            await Notice(561,LocalQuestsModule.ProjectionPackets(character,bag,quests,inDungeon:true)
                                .Single(packet=>packet.Opcode==561).Body);
                        if(outcome.Result==LocalDungeonSettlementStatus.Completed&&outcome.Joann is {} potion)
                            await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                                $"乔安药剂：本次通关经验已翻倍，剩余 {potion.Remaining} 次。"));
                        if(outcome.Result==LocalDungeonSettlementStatus.Completed
                            &&(receipt.ClearExperienceAward!=0||receipt.RankExperienceAward!=0)
                            &&await LocalAdventureModule.AfterRewardAsync(context,character,token) is {} adventure)
                            await Notice(LocalAdventurePackets.ProgressOpcode,adventure);
                        if(outcome.Run.Definition?.Abaddon==true||LocalWeiyangRules.IsEntrance(outcome.Run.Definition?.Id))
                        {
                            await Notice(35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                            await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                            if(outcome.Result==LocalDungeonSettlementStatus.Completed&&receipt.AbaddonTimes is {} times)
                                await Notice(1724,LocalAbaddonMechanicsPackets.Result(times.Best,times.Elapsed));
                            if(outcome.Result==LocalDungeonSettlementStatus.Completed&&receipt.AbaddonMail is {} mail)
                                await LocalAbaddonModule.ProjectMailAsync(outcome.Account,mail.MailId,context,packet.Sequence,token);
                            break;
                        }
                        var awards=LocalDungeonCharacterAwards.From(outcome.Run,receipt,character.Level);
                        var totals=awards.Kills;
                        var clearItems=(receipt.OculusReward?.Reward is {} oculusReward
                                ? oculusReward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                : receipt.SpecialReward?.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                    ??Enumerable.Empty<LocalDungeonCardRewardView>())
                            .Concat(receipt.CompletionReward?.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                                ??Enumerable.Empty<LocalDungeonCardRewardView>())
                            .Concat(LocalExileModule.CardRows(context,outcome.Run))
                            .Concat(LocalBlackCrowModule.CardRows(context,outcome.Run))
                            .ToArray();
                        var freeItems=receipt.FreeCardReward?.Items.IsDefaultOrEmpty==false
                            ?receipt.FreeCardReward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count))
                            :Enumerable.Empty<LocalDungeonCardRewardView>();
                        if(receipt.FreeCardReward?.Artifact is {} artifact)
                            freeItems=freeItems.Append(new(artifact.Template.TemplateId,1));
                        await Notice(35,LocalDungeonSettlementPackets.ClearReward(totals[0],totals[1],totals[2],totals[3],receipt.FreeCardReward?.Gold ?? 0,receipt.PaidCardReward?.Cost ?? 0,
                            freeItems.Concat(clearItems).ToArray(),awards.Clear,awards.Rank,
                            awards.Named?.Select(row=>new LocalDungeonNamedExperienceView(row.Code,row.Experience)).ToArray(),CardMember(context,outcome.Run)));
                        if(receipt.PaidCardReward is {Surprise:true}&&outcome.Settlement?.PaidCardRevealed!=true)
                            await Notice(LocalDungeonSettlementPackets.SurpriseCardNotification,LocalDungeonSettlementPackets.SurpriseCard());
                        if(receipt.CompletionReward is {DungeonId:LocalNormalFiend.Dungeon})
                            await Notice(13,LocalAssetsModule.BagPacket(outcome.Assets!));
                        await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));break;
                    case LocalDungeonSettlementStatus.Scroll:await Reply(69,LocalDungeonSettlementPackets.Scroll());break;
                    case LocalDungeonSettlementStatus.Layout:await Reply(70,LocalDungeonSettlementPackets.CardLayout(profile.Fatigue,CardMember(context,outcome.Run)));
                        // 没有翻牌的副本不会自己放开“再次挑战”，要跟一条菜单可用项。
                        if(outcome.RetryAvailable is {} retry)
                            await Notice(LocalDungeonSettlementPackets.OptionsNotification,LocalDungeonSettlementPackets.Options(retry));
                        break;
                    case LocalDungeonSettlementStatus.FreeCard:
                        await ProjectFreeCardAsync(outcome,context,packet.Sequence,token);break;
                    case LocalDungeonSettlementStatus.EmptyPaidCard:
                        await Reply(71,LocalDungeonSettlementPackets.EmptyPaidCard(outcome.Settlement!.EmptyCardRevealed));break;
                    case LocalDungeonSettlementStatus.PaidCard:
                        var paidReward=outcome.Receipt?.PaidCardReward??throw new ProtocolException("Paid-card reply omitted its frozen plan");
                        var paidAssets=outcome.Assets??throw new ProtocolException("Paid-card reply omitted its committed assets");
                        if(!LocalDungeonSettlementRules.HasPaidCardClaim(paidAssets,outcome.Run,outcome.Receipt))
                            throw new ProtocolException("Paid-card reply has no committed entitlement");
                        await Reply(71,LocalDungeonSettlementPackets.PaidCard(outcome.Settlement!.EmptyCardRevealed,PaidRewards(paidReward)));
                        if(paidReward.Cost!=0 || paidReward.Gold!=0 || !paidReward.Items.IsEmpty)
                        {
                            // Replays project the current bag, even after the
                            // original reward was moved/sold; no asset increment.
                            var grantIds=paidAssets.Receipts[LocalDungeonSettlementRules.PaidCardKey(outcome.Run)].Grants.Select(g=>g.InstanceId).ToHashSet();
                            var updates=LocalItemRules.All(paidAssets).Where(item=>item.Location==0&&grantIds.Contains(item.InstanceId))
                                .Select(LocalAssetsModule.ItemView).ToArray();
                            await Notice(14,LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)paidAssets.Gold),updates));
                            if(paidReward.Artifact is not null)
                                await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,paidAssets));
                            await Notice(13,LocalAssetsModule.BagPacket(paidAssets));
                        }
                        break;
                    case LocalDungeonSettlementStatus.ChoicePreview:
                        await Reply(72,LocalDungeonSettlementPackets.Exit(2,((LocalDungeonSettlementExitCommand)command).Option));break;
                    case LocalDungeonSettlementStatus.SirocoExitAcknowledged:
                    {
                        var choice=(LocalDungeonSettlementExitCommand)command;
                        await Reply(72,LocalDungeonSettlementPackets.Exit(choice.Action,choice.Option));
                        if(choice.Action==1)await LocalRaidModule.ReturnClearedSirocoAsync(context,token);
                        break;
                    }
                    case LocalDungeonSettlementStatus.ExitConfirmed:
                        // The inner choice already acknowledged and tore down the
                        // scene. Do not overwrite it with the outer option3.
                        break;
                    case LocalDungeonSettlementStatus.Exited:
                    case LocalDungeonSettlementStatus.ExitReplay:
                        var option=((LocalDungeonSettlementExitCommand)command).Option;
                        if(option==0)await Notice(36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)));
                        await Reply(72,LocalDungeonSettlementPackets.Exit(1,option));
                        if(option==0&&outcome.Result==LocalDungeonSettlementStatus.Exited
                            &&outcome.Settlement is {NextOrdinaryDungeon:>0} progression
                            &&(await context.Session.SubmitAsync(new LocalDungeonSelectCommand(progression.NextOrdinaryDungeon),token)).Outcome
                                is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened}
                            &&(await context.Session.SubmitAsync(new LocalDungeonEnterCommand(progression.NextOrdinaryDungeon,true,0){Difficulty=2},token)).Outcome
                                is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} advanced)
                        {
                            await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                            await LocalDungeonFlow.SendAsync(new WirePacket(packet.Transport,packet.Direction,1,16,packet.Sequence,false,[],packet.Raw),advanced,context,token);
                            break;
                        }
                        // 智慧的引导“再次挑战”由服务端直接开同难度的新一局；开不了才按回城处理。
                        if(option==0&&outcome.Result==LocalDungeonSettlementStatus.Exited&&outcome.Settlement?.ExitDungeon is {} repeat&&LocalWisdomRules.Supported(repeat)
                            &&(await context.Session.SubmitAsync(new LocalDungeonEnterCommand(repeat,true,0){Difficulty=difficulty},token)).Outcome
                                is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} again)
                        {
                            await Notice(27,LocalDungeonPackets.SelectorPreparation47());
                            await LocalDungeonFlow.SendAsync(new WirePacket(packet.Transport,packet.Direction,1,16,packet.Sequence,false,[],packet.Raw),again,context,token);
                            break;
                        }
                        if(outcome.Settlement?.WeiyangTownReturn()==true)
                        {
                            // 233256 #2003..2013 and #2578..2588. The full town refresh is part
                            // of this reply, even when the next compass is already selected.
                            var actor=LocalEntryModule.View(character);
                            await Notice(2,LocalActorProjection.Mode0(context,actor));
                            await Notice(23,LocalEntryPackets.Area(actor));
                            await Notice(24,LocalEntryPackets.Town(actor));
                            await Notice(2,LocalActorProjection.Mode1(context,actor,full:true));
                            await Notice(19,LocalSkillsModule.SkillsBody(character));
                            foreach(var combo in LocalSkillsModule.ComboProjection(character,context.Skills))
                                await Notice(combo.Opcode,combo.Body);
                            await Notice(376,LocalSkillsModule.CommandLocksBody(character));
                            await Notice(14,LocalAssetsModule.WornPacket(outcome.Assets!));
                            await Notice(120,LocalEntryPackets.TownScene());
                            await Notice(36,LocalEntryPackets.Fatigue(actor));
                            await Notice(1330,LocalRaidPackets.GuideStatus(actor.Id));
                            break;
                        }
                        // Retry/select-next also need native scene teardown. ACK72 only
                        // commits the window choice; NOTI23/24 wakes the scene
                        // consumer that sends the following real C15/C16.
                        // Its recovery barrier remains cleared by Game so that
                        // this branch does not wait for a town-position C35.
                        await LocalRevivalModule.SendAsync(outcome.Return??throw new ProtocolException("Settlement exit has no town return result"),context,packet.Sequence,72,token,quests);
                        break;
                }
                return new("LocalDungeonSettlement"+outcome.Result);
                ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
                ValueTask Reply(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
                static LocalDungeonCardRewardView[] PaidRewards(LocalDungeonPaidCardRewardPlan reward)
                    =>(reward.Gold==0?Enumerable.Empty<LocalDungeonCardRewardView>():[new LocalDungeonCardRewardView(0,reward.Gold)])
                        .Concat(reward.Items.Select(item=>new LocalDungeonCardRewardView(item.Template.TemplateId,item.Count)))
                .Concat(reward.Artifact is {} paidArtifact?[new LocalDungeonCardRewardView(paidArtifact.Template.TemplateId,1)]:[]).ToArray();
        }
    }
}

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRevivalModule
{
    // Serializes native projection with the idle death clock. Business state
    // remains owned by GameSession; this gate owns no character or asset data.
    // One gate per session: the wait covers storage and sends, so a shared gate let one stalled client stop everyone.
    // Never take another session's gate while holding one.
    private static readonly ConditionalWeakTable<GameSession,SemaphoreSlim> Gates=new();
    internal static SemaphoreSlim ProjectionGate(GameSession session)=>Gates.GetValue(session,static _=>new(1,1));
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalQuestCatalog? quests=null,ILocalOculusCatalog? oculus=null)
    {
        var registered=new HashSet<RouteKey>();
        foreach(var route in inner)yield return route.Key.Transport==TransportKind.Game
            ?Register(route.Key,new SerializedHandler(route.Key.Opcode==35?new RecoveryHandler(route.Value,quests):route.Value)):Register(route.Key,route.Value);
        var rest=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,9);
        if(registered.Add(rest))
        {
            BodyProbes.Register(9,new ParseBodyProbe(body=>LocalTownStaminaModule.Read(body)));
            yield return new(rest,new SerializedHandler(new LocalTownStaminaModule()));
        }
        foreach(ushort opcode in new ushort[]{40,41,42,132})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(registered.Add(key))yield return new(key,new SerializedHandler(new Handler(oculus,quests)));
        }
        // Preserve the full frame in diagnostics. The reference's length check
        // never made these reports an authoritative production reward source.
        foreach(ushort opcode in new ushort[]{38,39,43,46,47,117})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(!registered.Add(key))continue;
            if(opcode==38)BodyProbes.Register(38,new ParseBodyProbe(body=>
            {
                if(body.Length is not (11 or 15))throw new ProtocolException("Unknown C38 skill report length");
            }));
            yield return new(key,new SerializedHandler(new CombatReportHandler()));
        }
        KeyValuePair<RouteKey,IFrameHandler> Register(RouteKey key,IFrameHandler handler)
        {registered.Add(key);return new(key,handler);}
    }
    private sealed class SerializedHandler(IFrameHandler handler) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var gate=ProjectionGate(context.Session);
            await gate.WaitAsync(token);
            try
            {
                var result=await handler.HandleAsync(packet,context,token);
                if(packet.Opcode is 120 or 143&&result.Outcome is "LocalEntryTownReady" or "LocalEntryOculusReady")
                    await LocalTownStaminaModule.LoginAsync(context,packet.Sequence,token);
                return result;
            }
            finally{gate.Release();}
        }
    }
    private sealed class RecoveryHandler(IFrameHandler inner,ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is not ("LocalEntryPositionSaved" or "LocalEntryOculusMovementObserved" or "LocalEntryRaidMovementObserved"))return result;
            bool ozmaRetreat=context.Session.Snapshot.Get<LocalTownRecovery>() is {OzmaRetreatDungeon:>0};
            var confirmation=await context.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand(),token);
            if(confirmation.Outcome is not LocalTownRecoveryOutcome {Restored:true,Assets:{} assets} outcome)return result;
            // CH78 already rebuilt the camp with S42. C35 only releases the entry barrier.
            if(ozmaRetreat)return result;
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.TutorialReturn)
            {
                await context.RecordResultAsync("TownStateRestored","Tutorial C35 confirmed the previously projected return; UI=NOT_OBSERVED");
                return result;
            }
            var actor=LocalEntryModule.View(outcome.Account.Selected!);
            if(context.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Oculus or LocalChannelKind.Ozma or LocalChannelKind.Siroco or LocalChannelKind.Fiendwar or LocalChannelKind.Prey,Position:{} point})
                actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                    Direction=point.Direction,AreaState=0};
            // Real C2S35 is the native teardown barrier. Construct every body
            // before writing, and keep the complete restoration contiguous.
            // Solo entry never creates a native party. Explicit ordinary and
            // Oculus parties retain their real membership across town recovery.
            (ushort Opcode,byte[] Body)[] bodies=[(2,LocalActorProjection.Mode0(context,actor)),(2,LocalActorProjection.Mode1(context,actor)),
                ..LocalAssetsModule.GameplayPackets(assets,context.CashPurchaseLimits,outcome.Account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies),(2,LocalActorProjection.Mode1(context,actor,true)),
                ..LocalSpecialAssetsModule.BuildProjection(outcome.Account.Selected!,assets,context.PetNames),
                ..LocalCommerceModule.MailboxProjection(outcome.Account,announceUnread:false),
                (19,LocalSkillsModule.SkillsBody(outcome.Account.Selected!)),
                ..LocalSkillsModule.ComboProjection(outcome.Account.Selected!,context.Skills),
                ..(quests is null?Array.Empty<(ushort,byte[])>():LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,assets,quests)),
                (120,LocalEntryPackets.TownScene())];
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,p.Opcode,packet.Sequence,p.Body,compressed:p.Opcode==356)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("TownStateRestored","Real C2S35; actor/assets/skills/quests restored; UI=NOT_OBSERVED");
            await LocalRaidModule.PositionsAsync(context,restore:true);
            await LocalRaidCardsModule.ShowAsync(context,packet.Sequence,token);
            return result;
        }
    }
    private sealed class Handler(ILocalOculusCatalog? oculus,ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==40){var dto=LocalRevivalPackets.ReadDeath(packet.Body);command=new LocalPlayerDeathCommand(dto.X,dto.Y,dto.Related);}
            else if(packet.Opcode==41)command=new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            else
            {
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                if(packet.Opcode==42&&!await LocalDungeonSettlementModule.ClaimStormExitAsync(context,packet.Sequence,token,returningToTown:true))
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,42,packet.Sequence,LocalRevivalPackets.Rejected()),token);
                    return new("LocalStormLaneExitCardPending");
                }
                command=packet.Opcode==132?new LocalDungeonSelectionReturnCommand():new LocalDungeonReturnCommand();
            }
            var result=await context.Session.SubmitAsync(command,token);
            if(result.Outcome is LocalOculusOutcome returned)
            {
                if(packet.Opcode==41)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,41,packet.Sequence,LocalRevivalPackets.Rejected()),token);
                await LocalOculusModule.SendAsync(returned,oculus??throw new ProtocolException("Oculus return lacks its prepared catalog"),context,packet.Sequence,null,token);
                return new("LocalOculus"+returned.Result,returned.Reason);
            }
            var outcome=result.Outcome as LocalRevivalOutcome??throw new ProtocolException("Revival owner returned an unexpected result");
            if(packet.Opcode==42&&outcome.Result==LocalRevivalStatus.Returned&&context.ForwardPartyTransitionAsync is {} detach)
                await detach();
            if(packet.Opcode==42&&Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome.Result==LocalRevivalStatus.Returned
                &&context.Session.Snapshot.Get<LocalTownRecovery>() is {TutorialReturn:true,SelectorOnly:false} recovery
                &&recovery.Current(outcome.Account))
                return await LocalTutorialModule.ReturnAsync(outcome,recovery,context,packet.Sequence,token);
            await SendAsync(outcome,context,packet.Sequence,packet.Opcode,token,quests);
            return new("LocalRevival"+outcome.Result,outcome.Reason);
        }
    }
    public static async ValueTask SendAsync(LocalRevivalOutcome outcome,RouteContext context,ushort sequence,ushort opcode,CancellationToken token,
        ILocalQuestCatalog? quests=null)
    {
        await context.RecordResultAsync("LocalRevival"+outcome.Result,$"run={outcome.Run.RunId}; cycle={outcome.Run.DeathCycle}; reason={outcome.Reason}; UI=NOT_OBSERVED");
        if(outcome.Result==LocalRevivalStatus.Rejected)
        {
            if(opcode==41)await Reply(41,LocalRevivalPackets.Rejected());
            // 原生客户端的 1/132 可能排在已开始的 1/16 进图之后才被处理（选图已不存在）。
            // 过时的取消不回包，也不断线；断线会让真客户端直接退出游戏。
            else if(opcode==132&&Serve100.Protocol.Native.NativeGameCodec.Enabled)return;
            else if(opcode==42&&Serve100.Protocol.Native.NativeGameCodec.Enabled)await Reply(42,LocalEntryPackets.Failure(4));
            else throw new ProtocolException(outcome.Reason??"Dungeon action rejected");
            return;
        }
        if(outcome.Result==LocalRevivalStatus.Ignored)return;
        // N32 revival also clears native potion cooldowns. A duplicate C41
        // must not repeat that side effect after the player has used a potion.
        if(outcome.Result==LocalRevivalStatus.Replay&&opcode==41)
        {await Reply(41,LocalRevivalPackets.Rejected());return;}
        var character=outcome.Account.Selected!;
        if(outcome.Result==LocalRevivalStatus.Dead)await Notice(32,LocalRevivalPackets.State(character.Id,false));
        else if(outcome.Result==LocalRevivalStatus.Revived)
        {
            if(opcode==41)await Reply(41,LocalRevivalPackets.Accepted(character.Id));
            await Notice(32,LocalRevivalPackets.State(character.Id,true));
            await Notice(14,LocalRevivalPackets.Coin(checked((uint)outcome.Assets!.Coin)));
            await LocalRaidModule.PositionsAsync(context);
            if(outcome.Oculus is {} party)await Notice(1771,LocalOculusModule.RunningState(party));
        }
        else if(outcome.Result==LocalRevivalStatus.Returned)
        {
            if(opcode==41)await Reply(41,LocalRevivalPackets.Rejected());
            // Start native teardown; actor/bag/skills restoration belongs to
            // the client's subsequent real town-position confirmation.
            var actor=LocalEntryModule.View(character);
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            if(channel is {Kind:LocalChannelKind.Oculus or LocalChannelKind.Ozma or LocalChannelKind.Siroco or LocalChannelKind.Fiendwar or LocalChannelKind.Prey,Position:{} point})
                actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                    Direction=point.Direction,AreaState=0};
            if(opcode==42&&context.Session.Snapshot.Get<LocalTownRecovery>() is {OzmaRetreatDungeon:>0} retreat)
            {
                await Reply(42,LocalEntryPackets.TutorialReturnAccepted());
                if(!outcome.Apply)return;
                var raid=outcome.Raid!;
                var options=raid.Options!;
                var timer=raid.Timer!;
                var member=new LocalRaidMember(character.Id,character.Name,character.Job,character.Gameplay.Progression.GrowType,character.Level);
                var request=new LocalRaidCreateRequest(options.Raid,options.Title,options.Option0,options.Option1,options.Option2,options.Filter);
                var clock=new LocalRaidClock(timer.StartedAt,timer.Elapsed(TimeProvider.System));
                var progress=LocalRaidModule.OzmaProgress(raid);
                await Notice(2,LocalActorProjection.Mode0(context,actor));
                await Notice(23,LocalEntryPackets.Area(actor));
                await Notice(24,LocalEntryPackets.Town(actor));
                await Notice(2,LocalActorProjection.Mode1(context,actor,full:true));
                await Notice(19,LocalSkillsModule.SkillsBody(character));
                foreach(var combo in LocalSkillsModule.ComboProjection(character,context.Skills))
                    await Notice(combo.Opcode,combo.Body);
                await Notice(376,LocalSkillsModule.CommandLocksBody(character));
                await Notice(14,LocalAssetsPackets.EquippedItems(outcome.Assets!.Worn.Select(LocalAssetsModule.ItemView).ToArray()));
                await Notice(120,LocalEntryPackets.TownScene());
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                await Notice(571,LocalRaidPackets.Participation([(new LocalRaidRoom(1,retreat.OzmaRetreatDungeon,[actor.Id],0),0)]));
                await Notice(578,LocalRaidPackets.Roster(raid.Key,request,member,true,checked((uint)raid.Guide.RetryAfter.ToUnixTimeSeconds())));
                foreach(var row in LocalRaidPackets.OzmaNotices(clock,member,progress))await Notice(row.Opcode,row.Body);
                await Notice(1330,LocalRaidPackets.GuideStatus(actor.Id));
                return;
            }
            await Notice(23,LocalEntryPackets.Area(actor));
            // N24 按任务完成表建场景，等 C35 恢复任务手册时 NPC 已经生成。
            foreach(var p in LocalQuestsModule.ScenePackets(null,character,context.Session.Snapshot.Get<LocalAssetsSnapshot>(),channel,quests))
                await Notice(p.Opcode,p.Body);
            await Notice(24,LocalEntryPackets.Town(actor));
            if(character.Gameplay.Progression.WatcherGauge>0)
                await Notice(2086,LocalFissureWatcherPackets.Balance(character.Gameplay.Progression.WatcherGauge));
            if(outcome.DeathReviveNotice)await Notice(32,LocalRevivalPackets.State(character.Id,true));
            // 0/33 must follow the town rebuild. It carries the stamina
            // condition byte, so publishing a death penalty only after the
            // revive notice keeps the weakened state instead of clearing it.
            if(outcome.WeaknessCondition is byte condition)await Notice(33,LocalRevivalPackets.Weakness(condition));
            if(outcome.Raid is {ValidClassic:true,Classic:{Prey:false,Single:false}})
            {
                await LocalRaidModule.PositionsAsync(context);
                await LocalRaidModule.BoardAsync(context,sequence,token,changed:true);
            }
            else if(outcome.DeathReviveNotice&&context.Session.Snapshot.Get<LocalRaidState>() is {Timer.Running:true,Options.Raid:2 or 3 or 6 or 7})
                await LocalRaidModule.BoardAsync(context,sequence,token);
        }
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
        ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,sequence,body),token);
    }
    private sealed class CombatReportHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length>4096)throw new ProtocolException("Combat report exceeds capacity");
            if(packet is {Opcode:38,Body.Length:11 or 15}&&context.Skills is {} skills
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {SoloLesson.Combined:true} run)
            {
                ushort id=BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1));
                var result=await context.Session.SubmitAsync(new LocalSoloSkillCommand(run.RunId,run.DeadActors.Count,id,skills),token);
                return new("LocalSoloSkill"+(result.Outcome?.Status??"Ignored"));
            }
            if(packet.Opcode==39)
            {
                var death=LocalDungeonPackets.ReadDeathReport(packet.Body);
                await context.RecordResultAsync("CombatDeathReportParsed",$"actor={death.ActorKey}; reportedOwner={death.ReportedOwnerKey}; entries={death.Entries.Length}; source=ClientReport; no death eligibility issued");
            }
            await context.Session.SubmitAsync(new ObserveFrameCommand("UnverifiedCombat"+packet.Opcode),token);
            await context.RecordResultAsync("UnverifiedCombatReport","No authoritative hit/death source; no reward, quest progress or room-clear eligibility was issued");
            return new("PENDING","Authoritative combat source is required");
        }
    }
}

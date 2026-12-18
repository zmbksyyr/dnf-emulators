using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

// After the existing first-entry asset/skill/quest projections, start exactly
// this pending opening. No client C15/C16 or invented success ACK is required.
public static class LocalTutorialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
        =>routes.Select(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39 or 46 or 120 or 143}
            ?new KeyValuePair<RouteKey,IFrameHandler>(route.Key,new Handler(route.Value)):route);
    public static async ValueTask ProjectCompletionAsync(LocalTutorialOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var actor=LocalEntryModule.View(outcome.Account.Selected!);
        foreach(var (opcode,body) in new (ushort,byte[])[]{(2,LocalActorProjection.Mode1(context,actor,full:true)),
            (23,LocalEntryPackets.Area(actor)),(24,LocalEntryPackets.Town(actor))})
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalPartyWorldPackets.UserStateOpcode,sequence,TownState(actor)),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1330,sequence,
                LocalRaidPackets.GuideStatus(actor.Id)),token);
        }
    }
    // C37 set the local user to scene state. Restore the same town state as a
    // fresh selection once N24 has registered the returning actor.
    private static byte[] TownState(LocalCharacterView actor)=>
        LocalPartyWorldPackets.UserState(actor.Id,LocalPartyWorldPackets.TownState);
    // Both the skipped and cleared openings acknowledge C42 before rebuilding the town actor.
    // Keep this inside the revival projection gate, after the return and completion commits.
    internal static async ValueTask<RouteResult> ReturnAsync(LocalRevivalOutcome returned,LocalTownRecovery recovery,
        RouteContext context,ushort sequence,CancellationToken token)
    {
        if(returned.Account.Selected?.Gameplay.Tutorial is {Completed:true})
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,42,sequence,LocalEntryPackets.TutorialReturnAccepted()),token);
            return new("LocalRevivalReturned","Tutorial return replay");
        }
        var done=await context.Session.SubmitAsync(new LocalTutorialCompleteCommand(recovery.RunId),token);
        if(done.Outcome is not LocalTutorialOutcome {Completed:true,Account.Selected:{} character,Assets:{} assets} outcome
            ||!recovery.AtTutorialReturn(outcome.Account))
            throw new ProtocolException("Tutorial completion was not committed for this return");
        LocalAssetsRules.Validate(assets,outcome.Account);
        var actor=LocalEntryModule.View(character);
        (byte Class,ushort Opcode,byte[] Body)[] projection=[
            (1,42,LocalEntryPackets.TutorialReturnAccepted()),
            (0,2,LocalActorProjection.Mode0(context,actor)),
            (0,23,LocalEntryPackets.Area(actor,login:true)),(0,24,LocalEntryPackets.Town(actor,login:true)),
            (0,LocalPartyWorldPackets.UserStateOpcode,TownState(actor)),
            (0,2,LocalActorProjection.Mode1(context,actor,full:true)),
            (0,19,LocalSkillsModule.SkillsBody(character)),(0,376,LocalSkillsModule.CommandLocksBody(character)),
            (0,14,LocalAssetsPackets.EquippedItems(assets.Worn.Select(LocalAssetsModule.ItemView).ToArray())),
            (0,120,LocalEntryPackets.TownScene()),(0,36,LocalEntryPackets.Fatigue(actor)),(0,1330,LocalRaidPackets.GuideStatus(actor.Id))];
        var frames=projection.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,sequence,p.Body)).ToArray();
        await context.RecordResultAsync("LocalTutorialCompleted","Opening and return committed; UI=NOT_OBSERVED");
        foreach(var frame in frames)await context.SendAsync(frame,token);
        return new("LocalRevivalReturned");
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
            // After C42, the old scene can still report removed entities. Answer
            // only for this returning opener, before the general cinematic no-op.
            if(native&&packet.Opcode==39&&before is not null&&LocalEntryRules.Owns(before,context.Session.Id)
                &&context.Session.Snapshot.Get<LocalTownRecovery>()?.AtTutorialReturn(before)==true
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle}
                &&LocalDungeonPackets.ReadDeathReport(packet.Body) is {ActorKey:>0 and <ushort.MaxValue,ReportedOwnerKey:ushort.MaxValue} late)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,39,packet.Sequence,
                    LocalDungeonPackets.TutorialCleanupRejected((ushort)late.ActorKey)),token);
                return new("LocalTutorialCleanupRejected","Opening scene already closed");
            }
            // 开场没有普通副本的 1/117 结算凭据，保留独立的 1/46 处理。
            if(packet.Opcode==46&&native&&before?.Selected is {Gameplay.Tutorial.Completed:false}
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalTutorialRules.Gate})
            {
                LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);
                await context.RecordResultAsync("LocalTutorialPlayResult","Opening play result accepted without ordinary settlement");
                return new("LocalTutorialPlayResult");
            }
            var result=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode==46)return result;
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(!native&&result.Outcome is "LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"
                &&account?.Selected is {Gameplay.Tutorial.Completed:false}
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalTutorialRules.Gate,Room:{} room,Definition:{} definition} run
                &&room.X==definition.BossX&&room.Y==definition.BossY&&run.ClearedRooms.Contains((room.X,room.Y)))
            {
                var completion=await context.Session.SubmitAsync(new LocalTutorialFinishRunCommand(run.RunId),token);
                var tutorial=completion.Outcome as LocalTutorialOutcome??throw new ProtocolException("Unexpected opening finish result");
                await context.RecordResultAsync(tutorial.Completed?"LocalTutorialCompleted":"LocalTutorialCompletionRejected",tutorial.Reason);
                if(tutorial.Completed)await ProjectCompletionAsync(tutorial,context,packet.Sequence,token);
                return result;
            }
            // 原生客户端自己发 1/15、1/16 进教程，服务端不能抢先推副本包（会打乱客户端的加载顺序）。
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled)return result;
            if(result.Outcome!="LocalEntryTownLoading"||before is not {Phase:LocalEntryPhase.Selected,Selected:{} previous}
                ||account is not {Phase:LocalEntryPhase.TownLoading,Selected:{Gameplay.Tutorial:{Completed:false} progress} character}
                ||before.OwnerGuid!=account.OwnerGuid||before.Epoch!=account.Epoch||previous.Id!=character.Id
                ||context.Session.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town})return result;
            var selection=await context.Session.SubmitAsync(new LocalDungeonSelectCommand(progress.Dungeon),token);
            if(selection.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorAcknowledged})
                throw new ProtocolException("Pending tutorial selection was rejected");
            var admission=await context.Session.SubmitAsync(new LocalTutorialAutoEntryCommand(account.Epoch,character.Id,progress.ResourceHash),token);
            if(admission.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
                throw new ProtocolException("Pending tutorial admission was not committed");
            await LocalDungeonFlow.SendTutorialEntryAsync(started,context,packet.Sequence,token);
            return new("LocalTutorialAutomaticEntry");
        }
    }
}

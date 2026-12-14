using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

// Prepare the pending opening after the initial actor/asset projection.
// The native loader enters on C16; the legacy profile starts automatically.
public static class LocalTutorialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
        =>routes.Select(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39 or 42 or 46 or 120 or 143}
            ?new KeyValuePair<RouteKey,IFrameHandler>(route.Key,new Handler(route.Value)):route);
    public static async ValueTask ProjectCompletionAsync(LocalTutorialOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var actor=LocalEntryModule.View(outcome.Account.Selected!);
        foreach(var (opcode,body) in new (ushort,byte[])[]{(2,LocalActorProjection.Mode1(context,actor,full:true)),
            (23,LocalEntryPackets.Area(actor)),(24,LocalEntryPackets.Town(actor))})
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool native=Serve100.Protocol.Native.NativeGameCodec.Enabled;
            // 原生客户端：教程副本按普通副本走完通关、结算、翻牌，玩家 1/42 离开时才记完成并回城。
            if(packet.Opcode==42&&native&&before?.Selected is {Gameplay.Tutorial.Completed:false}
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalTutorialRules.Gate})
            {
                var left=await inner.HandleAsync(packet,context,token);
                var done=await context.Session.SubmitAsync(new LocalTutorialCompleteCommand(),token);
                var outcome=done.Outcome as LocalTutorialOutcome??throw new ProtocolException("Unexpected opening completion result");
                await context.RecordResultAsync(outcome.Completed?"LocalTutorialCompleted":"LocalTutorialCompletionRejected",outcome.Reason);
                return left;
            }
            // 教程副本没有 1/117 首领确认，也就没有结算入场凭据；这次 1/46 不回包。
            if(packet.Opcode==46&&native&&before?.Selected is {Gameplay.Tutorial.Completed:false}
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalTutorialRules.Gate})
            {
                LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);
                await context.RecordResultAsync("LocalTutorialPlayResult","Opening play result accepted without settlement; no reply (finished server sends none)");
                return new("LocalTutorialPlayResult");
            }
            var result=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode is 42 or 46)return result;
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
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
                return new("LocalTutorialSelectorPrepared");
            var admission=await context.Session.SubmitAsync(new LocalTutorialAutoEntryCommand(account.Epoch,character.Id,progress.ResourceHash),token);
            if(admission.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted} started)
                throw new ProtocolException("Pending tutorial admission was not committed");
            await LocalDungeonFlow.SendTutorialEntryAsync(started,context,packet.Sequence,token);
            return new("LocalTutorialAutomaticEntry");
        }
    }
}

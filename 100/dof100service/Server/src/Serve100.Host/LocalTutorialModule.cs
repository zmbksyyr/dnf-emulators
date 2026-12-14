using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

// Prepare the pending opening after the initial actor/asset projection.
// The native loader enters on C16; the legacy profile starts automatically.
public static class LocalTutorialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
        =>routes.Select(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39 or 120 or 143}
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
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is "LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"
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

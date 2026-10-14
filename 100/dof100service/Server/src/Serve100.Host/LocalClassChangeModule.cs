using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalClassChangeModule(ILocalQuestCatalog quests)
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalClassChangePackets.Opcode),new Handler(quests));
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalClassChangePackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalClassChangeCommand(request.Grow),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Class-change executor returned an unexpected result");
            await context.RecordResultAsync("LocalClassChange"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,RequestedGrow=request.Grow,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Class-change owner lease lost");
            bool success=outcome.Result is LocalGameplayStatus.ClassChanged or LocalGameplayStatus.Unchanged;
            if(success)
            {
                var character=outcome.Account.Selected!;
                // Native03384450 reads the current player's branch on success.
                // Publish committed identity/skills before acknowledging1880.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalEntryPackets.Mode0(LocalEntryModule.View(character))),token);
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,character,token);
                await new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).ProjectAsync(context,packet.Sequence,character,outcome.Assets!,token);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalClassChangePackets.Opcode,packet.Sequence,
                success?LocalClassChangePackets.Accepted():LocalClassChangePackets.Rejected(outcome.Error)),token);
            return new("LocalClassChange"+outcome.Result,outcome.Reason);
        }
    }
}

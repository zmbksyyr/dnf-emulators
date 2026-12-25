using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalTeleportModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(LocalTeleportPackets.Opcode,new ParseBodyProbe(body=>LocalTeleportPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTeleportPackets.Opcode),new Handler());
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AuraRoutes(Action<uint> prepare)
    {
        BodyProbes.Register(LocalTeleportPackets.AuraOpcode,new ParseBodyProbe(body=>LocalTeleportPackets.ReadAura(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTeleportPackets.AuraOpcode),new Handler(prepare));
    }
    private sealed class Handler(Action<uint>? prepare=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=prepare is null?LocalTeleportPackets.Read(packet.Body):LocalTeleportPackets.ReadAura(packet.Body);
            bool guild=use.NativeMode==LocalTeleportPackets.GuildMode;
            if(guild)use=use with {List=LocalGuildTeleportDefinition.List};
            if(prepare is not null)
            {
                var c=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                var aura=c?.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==9);
                if(aura is not null)
                {
                    use=use with {TemplateId=aura.Template.TemplateId};
                    try{await Task.Run(()=>prepare(use.TemplateId),token);}
                    catch(InvalidDataException){/* no verified effect, owner rejects this request */}
                }
            }
            var effect=await context.Session.SubmitAsync(new LocalTeleportCommand(packet.Sequence,use.Slot,use.TemplateId,use.List,use.Town,use.Area,use.X,use.Y,use.NativeMode),token);
            var outcome=effect.Outcome as LocalTeleportOutcome??throw new ProtocolException("Teleport owner omitted its result");
            if(outcome.Result==LocalTeleportStatus.LeaseLost)throw new ProtocolException("Teleport account lease lost");
            bool success=outcome.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,packet.Opcode,success?LocalTeleportPackets.Accepted():LocalTeleportPackets.Rejected())};
            if(success)
            {
                var actor=LocalEntryModule.View(outcome.Account.Selected!);
                packets.Add((0,23,LocalEntryPackets.Area(actor)));packets.Add((0,24,LocalEntryPackets.Town(actor)));
                if(guild)packets.Add((0,13,LocalAssetsModule.BagPacket(outcome.Assets!)));
            }
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalTeleport"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.TemplateId,use.Slot,use.Town,use.Area,use.NativeMode,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalTeleport"+outcome.Result,outcome.Reason);
        }
    }
}

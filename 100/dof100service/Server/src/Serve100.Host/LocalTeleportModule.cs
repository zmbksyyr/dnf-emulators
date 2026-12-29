using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalTeleportModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(ILocalQuestCatalog? quests=null)
    {
        BodyProbes.Register(LocalTeleportPackets.Opcode,new ParseBodyProbe(body=>LocalTeleportPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTeleportPackets.Opcode),new Handler(quests));
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> AuraRoutes(Action<uint> prepare,ILocalQuestCatalog? quests=null)
    {
        BodyProbes.Register(LocalTeleportPackets.AuraOpcode,new ParseBodyProbe(body=>LocalTeleportPackets.ReadAura(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTeleportPackets.AuraOpcode),new Handler(quests,prepare));
    }
    /// <summary>传送成功后让客户端换到新位置的几个包。</summary>
    internal static IEnumerable<(byte Class,ushort Opcode,byte[] Body)> Arrival(RouteContext context,LocalCharacter? before,LocalTeleportOutcome outcome,ILocalQuestCatalog? quests)
    {
        var current=outcome.Account.Selected!;
        var actor=LocalEntryModule.View(current);
        yield return (0,23,LocalEntryPackets.Area(actor));
        foreach(var p in LocalQuestsModule.ScenePackets(before,current,outcome.Assets,context.Session.Snapshot.Get<LocalChannelState>(),quests))
            yield return (0,p.Opcode,p.Body);
        yield return (0,24,LocalEntryPackets.Town(actor));
    }
    private sealed class Handler(ILocalQuestCatalog? quests,Action<uint>? prepare=null):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=prepare is null?LocalTeleportPackets.Read(packet.Body):LocalTeleportPackets.ReadAura(packet.Body);
            bool guild=use.NativeMode==LocalTeleportPackets.GuildMode;
            if(guild)use=use with {List=LocalGuildTeleportDefinition.List};
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(prepare is not null)
            {
                var aura=before?.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==3&&row.Slot==9);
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
                packets.AddRange(Arrival(context,before,outcome,quests));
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

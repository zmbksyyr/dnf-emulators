using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native C829 guardian-gem and C858 medal compounding from the list38 window.</summary>
public static class LocalGuildCompoundModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in LocalGuildCompoundPackets.Opcodes)
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>LocalGuildCompoundPackets.Read(body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode));
        }
    }
    private sealed class Handler(ushort opcode):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            LocalGuildCompoundRequest request;
            try
            {
                request=LocalGuildCompoundPackets.Read(packet.Body);
                if(request.Grade>6 || request.Slots.Take((int)request.Count).Any(slot=>slot>ushort.MaxValue))
                    throw new ProtocolException("Guild compound grade or slot is outside the list38 schema");
            }
            catch(ProtocolException ex)
            {
                await SendAsync(context,packet,LocalGuildCompoundPackets.Rejected(),token);
                await context.RecordResultAsync("LocalGuildCompoundRejected",ex.Message);
                return new("LocalGuildCompoundRejected",ex.Message);
            }
            var gem=opcode==LocalGuildCompoundPackets.GemOpcode;
            var command=new LocalEquipmentCraftCommand(packet.Sequence,
                gem?LocalEquipmentCraftMethod.GuildCompoundGem:LocalEquipmentCraftMethod.GuildCompoundMedal,
                LocalMedalInventory.Location,0,0)
            {
                CompoundSlots=request.Slots.Take(checked((int)request.Count)).Select(slot=>checked((ushort)slot)).ToImmutableArray(),
                CompoundGrade=checked((byte)request.Grade),CompoundCount=checked((byte)request.Count)
            };
            var effect=await context.Session.SubmitAsync(command,token);
            var outcome=effect.Outcome as LocalEquipmentCraftOutcome??throw new ProtocolException("Guild compound owner omitted its result");
            if(outcome.LeaseLost)throw new ProtocolException("Guild compound account owner is retired");
            if(outcome.Result is not {} result || outcome.Assets is not {} current || result.ProducedTemplate==0)
            {
                byte error=outcome.Reason=="Asset destination category is full"?(byte)95:(byte)1;
                await SendAsync(context,packet,LocalGuildCompoundPackets.Rejected(error),token);
                // The client may have removed selected rows optimistically; return
                // the authoritative list38 snapshot so untouched materials reappear.
                if(assets is not null)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                        LocalAssetsModule.MedalPacket(assets)),token);
                await context.RecordResultAsync("LocalGuildCompoundRejected",outcome.Reason);
                return new("LocalGuildCompoundRejected",outcome.Reason);
            }
            LocalAssetsRules.Validate(current,outcome.Account);
            await SendAsync(context,packet,LocalGuildCompoundPackets.Accepted(result.ProducedTemplate),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                LocalAssetsModule.MedalPacket(current)),token);
            await context.RecordResultAsync("LocalGuildCompoundUsed",System.Text.Json.JsonSerializer.Serialize(new
                {Gem=gem,request.Grade,request.Count,request.Slots,result.ProducedTemplate,current.Revision,outcome.Replayed,ClientUI="NOT_OBSERVED"}));
            return new("LocalGuildCompoundUsed",null);
        }
        private static ValueTask SendAsync(RouteContext context,WirePacket packet,byte[] body,CancellationToken token)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
    }
}

using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// C1/267 equipment lock and C1/705 position lock are the only captured successful
/// set operations. The server acknowledges a committed set; equipment lock also
/// emits the observed S0/251 state change. No unlock, cancel, timer, relogin or
/// inventory rearrangement semantics are inferred from these two frames.
/// </summary>
public static class LocalItemProtectionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> RouteHandlers()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.EquipmentLockOpcode),
            new Handler(LocalItemProtectionKind.EquipmentLock));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.PositionLockOpcode),
            new Handler(LocalItemProtectionKind.PositionLock));
    }

    public sealed class Handler(LocalItemProtectionKind kind):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!LocalItemProtectionPackets.TryRead(packet.Body,out var dto))
            {
                await context.RecordResultAsync("LocalItemProtectionInvalid",JsonSerializer.Serialize(new
                    {Length=packet.Body.Length,Kind=kind.ToString(),Reason="Unsupported item-protection payload",ClientUI="NOT_OBSERVED"}));
                return new("LocalItemProtectionInvalid","Unsupported item-protection payload");
            }
            var result=await context.Session.SubmitAsync(new LocalItemProtectionCommand(dto.List,dto.Slot,kind),token);
            var outcome=result.Outcome as LocalAssetsOutcome
                ??throw new ProtocolException("Item protection owner omitted its outcome");
            await context.RecordResultAsync("LocalItemProtection"+outcome.Result,JsonSerializer.Serialize(new
                {outcome.Reason,dto.List,dto.Slot,Kind=kind.ToString(),Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Item protection owner is retired");
            if(outcome.Result!=LocalAssetsStatus.Protected)
                return new("LocalItemProtection"+outcome.Result,outcome.Reason);
            ushort opcode=kind==LocalItemProtectionKind.EquipmentLock
                ?LocalItemProtectionPackets.EquipmentLockOpcode:LocalItemProtectionPackets.PositionLockOpcode;
            // Captured sequence: ACK267 followed by S0/251; ACK705 has no extra S0.
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,
                LocalItemProtectionPackets.Accepted(dto.List,dto.Slot)),token);
            if(kind==LocalItemProtectionKind.EquipmentLock)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                    LocalItemProtectionPackets.StateChangedOpcode,packet.Sequence,
                    LocalItemProtectionPackets.EquipmentLocked(dto.List,dto.Slot)),token);
            return new("LocalItemProtectionProtected",outcome.Reason);
        }
    }
}

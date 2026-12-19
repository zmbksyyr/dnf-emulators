using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// C1/267 toggles native equipment lock: unlocked items become state 1, while a
/// repeated request on a locked item is the client's unlock action. This local
/// server completes that unlock immediately (S1/268 with zero remaining seconds
/// and an N251 state 0 row). C1/705 remains the observed position-lock set only.
/// N251 is also replayed after full inventory/equipment projections so the lock
/// icon survives sorting, moves and character reselection.
/// </summary>
public static class LocalItemProtectionModule
{
    public static byte[]? LockStates(LocalAssetsSnapshot? assets)
    {
        if(assets is null)return null;
        var rows=LocalItemRules.All(assets).Where(row=>row.Attributes.NativeLockOverlay)
            .OrderBy(row=>row.Location).ThenBy(row=>row.Slot)
            .Select(row=>new LocalItemProtectionState(row.Location,row.Slot,1)).ToArray();
        return rows.Length==0?null:LocalItemProtectionPackets.States(rows);
    }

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
            if(kind==LocalItemProtectionKind.EquipmentLock&&outcome.ProtectionUnlocked)
            {
                // S1/268 is the client's unlock-request answer. Zero remaining
                // seconds is immediately overridden by the state-0 N251 row,
                // so the single-player unlock does not enter the timed state.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                    LocalItemProtectionPackets.EquipmentUnlockedOpcode,packet.Sequence,
                    LocalItemProtectionPackets.Unlocked(dto.List,dto.Slot,0)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                    LocalItemProtectionPackets.StateChangedOpcode,packet.Sequence,
                    LocalItemProtectionPackets.States([new(dto.List,dto.Slot,0)])),token);
                return new("LocalItemProtectionUnlocked",outcome.Reason);
            }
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

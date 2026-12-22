using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// C1/268 explicitly unlocks equipment. C1/267 keeps toggle compatibility.
/// Both complete unlocks immediately with S1/268 zero seconds and N251 state 0.
/// C1/705 sets the position lock and C1/706 clears it; neither has an extra N251.
/// Rebuild both lock icons after sorting, moves and character reselection.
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

    public static async ValueTask ReplayLocksAsync(RouteContext context,ushort sequence,LocalAssetsSnapshot assets,CancellationToken token)
    {
        if(LockStates(assets) is {} locks)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalItemProtectionPackets.StateChangedOpcode,sequence,locks),token);
        // N13 replaces the bag objects. Blue pins use S1/705, independently of the yellow N251 state.
        foreach(var row in LocalItemRules.All(assets).Where(r=>r.Location==0 && r.Attributes.NativeSortLocked).OrderBy(r=>r.Slot))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                LocalItemProtectionPackets.PositionLockOpcode,sequence,LocalItemProtectionPackets.Accepted(0,row.Slot)),token);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> RouteHandlers()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.EquipmentLockOpcode),
            new Handler(LocalItemProtectionKind.EquipmentLock));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.EquipmentUnlockedOpcode),
            new Handler(LocalItemProtectionKind.EquipmentLock,unlockOnly:true));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.PositionLockOpcode),
            new Handler(LocalItemProtectionKind.PositionLock));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalItemProtectionPackets.PositionUnlockOpcode),
            new Handler(LocalItemProtectionKind.PositionLock,unlockOnly:true));
    }

    public sealed class Handler(LocalItemProtectionKind kind,bool unlockOnly=false):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool equipment=kind==LocalItemProtectionKind.EquipmentLock;
            string operation=unlockOnly?(equipment?"EquipmentUnlock":"PositionUnlock"):kind.ToString();
            if(!LocalItemProtectionPackets.TryRead(packet.Body,out var dto,equipment&&unlockOnly))
            {
                await context.RecordResultAsync("LocalItemProtectionInvalid",JsonSerializer.Serialize(new
                    {Length=packet.Body.Length,Kind=operation,Reason="Unsupported item-protection payload",ClientUI="NOT_OBSERVED"}));
                return new("LocalItemProtectionInvalid","Unsupported item-protection payload");
            }
            var result=await context.Session.SubmitAsync(new LocalItemProtectionCommand(dto.List,dto.Slot,kind,unlockOnly),token);
            var outcome=result.Outcome as LocalAssetsOutcome
                ??throw new ProtocolException("Item protection owner omitted its outcome");
            await context.RecordResultAsync("LocalItemProtection"+outcome.Result,JsonSerializer.Serialize(new
                {outcome.Reason,dto.List,dto.Slot,Kind=operation,Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Item protection owner is retired");
            if(outcome.Result!=LocalAssetsStatus.Protected)
                return new("LocalItemProtection"+outcome.Result,outcome.Reason);
            ushort opcode=kind==LocalItemProtectionKind.EquipmentLock
                ?LocalItemProtectionPackets.EquipmentLockOpcode
                :unlockOnly?LocalItemProtectionPackets.PositionUnlockOpcode:LocalItemProtectionPackets.PositionLockOpcode;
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

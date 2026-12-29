using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// C1/268 explicitly unlocks equipment. C1/267 keeps toggle compatibility.
/// Both complete unlocks immediately with S1/268 zero seconds and N251 state 0.
/// C1/705 sets the position lock and C1/706 clears it; neither has an extra N251.
/// Restore lock icons on the inventory objects actually rebuilt by the outgoing frame.
/// </summary>
public static class LocalItemProtectionModule
{
    internal static Func<byte[],CancellationToken,ValueTask> WithLockReplay(GameSession session,
        Func<byte[],CancellationToken,ValueTask> send)
    {
        int header=WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient);
        return (frame,token)=>
        {
            if(frame is not [0,13 or 14,0,..] || frame.Length<=header || frame[15]!=0
                || !(frame[header]==0 || frame[1]==14&&frame[header]==3))
                return send(frame,token);
            var snapshot=session.Snapshot;
            if(snapshot.Get<LocalAssetsSnapshot>() is not {} assets
                || snapshot.Get<LocalAccountSnapshot>() is not {} account || !assets.Current(account))
                return send(frame,token);
            var locks=RebuiltLocks(assets,frame[1],frame.AsSpan(header));
            return locks.Count==0?send(frame,token):SendAndRestore(frame,locks,token);
        };

        async ValueTask SendAndRestore(byte[] frame,List<LocalItemAsset> locks,CancellationToken token)
        {
            ushort sequence=BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(11));
            await send(frame,token);
            await ReplayAsync(send,sequence,locks,token);
        }
    }

    // N13 普通整包有扩展格数，N14 只有本次替换的行。穿戴栏还会收到不同布局的装扮和宠物包。
    private static List<LocalItemAsset> RebuiltLocks(LocalAssetsSnapshot assets,byte opcode,ReadOnlySpan<byte> body)
    {
        int start=opcode==13?5:3, width=ItemCore.Width;
        if(body.Length<start || body.Length!=start+BinaryPrimitives.ReadUInt16LittleEndian(body[(start-2)..])*width)
            return [];
        byte list=body[0];
        var rows=body[start..];
        // 金币和复活币行不重建物品，纯钱包包不查锁。
        while(!rows.IsEmpty && BinaryPrimitives.ReadUInt16LittleEndian(rows)<2)rows=rows[width..];
        if(rows.IsEmpty)return [];
        var locks=new List<LocalItemAsset>();
        foreach(var row in ProtectedItems(assets))
        {
            if(row.Location!=list)continue;
            for(int i=0;i<rows.Length;i+=width)
                if(BinaryPrimitives.ReadUInt16LittleEndian(rows[i..])==row.Slot
                    && BinaryPrimitives.ReadUInt32LittleEndian(rows[(i+2)..])==row.Template.TemplateId)
                {
                    locks.Add(row);
                    break;
                }
        }
        return locks;
    }

    // 高频增量只转换带锁武器，避免每次拾取、消耗都复制整份背包。
    private static IEnumerable<LocalItemAsset> ProtectedItems(LocalAssetsSnapshot assets)
        =>assets.Items.Where(r=>r.Attributes.NativeLockOverlay || r.Location==0&&r.Attributes.NativeSortLocked)
            .Concat(assets.Weapons.Where(w=>w.Attributes is {NativeLockOverlay:true}
                || w.Location==0&&w.Attributes is {NativeSortLocked:true}).Select(LocalItemRules.FromWeapon))
            .OrderBy(r=>r.Location).ThenBy(r=>r.Slot);

    public static byte[]? LockStates(LocalAssetsSnapshot? assets)=>assets is null?null:LockStates(ProtectedItems(assets));
    private static byte[]? LockStates(IEnumerable<LocalItemAsset> items)
    {
        var rows=items.Where(row=>row.Attributes.NativeLockOverlay)
            .Select(row=>new LocalItemProtectionState(row.Location,row.Slot,1)).ToArray();
        return rows.Length==0?null:LocalItemProtectionPackets.States(rows);
    }

    // TownReady 另有角色创建完成后的首次同步，此时没有背包包体。
    public static ValueTask ReplayLocksAsync(RouteContext context,ushort sequence,LocalAssetsSnapshot assets,CancellationToken token)
        =>ReplayAsync(context.SendAsync,sequence,ProtectedItems(assets).ToArray(),token);

    private static async ValueTask ReplayAsync(Func<byte[],CancellationToken,ValueTask> send,ushort sequence,
        IReadOnlyList<LocalItemAsset> items,CancellationToken token)
    {
        if(LockStates(items) is {} locks)
            await send(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalItemProtectionPackets.StateChangedOpcode,sequence,locks),token);
        foreach(var row in items.Where(r=>r.Location==0 && r.Attributes.NativeSortLocked))
            await send(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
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

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBlackCrowToolsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{1921,1922})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Read(op,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler());
        }
    }

    public static LocalEquipmentCraftCommand Read(ushort op,ushort sequence,ReadOnlySpan<byte> body)
    {
        if(body.Length<6||body.Length>16||body[6..].ContainsAnyExcept((byte)0))
            throw new ProtocolException("Invalid Black Crow tool request");
        var r=new PacketReader(body);
        byte list=r.U8();
        ushort slot=r.U16();
        if(op==1922)return new(sequence,LocalEquipmentCraftMethod.BlackCrowTransfer,r.U8(),r.U16(),0,
            SourceList:list,SourceSlot:slot);
        if(op!=1921)throw new ProtocolException("Unknown Black Crow tool");
        short payment=unchecked((short)r.U16());
        return new(sequence,LocalEquipmentCraftMethod.BlackCrowSelect,list,slot,0,MaterialSlot:payment,Selection:r.U8());
    }

    internal static async ValueTask<RouteResult> OpenAsync(WirePacket packet,RouteContext context,LocalPotionUseRequest use,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalBlackCrowOpenVoucher(use.Slot,use.TemplateId),token);
        var voucher=(effect.Outcome as LocalBlackCrowVoucherWindow)?.Voucher;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,44,packet.Sequence,
            voucher!=null?LocalPotionPackets.Accepted(use):LocalPotionPackets.Rejected(use)),token);
        if(voucher==null)return new("LocalBlackCrowVoucherRejected");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,
            LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(voucher)])),token);
        return new("LocalBlackCrowVoucherOpened");
    }

    // C1854 mode 2 没有传入券槽。普通遴选仅使用当前 C44 窗口的券，光影三条重抽仍走改造流程。
    internal static bool VoucherOpen(RouteContext context,byte list,ushort slot)
        =>context.Session.Snapshot.Get<LocalBlackCrowVoucherWindow>()?.Voucher!=null
            &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
            &&LocalItemRules.All(assets).Any(i=>i.Location==list&&i.Slot==slot&&i.Attributes.ChangeAbility is >0 and <=255);

    internal static ValueTask<RouteResult> RedeemAsync(WirePacket packet,RouteContext context,byte list,ushort slot,uint item,CancellationToken token)
    {
        var voucher=context.Session.Snapshot.Get<LocalBlackCrowVoucherWindow>()!.Voucher!;
        var command=new LocalEquipmentCraftCommand(packet.Sequence,LocalEquipmentCraftMethod.BlackCrowSelect,list,slot,item,
            MaterialSlot:checked((short)voucher.Slot),Selection:byte.MaxValue);
        return ApplyAsync(command,packet,context,token);
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try{command=Read(packet.Opcode,packet.Sequence,packet.Body);}
            catch(ProtocolException e){return await RejectAsync(packet,context,e.Message,token);}
            return await ApplyAsync(command,packet,context,token);
        }
    }

    private static async ValueTask<RouteResult> ApplyAsync(LocalEquipmentCraftCommand command,WirePacket packet,RouteContext context,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(command,token);
        if(effect.Outcome is not LocalEquipmentCraftOutcome outcome||outcome.LeaseLost)
            throw new ProtocolException("Black Crow tool owner retired");
        if(outcome.Result==null||outcome.Assets is not {} assets||outcome.BeforeAssets is not {} before)
            return await RejectAsync(packet,context,outcome.Reason,token);
        var bag=LocalItemRules.All(before).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
        var now=LocalItemRules.All(assets).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
        var changed=now.Values.Where(i=>!bag.TryGetValue(i.Slot,out var old)||!LocalItemRules.Same(old,i))
            .Select(LocalAssetsModule.ItemView).ToArray();
        await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(before.Gold==assets.Gold?null:checked((uint)assets.Gold),
            changed,bag.Keys.Except(now.Keys).ToArray()));
        var worn=assets.Worn.Where(i=>!before.Worn.Any(old=>LocalItemRules.Same(old,i))).OrderBy(i=>i.Slot).ToArray();
        foreach(var item in worn)await Send(0,14,LocalAssetsPackets.OrdinaryWornUpdate(item.Slot,LocalAssetsModule.ItemView(item)));
        if(worn.Length>0)await Send(0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true));
        await Send(1,packet.Opcode,packet.Opcode==1854
            ?new PacketWriter(9).U8(1).U32(outcome.Result.NewLevel).I32(2).Bytes():[1,0,0,0,0]);
        return new("LocalBlackCrowToolsApplied");

        ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
    }

    private static async ValueTask<RouteResult> RejectAsync(WirePacket packet,RouteContext context,string? reason,CancellationToken token)
    {
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
            packet.Opcode==1854?LocalEquipmentCraftPackets.Rejected(19):[1,19,0,0,0]),token);
        return new("LocalBlackCrowToolsRejected",reason);
    }
}

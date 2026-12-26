using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBlackCrowRemodelModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{1854,1855,1856})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Read(op,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler());
        }
    }

    internal static LocalBlackCrowRemodelCommand Read(ushort op,ushort sequence,ReadOnlySpan<byte> body)
    {
        int size=op switch {1854=>11,1855=>6,1856=>15,_=>throw new ProtocolException("Invalid Black Crow opcode")};
        if(body.Length<size||body.Length>16||body[size..].ContainsAnyExcept((byte)0))
            throw new ProtocolException("Invalid Black Crow selection request");
        var reader=new PacketReader(body);
        byte list=op==1854?reader.U8():(byte)3;
        ushort slot=reader.U16();
        uint item=reader.U32();
        if(op==1855)return new(sequence,slot,item,byte.MaxValue);
        if(op==1856)
        {
            if(body[6]!=0||body[8]!=0||body[9]!=1||body[14]>1)
                throw new ProtocolException("Invalid Black Crow light upgrade");
            return new(sequence,slot,item,LocalEquipmentCraftRules.BlackCrowLightUpgrade,0,body[7],
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body[10..]));
        }
        uint mode=reader.U32();
        if(mode>2||list!=3&&(mode!=2||list!=0))throw new ProtocolException("Unsupported Black Crow selection mode");
        return new(sequence,slot,item,(byte)mode,list);
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalBlackCrowRemodelCommand request;
            try{request=Read(packet.Opcode,packet.Sequence,packet.Body);}
            catch(ProtocolException ex){return await Reject(ex.Message);}
            if(packet.Opcode==1854&&request.Mode==2&&LocalBlackCrowToolsModule.VoucherOpen(context,request.List,request.Slot))
                return await LocalBlackCrowToolsModule.RedeemAsync(packet,context,request.List,request.Slot,request.Item,token);
            var effect=await context.Session.SubmitAsync(request,token);
            if(effect.Outcome is not LocalBlackCrowRemodelOutcome result)throw new ProtocolException("Missing Black Crow result");
            if(result.Error=="Lease")throw new ProtocolException("Black Crow selection owner retired");
            if(result.Assets is not {} assets||result.Before is not {} before)return await Reject(result.Error);
            byte[] ack=packet.Opcode switch
            {
                1854=>new PacketWriter(9).U8(1).U32(result.Option).I32(request.Mode).Bytes(),
                1856=>new PacketWriter(7).U8(1).U16(request.Slot).U32(request.Output).Bytes(),
                _=>[1]
            };
            // 光影升级窗口在成功回调中先核对包内目标模板，因此先推送背包变化。
            bool light=request.Mode is 2 or LocalEquipmentCraftRules.BlackCrowLightUpgrade;
            if(!light)await Send(1,packet.Opcode,ack);
            if(packet.Opcode!=1855)
            {
                var bag=LocalItemRules.All(before).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
                var now=LocalItemRules.All(assets).Where(i=>i.Location==0).ToDictionary(i=>i.Slot);
                var changed=now.Values.Where(i=>!bag.TryGetValue(i.Slot,out var old)||!LocalItemRules.Same(i,old)
                    ||light&&request.List==0&&i.Slot==request.Slot).Select(LocalAssetsModule.ItemView).ToArray();
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),changed,bag.Keys.Except(now.Keys).ToArray()));
            }
            if(request.Mode!=0&&request.List==3)
            {
                var item=assets.Worn.Single(i=>i.Slot==request.Slot);
                await Send(0,14,LocalAssetsPackets.OrdinaryWornUpdate(item.Slot,LocalAssetsModule.ItemView(item)));
                await Send(0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(result.Account.Selected!),true));
            }
            if(light)await Send(1,packet.Opcode,ack);
            return new("LocalBlackCrowRemodelApplied");

            async ValueTask<RouteResult> Reject(string? reason)
            {
                await Send(1,packet.Opcode,LocalEquipmentCraftPackets.Rejected(19));
                return new("LocalBlackCrowRemodelRejected",reason);
            }
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
        }
    }
}

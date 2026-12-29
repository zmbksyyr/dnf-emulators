using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalVendingModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? notices=null)
    {
        BodyProbes.Register(LocalVendingPackets.Opcode,new ParseBodyProbe(body=>LocalVendingPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalVendingPackets.Opcode),new Handler(notices));
    }
    private sealed class Handler(LocalGmOperatorService? notices):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            (uint Machine,ushort Slot) request;
            try{request=LocalVendingPackets.Read(packet.Body);}
            catch(ProtocolException ex)
            {
                await Send(1,packet.Opcode,LocalEntryPackets.Failure(20));
                return new("LocalVendingRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(new LocalVendingCommand(packet.Sequence,request.Machine,request.Slot),token);
            var result=effect.Outcome as LocalVendingOutcome??throw new ProtocolException("Vending outcome missing");
            if(result.Result==LocalVendingStatus.LeaseLost)throw new ProtocolException("Vending owner retired");
            if(result.Prize is {} prize)
            {
                var assets=result.Assets!;
                var rows=result.Changed.Select(LocalAssetsModule.ItemView).ToList();
                uint? coin=prize.Item==1?checked((uint)assets.Coin):null;
                await Send(1,packet.Opcode,LocalVendingPackets.Granted(request.Slot,result.Left,prize.Item,prize.Count,rows,coin));
                var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
                if(result.Left>0)rows.Add(LocalAssetsModule.ItemView(source!));
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,rows,source is null?[request.Slot]:[],coin));
                if(prize.Broadcast&&notices is not null)
                    await notices.BroadcastNativeNoticeAsync(result.Account,
                        LocalGiftNoticePackets.VendingMachine(result.Account.Selected!.Id,prize.Item,prize.Count),true,token);
            }
            else
            {
                await Send(1,packet.Opcode,LocalEntryPackets.Failure(20));
                if(result.Result==LocalVendingStatus.Replay&&result.Assets is {} current)await Send(0,13,LocalAssetsModule.BagPacket(current));
                if(result.Reason is {} info)await Send(0,LocalServerNoticePackets.Opcode,
                    LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(info)));
            }
            await context.RecordResultAsync("LocalVending"+result.Result,
                $"Machine={request.Machine} Slot={request.Slot} Item={result.Prize?.Item} Count={result.Prize?.Count} {result.Reason}");
            return new("LocalVending"+result.Result,result.Reason);
        }
    }
}

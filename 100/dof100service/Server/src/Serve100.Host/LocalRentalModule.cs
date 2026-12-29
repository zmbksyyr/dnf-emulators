using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>网吧武器租赁（C485）。</summary>
public static class LocalRentalModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalRentalCatalog catalog,Action<uint> prepare)
        =>inner.Append(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,485),new Handler(catalog,prepare)));

    private sealed class Handler(ILocalRentalCatalog catalog,Action<uint> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            byte job=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Job??byte.MaxValue;
            var done=new LocalRentalOutcome("请选择一把网吧武器。");
            if(packet.Body is [1,1,0,var choice])
            {
                var weapons=catalog.Weapons(job);
                if(choice<weapons.Length)prepare(weapons[choice].Item);
                done=(await context.Session.SubmitAsync(new LocalRentalCommand(choice),token)).Outcome as LocalRentalOutcome
                    ??throw new ProtocolException("Rental owner omitted its result");
            }
            if(done.Assets is not {} assets)
            {
                await Send(1,485,LocalEntryPackets.Failure(1));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("网吧武器 · "+LocalUseItemRules.Notice(done.Reason)));
                return new("LocalRentalRejected",done.Reason);
            }
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await Send(1,485,[1,0]);
            await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("网吧武器已放入装备栏，下次早 6 点回收。换租将收回原租赁武器。"));
            LocalItemGainNoticeModule.Settle(context.Session);
            return new("LocalRentalSaved");
        }
    }
}

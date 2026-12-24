using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>史诗祈愿的保存和重新下发；登录时的首份清单由 NativeFinishedModule.PushBody 投影。</summary>
public static class LocalEpicWishModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        BodyProbes.Register(LocalEpicWishPackets.UpdateOpcode,new ParseBodyProbe(body=>LocalEpicWishPackets.ReadUpdate(body)));
        return routes.Append(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalEpicWishPackets.UpdateOpcode),new Handler()));
    }
    public static byte[] List(LocalCharacter? character)
    {
        var saved=character?.Gameplay.EpicWishes??LocalEpicWishes.Empty;
        return LocalEpicWishPackets.List(saved.Items(0),saved.Items(1));
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var (list,items)=LocalEpicWishPackets.ReadUpdate(packet.Body);
            var response=await context.Session.SubmitAsync(new LocalEpicWishCommand(list,items.ToImmutableArray()),token);
            var outcome=response.Outcome as LocalGameplayOutcome??throw new ProtocolException("Epic wish omitted its owner outcome");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Epic wish owner is retired");
            bool saved=outcome.Result is LocalGameplayStatus.Accepted or LocalGameplayStatus.Unchanged;
            // 客户端保存后不会自己更新手里的清单，要先发 N1280，再用应答弹出结果。
            await Send(0,LocalEpicWishPackets.ListOpcode,List(outcome.Account.Selected));
            await Send(1,LocalEpicWishPackets.UpdateOpcode,LocalEpicWishPackets.Result(saved));
            await context.RecordResultAsync("LocalEpicWish"+outcome.Result,$"list={list} items={string.Join(',',items)} {outcome.Reason}");
            return new("LocalEpicWish"+outcome.Result,outcome.Reason);
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
        }
    }
}

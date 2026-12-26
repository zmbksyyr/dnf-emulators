using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFateExchangeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        // 原生 707 线上按加密块补齐；4B NPC 体与 8B 零尾体都由同一解析器判定真实长度。
        BodyProbes.Register(707,new ParseBodyProbe(body=>LocalFateExchangePackets.ReadCounts707(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,707),new Handler());
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> TradingRoutes()
    {
        BodyProbes.Register(885,new ParseBodyProbe(body=>LocalCommercePackets.ReadTradingNpc(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,885),new TradingHandler());
    }

    private sealed class TradingHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            uint npc=packet.Body.Length==4?LocalCommercePackets.ReadTradingNpc(packet.Body):0;
            var effect=await context.Session.SubmitAsync(new LocalFateExchangeQueryCommand(npc,Trading:true),token);
            bool visible=effect.Outcome is LocalFateExchangeQueryOutcome {Result:LocalFateExchangeQueryStatus.Projected};
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,885,packet.Sequence,
                visible?LocalCommercePackets.TradingMenu(npc):LocalCommercePackets.Rejected(2)),token);
            return new(visible?"LocalTradingMenu":"LocalTradingRejected",$"npc={npc}");
        }
    }

    // Shared by pure C707 queries and the committed purchase-count refresh.
    public static byte[] CountsBody(IReadOnlyList<LocalFateExchangeCount> counts)
    {
        if(counts is null || counts is ImmutableArray<LocalFateExchangeCount> {IsDefault:true}
            || counts.Count>LocalFateExchangePackets.MaximumNpcProducts
            || counts.Any(row=>row is null))
            throw new ProtocolException("Activity purchase-count projection contains unsupported products");
        return LocalFateExchangePackets.NpcCounts707(counts.Select(row=>(row.Group,row.Product,row.Purchased)).ToArray());
    }

    private sealed class Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalFateExchangeCountsRequest request;
            try{request=LocalFateExchangePackets.ReadCounts707(packet.Body);}
            catch(ProtocolException ex)
            {
                await context.RecordResultAsync("LocalFateExchangeRejected",JsonSerializer.Serialize(new
                    {Opcode=707,Reason=ex.Message,BodyLength=packet.Body.Length,ClientUI="NOT_OBSERVED"}));
                await Reply(LocalFateExchangePackets.Failure707());
                return new("LocalFateExchangeRejected",ex.Message);
            }
            // Every U32 value, including FFFFFFFF, reaches the Game owner for
            // the scoped business decision. A legal shape is not authorization.
            var effect=await context.Session.SubmitAsync(new LocalFateExchangeQueryCommand(request.Npc),token);
            var outcome=effect.Outcome as LocalFateExchangeQueryOutcome
                ??throw new ProtocolException("Activity purchase-count owner omitted its result");
            await context.RecordResultAsync("LocalFateExchange"+outcome.Result,JsonSerializer.Serialize(new
            {
                Opcode=707,request.Npc,Shape=request.Shape.ToString(),BodyLength=request.CompleteBody.Length,
                outcome.Result,outcome.Reason,Character=outcome.Account.Selected?.Id,
                AccountRevision=outcome.Account.AssetRevision,ClientUI="NOT_OBSERVED"
            }));
            if(outcome.Result==LocalFateExchangeQueryStatus.LeaseLost)
                throw new ProtocolException("Activity exchange account owner is retired");
            var body=outcome.Result switch
            {
                LocalFateExchangeQueryStatus.Projected=>CountsBody(outcome.Counts),
                LocalFateExchangeQueryStatus.Rejected or LocalFateExchangeQueryStatus.PersistenceFailure
                    =>LocalFateExchangePackets.Failure707(outcome.Error),
                _=>throw new ProtocolException("Unsupported activity purchase-count outcome")
            };
            // 客户端在 C707 回调时读取 45 页余额。44 页是命运收藏和佣兵红宝石，不能拿来覆盖账号材料。
            if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&outcome is {Result:LocalFateExchangeQueryStatus.Projected,Assets:{} assets})
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalAssetsModule.CommonInventoryPacket(assets)),token);
            await Reply(body);
            return new("LocalFateExchange"+outcome.Result,outcome.Reason);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                1,707,packet.Sequence,body),token);
        }
    }
}

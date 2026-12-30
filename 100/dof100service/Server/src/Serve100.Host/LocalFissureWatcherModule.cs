using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFissureWatcherModule
{
    public static byte[] State(LocalFissureWatcherState state,byte level)
        =>LocalFissureWatcherPackets.State(LocalFissureWatcherRules.Missions.Select(row=>((byte)row.Id,
            state.Progress.GetValueOrDefault(row.Id),LocalFissureWatcherRules.Claimable(state,row,level),state.Claimed.Contains(row.Id))).ToArray());

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        // 请求末尾全是零，不注册探针会被当作补齐裁掉。
        BodyProbes.Register(LocalFissureWatcherPackets.ClaimOpcode,new ParseBodyProbe(body=>LocalFissureWatcherPackets.ReadClaim(body)));
        foreach(var route in routes)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalFissureWatcherPackets.ClaimOpcode),new ClaimHandler());
    }

    public static async Task<byte[]> Bootstrap(GameSession session,byte[] template,CancellationToken token)
    {
        try
        {
            return (await session.SubmitAsync(new LocalFissureWatcherQuery(),token)).Outcome
                is LocalFissureWatcherOutcome {Result:LocalFissureWatcherStatus.Unchanged} outcome?State(outcome.State,outcome.Account.Selected!.Level):template;
        }
        catch(NotSupportedException){return template;}
    }

    private sealed class ClaimHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte mission=LocalFissureWatcherPackets.ReadClaim(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalFissureWatcherCommand(mission),token);
            var outcome=result.Outcome as LocalFissureWatcherOutcome
                ??throw new ProtocolException("Event 143 claim owner omitted its outcome");
            await context.RecordResultAsync("LocalFissureWatcher"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Mission=mission,Character=outcome.Account.Selected?.Id,ClientUI="NOT_OBSERVED"}));
            if(outcome is {Result:LocalFissureWatcherStatus.Changed,BeforeAssets:{} before,Assets:{} after})
            {
                var reward=LocalFissureWatcherRules.Missions[mission-1];
                // 抓包顺序：应答、背包行、状态。
                await Send(1,LocalFissureWatcherPackets.ClaimOpcode,LocalFissureWatcherPackets.Claimed(reward.Item,reward.Count));
                foreach(var (opcode,body) in LocalActivityNotices.Rewards(before,after))await Send(0,opcode,body);
            }
            // 没有抓到领取失败的应答，失败时只回当前状态。
            if(outcome.State.Version.Length!=0)await Send(0,LocalFissureWatcherPackets.StateOpcode,State(outcome.State,outcome.Account.Selected!.Level));
            return new("LocalFissureWatcher"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort opcode,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}

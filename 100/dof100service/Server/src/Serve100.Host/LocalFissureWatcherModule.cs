using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// EV143 "裂缝注视者快车道". The 72-byte N538 snapshot has seven ten-byte rows
// after its two-byte header. The login capture starts with the daily-login row
// claimable; the successful claim clears that flag and marks the row claimed.
public static class LocalFissureWatcherModule
{
    private const string ClaimableHex=
        "070101000000010000000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";
    private const string ClaimedHex=
        "070101000000000100000002000000000000000000030000000000000000000400000000000000000005000000000000000000060000000000000000000700000000000000000000";
    public static byte[] DailyLoginState(bool claimed)=>Convert.FromHexString(claimed?ClaimedHex:ClaimableHex);

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        // The captured claim body ends in seven zero bytes, so the transport
        // needs the parser to keep all sixteen bytes instead of trimming them.
        BodyProbes.Register(LocalFissureWatcherPackets.ClaimOpcode,
            new ParseBodyProbe(body=>LocalFissureWatcherPackets.ReadDailyLoginClaim(body)));
        foreach(var route in routes)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalFissureWatcherPackets.ClaimOpcode),new ClaimHandler());
    }

    // Native N14 delta for the ordinary-bag rows that the claim changed. The
    // captured notification contains only the granted ticket row (absolute
    // count) and no wallet rows.
    public static byte[] RewardNotice(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var previous=LocalItemRules.All(before).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
        var changed=LocalItemRules.All(after).Where(row=>row.Location==0)
            .Where(row=>!previous.TryGetValue(row.Slot,out var prior)||!LocalItemRules.Same(prior,row))
            .OrderBy(row=>row.Slot).Select(LocalAssetsModule.ItemView).ToArray();
        if(changed.Length==0)throw new ProtocolException("Event 143 claim omitted its granted ordinary item");
        return LocalAssetsPackets.OrdinaryBagUpdate(null,changed);
    }

    private sealed class ClaimHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalFissureWatcherPackets.ReadDailyLoginClaim(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalFissureWatcherCommand(packet.Body.ToArray()),token);
            var outcome=result.Outcome as LocalFissureWatcherOutcome
                ??throw new ProtocolException("Event 143 claim owner omitted its outcome");
            await context.RecordResultAsync("LocalFissureWatcher"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                    Template=LocalFissureWatcherRules.DailyLoginTemplate,Count=LocalFissureWatcherRules.DailyLoginCount,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalFissureWatcherStatus.Changed)
            {
                if(outcome.BeforeAssets is not {} before||outcome.Assets is not {} after)
                    throw new ProtocolException("Event 143 claim omitted its committed assets");
                // Captured success order: S1/614, N14 bag row, N538 state.
                await Send(1,LocalFissureWatcherPackets.ClaimOpcode,
                    LocalFissureWatcherPackets.DailyLoginClaimed(LocalFissureWatcherRules.DailyLoginTemplate,LocalFissureWatcherRules.DailyLoginCount));
                await Send(0,14,RewardNotice(before,after));
                await Send(0,LocalFissureWatcherPackets.DailyLoginStateOpcode,DailyLoginState(true));
            }
            else if(outcome.Account.Selected is not null&&outcome.Assets is {} current&&current.Current(outcome.Account))
            {
                // Replays and unsupported business states must not resend the
                // reward-bearing ACK or the bag gain row. Return only the
                // persisted state snapshot; no failed claim reply was captured.
                await Send(0,LocalFissureWatcherPackets.DailyLoginStateOpcode,
                    DailyLoginState(LocalFissureWatcherRules.DailyLoginClaimed(current)));
            }
            return new("LocalFissureWatcher"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort opcode,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}

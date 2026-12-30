using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// EV115 "燃烧疲劳" town bottom HUD checkbox. The captured enable exchange is
// C1/554 8B 01 00...00 -> S1/554 the same 8 bytes -> S0/476 16B with byte2=01.
// S554 acknowledges success for either direction. N476 carries the actual setting.
public static class LocalBurningFatigueModule
{
    public const ushort RequestOpcode=554,StateOpcode=476;
    public const string OpenRequestHex="0100000000000000",EnabledStateHex="00000100000000000000000000000000";
    public static byte[] Acknowledge()=>Convert.FromHexString(OpenRequestHex);
    public static byte[] State(bool enabled)=>enabled?Convert.FromHexString(EnabledStateHex):new byte[16];

    // Projection for the login bootstrap. Persisted receipts are read through
    // the existing asset owner when the in-session snapshot is absent or stale.
    public static async ValueTask<byte[]> ProjectAsync(GameSession session,CancellationToken token)
    {
        var snapshot=session.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        var assets=snapshot.Get<LocalAssetsSnapshot>();
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,session.Id)
            ||!LocalFestivalCalendar.Active(115)||!LocalBurningFatigueRules.AllowedTown(character))return State(false);
        if(assets is null||!assets.Current(account))
        {
            try
            {
                var read=await session.SubmitAsync(new LocalAssetsReadCommand(),token);
                if(read.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} projected})assets=projected;
            }
            catch(NotSupportedException){}
        }
        return State(LocalBurningFatigueRules.IsEnabled(assets));
    }

    public sealed class ToggleHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!LocalBurningFatigueRules.IsToggleRequest(packet.Body))
            {
                await context.RecordResultAsync("LocalBurningFatigueInvalid",System.Text.Json.JsonSerializer.Serialize(new
                    {Length=packet.Body.Length,Reason="Unsupported burning-fatigue payload",ClientUI="NOT_OBSERVED"}));
                return new("LocalBurningFatigueInvalid","Unsupported burning-fatigue payload");
            }
            var result=await context.Session.SubmitAsync(new LocalBurningFatigueCommand(packet.Body),token);
            var outcome=result.Outcome as LocalBurningFatigueOutcome
                ??throw new ProtocolException("Burning fatigue owner omitted its outcome");
            await context.RecordResultAsync("LocalBurningFatigue"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,outcome.Enabled,Character=outcome.Account.Selected?.Id,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result is LocalBurningFatigueStatus.Changed or LocalBurningFatigueStatus.Replay)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,RequestOpcode,
                    packet.Sequence,Acknowledge()),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,StateOpcode,
                    packet.Sequence,State(outcome.Enabled)),token);
                // N86/21 只回扣款本人。当前免费开启不会产生额外聊天行。
                if(outcome is {Apply:true,Result:LocalBurningFatigueStatus.Changed,ChargedGold:>0 and <=ushort.MaxValue})
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,86,0,
                        LocalEventNoticePackets.BurningFatigue((ushort)outcome.ChargedGold)),token);
            }
            return new("LocalBurningFatigue"+outcome.Result,outcome.Reason);
        }
    }
}

using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

internal static class LocalSupportGiftModule
{
    private static byte[] Notice(byte[] source,LocalSupportState? state)
        =>LocalSupportGuidePackets.Welcome(source,state?.Eligible(DateTimeOffset.UtcNow.ToUnixTimeSeconds())==true,
            state?.Claimed==true,state?.Expires??0,state?.Tutorial==true);

    internal static async ValueTask<byte[]> Bootstrap(GameSession session,byte[] source,CancellationToken token)
    {
        if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is null)return Notice(source,null);
        var result=await session.SubmitAsync(new LocalSupportCommand(false),token);
        return Notice(source,(result.Outcome as LocalSupportOutcome)?.State);
    }

    internal static async ValueTask<RouteResult> Claim(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalSupportCommand(true),token);
        var outcome=result.Outcome as LocalSupportOutcome;
        if(outcome is not {Status:"Claimed",Assets:{} assets,State:{} state})
        {
            await Send(1,packet.Opcode,LocalSupportGuidePackets.Reply(false));
            if(outcome?.State is {Claimed:true} claimed)await Refresh(claimed);
            return new("LocalSupportGiftRejected",outcome?.Status);
        }
        var added=LocalAssetsPackets.OrdinaryBagUpdate(null,outcome.Rewards.Select(LocalAssetsModule.ItemView).ToArray());
        await Send(1,packet.Opcode,LocalSupportGuidePackets.Reply(true));
        await Send(0,14,added);
        await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
        await Send(0,13,LocalFateModule.CollectionPacket(assets));
        await Refresh(state);
        return new("LocalSupportGiftClaimed");

        ValueTask Refresh(LocalSupportState current)=>Send(0,LocalSupportGuidePackets.WelcomeNotice,
            Notice(NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==LocalSupportGuidePackets.WelcomeNotice).Body,current));
        ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
    }
}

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

    /// <summary>
    /// N1811 回归活动签到状态（成品服 20261222-012611 #115/#178/#184，34 个 I32）：
    /// [0] 活动开启 | [1] 活动欢迎礼 2=已领 | [2..15] 签到第 1..14 天 0=未到 1=可领 2=已领 |
    /// [16..29] 推荐地下城第 1..14 档（每 10 次一档）同上 | [30] 可领签到天数 | [31] 当日活动币 | [32] 推荐地下城次数 | [33] 0。
    /// </summary>
    internal static byte[] AttendancePacket(LocalSupportState? state,long now)
    {
        var body=new byte[136];
        void Put(int index,int value)=>System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(index*4),value);
        if(state is not {Attendance:{} a}||!state.ReturnEvent(now))return body;
        Put(0,1);
        Put(1,a.WelcomeClaimed?2:0);
        for(int day=1;day<=LocalReturnAttendance.MaxDays;day++)Put(1+day,a.IsClaimed(day)?2:day<=a.Days?1:0);
        for(int tier=1;tier<=LocalReturnAttendance.MaxDays;tier++)Put(15+tier,tier<=a.DungeonClaimed?2:a.DungeonClears>=tier*LocalReturnAttendance.ClearsPerTier?1:0);
        Put(30,a.Claimable);
        Put(31,a.CoinsEarned);
        Put(32,a.DungeonClears);
        return body;
    }

    /// <summary>活动期内返回 N1811 包体并计入当天签到；不在活动期或没有签到奖励表时返回 null（不发）。</summary>
    internal static async ValueTask<byte[]?> AttendanceBootstrap(GameSession session,CancellationToken token)
    {
        if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is null)return null;
        var result=await session.SubmitAsync(new LocalSupportCommand(false,Attendance:true),token);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return result.Outcome is LocalSupportOutcome {Status:"Projected",State:{Attendance:not null} state}&&state.Active(now)
            ?AttendancePacket(state,now):null;
    }

    /// <summary>C1759 领取签到（成品服 #174..#184）：S1759 01 + N14 新道具 + N13 共享背包 + N1811。包体两次相同，按最早一天未领发放。</summary>
    internal static async ValueTask<RouteResult> ClaimAttendance(WirePacket packet,RouteContext context,CancellationToken token)
    {
        // CN100 C1759 共 32 字节。第 13 字节区分欢迎礼、签到、推荐图，档次由已保存进度决定。
        if(packet.Body.Length!=32||packet.Body[13] is not (1 or 2 or 4))
        {
            await Send(1,packet.Opcode,LocalNativeGapModule.Failure(7));
            return new("LocalReturnAttendanceRejected","Action");
        }
        var result=await context.Session.SubmitAsync(new LocalSupportCommand(true,Event:(LocalReturnClaim)packet.Body[13]),token);
        var outcome=result.Outcome as LocalSupportOutcome;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(outcome is not {Status:"Claimed",Assets:{} assets,State:{} state})
        {
            await Send(1,packet.Opcode,LocalNativeGapModule.Failure(7));
            if(outcome?.State is {} current)await Send(0,1811,AttendancePacket(current,now));
            return new("LocalReturnAttendanceRejected",outcome?.Status);
        }
        var body=new byte[16];body[0]=1;
        await Send(1,packet.Opcode,body);
        await Send(0,14,LocalAssetsPackets.OrdinaryBagUpdate(null,outcome.Rewards.Select(LocalAssetsModule.ItemView).ToArray()));
        await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
        await Send(0,1811,AttendancePacket(state,now));
        return new("LocalReturnAttendanceClaimed",$"next={state.Attendance?.NextClaim}");

        ValueTask Send(byte cls,ushort op,byte[] payload)=>context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient,cls,op,packet.Sequence,payload),token);
    }

    /// <summary>C1758 动作 13（成品服 20261222-012611 #170..#172）：引导已看过，S1758 01 + N1807 第 16 字节置 1。</summary>
    internal static async ValueTask<RouteResult> CompleteTutorial(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalSupportCommand(false,Tutorial:true),token);
        var outcome=result.Outcome as LocalSupportOutcome;
        bool saved=outcome is {Status:"TutorialCompleted",State:not null};
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
            LocalSupportGuidePackets.Reply(saved)),token);
        if(!saved)return new("LocalSupportTutorialRejected",outcome?.Status);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalSupportGuidePackets.WelcomeNotice,packet.Sequence,
            Notice(NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==LocalSupportGuidePackets.WelcomeNotice).Body,outcome!.State)),token);
        return new("LocalSupportTutorialCompleted");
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

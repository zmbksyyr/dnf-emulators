using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

// 活动 2585 的 C1873 请求和 0/2035 状态页。
public static class LocalWiseDnfLifeModule
{
    // 解密后按 8 字节对齐的长度；字段在 13 字节头之后：动作、参数一、参数二，各 I32。
    public const int RequestLength=32,StateLength=376;
    public static LocalWiseDnfLifeRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<25)return new(LocalWiseDnfLifeAction.Refresh,0,0);
        int action=BinaryPrimitives.ReadInt32LittleEndian(body[13..]);
        return new(action is >=1 and <=6?(LocalWiseDnfLifeAction)action:LocalWiseDnfLifeAction.Refresh,
            BinaryPrimitives.ReadInt32LittleEndian(body[17..]),BinaryPrimitives.ReadInt32LittleEndian(body[21..]));
    }
    public static byte[] State(LocalWiseDnfLifeState state,uint now)
    {
        var body=new byte[StateLength];
        void I32(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at),value);
        body[0]=state.Level;I32(1,state.Experience);
        for(int i=0;i<LocalWiseDnfLifeRules.MaximumLevel;i++)body[5+i]=(byte)(state.Gifts>>i&1);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(105),now);
        I32(109,state.WeeklyExperience);
        foreach(var (id,mission) in state.Missions){I32(113+8*id,mission.Progress);I32(117+8*id,mission.Claimed);}
        I32(357,state.GuideFlags);
        state.BuffCounts.CopyTo(body.AsSpan(361));
        body[368]=state.ActiveBuff;I32(369,state.SelectedSet);
        return body;
    }
    public static async Task<byte[]> Bootstrap(GameSession session,byte[] template,uint now,CancellationToken token)
        =>await Submit(session,new(LocalWiseDnfLifeAction.Refresh,0,0),token) is {Reason:null} outcome
            ?State(outcome.State,now):NativeEventClock.Project(2035,template,now);
    public static async Task<RouteResult> HandleAsync(WirePacket packet,RouteContext context,byte[] accepted,CancellationToken token)
    {
        var request=Read(packet.Body);
        if(!LocalFestivalCalendar.Active(2585))
        {
            bool query=request.Action==LocalWiseDnfLifeAction.Refresh;
            await Send(1,1873,query?accepted:[0,1,0,0,0,0,0,0]);
            return new(query?"NativeLoginQueryAccepted":"NativeLoginQueryRejected","event=2585 closed");
        }
        var outcome=await Submit(context.Session,request,token);
        bool rejected=outcome is {Result:LocalWiseDnfLifeStatus.Rejected};
        await Send(1,1873,rejected?[0,1,0,0,0,0,0,0]:accepted);
        if(rejected&&request.Action==LocalWiseDnfLifeAction.SelectBuff&&request.First is >0 and <=LocalWiseDnfLifeRules.Buffs)
            await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                (request.First==LocalWiseDnfLifeRules.SetBuff?"“获得指定套装”增益次数不足，套装选择已保存。":"该增益次数不足。")
                +$"在畅玩探索领取第 {string.Join('、',LocalWiseDnfLifeRules.BuffLevels(request.First))} 级奖励各得 1 次。"));
        if(outcome is {BeforeAssets:{} before,Assets:{} after})
            foreach(var (opcode,body) in LocalActivityNotices.Rewards(before,after))await Send(0,opcode,body);
        if(outcome?.State.Version.Length>0)
            await Send(0,2035,State(outcome.State,checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
        return new(rejected?"NativeLoginQueryRejected":"NativeLoginQueryAccepted",$"op=1873; action={request.Action}; {outcome?.Reason}");
        ValueTask Send(byte cls,ushort opcode,byte[] body)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
    }
    /// <summary>进图扣了增益次数后，把剩余次数刷给客户端。</summary>
    public static async ValueTask ProjectAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(LocalFestivalCalendar.Active(2585)&&await Submit(context.Session,new(LocalWiseDnfLifeAction.Refresh,0,0),token) is {Reason:null} outcome)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2035,sequence,
                State(outcome.State,checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()))),token);
    }
    // 没有接活动存档的宿主（旧测试）不认识该命令。
    private static async Task<LocalWiseDnfLifeOutcome?> Submit(GameSession session,LocalWiseDnfLifeRequest request,CancellationToken token)
    {
        try{return (await session.SubmitAsync(new LocalWiseDnfLifeCommand(request),token)).Outcome as LocalWiseDnfLifeOutcome;}
        catch(NotSupportedException){return null;}
    }
}

public static class LocalActivityNotices
{
    /// <summary>活动奖励的物品通知：账号通用栏发 N13 整表，普通背包发 N14 变动行。</summary>
    public static IEnumerable<(ushort Opcode,byte[] Body)> Rewards(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        var previous=LocalItemRules.All(before).ToDictionary(row=>(row.Location,row.Slot));
        var changed=LocalItemRules.All(after).Where(row=>!previous.TryGetValue((row.Location,row.Slot),out var old)||!LocalItemRules.Same(old,row)).ToArray();
        if(changed.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))yield return (13,LocalAssetsModule.CommonInventoryPacket(after));
        var bag=changed.Where(row=>row.Location==0).OrderBy(row=>row.Slot).Select(LocalAssetsModule.ItemView).ToArray();
        if(bag.Length!=0)yield return (14,LocalAssetsPackets.OrdinaryBagUpdate(null,bag));
    }
}

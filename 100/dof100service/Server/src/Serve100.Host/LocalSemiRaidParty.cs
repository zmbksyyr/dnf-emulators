using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 魔界、流放、黑鸦共用的多人规则：队长建队、开始、选图、进图，队员在自己的会话里跟着提交同一场次。
/// 每人的次数、疲劳、奖励各算各的；只有一个人时这里什么都不做，走原来的单人流程。
/// </summary>
internal static class LocalSemiRaidParty
{
    private const string LeaderOnly="组队中只有队长可以操作，请等待队长。";

    // Some C12 senders keep the generic party type or capacity. Resolve only
    // the matching channel and mode. A generic town party stays a town party.
    internal static LocalPartyCreateRequest NormalizeCreate(int channel,LocalPartyCreateRequest request)
    {
        if(request.Capacity is <1 or >4||request is {SemiRaidType:0,SemiRaidMode:0,Dungeon:0})return request;
        byte type=(channel,request.SemiRaidMode,request.Dungeon) switch
        {
            (LocalChannelCatalog.ExileId,0,0 or 100000377 or 100000490 or 100000379 or 100000380 or 100000381)=>7,
            (LocalChannelCatalog.ExileId,2,0 or >=100000382 and <=100000386)=>7,
            (LocalChannelCatalog.ExileId,6,0 or >=100002664 and <=100002668)=>7,
            (LocalChannelCatalog.EvildomWarId,0,0 or 5428 or >=5416 and <=5421)=>5,
            (LocalChannelCatalog.EvildomWarId,1,0 or 5428 or >=5422 and <=5427)=>5,
            (LocalChannelCatalog.EvildomWarId,2,0 or 5428 or >=5436 and <=5441)=>5,
            (LocalChannelCatalog.EvildomWarId,6,0 or 5428 or >=100002670 and <=100002675)=>5,
            (LocalChannelCatalog.BlackCrowId,0,0 or LocalBlackCrowRules.PartyDungeonId)=>8,
            (LocalChannelCatalog.BlackCrowId,2,0 or LocalBlackCrowRules.GuideDungeonId)=>8,
            (LocalChannelCatalog.BlackCrowId,5,0 or LocalBlackCrowRules.SquadDungeonId)=>8,
            (LocalChannelCatalog.BlackCrowId,6,0 or LocalBlackCrowRules.DungeonId)=>8,
            _=>0
        };
        if(type==0||request.SemiRaidType!=0&&request.SemiRaidType!=type&&!(type==8&&request.SemiRaidType==11))
            return request;
        return request with {SemiRaidType=type,Capacity=request.SemiRaidMode is 2 or 5 or 6?(byte)1:request.Capacity};
    }

    /// <summary>发送者是队员：提示一次并返回 true，由调用方回拒绝应答。</summary>
    public static async ValueTask<bool> MemberAsync(LocalPartyWorld? world,RouteContext context,WirePacket packet,CancellationToken token)
    {
        if(world is null||(await world.DungeonRoleAsync(context.Session,token)).Role!=PartyDungeonRole.Member)return false;
        await SayAsync(context,packet.Sequence,LeaderOnly,token);
        return true;
    }

    /// <summary>队长开始或进图前：队员都要在等候区，并通过各自的条件。返回 null 表示不能继续，已提示原因。</summary>
    public static async ValueTask<IReadOnlyList<(string Name,RouteContext Context)>?> ReadyAsync(LocalPartyWorld? world,RouteContext context,
        WirePacket packet,Func<GameSession,ValueTask<string?>>? check,CancellationToken token)
    {
        if(world is null)return [];
        var (mates,busy)=await world.MatesAsync(context.Session,token);
        if(busy is not null)
        {
            await SayAsync(context,packet.Sequence,$"队员 {busy} 还没有回到等候区，请稍后再试。",token);
            return null;
        }
        if(check is not null)
            foreach(var (name,mate) in mates)
            {
                if(await check(mate.Session) is not {} reason)continue;
                await SayAsync(context,packet.Sequence,$"队员 {name} "+reason switch
                {
                    "Level"=>"等级不够，无法开始。",
                    "Fatigue"=>"疲劳值不足，无法开始。",
                    "DailyLimit"=>"今天的挑战次数已用完。",
                    "WeeklyLimit"=>"本周的挑战次数已用完。",
                    _=>"当前状态无法开始，请回到等候区后再试。"
                },token);
                return null;
            }
        return mates;
    }

    /// <summary>C12 能否建队：队员不能把别人的队伍改成半团本。</summary>
    public static async ValueTask<bool> CanCreateAsync(LocalPartyWorld? world,RouteContext context,LocalPartyCreateRequest create,CancellationToken token)
        =>world is null||await world.CheckOrdinaryCreateAsync(context.Session,LocalPartySettings.SemiRaid(create),token)!=OrdinaryPartyCreateCheck.Reject;

    /// <summary>建队成功后登记到在线世界，别人才能受邀加入。返回 true 表示已由世界发过全队名册，不再发单人 N9。</summary>
    public static async ValueTask<bool> CreatedAsync(LocalPartyWorld? world,RouteContext context,LocalPartyCreateRequest create,ushort character,CancellationToken token)
        =>world is not null&&await world.ApplyOrdinaryCreateAsync(context.Session,LocalPartySettings.SemiRaid(create),character,token);

    /// <summary>通关回城：成品服随即发 N9 移除队伍。每个人在自己回城时离队，最后一人离开后队伍消失。</summary>
    public static async ValueTask DisbandAsync(LocalPartyWorld? world,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(world is not null&&await world.LeaveFinishedAsync(context.Session,sequence,token))return;
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character})return;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,9,sequence,
            LocalPartyPackets.Remove(character.Id,0,context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0)),token);
    }

    public static ValueTask SayAsync(RouteContext context,ushort sequence,string text,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,sequence,
            LocalServerNoticePackets.Announcement(text)),token);
}

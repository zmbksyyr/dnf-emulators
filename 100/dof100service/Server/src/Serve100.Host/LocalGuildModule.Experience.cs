using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    /// <summary>有公会且经验未满。</summary>
    public bool CanGainExperience(ushort actor)=>_registry.Of(actor) is {Experience:<LocalGuildExperienceRules.Maximum};

    /// <summary>给角色所在公会加经验，保存并推给在线成员；没有公会时不处理。</summary>
    public async Task AddExperienceAsync(ushort actor,uint amount,CancellationToken token)
    {
        if(!_membersOf.TryGetValue(actor,out var membership))return;
        await GmChangeAsync(membership.Id,guild=>{guild.AddExperience(amount,_clock.GetUtcNow());return 0;},token);
    }

    /// <summary>通关收益一次入账：公会经验、公会积分和本人的贡献度。</summary>
    public async Task ClearAsync(ushort actor,LocalGuildClearReward reward,CancellationToken token)
    {
        if(!_membersOf.TryGetValue(actor,out var membership))return;
        await GmChangeAsync(membership.Id,guild=>
        {
            // 排队期间可能已经退会。
            if(guild.Member(actor) is not {} member)return 0;
            var now=_clock.GetUtcNow();
            guild.AddExperience(reward.Experience,now);
            guild.GuildPoints=(uint)Math.Min(uint.MaxValue,(ulong)guild.GuildPoints+reward.Points);
            member.Contribute(reward.Contribution,now);
            return 0;
        },token);
    }
}

/// <summary>公会经验书：1200–1202 走 1/30，带 [increase guild exp fund] 的走 1/507。按背包槽位里的道具识别。</summary>
public static class LocalGuildBookModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalGuildService guilds)
        =>inner.Select(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:30 or 507}
            ?new(route.Key,new Handler(route.Value,guilds)):route);

    private sealed class Handler(IFrameHandler inner,LocalGuildService guilds):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=packet.Opcode==507?LocalQuestTicketPackets.Read(packet.Body):null;
            ushort slot=use?.Slot??LocalExperienceBookPackets.Read(packet.Body);
            var source=context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.FirstOrDefault(row=>row.Location==0&&row.Slot==slot);
            if(source is null||LocalGuildExperienceRules.Book(source.Template.TemplateId)==0)return await inner.HandleAsync(packet,context,token);
            var result=await context.Session.SubmitAsync(new LocalGuildBookCommand(packet.Sequence,slot),token);
            var outcome=(LocalGuildBookOutcome)result.Outcome!;
            bool used=outcome.Amount!=0;
            await Send(1,packet.Opcode,use is null
                ?used?LocalExperienceBookPackets.Accepted(slot,0):LocalExperienceBookPackets.Rejected()
                :used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use));
            if(used)
            {
                await Send(0,13,LocalAssetsModule.BagPacket(outcome.Assets!));
                await guilds.AddExperienceAsync(outcome.Account.Selected!.Id,outcome.Amount,token);
            }
            await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(used
                ?$"公会经验 +{outcome.Amount}":"无法使用公会经验书：需要已加入公会，且公会经验未满。"));
            string detail=$"item={source.Template.TemplateId}; slot={slot}; action={use?.Action}; amount={outcome.Amount}";
            await context.RecordResultAsync("LocalGuildBook"+outcome.Status,detail);
            return new("LocalGuildBook"+outcome.Status,detail);
            ValueTask Send(byte cls,ushort opcode,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}

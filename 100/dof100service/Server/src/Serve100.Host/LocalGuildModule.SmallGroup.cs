using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using P = Serve100.Protocol.LocalGuildPackets;
using Rules = Serve100.Game.LocalGuildSmallGroupRules;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    private volatile ImmutableDictionary<ushort,ImmutableHashSet<ushort>> _smallGroupOf=ImmutableDictionary<ushort,ImmutableHashSet<ushort>>.Empty;
    private static P.SmallGroupRow GroupRow(LocalGuild guild,LocalGuildSmallGroup g)
        =>new(g.Id,Rules.MemberLimit,g.Private,g.Name,g.Text,guild.Member(g.Leader)!.Name,g.Leader);
    private static P.SmallGroupRow[] GroupRows(LocalGuild guild)=>guild.SmallGroups.Select(g=>GroupRow(guild,g)).ToArray();
    private static (ushort Opcode,byte[] Body)[] GroupLists(LocalGuild guild)
        =>[(P.SmallGroupListNoticeOpcode,P.SmallGroupList(GroupRows(guild))),
            (P.SmallGroupMembersNoticeOpcode,P.SmallGroupMembers(guild.SmallGroups.SelectMany(g=>g.Members.Select(m=>(g.Id,m))).ToArray()))];

    private async ValueTask<string> SmallGroupAsync(P.SmallGroupRequest r,WirePacket packet,RouteContext context,LocalGuildCharacter self,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        if(_registry.Of(self.Id) is not {} guild)
        {await Ack(context,packet,P.SmallGroupResult(r.Action,(uint)LocalSmallGroupError.Rejected),token);return "small group: not member";}
        if(r.Action==P.GroupList)
        {
            await Ack(context,packet,P.SmallGroupResult(r.Action),token);
            // 小组页按本人的公会、权限表与职级决定是否允许创建，先于列表刷新。
            await SendIdentityAsync(ToContext(context),StatePackets(self.Id,guild,await OnlineMapAsync(token)),token);
            foreach(var (opcode,body) in GroupLists(guild))await Notice(context,opcode,body,token);
            return $"small groups guild={guild.Id} rows={guild.SmallGroups.Count}";
        }
        var before=GroupRows(guild);
        LocalGuildSmallGroup? created=null;
        var error=r.Action switch
        {
            P.GroupCreate=>Rules.Create(guild,self.Id,r.Name,r.Text,r.Private,r.Password,out created),
            P.GroupDisband=>Rules.Disband(guild,self.Id,r.Id),
            P.GroupAppoint=>Rules.Appoint(guild,self.Id,r.Id,r.Target),
            P.GroupRename=>Rules.Rename(guild,self.Id,r.Id,r.Name),
            P.GroupDescribe=>Rules.Describe(guild,self.Id,r.Id,r.Text),
            P.GroupProtect=>Rules.Protect(guild,self.Id,r.Id,r.Private,r.Password),
            P.GroupJoin=>Rules.Join(guild,self.Id,r.Id,r.Password),
            P.GroupLeave=>Rules.Leave(guild,self.Id,r.Id),
            P.GroupInvite=>Rules.Invite(guild,self.Id,r.Id,r.Target),
            P.GroupKick=>Rules.Kick(guild,self.Id,r.Id,r.Target),
            _=>LocalSmallGroupError.Rejected
        };
        if(error!=LocalSmallGroupError.None)
        {
            await Ack(context,packet,P.SmallGroupResult(r.Action,(uint)error),token);
            return $"small group action={r.Action} id={r.Id} rejected {error}";
        }
        Commit();
        await Ack(context,packet,P.SmallGroupResult(r.Action),token);
        // 主动解散和最后一人退出都要清掉客户端的小组行和成员映射。
        if(guild.SmallGroups.Count<before.Length)
        {
            QueueGroups(after,guild,before,token);
            return $"small group {r.Id} disbanded action={r.Action}";
        }
        uint id=created?.Id??r.Id;
        var row=GroupRow(guild,guild.SmallGroups.Single(g=>g.Id==id));
        List<(ushort,byte[])> notices=[];
        if(r.Action is >=P.GroupCreate and <=P.GroupProtect)notices.Add((P.SmallGroupNoticeOpcode,P.SmallGroup(r.Action,row)));
        if(r.Action is P.GroupCreate or P.GroupJoin or P.GroupLeave)
            notices.Add((P.SmallGroupMemberNoticeOpcode,P.SmallGroupMember(id,self.Id,r.Action==P.GroupCreate?P.GroupJoin:r.Action,self.Name)));
        if(r.Action is P.GroupInvite or P.GroupKick)
            notices.Add((P.SmallGroupMemberNoticeOpcode,P.SmallGroupMember(id,r.Target,r.Action,guild.Member(r.Target)!.Name)));
        after.Add(()=>BroadcastAsync(guild,notices,token));
        return $"small group action={r.Action} id={id} target={r.Target}";
    }

    /// <summary>退会、开除、级别变更后：通知已解散的小组，再下发全量列表。before 为变更前的小组。</summary>
    private void QueueGroups(List<Func<ValueTask>> after,LocalGuild guild,P.SmallGroupRow[] before,CancellationToken token)
    {
        if(before.Length==0)return;
        List<(ushort,byte[])> notices=[..before.Where(row=>guild.SmallGroups.All(g=>g.Id!=row.Id))
            .Select(row=>(P.SmallGroupNoticeOpcode,P.SmallGroup(P.GroupDisband,row))),..GroupLists(guild)];
        after.Add(()=>BroadcastAsync(guild,notices,token));
    }
    private async ValueTask BroadcastAsync(LocalGuild guild,IReadOnlyList<(ushort Opcode,byte[] Body)> notices,CancellationToken token)
    {
        if(_world is null)return;
        foreach(ushort actor in _membersOf.Where(m=>m.Value.Id==guild.Id).Select(m=>m.Key))
            foreach(var (opcode,body) in notices)await _world.SendToActorAsync(actor,0,opcode,body,token);
    }
}

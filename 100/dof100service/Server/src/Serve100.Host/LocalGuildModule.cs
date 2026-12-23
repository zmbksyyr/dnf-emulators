using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;
using P = Serve100.Protocol.LocalGuildPackets;

namespace Serve100.Host;

/// <summary>
/// 公会适配层：37.9.13 原生公会窗口请求 → LocalGuildRegistry 规则 → 原生回包/通知。
/// 公会状态只由本服务持有（单锁串行，变更后立即保存）；在线状态与跨角色发包复用 LocalPartyWorld。
/// 协议依据见 Docs/Protocols/Guild.md，规则见 Docs/Modules/Guild.md。
/// </summary>
public sealed class LocalGuildService
{
    private readonly ILocalGuildStore _store;
    private readonly LocalGuildRegistry _registry;
    private readonly LocalPartyWorld? _world;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate=new(1,1);
    // 角色 → 同公会全部成员ID 的无锁快照，供世界聊天在持有世界锁时查询。
    private volatile ImmutableDictionary<ushort,IReadOnlyCollection<ushort>> _membersOf=ImmutableDictionary<ushort,IReadOnlyCollection<ushort>>.Empty;
    private volatile ImmutableHashSet<ushort> _officers=ImmutableHashSet<ushort>.Empty;
    public bool IsOfficer(ushort character)=>_officers.Contains(character);
    public bool IsMember(ushort character)=>_membersOf.ContainsKey(character);
    private readonly TimeProvider _clock;
    // 在 _gate 内访问。角色切换（含重选同一角色）后丢弃整个窗口状态。
    private readonly ConditionalWeakTable<GameSession,Selection> _selections=new();
    private readonly ConcurrentDictionary<ushort,bool> _memberListOpened=new();

    private sealed record SelectionKey(Guid Session,string Account,long Epoch,ushort Actor,long Generation);
    private sealed class Selection(SelectionKey key)
    {
        public SelectionKey Key {get;}=key;
        public CreateDraft? Draft;
        public PendingInvite? Invite;
        public PendingPermit? Permit;
    }
    private sealed class CreateDraft(string name,string promotion="")
    {
        public string Name {get;}=name;
        public string Promotion {get;}=promotion;
        public bool Authorized;
        public SelectionKey? Founder;
    }
    private sealed record PendingInvite(uint GuildId,DateTimeOffset Expires);
    private sealed record PendingPermit(WeakReference<GameSession> Creator,ushort Actor,CreateDraft Draft,DateTimeOffset Expires);

    private Selection? Current(GameSession session,ushort actor)
    {
        var snapshot=session.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        if(!snapshot.Active||account?.Selected?.Id!=actor||!LocalEntryRules.Owns(account,session.Id,session.Account))return null;
        var key=new SelectionKey(session.Id,account.Account,account.Epoch,actor,snapshot.Get<LocalChannelState>()?.SelectionGeneration??0);
        if(_selections.TryGetValue(session,out var previous)&&previous.Key==key)return previous;
        var selection=new Selection(key);
        _selections.Remove(session);
        _selections.Add(session,selection);
        return selection;
    }

    public LocalGuildService(ILocalGuildStore store,LocalPartyWorld? world,ILogger log,TimeProvider? clock=null)
    {
        _store=store;_world=world;_log=log;
        _clock=clock??TimeProvider.System;
        _registry=new LocalGuildRegistry(store.Load());
        RebuildIndex();
        if(world is not null)
        {
            world.GuildMembersOf=actor=>_membersOf.TryGetValue(actor,out var members)?members:[];
            world.GuildPresenceChanged+=OnPresenceAsync;
        }
    }

    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private void RebuildIndex()
    {
        var builder=ImmutableDictionary.CreateBuilder<ushort,IReadOnlyCollection<ushort>>();
        foreach(var guild in _registry.Guilds)
        {
            var ids=guild.Members.Select(m=>m.Id).ToImmutableHashSet();
            foreach(var id in ids)builder[id]=ids;
        }
        _membersOf=builder.ToImmutable();
        _officers=_registry.Guilds.SelectMany(g=>g.Members).Where(m=>LocalGuildRules.CanManage(m.Grade))
            .Select(m=>m.Id).ToImmutableHashSet();
    }
    /// <summary>GM 修改登录账号后，成员和申请里记的账号一起改。</summary>
    internal async Task RenameAccountAsync(string account,string target)
    {
        await _gate.WaitAsync();
        try
        {
            bool changed=false;
            foreach(var guild in _registry.Guilds)
            {
                foreach(var member in guild.Members.Where(m=>m.Account==account)){member.Account=target;changed=true;}
                foreach(var row in guild.Applications.Where(a=>a.Account==account)){row.Account=target;changed=true;}
            }
            if(changed)Commit();
        }
        finally{_gate.Release();}
    }
    private void Commit(){_store.Save(_registry.State);RebuildIndex();}

    private static P.GuildRow Row(LocalGuild g)=>new(g.Id,g.Name,g.Master?.Name??"",g.Promotion,g.JoinMode,(ushort)g.Members.Count,g.Level);
    private static LocalGuildCharacter? Self(RouteContext context)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} c)return null;
        return new(c.Id,c.Name,account.Account,c.Job,c.Gameplay.Progression.GrowType,c.Level);
    }

    // ------------------------------------------------------------ 请求入口
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        P.Request request;
        try{request=P.Read(packet.Opcode,packet.Body);}
        catch(ProtocolException e)
        {
            await Ack(context,packet,P.Fail(P.ErrorGeneric),token);
            await context.RecordResultAsync("LocalGuildRejected",$"op={packet.Opcode}; body={Convert.ToHexString(packet.Body)}; {e.Message}");
            return new("LocalGuildRejected",e.Message);
        }
        var self=Self(context);
        if(self is null)
        {
            await Ack(context,packet,P.Fail(P.ErrorGeneric),token);
            return new("LocalGuildNoCharacter");
        }
        string outcome;
        await _gate.WaitAsync(token);
        List<Func<ValueTask>> after=[];
        try{outcome=await DispatchAsync(request,packet,context,self,after,token);}
        finally{_gate.Release();}
        // 跨角色通知在释放公会锁后发送，避免与世界锁交叉等待。
        foreach(var action in after)
        {
            try{await action();}catch(Exception e){_log.LogWarning(e,"GuildNotifyFailed Op={Op}",packet.Opcode);}
        }
        await context.RecordResultAsync("LocalGuild",$"op={packet.Opcode}; actor={self.Id}; {outcome}");
        return new("LocalGuild",outcome);
    }

    private async ValueTask<string> DispatchAsync(P.Request r,WirePacket packet,RouteContext context,LocalGuildCharacter self,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        if(Current(context.Session,self.Id) is not {} selection)
        {await Ack(context,packet,P.Fail(P.ErrorState),token);return "selection changed";}
        switch(r.Opcode)
        {
            case P.BoardOpcode:
            {
                if(r.Byte0==2&&r.Value>byte.MaxValue)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "board: page outside ACK range";}
                var all=_registry.Guilds.Where(g=>r.Byte0==2||string.IsNullOrEmpty(r.Text)||g.Name.Contains(r.Text,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(g=>g.Members.Count).ThenBy(g=>g.Id).ToArray();
                int page=r.Byte0==2?(int)r.Value:0;
                var rows=all.Skip(page*30).Take(30).Select(Row).ToArray();
                await Ack(context,packet,P.BoardList(all.Length,page,rows),token);
                return $"board total={all.Length} page={page} rows={rows.Length}";
            }
            case P.AccountIndexOpcode:
            {
                var (guilds,mappings)=AccountGuilds(context);
                await Ack(context,packet,P.AccountIndex(guilds.Select(Row).ToArray(),mappings),token);
                return $"account guilds={guilds.Count}";
            }
            case P.JoinInfoOpcode:
            {
                // 成品服：C365 → 0/308 本角色公会概况（无公会时 16 字节全 0）
                var mine=_registry.Of(self.Id);
                await Notice(context,P.MembershipNoticeOpcode,P.Membership(mine is null?null:Row(mine)),token);
                return mine is null?"membership none":$"membership guild={mine.Id}";
            }
            case P.MyCharactersOpcode:
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var rows=(account?.Characters??[]).Select(c=>
                {
                    var g=_registry.Of(c.Id);var pending=_registry.PendingOf(c.Id,out var pg);
                    return (c.Name,g?.Name??pg?.Name??"",g is null&&pending is not null);
                }).ToArray();
                await Ack(context,packet,P.MyCharacters(rows),token);
                return $"my characters={rows.Length}";
            }
            case P.DetailOpcode:
            {
                var g=_registry.FindByName(r.Text);
                if(g is null){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "detail missing";}
                await Ack(context,packet,P.Detail(Row(g),LocalGuildRules.MemberLimit),token);
                return $"detail guild={g.Id}";
            }
            case P.NameCheckOpcode:
            {
                selection.Draft=null;
                if(_registry.Of(self.Id) is not null){await Ack(context,packet,P.Fail(P.ErrorAlreadyMember),token);return "name check: already member";}
                if(!LocalGuildRules.ValidName(r.Text)){await Ack(context,packet,P.Fail(P.ErrorInvalidName),token);return "name check: invalid";}
                if(!_registry.NameAvailable(r.Text)){await Ack(context,packet,P.Fail(P.ErrorDuplicateName),token);return "name check: duplicate";}
                var draft=selection.Draft=new CreateDraft(r.Text.Trim());
                await Ack(context,packet,P.Ok(),token);
                await Notice(context,P.CreateAuthNoticeOpcode,P.CreateAuth(2),token);
                return $"name check ok: {draft.Name}";
            }
            case P.PromotionCheckOpcode:
            {
                if(selection.Draft is not {} draft)
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "promotion: no checked name";}
                if(string.IsNullOrWhiteSpace(r.Text)){await Ack(context,packet,P.Fail(P.ErrorPromoterMissing),token);return "promotion: empty";}
                selection.Draft=new CreateDraft(draft.Name,r.Text.Trim());
                await Ack(context,packet,P.Ok(),token);
                return "promotion ok";
            }
            case P.CreatePermitOpcode:
                return await CreatePermitAsync(r,packet,context,self,selection,after,token);
            case P.CreatePermitReplyOpcode:
                return await CreatePermitReplyAsync(r,packet,context,selection,after,token);
            case P.CreateCancelOpcode:
                selection.Draft=null;
                await Ack(context,packet,P.Ok(),token);
                return "create cancelled";
            case P.CreateCommitOpcode:
            {
                if(r.Value!=1||selection.Draft is not {Authorized:true} draft)
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "create: not authorized";}
                LocalGuildCharacter? founder=null;
                if(draft.Founder is {} founderKey&&_world is not null)
                {
                    var peer=(await _world.OnlinePeersAsync(token)).FirstOrDefault(p=>p.Actor==founderKey.Actor);
                    if(peer is not null&&Current(peer.Session,peer.Actor)?.Key!=founderKey)
                    {await Ack(context,packet,P.Fail(P.ErrorState),token);return "create: founder selection changed";}
                    if(peer is not null)founder=CharacterOf(peer);
                }
                if(Current(context.Session,self.Id)!=selection)
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "create: selection changed";}
                var (guild,error)=_registry.Create(self,draft.Name,draft.Promotion,founder,Now);
                if(guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"create rejected {error}";}
                Commit();
                selection.Draft=null;
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>RefreshSelfAsync(context,guild.Id,token));
                if(founder is not null)after.Add(()=>RefreshActorAsync(founder.Id,token));
                return $"created guild={guild.Id} name={guild.Name} founder={founder?.Id}";
            }
            case P.MemberListOpcode: case P.MemberListNextOpcode: case P.MemberListAllOpcode: case P.MemberListAllNextOpcode:
            {
                var guild=_registry.Of(self.Id);
                if(guild is null){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "member list: not member";}
                _memberListOpened[self.Id]=true;
                if(_registry.Touch(self,Now))Commit();
                var online=await OnlineMapAsync(token);
                await SendStateAsync(ToContext(context),self.Id,guild,online,token,includeActor:true);
                bool next=r.Opcode is P.MemberListNextOpcode or P.MemberListAllNextOpcode;
                await Ack(context,packet,P.MemberList(r.Opcode,guild.Id,guild.Name,next?[]:Rows(guild,online)),token);
                return $"member list guild={guild.Id} rows={(next?0:guild.Members.Count)}";
            }
            case P.InviteOpcode:
            {
                var target=await FindOnlineAsync(r.Text,token);
                if(target is null){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return $"invite: {r.Text} offline";}
                var error=_registry.CheckInvite(self.Id,target.Actor,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"invite rejected {error}";}
                if(Current(target.Session,target.Actor) is not {} recipient)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "invite: target changed";}
                recipient.Invite=new(guild.Id,_clock.GetUtcNow().AddSeconds(120));
                await Ack(context,packet,P.Ok(),token);
                after.Add(async()=>await _world!.SendToActorAsync(target.Actor,1,P.InvitePushOpcode,P.InvitePush(self.Id,guild.Id,self.Name),token));
                return $"invite sent target={target.Actor} guild={guild.Id}";
            }
            case P.InviteReplyOpcode:
            {
                if(r.Byte0>1||packet.Body.AsSpan(Math.Min(1,packet.Body.Length)).ContainsAnyExcept((byte)0)
                    ||selection.Invite is not {} invite||invite.Expires<=_clock.GetUtcNow())
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "invite reply: none pending";}
                selection.Invite=null;
                if(r.Byte0!=1){await Ack(context,packet,P.Ok(),token);return "invite declined";}
                var error=_registry.Join(invite.GuildId,self,Now);
                if(error!=LocalGuildError.None){await Ack(context,packet,P.Fail((ushort)error),token);return $"join rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                var guild=_registry.Find(invite.GuildId)!;
                after.Add(()=>RefreshSelfAsync(context,guild.Id,token));
                after.Add(()=>PublishGuildAsync(guild.Id,self.Id,token));
                return $"joined guild={guild.Id}";
            }
            case P.LeaveOpcode:
            {
                bool self_=string.IsNullOrWhiteSpace(r.Text)||LocalGuildRules.SameName(r.Text,self.Name);
                if(self_)
                {
                    var error=_registry.Leave(self.Id,out var guild,out bool disbanded);
                    if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"leave rejected {error}";}
                    Commit();
                    await Ack(context,packet,P.Left(1,self.Name,guild.Name),token);
                    after.Add(()=>RefreshSelfAsync(context,0,token));
                    if(!disbanded)after.Add(()=>PublishGuildAsync(guild.Id,self.Id,token));
                    return $"left guild={guild.Id} disbanded={disbanded}";
                }
                else
                {
                    var error=_registry.Kick(self.Id,r.Text,out var guild,out var removed);
                    if(error!=LocalGuildError.None||guild is null||removed is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"kick rejected {error}";}
                    Commit();
                    await Ack(context,packet,P.Left(2,removed.Name,guild.Name),token);
                    after.Add(()=>RefreshActorAsync(removed.Id,token));
                    after.Add(()=>PublishGuildAsync(guild.Id,0,token));
                    return $"kicked {removed.Id} from guild={guild.Id}";
                }
            }
            case P.DelegateOpcode:
            {
                var error=_registry.Delegate(self.Id,r.Text,out var guild,out var target);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"delegate rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token));
                return $"delegated guild={guild.Id} to {target?.Id}";
            }
            case P.GradeOpcode:
            {
                var error=_registry.ChangeGrade(self.Id,r.Text,r.Byte1,out var guild,out var target);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"grade rejected {error}";}
                Commit();
                await Ack(context,packet,P.GradeChanged(r.Byte0,target!.Name,r.Byte1),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token));
                return $"grade {target.Id}={r.Byte1}";
            }
            case P.NoticeOpcode:
            {
                var error=_registry.SetNotice(self.Id,r.Text,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"notice rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,message:guild.Notice));
                return "notice set";
            }
            case P.DisbandOpcode:
            {
                var members=_registry.Of(self.Id)?.Members.Select(m=>m.Id).ToArray()??[];
                var error=_registry.Disband(self.Id,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"disband rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                foreach(var id in members)after.Add(()=>RefreshActorAsync(id,token));
                return $"disbanded guild={guild.Id}";
            }
            case P.ApplyOpcode:
            {
                var error=_registry.Apply(r.Text,self,r.Text2,Now,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"apply rejected {error}";}
                Commit();
                await Ack(context,packet,P.Applied(Row(guild)),token);
                if(guild.JoinMode==1)
                {
                    after.Add(()=>RefreshSelfAsync(context,guild.Id,token));
                    after.Add(()=>PublishGuildAsync(guild.Id,self.Id,token));
                    return $"apply joined immediately guild={guild.Id}";
                }
                return $"applied guild={guild.Id}";
            }
            case P.CancelApplyOpcode:
            {
                var error=_registry.CancelApply(self.Id,r.Value);
                if(error!=LocalGuildError.None){await Ack(context,packet,P.Fail((ushort)error),token);return "cancel apply: none";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                return "apply cancelled";
            }
            case P.ApproveOpcode: case P.DenyOpcode:
            {
                bool approve=r.Opcode==P.ApproveOpcode;
                // C352 下发的是 (角色 ID, region)，两者必须共同匹配，不能只按低位 ID 消费本服申请。
                if(r.Value is 0 or >ushort.MaxValue||r.Byte0!=P.MemberRegion)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "decide: invalid applicant key";}
                var error=_registry.Decide(self.Id,(ushort)r.Value,approve,Now,out var guild,out var application);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"decide rejected {error}";}
                Commit();
                await Ack(context,packet,P.Decided(r.Value,P.MemberRegion),token);
                if(approve&&application is not null)
                {
                    after.Add(()=>RefreshActorAsync(application.Id,token));
                    after.Add(()=>PublishGuildAsync(guild.Id,0,token));
                }
                return $"application {r.Value} approve={approve}";
            }
            case P.ApplyListOpcode:
            {
                var guild=_registry.Of(self.Id);
                var rows=(guild?.Applications??[]).Select(a=>new P.ApplicantRow(a.Id,a.Name,a.Job,a.Grow,a.Level,a.Message)).ToArray();
                byte[] list;
                try{list=P.ApplyList(rows);}
                catch(ProtocolException){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "apply list exceeds packet budget";}
                await Ack(context,packet,list,token);
                return $"apply list rows={rows.Length}";
            }
            case P.JoinCheckOpcode:
            {
                var guild=_registry.PendingOf(self.Id,out var pg) is not null?pg:_registry.Of(self.Id);
                await Ack(context,packet,P.JoinCheck(guild is null?null:Row(guild),LocalGuildRules.MemberLimit),token);
                return "join check";
            }
        }
        throw new ProtocolException("Unregistered guild opcode");
    }

    private async ValueTask<string> CreatePermitAsync(P.Request r,WirePacket packet,RouteContext context,LocalGuildCharacter self,Selection selection,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        if(selection.Draft is not {} previous||previous.Promotion.Length==0)
        {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "permit: draft incomplete";}
        var founder=string.IsNullOrWhiteSpace(r.Text)||LocalGuildRules.SameName(r.Text,self.Name)?null:await FindOnlineAsync(r.Text,token);
        // 每次重新请求授权都生成独立的草稿，旧确认窗不能授权新一轮。
        var draft=selection.Draft=new CreateDraft(previous.Name,previous.Promotion);
        if(founder is not null&&_registry.Of(founder.Actor) is null&&founder.Actor!=self.Id)
        {
            // 原生流程：在线发起人收到 0/672 确认窗（0x116），C734 回复后给创建人 0/673。
            if(Current(founder.Session,founder.Actor) is not {} recipient)
            {await Ack(context,packet,P.Fail(P.ErrorState),token);return "permit: founder changed";}
            draft.Founder=recipient.Key;
            recipient.Permit=new(new(context.Session),self.Id,draft,_clock.GetUtcNow().AddSeconds(60));
            await Ack(context,packet,P.Ok(),token);
            after.Add(async()=>await _world!.SendToActorAsync(founder.Actor,0,P.CreateInviteNoticeOpcode,
                P.CreateInvite(self.Name,r.Byte0,draft.Name,draft.Promotion),token));
            return $"permit sent to founder {founder.Actor}";
        }
        // 本服规则：发起人不在线/不可用时不阻塞创建，直接授权（见 Docs/Modules/Guild.md）。
        draft.Founder=null;draft.Authorized=true;
        await Ack(context,packet,P.Ok(),token);
        await Notice(context,P.CreateAuthNoticeOpcode,P.CreateAuth(1),token);
        return $"permit auto-authorized (founder '{r.Text}' unavailable)";
    }

    private async ValueTask<string> CreatePermitReplyAsync(P.Request r,WirePacket packet,RouteContext context,Selection selection,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        if(r.Byte0>1||packet.Body.AsSpan(Math.Min(1,packet.Body.Length)).ContainsAnyExcept((byte)0)
            ||selection.Permit is not {} permit||permit.Expires<=_clock.GetUtcNow()
            ||!permit.Creator.TryGetTarget(out var owner)||Current(owner,permit.Actor)?.Draft!=permit.Draft
            ||permit.Draft.Founder!=selection.Key)
        {await Ack(context,packet,P.Fail(P.ErrorState),token);return "permit reply: none pending";}
        selection.Permit=null;
        await Ack(context,packet,P.Ok(),token);
        bool accepted=r.Byte0==1;
        var draft=permit.Draft;
        draft.Authorized=accepted;
        if(!accepted)draft.Founder=null;
        ushort creator=permit.Actor;
        after.Add(async()=>await _world!.SendToActorAsync(creator,0,P.CreateAuthNoticeOpcode,P.CreateAuth(accepted?(byte)1:(byte)0),token));
        return $"permit reply accepted={accepted}";
    }

    // ------------------------------------------------------------ 状态投影
    private (List<LocalGuild> Guilds,List<(uint,string)> Mappings) AccountGuilds(RouteContext context)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var guilds=new List<LocalGuild>();var mappings=new List<(uint,string)>();
        foreach(var c in account?.Characters??[])
        {
            var g=_registry.Of(c.Id);
            if(g is null)continue;
            if(!guilds.Contains(g))guilds.Add(g);
            mappings.Add((g.Id,c.Name));
        }
        return (guilds,mappings);
    }
    private async ValueTask<Dictionary<ushort,LocalPartyWorld.OnlinePeer>> OnlineMapAsync(CancellationToken token)
    {
        if(_world is null)return [];
        var result=new Dictionary<ushort,LocalPartyWorld.OnlinePeer>();
        foreach(var p in await _world.OnlinePeersAsync(token))result[p.Actor]=p;
        return result;
    }
    private async ValueTask<LocalPartyWorld.OnlinePeer?> FindOnlineAsync(string name,CancellationToken token)
    {
        if(_world is null||string.IsNullOrWhiteSpace(name))return null;
        return (await _world.OnlinePeersAsync(token)).FirstOrDefault(p=>LocalGuildRules.SameName(p.Name,name));
    }
    private static LocalGuildCharacter? CharacterOf(LocalPartyWorld.OnlinePeer peer)
    {
        var account=peer.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} c||c.Id!=peer.Actor)return new(peer.Actor,peer.Name,peer.Account,0,0,1);
        return new(c.Id,c.Name,account.Account,c.Job,c.Gameplay.Progression.GrowType,c.Level);
    }
    private static IReadOnlyList<P.MemberRow> Rows(LocalGuild guild,Dictionary<ushort,LocalPartyWorld.OnlinePeer> online)
    {
        long now=Now;
        return guild.Members.OrderBy(m=>m.Grade).ThenBy(m=>m.Name,StringComparer.Ordinal).Select(m=>
        {
            bool on=online.TryGetValue(m.Id,out var peer);
            return new P.MemberRow(m.Id,m.Name,m.Memo,m.Level,m.Job,m.Grow,m.Grade,on,on?peer!.Channel:P.OfflineChannel,
                on?0u:(uint)Math.Clamp(now-Math.Max(m.LastSeen,m.JoinedAt),1,uint.MaxValue));
        }).ToArray();
    }
    private static P.Management ManagementOf(LocalGuild g,int online)
        =>new(g.Name,(ushort)g.Members.Count,(ushort)online,g.Notice,g.Level,g.Experience,g.Master?.Name??"",g.Promotion,
            Enumerable.Range(0,6).Select(i=>(LocalGuildRules.Permissions(i),g.GradeNames.TryGetValue(i,out var n)?n:"")).ToArray(),
            LocalGuildRules.MemberLimit,g.JoinMode);

    /// <summary>向某角色发送其公会状态：N283(本人公会ID/名)、N70(成员才发)、N127(职位/100)、N308(概况)。</summary>
    private delegate ValueTask Sender(byte cls,ushort opcode,byte[] body,CancellationToken token);
    private static Sender ToContext(RouteContext context)
        =>(cls,opcode,body,token)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,0,body),token);
    private Sender ToActor(ushort actor)=>async(cls,opcode,body,token)=>await _world!.SendToActorAsync(actor,cls,opcode,body,token);
    private async ValueTask SendStateAsync(Sender send,ushort actor,LocalGuild? guild,
        Dictionary<ushort,LocalPartyWorld.OnlinePeer> online,CancellationToken token,bool includeActor)
    {
        var member=guild?.Member(actor);
        if(member is null)guild=null;
        if(includeActor)await send(0,P.ActorGuildNoticeOpcode,P.ActorGuild(actor,guild?.Id??0,guild?.Name??""),token);
        if(guild is not null)
            await send(0,P.ManagementNoticeOpcode,P.ManagementState(ManagementOf(guild,guild.Members.Count(m=>online.ContainsKey(m.Id)))),token);
        await send(0,P.GradeNoticeOpcode,P.Grade(member?.Grade??100),token);
        await send(0,P.MembershipNoticeOpcode,P.Membership(guild is null?null:Row(guild)),token);
    }

    /// <summary>刷新请求者本人（含头顶公会名广播）。</summary>
    private async ValueTask RefreshSelfAsync(RouteContext context,uint expectedGuild,CancellationToken token)
    {
        var self=Self(context);if(self is null)return;
        LocalGuild? guild;
        await _gate.WaitAsync(token);try{guild=_registry.Of(self.Id);}finally{_gate.Release();}
        var online=await OnlineMapAsync(token);
        await SendStateAsync(ToContext(context),self.Id,guild,online,token,includeActor:true);
        if(_world is not null)
            await _world.SendToSceneAsync(context.Session,0,P.ActorGuildNoticeOpcode,P.ActorGuild(self.Id,guild?.Id??0,guild?.Name??""),token);
    }
    /// <summary>刷新另一在线角色（被踢、被批准、解散、发起人入会）。</summary>
    private async ValueTask RefreshActorAsync(ushort actor,CancellationToken token)
    {
        if(_world is null)return;
        var online=await OnlineMapAsync(token);
        if(!online.TryGetValue(actor,out var peer))return;
        LocalGuild? guild;
        await _gate.WaitAsync(token);try{guild=_registry.Of(actor);}finally{_gate.Release();}
        await SendStateAsync(ToActor(actor),actor,guild,online,token,includeActor:true);
        await _world.SendToSceneAsync(peer.Session,0,P.ActorGuildNoticeOpcode,P.ActorGuild(actor,guild?.Id??0,guild?.Name??""),token);
    }
    /// <summary>公会成员变化后：给其他在线成员重发 N70/N127，已打开成员窗口的重发成员列表；可选附带公告 N141。</summary>
    private async ValueTask PublishGuildAsync(uint guildId,ushort skip,CancellationToken token,string? message=null)
    {
        if(_world is null)return;
        LocalGuild? guild;
        await _gate.WaitAsync(token);try{guild=_registry.Find(guildId);}finally{_gate.Release();}
        if(guild is null)return;
        var online=await OnlineMapAsync(token);
        var management=P.ManagementState(ManagementOf(guild,guild.Members.Count(m=>online.ContainsKey(m.Id))));
        var rows=Rows(guild,online);
        foreach(var member in guild.Members.ToArray())
        {
            if(member.Id==skip||!online.ContainsKey(member.Id))continue;
            await _world.SendToActorAsync(member.Id,0,P.ManagementNoticeOpcode,management,token);
            await _world.SendToActorAsync(member.Id,0,P.GradeNoticeOpcode,P.Grade(member.Grade),token);
            if(message is not null)await _world.SendToActorAsync(member.Id,0,P.MessageNoticeOpcode,P.Message(message),token);
            if(_memberListOpened.ContainsKey(member.Id))
                await _world.SendToActorAsync(member.Id,1,P.MemberListOpcode,P.MemberList(P.MemberListOpcode,guild.Id,guild.Name,rows),token);
        }
    }

    // ------------------------------------------------------------ 上下线
    private async ValueTask OnPresenceAsync(LocalPartyWorld.OnlinePeer peer,bool online)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=cts.Token;
        if(!online)_memberListOpened.TryRemove(peer.Actor,out _);
        LocalGuild? guild;
        await _gate.WaitAsync(token);
        try
        {
            if(!online&&_selections.TryGetValue(peer.Session,out var state)&&state.Key.Actor==peer.Actor)
                _selections.Remove(peer.Session);
            guild=_registry.Of(peer.Actor);
            if(guild is not null)
            {
                var character=online?CharacterOf(peer):null;
                if(character is not null)_registry.Touch(character,Now);
                else if(guild.Member(peer.Actor) is {} m)m.LastSeen=Now;
                Commit();
            }
        }
        finally{_gate.Release();}
        if(!online)
        {
            if(guild is not null)await PublishGuildAsync(guild.Id,peer.Actor,token);
            return;
        }
        // 进城后场景对象就绪再投影，避免 class0 包落在场景构建中途。
        await Task.Delay(TimeSpan.FromSeconds(1),token);
        var map=await OnlineMapAsync(token);
        if(!map.ContainsKey(peer.Actor))return;
        await SendStateAsync(ToActor(peer.Actor),peer.Actor,guild,map,token,includeActor:true);
        if(guild is not null)
        {
            await _world!.SendToSceneAsync(peer.Session,0,P.ActorGuildNoticeOpcode,P.ActorGuild(peer.Actor,guild.Id,guild.Name),token);
            await PublishGuildAsync(guild.Id,peer.Actor,token);
        }
        // 同场景其他已入会角色的头顶公会名
        foreach(var other in await _world!.ScenePeersAsync(peer.Session,token))
        {
            LocalGuild? og;
            await _gate.WaitAsync(token);try{og=_registry.Of(other.Actor);}finally{_gate.Release();}
            if(og is not null)await _world.SendToActorAsync(peer.Actor,0,P.ActorGuildNoticeOpcode,P.ActorGuild(other.Actor,og.Id,og.Name),token);
        }
    }

    private static ValueTask Ack(RouteContext context,WirePacket packet,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
    private static ValueTask Notice(RouteContext context,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body),token);
}

public static class LocalGuildModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalGuildService? service)
    {
        if(service is null){foreach(var route in inner)yield return route;yield break;}
        var owned=new HashSet<ushort>(LocalGuildPackets.RequestOpcodes);
        // 公会宣传栏 1445/1446/365 原由 LocalSocialModule 回空表，现由公会模块接管。
        foreach(var route in inner)
            if(!(route.Key.Direction==PacketDirection.ClientToServer&&route.Key.Class==1&&owned.Contains(route.Key.Opcode)))yield return route;
        var handler=new Handler(service);
        foreach(ushort opcode in LocalGuildPackets.RequestOpcodes)
        {
            BodyProbes.Register(opcode,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
        }
    }
    private sealed class Handler(LocalGuildService service):IFrameHandler,IBodyProbe
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>service.HandleAsync(packet,context,token);
        public bool Accepts(WirePacket packet)=>LocalGuildPackets.TryRead(packet.Opcode,packet.Body);
    }
}

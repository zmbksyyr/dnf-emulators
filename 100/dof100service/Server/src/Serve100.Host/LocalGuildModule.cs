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
public sealed partial class LocalGuildService
{
    private readonly ILocalGuildStore _store;
    public ILocalGuildCargoStore? CargoStore {get;init;}
    public ILocalGuildDonationStore? DonationStore {get;init;}
    public bool CargoTransfersEnabled {get;init;}
    // 自动入会需要用存档里的角色名单；网页 GM 和测试环境可分别提供数据库路径或名单。
    public string? DatabasePath {get;init;}
    public Func<IReadOnlyList<LocalGuildCharacter>?>? RosterProvider {get;set;}
    private LocalGuildRegistry _registry;
    private readonly LocalPartyWorld? _world;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate=new(1,1);
    // 同一份已保存会籍供聊天和场景投影使用，持有世界锁时无需再进公会锁。
    private sealed record Membership(uint Id,string Name,ImmutableHashSet<ushort> Members,ImmutableDictionary<ushort,uint> Groups,
        ImmutableDictionary<uint,int> DungeonWins,ImmutableHashSet<uint> OpenDungeons,long ContributionDay=0,uint DailyContribution=0);
    private volatile ImmutableDictionary<ushort,Membership> _membersOf=ImmutableDictionary<ushort,Membership>.Empty;
    private volatile ImmutableHashSet<ushort> _officers=ImmutableHashSet<ushort>.Empty;
    public bool IsOfficer(ushort character)=>_officers.Contains(character);
    public async ValueTask<LocalGuildCraftBuffs> CraftBuffs(ushort actor,CancellationToken token)
    {
        if(!IsMember(actor))return default;
        await _gate.WaitAsync(token);
        try{return LocalGuildCraftBuffs.Resolve(_registry.Of(actor),actor,_clock.GetUtcNow().ToUnixTimeSeconds());}
        finally{_gate.Release();}
    }
    public bool IsMember(ushort character)=>_membersOf.ContainsKey(character);
    // 只从成功保存后发布的会籍读取，不在角色事务中反向申请公会锁。
    internal int DailyContribution(LocalAccountSnapshot account,long day)
    {
        var members=_membersOf;
        long total=0;
        foreach(var character in account.Characters)
            if(members.TryGetValue(character.Id,out var member)&&member.ContributionDay==day)
                total+=member.DailyContribution;
        return (int)Math.Min(int.MaxValue,total);
    }
    internal uint GuildOf(ushort actor)=>_membersOf.GetValueOrDefault(actor)?.Id??0;
    internal bool DungeonOpen(ushort actor,uint id)=>_membersOf.GetValueOrDefault(actor)?.OpenDungeons.Contains(id)==true;
    internal byte[] DungeonProgress(ushort actor)
    {
        var membership=_membersOf.GetValueOrDefault(actor);
        var packet=new PacketWriter(65).U8(membership is null?(byte)0:(byte)1).Raw(new byte[12]).U32((uint)LocalGuildDungeon.Gates.Length);
        foreach(var gate in LocalGuildDungeon.Gates)
            packet.U32(gate.Id).U32((uint)(membership?.DungeonWins.GetValueOrDefault(gate.Id)??0));
        return packet.Bytes();
    }
    internal async Task DungeonClearedAsync(ushort actor,LocalDungeonState run,CancellationToken token)
    {
        if(run is not {Gate:37,DungeonCleared:true,Definition:{GuildOwner:>0} dungeon}||!LocalCountedDungeon.Guild(dungeon.Id))return;
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.Of(actor) is not {} guild||guild.Id!=dungeon.GuildOwner||guild.Member(actor) is not {} member
                ||!guild.Dungeon.Open(dungeon.Id))return;
            var now=_clock.GetUtcNow();
            LocalGuildRankingRules.Settle(_registry.Guilds.ToArray(),now);
            member.Contribute(guild.Dungeon.Clear(dungeon.Id,now),now);
            Commit();
        }
        finally{_gate.Release();}
    }
    internal byte[]? GuildLabelOf(ushort actor)=>_membersOf.TryGetValue(actor,out var guild)?P.ActorGuild(actor,guild.Id,guild.Name):null;
    internal LocalCharacterView WithMembership(LocalCharacterView view)=>_membersOf.TryGetValue(view.Id,out var guild)
        ?view with {GuildId=guild.Id,SmallGroupId=guild.Groups.GetValueOrDefault(view.Id)}
        :view with {GuildId=0,SmallGroupId=0};
    private readonly TimeProvider _clock;
    // 在 _gate 内访问。角色切换（含重选同一角色）后丢弃整个窗口状态。
    private readonly ConditionalWeakTable<GameSession,Selection> _selections=new();
    private readonly ConcurrentDictionary<ushort,ushort> _memberListOpened=new();

    private sealed record SelectionKey(Guid Session,string Account,long Epoch,ushort Actor,long Generation);
    private sealed class Selection(SelectionKey key)
    {
        public SelectionKey Key {get;}=key;
        public CreateDraft? Draft;
        public PendingInvite? Invite;
        public PendingPermit? Permit;
        public uint? OpenCargo;
        public (uint Guild,ushort Sequence)? LastCargoUpgrade;
        public Queue<ushort> RecentDonations {get;}=new();
    }
    private sealed class CreateDraft(string name,string? promotion=null)
    {
        public string Name {get;}=name;
        public bool HasPromotion {get;}=promotion is not null;
        public string Promotion {get;}=promotion??"";
        public bool Authorized;
        public SelectionKey? Founder;
    }
    private sealed record PendingInvite(uint GuildId,ushort Inviter,DateTimeOffset Expires);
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
            world.GuildMembersOf=actor=>_membersOf.TryGetValue(actor,out var guild)?guild.Members:[];
            world.SmallGroupMembersOf=actor=>_smallGroupOf.TryGetValue(actor,out var group)?group:[];
            world.GuildLabelOf=GuildLabelOf;
            world.GuildPresenceChanged+=OnPresenceAsync;
        }
    }

    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    private void RebuildIndex()
    {
        var builder=ImmutableDictionary.CreateBuilder<ushort,Membership>();
        foreach(var guild in _registry.Guilds)
        {
            var ids=guild.Members.Select(m=>m.Id).ToImmutableHashSet();
            var groups=guild.SmallGroups.SelectMany(g=>g.Members.Select(id=>(Actor:id,Group:g.Id)))
                .ToImmutableDictionary(x=>x.Actor,x=>x.Group);
            guild.Dungeon.Scrolls=_scrollTotals.GetValueOrDefault((guild.Id,guild.CreatedAt))??ImmutableDictionary<uint,int>.Empty;
            var gauges=LocalGuildDungeon.Gates.ToImmutableDictionary(g=>g.Id,g=>guild.Dungeon.Gauge(g.Id));
            var membership=new Membership(guild.Id,guild.Name,ids,groups,gauges,
                LocalGuildDungeon.Gates.Where(g=>guild.Dungeon.Open(g.Id)).Select(g=>g.Id).ToImmutableHashSet());
            foreach(var member in guild.Members)
                builder[member.Id]=membership with {ContributionDay=member.ContributionDay,DailyContribution=member.DailyContribution};
        }
        _membersOf=builder.ToImmutable();
        _smallGroupOf=_registry.Guilds.SelectMany(g=>g.SmallGroups).Select(g=>g.Members.ToImmutableHashSet())
            .SelectMany(ids=>ids.Select(id=>(id,ids))).ToImmutableDictionary(x=>x.id,x=>x.ids);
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
                foreach(var taker in guild.Hongbaos.SelectMany(h=>h.Takers).Where(t=>t.Account==account)){taker.Account=target;changed=true;}
            }
            if(changed)Commit();
        }
        finally{_gate.Release();}
    }
    private sealed class GuildSaveException(Exception cause):IOException("Guild save failed",cause);
    private void Commit()
    {
        try{_store.Save(_registry.State);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            // 文件按整份原子替换。失败时在锁内恢复最后一次成功的名单，不能把本次变更带到下一次保存。
            _registry=new LocalGuildRegistry(_store.Load());
            RebuildIndex();
            throw new GuildSaveException(e);
        }
        RebuildIndex();
    }

    private static P.GuildRow Row(LocalGuild g)=>new(g.Id,g.Name,g.Master?.Name??"",g.Promotion,g.JoinMode,(ushort)g.Members.Count,
        g.Level,g.Tags,(uint)Math.Clamp(g.CreatedAt,0,uint.MaxValue));
    private P.GuildRow DetailRow(LocalGuild g)
    {
        var now=_clock.GetUtcNow();
        long week=LocalCashPurchaseLimits.WeekStart(now);
        var ranked=LocalGuildRankingRules.Ordered(_registry.Guilds,now);
        return Row(g) with {GuildClass=g.GuildClass,WeeklyVisitors=(uint)g.Members.Count(m=>m.LastSeen>=week),
            Rank=(uint)(Array.IndexOf(ranked,g)+1)};
    }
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
            // 1/1499 也被 NativeFinishedModule 用于非公会排行形状的登录查询：保持它原本的
            // “非空请求回显、空请求或未选角回 2”行为，只在自己接管的 4B 排行查询形状上发榜单。
            if(packet.Opcode==P.GuildRankingSearchOpcode)
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                bool selected=account is {} state&&LocalEntryRules.CanTownSync(state)&&LocalEntryRules.Owns(state,context.Session.Id);
                if(packet.Body.Length>0&&selected)
                {
                    await Ack(context,packet,packet.Body.ToArray(),token);
                    return new("NativeLoginQueryAccepted","guild ranking nonstandard body echoed");
                }
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                    [0,2,0,0,0,0,0,0]),token);
                return new("NativeLoginQueryRejected","op=1499");
            }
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
        catch(GuildSaveException e)
        {
            _log.LogWarning(e,"GuildSaveFailed Op={Op} Actor={Actor}",packet.Opcode,self.Id);
            await Ack(context,packet,P.Fail(P.ErrorGeneric),token);
            return new("LocalGuildRejected","guild save failed");
        }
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
        await AdvanceGuildsAsync(token);
        if(Current(context.Session,self.Id) is not {} selection)
        {await Ack(context,packet,P.Fail(P.ErrorState),token);return "selection changed";}
        LocalGuildStorage? persisted=null;
        if(r.Opcode is P.CargoOpcode or P.CargoMoveOpcode or P.CargoPushOpcode or P.CargoPopOpcode or P.DisbandOpcode or P.LeaveOpcode
            &&CargoStore is {} storage&&_registry.Of(self.Id) is {} current)
        {
            persisted=await storage.ReadGuildStorageAsync(current.Id,current.CreatedAt,token);
            if(persisted is not null)
            {
                if(current.CargoRevision==0&&current.Cargo.Count!=0)
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "cargo: conflicting legacy storage";}
                current.Cargo=[..persisted.Items];current.CargoRevision=persisted.Revision;
            }
            else if(current.CargoRevision!=0)
            {await Ack(context,packet,P.Fail(P.ErrorState),token);return "cargo: storage changed";}
        }
        switch(r.Opcode)
        {
            case P.PointHistoryOpcode:
            {
                var guild=_registry.Of(self.Id);
                P.PointHistoryRow[] rows=guild is null?[]:guild.PointHistory.Take(50)
                    .Select(x=>new P.PointHistoryRow(x.At,x.Name,x.Action,x.Delta,x.Balance)).ToArray();
                await Ack(context,packet,P.PointHistory(rows),token);
                return $"point history guild={guild?.Id} rows={rows.Length}";
            }
            case P.CargoUpgradeOpcode:
                return await UpgradeCargoAsync(packet,context,self,selection,after,token);
            case P.CargoHistoryOpcode:
            {
                var guild=_registry.Of(self.Id);
                if(guild is null||!guild.Can(self.Id,LocalGuildRules.Cargo))
                {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "cargo history: denied";}
                IReadOnlyList<LocalGuildCargoLog> history=CargoStore is null?[]:
                    await CargoStore.ReadGuildCargoHistoryAsync(guild.Id,guild.CreatedAt,token);
                var rows=history.Select(x=>new P.CargoHistoryRow(x.Name,x.Action,x.At,x.Item,x.Count)).ToArray();
                await Ack(context,packet,P.CargoHistory(rows),token);
                return $"cargo history guild={guild.Id} rows={rows.Length}";
            }
            case P.CargoPushOpcode:
            case P.CargoPopOpcode:
            {
                var guild=_registry.Of(self.Id);
                if(!CargoTransfersEnabled||CargoStore is null||guild is null||selection.OpenCargo!=guild.Id
                    ||!guild.Can(self.Id,LocalGuildRules.Cargo)||r.Byte0!=0||persisted is null&&guild.Cargo.Count!=0)
                {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "cargo transfer: denied";}
                bool deposit=r.Opcode==P.CargoPushOpcode;
                var command=new LocalGuildCargoCommand(packet.Sequence,self.Id,persisted??new(guild.Id,guild.CreatedAt,0,[]),
                    guild.CargoCapacity,new(deposit,r.BagSlot,r.Cell,r.Value,r.Count));
                if((await context.Session.SubmitAsync(command,token)).Outcome is not LocalGuildCargoOutcome {Status:"Stored",Assets:{} bag,Plan:{} plan})
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "cargo transfer: rejected";}
                guild.Cargo=[..plan.Storage.Items];guild.CargoRevision=plan.Storage.Revision;
                var ack=new PacketWriter(10).U8(1);
                if(deposit)ack.U8(0).U16(plan.BagSlot).U32(r.Count).U16(r.Cell);
                else ack.U16(r.Cell).U8(0).U16(plan.BagSlot).U32(r.Count);
                await Ack(context,packet,ack.Bytes(),token);
                await Notice(context,13,LocalAssetsModule.BagPacket(bag),token);
                await Notice(context,P.CargoNoticeOpcode,CargoSnapshot(guild),token);
                after.Add(()=>PublishCargoAsync(guild.Id,self.Id,token));
                return $"cargo transfer guild={guild.Id} deposit={deposit} cell={r.Cell} count={r.Count}";
            }
            case P.CargoOpcode:
            {
                var guild=_registry.Of(self.Id);
                if(guild is null||!guild.Can(self.Id,LocalGuildRules.Cargo))
                {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "cargo: denied";}
                selection.OpenCargo=guild.Id;
                await Ack(context,packet,P.Ok(CargoSnapshot(guild)),token);
                return $"cargo guild={guild.Id} rows={guild.Cargo.Count}";
            }
            case P.CargoMoveOpcode:
            {
                var move=r.Move!;
                var error=_registry.MoveCargo(self.Id,move.From,move.SourceId,move.To,move.DestinationId,out var guild);
                if(error!=LocalGuildError.None||guild is null)
                {await Ack(context,packet,P.Fail((ushort)error),token);return $"cargo move denied {error}";}
                if(persisted is null)Commit();
                else
                {
                    try
                    {
                        var moved=persisted with {Revision=checked(persisted.Revision+1),Items=[..guild.Cargo]};
                        await CargoStore!.MoveGuildStorageAsync(moved,token);
                        guild.CargoRevision=moved.Revision;
                    }
                    catch(Exception e)
                    {
                        guild.Cargo=[..persisted.Items];
                        if(e is OperationCanceledException)throw;
                        throw new GuildSaveException(e);
                    }
                }
                await Ack(context,packet,P.CargoMoved(move),token);
                await Notice(context,P.CargoNoticeOpcode,CargoSnapshot(guild),token);
                after.Add(()=>PublishCargoAsync(guild.Id,self.Id,token));
                return $"cargo moved guild={guild.Id} from={move.From} to={move.To}";
            }
            case P.RecommendOpcode:
            {
                var rows=_registry.Guilds.Where(g=>g.JoinMode!=2&&g.Master!=null&&g.Members.Count<LocalGuildRules.MemberLimit)
                    .OrderByDescending(g=>g.Experience).ThenBy(g=>g.Id).Take(10).Select(Row).ToArray();
                await Ack(context,packet,P.Recommendations(rows),token);
                return $"recommended guilds={rows.Length}";
            }
            case P.BoardOpcode:
            {
                if(r.Byte0>2||r.Byte0==2&&!LocalGuildRules.ValidTags(r.Value))
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "board: invalid search";}
                var all=_registry.Guilds.Where(g=>r.Byte0==2?(g.Tags&r.Value)==r.Value:
                    (r.Byte0==1?g.Master?.Name??"":g.Name).Contains(r.Text,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(g=>g.Members.Count).ThenBy(g=>g.Id).ToArray();
                int page=r.Byte0==2?r.Byte1:0;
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
            case P.GuildRankingOpcode:
            {
                var guild=_registry.Of(self.Id);
                await Ack(context,packet,guild is null?P.GuildRanking(0,NoScores,NoScores,0):RankingPacket(guild),token);
                return $"guild ranking guild={guild?.Id??0}";
            }
            case P.GuildRankingSearchOpcode:
            {
                // 每次登录都会查询；回包按行定长，只发前 100 名，避免公会多时超出发包上限。
                var now=_clock.GetUtcNow();
                var rows=LocalGuildRankingRules.Ordered(_registry.Guilds,now).Take(100)
                    .Select((g,i)=>new P.RankingRow(g.Id,(uint)(i+1),LocalGuildRankingRules.Total(g,now),g.Name,g.Master?.Name??"",(ushort)g.Members.Count,g.GuildClass)).ToArray();
                await Ack(context,packet,P.GuildRankingSearch(r.Byte0,0,rows),token);
                return $"guild ranking search mode={r.Byte0} category={r.Byte1} page={r.Value} rows={rows.Length}";
            }
            case P.JoinInfoOpcode:
            {
                await Notice(context,P.MembershipNoticeOpcode,PendingState(self.Id),token);
                return "pending application";
            }
            case P.RefreshOpcode: case P.HallRefreshOpcode:
            {
                var guild=_registry.Of(self.Id);
                // 只有“公会晋阶”弹窗打开时客户端才发 C1761；窗口没开时它会丢掉弹窗信号，所以收到才算弹过。
                if(packet.Opcode==P.HallRefreshOpcode&&guild?.Member(self.Id) is {PromotionPending:true} promoted)
                {promoted.PromotionPending=false;Commit();}
                var state=StatePackets(self.Id,guild,await OnlineMapAsync(token));
                await SendStateAsync(ToContext(context),state,token);
                return $"refresh guild={guild?.Id}";
            }
            case P.HongbaoListOpcode: case P.HongbaoHistoryOpcode: case P.HongbaoGiveOpcode: case P.HongbaoTakeOpcode:
                return await HongbaoAsync(r,packet,context,self,after,token);
            case P.SmallGroupOpcode:
                return await SmallGroupAsync(r.Group!,packet,context,self,after,token);
            case P.SmallGroupInfoOpcode:
            {
                var guild=_registry.Of(self.Id);
                var group=guild?.SmallGroups.FirstOrDefault(g=>g.Id==r.Value);
                await Ack(context,packet,P.SmallGroupInfo(group is null?null:GroupRow(guild!,group)),token);
                return $"small group info id={r.Value}";
            }
            case P.HallActionOpcode:
                return await HallActionAsync(r,packet,context,self,token);
            case P.MemberGradesOpcode:
            {
                if(_registry.Of(self.Id) is not {} guild)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "member grades: not member";}
                await Ack(context,packet,MemberGrades(guild),token);
                return $"member grades guild={guild.Id} rows={guild.Members.Count}";
            }
            case P.AttendanceOpcode:
            {
                if(_registry.Of(self.Id) is not {} guild)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "attendance: not member";}
                var online=await OnlineMapAsync(token);
                var now=_clock.GetUtcNow();
                long start=LocalCashPurchaseLimits.DayStart(now),end=now.ToUnixTimeSeconds();
                var names=guild.Members.Where(m=>online.ContainsKey(m.Id)
                        ||m.LastSeen>0&&m.LastSeen>=start&&m.LastSeen<=end)
                    .OrderBy(m=>m.Id).Select(m=>m.Name).ToArray();
                await Ack(context,packet,P.Attendance(names),token);
                return $"attendance guild={guild.Id} rows={names.Length}";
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
                await Ack(context,packet,P.Detail(DetailRow(g),LocalGuildRules.MemberLimit),token);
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
                if(r.Text.Contains('\uFFFD')||r.Text.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n')))
                {await Ack(context,packet,P.Fail(P.ErrorPromoterMissing),token);return "promotion: invalid";}
                selection.Draft=new CreateDraft(draft.Name,r.Text.Trim());
                await Ack(context,packet,P.Ok(),token);
                return "promotion ok";
            }
            case P.CreatePermitOpcode:
                return await CreatePermitAsync(r,packet,context,self,selection,after,token);
            case P.CreatePermitReplyOpcode:
                return await CreatePermitReplyAsync(r,packet,context,selection,after,token);
            case P.CreateOpenOpcode:
            case P.CreateCancelOpcode:
                if(selection.Draft is {Founder:{} key} draftToCancel&&_world is not null)
                {
                    var peer=(await _world.OnlinePeersAsync(token,includeDungeon:true)).FirstOrDefault(p=>p.Actor==key.Actor);
                    if(peer is not null&&Current(peer.Session,key.Actor) is {} recipient&&recipient.Key==key
                        &&recipient.Permit?.Draft==draftToCancel)
                    {
                        recipient.Permit=null;
                        after.Add(async()=>await _world.SendToActorAsync(key.Actor,0,P.CreateCancelNoticeOpcode,[],token));
                    }
                }
                selection.Draft=null;
                // C158 仅打开创建窗口，重新核名和取得担保前不能沿用旧草稿。无 S158。
                if(r.Opcode==P.CreateOpenOpcode)return "creation opened";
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
                    if(peer is null||Current(peer.Session,peer.Actor)?.Key!=founderKey)
                    {await Ack(context,packet,P.Fail(P.ErrorState),token);return "create: founder selection changed";}
                    founder=CharacterOf(peer);
                }
                if(Current(context.Session,self.Id)!=selection)
                {await Ack(context,packet,P.Fail(P.ErrorState),token);return "create: selection changed";}
                _registry.PendingOf(self.Id,out var previous);
                LocalGuild? founderPrevious=null;
                if(founder is not null)_registry.PendingOf(founder.Id,out founderPrevious);
                var (guild,error)=_registry.Create(self,draft.Name,draft.Promotion,founder,Now);
                if(guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"create rejected {error}";}
                Commit();
                selection.Draft=null;
                await Ack(context,packet,P.Ok(),token);
                await Notice(context,P.CreatedNoticeOpcode,P.Created(guild.Id,guild.Name),token);
                after.Add(()=>RefreshAsync(self.Id,guild.Id,token,context));
                if(founder is not null)QueueJoin(after,guild,founder.Id,founder.Name,token);
                if(previous is not null)after.Add(()=>PublishApplicationsAsync(previous.Id,token));
                if(founderPrevious is not null&&founderPrevious!=previous)after.Add(()=>PublishApplicationsAsync(founderPrevious.Id,token));
                return $"created guild={guild.Id} name={guild.Name} founder={founder?.Id}";
            }
            case P.MemberListOpcode: case P.MemberListNextOpcode: case P.MemberListAllOpcode: case P.MemberListAllNextOpcode:
            {
                var guild=_registry.Of(self.Id);
                if(r.Opcode==P.MemberListAllOpcode&&r.Value==0&&guild is null)
                {await Ack(context,packet,P.MemberList(r.Opcode,0,"",[]),token);return "member list: empty";}
                if(guild is null){await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "member list: not member";}
                if(r.Opcode==P.MemberListAllOpcode&&r.Value!=0&&r.Value!=guild.Id)
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "member list: different guild";}
                _memberListOpened[self.Id]=r.Opcode is P.MemberListAllOpcode or P.MemberListAllNextOpcode
                    ?P.MemberListAllOpcode:P.MemberListOpcode;
                if(_registry.Touch(self,Now))Commit();
                var online=await OnlineMapAsync(token);
                var send=ToContext(context);
                await SendStateAsync(send,StatePackets(self.Id,guild,online),token);
                bool next=r.Opcode is P.MemberListNextOpcode or P.MemberListAllNextOpcode;
                // 右键菜单有时先于 C1447 构建，首屏成员行到达前先安装本会的职级表。
                IReadOnlyList<P.MemberRow> rows=next?[]:Rows(guild,online);
                if(!next)
                {
                    if(_world is not null)await _world.RegisterGuildRosterAsync(context.Session,self.Id,rows,token);
                    await send(1,P.MemberGradesOpcode,MemberGrades(guild),token);
                }
                await Ack(context,packet,P.MemberList(r.Opcode,guild.Id,guild.Name,rows),token);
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
                if(recipient.Invite is {} pending&&pending.Expires>_clock.GetUtcNow()
                    &&(pending.Inviter!=self.Id||pending.GuildId!=guild.Id)
                    &&_registry.Of(pending.Inviter) is {} origin&&origin.Id==pending.GuildId
                    &&origin.Can(pending.Inviter,LocalGuildRules.Invite))
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "invite: another invitation pending";}
                var push=P.InvitePush(DetailRow(guild),self.Name,LocalGuildRules.MemberLimit);
                recipient.Invite=new(guild.Id,self.Id,_clock.GetUtcNow().AddSeconds(120));
                await Ack(context,packet,P.Ok(),token);
                after.Add(async()=>await _world!.SendToActorAsync(target.Actor,0,P.InvitePushOpcode,push,token));
                return $"invite sent target={target.Actor} guild={guild.Id}";
            }
            case P.InviteReplyOpcode:
            {
                if(r.Byte0>1||packet.Body.AsSpan(Math.Min(1,packet.Body.Length)).ContainsAnyExcept((byte)0)
                    ||selection.Invite is not {} invite||invite.Expires<=_clock.GetUtcNow())
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "invite reply: none pending";}
                selection.Invite=null;
                if(r.Byte0!=1)
                {
                    await Ack(context,packet,P.Ok(),token);
                    after.Add(async()=>await _world!.SendToActorAsync(invite.Inviter,0,P.InviteResultOpcode,P.InviteResult(false,self.Name),token));
                    return "invite declined";
                }
                var error=_registry.CheckInvite(invite.Inviter,self.Id,out var guild);
                if(error!=LocalGuildError.None||guild?.Id!=invite.GuildId)
                {await Ack(context,packet,P.Fail(error==LocalGuildError.None?P.ErrorGeneric:(ushort)error),token);return "invite no longer valid";}
                _registry.PendingOf(self.Id,out var previous);
                error=_registry.Join(invite.GuildId,self,Now);
                if(error!=LocalGuildError.None){await Ack(context,packet,P.Fail((ushort)error),token);return $"join rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(async()=>await _world!.SendToActorAsync(invite.Inviter,0,P.InviteResultOpcode,P.InviteResult(true,self.Name),token));
                QueueJoin(after,guild,self.Id,self.Name,token,context);
                if(previous is not null)after.Add(()=>PublishApplicationsAsync(previous.Id,token));
                return $"joined guild={guild.Id}";
            }
            case P.LeaveOpcode:
            {
                bool self_=string.IsNullOrWhiteSpace(r.Text)||LocalGuildRules.SameName(r.Text,self.Name);
                if(self_)
                {
                    // GM 开启禁止退会后，角色不能主动退出公会（包括会长单独退出即解散）。
                    if(_registry.State.BlockLeave)
                    {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "leave blocked by GM switch";}
                    var groups=_registry.Of(self.Id) is {} own?GroupRows(own):[];
                    var error=_registry.Leave(self.Id,out var guild,out bool disbanded);
                    if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"leave rejected {error}";}
                    Commit();
                    if(!disbanded)QueueGroups(after,guild,groups,token);
                    await Ack(context,packet,P.Left(1,self.Name,guild.Name),token);
                    after.Add(()=>RefreshAsync(self.Id,0,token,context));
                    if(disbanded)ClearApplicants(after,guild,token);
                    else after.Add(()=>PublishGuildAsync(guild.Id,self.Id,token,
                        (P.LeftNoticeOpcode,P.Departed(guild.Id,guild.Name,self.Id,self.Name,1))));
                    return $"left guild={guild.Id} disbanded={disbanded}";
                }
                else
                {
                    var groups=_registry.Of(self.Id) is {} own?GroupRows(own):[];
                    var error=_registry.Kick(self.Id,r.Text,out var guild,out var removed);
                    if(error!=LocalGuildError.None||guild is null||removed is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"kick rejected {error}";}
                    Commit();
                    QueueGroups(after,guild,groups,token);
                    await Ack(context,packet,P.Left(2,removed.Name,guild.Name),token);
                    after.Add(()=>RefreshAsync(removed.Id,0,token));
                    after.Add(()=>PublishGuildAsync(guild.Id,0,token,
                        (P.LeftNoticeOpcode,P.Departed(guild.Id,guild.Name,removed.Id,removed.Name,2))));
                    return $"kicked {removed.Id} from guild={guild.Id}";
                }
            }
            case P.DelegateOpcode:
            {
                var groups=_registry.Of(self.Id) is {} own?GroupRows(own):[];
                var error=_registry.Delegate(self.Id,r.Text,out var guild,out var target);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"delegate rejected {error}";}
                Commit();
                QueueGroups(after,guild,groups,token);
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,(P.MasterNoticeOpcode,P.MasterChanged(target!.Name)),target.Id,self.Id));
                return $"delegated guild={guild.Id} to {target!.Id}";
            }
            case P.GradeOpcode:
            {
                var groups=_registry.Of(self.Id) is {} own?GroupRows(own):[];
                var error=_registry.ChangeGrade(self.Id,r.Text,r.Byte1,out var guild,out var target);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"grade rejected {error}";}
                Commit();
                QueueGroups(after,guild,groups,token);
                await Ack(context,packet,P.GradeChanged(r.Byte0,target!.Name,r.Byte1),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,appointed:target.Id));
                return $"grade {target.Id}={r.Byte1}";
            }
            case P.PermissionsOpcode: case P.GradeNameOpcode:
            {
                LocalGuild? guild;
                var error=r.Opcode==P.PermissionsOpcode
                    ?_registry.ChangePermissions(self.Id,r.Byte0,r.Value,out guild)
                    :_registry.RenameGrade(self.Id,r.Byte0,r.Text,out guild);
                if(error!=LocalGuildError.None||guild is null)
                {await Ack(context,packet,P.Fail((ushort)error),token);return $"role settings rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                byte editedGrade=r.Opcode==P.PermissionsOpcode?r.Byte0:(byte)0;
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,editedGrade:editedGrade));
                return $"role settings guild={guild.Id} grade={r.Byte0}";
            }
            case P.NoticeOpcode:
            {
                var error=_registry.SetNotice(self.Id,r.Text,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"notice rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,(P.MessageNoticeOpcode,P.Message(guild.Notice))));
                return "notice set";
            }
            case P.RepresentativeOpcode:
            {
                var guild=_registry.Of(self.Id);
                var snapshot=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var target=guild?.Members.FirstOrDefault(m=>LocalGuildRules.SameName(m.Name,r.Text));
                if(guild is null||target is null||r.Byte0!=P.MemberRegion||string.IsNullOrWhiteSpace(r.Text)
                    ||target.Account!=self.Account||!snapshot.Characters.Any(c=>c.Id==target.Id&&LocalGuildRules.SameName(c.Name,target.Name)))
                {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "representative: character not owned in this guild";}
                HashSet<uint> changed=[];
                foreach(var group in _registry.Guilds)
                    foreach(var member in group.Members.Where(m=>m.Account==self.Account))
                    {
                        bool active=ReferenceEquals(member,target);
                        if(member.Representative==active)continue;
                        member.Representative=active;
                        changed.Add(group.Id);
                    }
                if(changed.Count!=0)Commit();
                await Ack(context,packet,P.Ok(),token);
                foreach(uint id in changed)after.Add(()=>PublishGuildAsync(id,0,token));
                return $"representative actor={target.Id} guild={guild.Id}";
            }
            case P.MemoOpcode:
            {
                var error=_registry.SetMemo(self.Id,r.Text,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return "memo rejected";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token,(P.MemoNoticeOpcode,P.Memo(self.Name,r.Text))));
                return $"memo set guild={guild.Id}";
            }
            case P.RecruitmentOpcode:
            {
                var error=_registry.SetRecruitment(self.Id,r.Value,r.Text,r.Byte0,r.Tags,r.Byte1,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return "recruitment rejected";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                after.Add(()=>PublishGuildAsync(guild.Id,0,token));
                return $"recruitment set guild={guild.Id} mask={r.Value}";
            }
            case P.DisbandOpcode:
            {
                if(_registry.State.BlockLeave)
                {await Ack(context,packet,P.Fail((ushort)LocalGuildError.Forbidden),token);return "disband blocked by GM switch";}
                var members=_registry.Of(self.Id)?.Members.Select(m=>m.Id).ToArray()??[];
                var error=_registry.Disband(self.Id,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"disband rejected {error}";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                foreach(var id in members)after.Add(()=>RefreshAsync(id,0,token,id==self.Id?context:null));
                ClearApplicants(after,guild,token);
                return $"disbanded guild={guild.Id}";
            }
            case P.ApplyOpcode:
            {
                _registry.PendingOf(self.Id,out var previous);
                var error=_registry.Apply(r.Text,self,r.Text2,Now,out var guild);
                if(error!=LocalGuildError.None||guild is null){await Ack(context,packet,P.Fail((ushort)error),token);return $"apply rejected {error}";}
                Commit();
                await Ack(context,packet,P.Applied(Row(guild)),token);
                if(previous is not null&&(previous!=guild||guild.JoinMode==1))
                    after.Add(()=>PublishApplicationsAsync(previous.Id,token));
                if(guild.JoinMode==1)
                {
                    QueueJoin(after,guild,self.Id,self.Name,token,context);
                    return $"apply joined immediately guild={guild.Id}";
                }
                await Notice(context,P.MembershipNoticeOpcode,PendingState(self.Id),token);
                after.Add(()=>PublishApplicationsAsync(guild.Id,token));
                return $"applied guild={guild.Id}";
            }
            case P.CancelApplyOpcode:
            {
                _registry.PendingOf(self.Id,out var pending);
                var error=_registry.CancelApply(self.Id,r.Value);
                if(error!=LocalGuildError.None){await Ack(context,packet,P.Fail((ushort)error),token);return "cancel apply: none";}
                Commit();
                await Ack(context,packet,P.Ok(),token);
                await Notice(context,P.MembershipNoticeOpcode,PendingState(self.Id),token);
                if(pending is not null)after.Add(()=>PublishApplicationsAsync(pending.Id,token));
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
                if(approve)QueueJoin(after,guild,application!.Id,application.Name,token);
                else after.Add(()=>PublishPendingAsync(application!.Id,token));
                after.Add(()=>PublishApplicationsAsync(guild.Id,token));
                return $"application {r.Value} approve={approve}";
            }
            case P.ApplyListOpcode:
            {
                var guild=_registry.Of(self.Id);
                var rows=guild is not null&&guild.Can(self.Id,LocalGuildRules.Decide)?Applicants(guild):[];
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

    /// <summary>扣个人费用（公会硬币道具、金币）并刷新背包；公共资金由名册扣。</summary>
    private static async Task<bool> PayAsync(RouteContext context,LocalGuildBenefitSpec spec,CancellationToken token)
    {
        if(spec.GuildCoinCost==0&&spec.GoldCost==0)return true;
        var fee=(LocalGuildFeeOutcome)(await context.Session.SubmitAsync(new LocalGuildFeeCommand(spec.GuildCoinCost,spec.GoldCost),token)).Outcome!;
        if(fee.Paid)await Notice(context,13,LocalAssetsModule.BagPacket(fee.Assets),token);
        return fee.Paid;
    }
    /// <summary>推进到期的升级和生产，返回等待发邮件的产物。</summary>
    internal async Task<(ushort Actor,string Account,LocalGuildDelivery Delivery)[]> DeliveriesAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await AdvanceGuildsAsync(token);
            return _registry.Guilds.SelectMany(g=>g.Members).SelectMany(m=>m.Deliveries.Select(d=>(m.Id,m.Account,d))).ToArray();
        }
        finally{_gate.Release();}
    }
    internal async Task DeliveredAsync(ushort actor,Guid key,CancellationToken token)
    {
        var online=await OnlineMapAsync(token);GuildStatePackets state;
        await _gate.WaitAsync(token);
        try
        {
            var guild=_registry.Of(actor);
            if(guild?.Member(actor)?.Deliveries.RemoveAll(d=>d.Key==key) is not >0)return;
            Commit();
            state=StatePackets(actor,guild,online);
        }
        finally{_gate.Release();}
        await SendStateAsync(ToActor(actor),state,token);
    }

    private async ValueTask<string> HallActionAsync(P.Request r,WirePacket packet,RouteContext context,LocalGuildCharacter self,CancellationToken token)
    {
        if(r.Value==3)
        {
            LocalGuild? guild;LocalGuildMember? member;LocalGuildBenefitSpec? spec;LocalGuildBenefitEntry? entry;
            long purchaseTime=Now;
            LocalGuildError error=_registry.PurchaseBenefit(self.Id,r.NpcId,r.Arg0,purchaseTime,false,out guild,out member,out spec,out entry);
            if(error==LocalGuildError.None)error=await PayAsync(context,spec!,token)
                ?_registry.PurchaseBenefit(self.Id,r.NpcId,r.Arg0,purchaseTime,true,out guild,out member,out spec,out entry):LocalGuildError.InsufficientBenefitFunds;
            if(error!=LocalGuildError.None||guild is null||member is null||spec is null)
            {
                await Ack(context,packet,P.HallAction(3,(uint)error),token);
                return $"hall benefit id={r.Arg0} npc={r.NpcId} rejected {error}";
            }
            Commit();
            await Ack(context,packet,P.HallAction(3),token);
            if(LocalGuildHallRules.IsTrainerBenefit(spec.BenefitId))
                await Notice(context,P.TrainerBuffNoticeOpcode,HallTrainerBuffs(guild,member),token);
            else
            {
                var row=new P.BenefitRow(entry!.BenefitId,entry.CountOrValue,entry.ExpireAt);
                await Notice(context,P.BenefitInfoNoticeOpcode,P.BenefitInfo(row),token);
                await Notice(context,P.BenefitInfoAllNoticeOpcode,HallBenefits(guild,member),token);
                if(spec.IsCommon)
                {
                    var state=StatePackets(self.Id,guild,await OnlineMapAsync(token));
                    if(state.Management is not null)await Notice(context,P.ManagementNoticeOpcode,state.Management,token);
                }
            }
            return $"hall benefit id={spec.BenefitId} npc={r.NpcId} kind={spec.Kind} common={spec.IsCommon}";
        }
        if(r.Value is 4 or 5)
        {
            LocalGuild? guild;LocalGuildBenefitEntry? craft;LocalGuildError error;
            if(r.Value==5)error=_registry.CancelCraft(self.Id,r.Arg0,out guild,out craft);
            else
            {
                error=_registry.StartCraft(self.Id,r.Arg0,Now,false,out guild,out var spec,out craft);
                if(error==LocalGuildError.None)error=await PayAsync(context,spec!,token)
                    ?_registry.StartCraft(self.Id,r.Arg0,Now,true,out guild,out spec,out craft):LocalGuildError.CraftFunds;
            }
            if(error!=LocalGuildError.None)
            {
                await Ack(context,packet,P.HallAction(r.Value,(uint)error),token);
                return $"hall craft action={r.Value} id={r.Arg0} rejected {error}";
            }
            Commit();
            await Ack(context,packet,P.HallAction(r.Value),token);
            await Notice(context,P.BenefitInfoNoticeOpcode,P.BenefitInfo(BenefitRow(craft!)),token);
            await SendStateAsync(ToContext(context),StatePackets(self.Id,guild,await OnlineMapAsync(token)),token);
            return $"hall craft action={r.Value} id={r.Arg0} ends={craft!.ExpireAt}";
        }
        if(r.Value==6)
        {
            var error=_registry.SaveTrainerSlots(self.Id,r.Args??[],Now,out var guild,out var member);
            if(error!=LocalGuildError.None||guild is null||member is null)
            {
                await Ack(context,packet,P.HallAction(6,(uint)error),token);
                return $"hall trainer slots rejected {error}";
            }
            Commit();
            await Ack(context,packet,P.HallAction(6),token);
            await Notice(context,P.TrainerBuffNoticeOpcode,HallTrainerBuffs(guild,member),token);
            return "hall trainer slots saved";
        }
        LocalGuild? actionGuild=null;LocalGuildFacility? changed=null;
        LocalGuildError failure=r.Value switch
        {
            1=>_registry.UpgradeFacility(self.Id,r.NpcId,Now,out actionGuild,out changed),
            2=>_registry.ContractFacility(self.Id,r.NpcId,r.Arg0,Now,out actionGuild,out changed),
            _=>LocalGuildError.InvalidHallAction
        };
        if(failure!=LocalGuildError.None||actionGuild is null||changed is null)
        {
            await Ack(context,packet,P.HallAction(r.Value,(uint)failure),token);
            return $"hall action={r.Value} npc={r.NpcId} rejected {failure}";
        }
        Commit();
        await Ack(context,packet,P.HallAction(r.Value),token);
        await Notice(context,P.NpcInfoNoticeOpcode,P.NpcInfo(HallRow(changed)),token);
        var updated=StatePackets(self.Id,actionGuild,await OnlineMapAsync(token));
        if(updated.Management is not null)await Notice(context,P.ManagementNoticeOpcode,updated.Management,token);
        await Notice(context,P.NpcInfoAllNoticeOpcode,updated.NpcAll!,token);
        await Notice(context,P.BenefitInfoAllNoticeOpcode,updated.Benefits!,token);
        await Notice(context,P.TrainerBuffNoticeOpcode,updated.TrainerBuff!,token);
        return $"hall action={r.Value} npc={r.NpcId} arg={r.Arg0}";
    }

    private async ValueTask<string> CreatePermitAsync(P.Request r,WirePacket packet,RouteContext context,LocalGuildCharacter self,Selection selection,
        List<Func<ValueTask>> after,CancellationToken token)
    {
        if(selection.Draft is not {HasPromotion:true} previous)
        {await Ack(context,packet,P.Fail(P.ErrorGeneric),token);return "permit: draft incomplete";}
        var founder=string.IsNullOrWhiteSpace(r.Text)||LocalGuildRules.SameName(r.Text,self.Name)?null:await FindOnlineAsync(r.Text,token);
        // 每次重新请求授权都生成独立的草稿，旧确认窗不能授权新一轮。
        var draft=selection.Draft=new CreateDraft(previous.Name,previous.Promotion);
        if(founder is not null&&founder.Actor!=self.Id)
        {
            if(_registry.Of(founder.Actor) is not null)
            {await Ack(context,packet,P.Fail(P.ErrorAlreadyMember),token);return "permit: founder already in guild";}
            // 原生流程：在线发起人收到 0/672 确认窗（0x116），C734 回复后给创建人 0/673。
            if(Current(founder.Session,founder.Actor) is not {} recipient)
            {await Ack(context,packet,P.Fail(P.ErrorState),token);return "permit: founder changed";}
            if(recipient.Permit is {} pending&&pending.Actor!=self.Id&&pending.Expires>_clock.GetUtcNow()
                &&pending.Creator.TryGetTarget(out var owner)&&Current(owner,pending.Actor)?.Draft==pending.Draft)
            {await Ack(context,packet,P.Fail(P.ErrorState),token);return "permit: another request pending";}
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
            if(g is null)
            {
                if(_registry.PendingOf(c.Id,out var pending) is not null&&pending is not null&&!guilds.Contains(pending))
                    guilds.Add(pending);
                continue;
            }
            if(!guilds.Contains(g))guilds.Add(g);
            mappings.Add((g.Id,c.Name));
        }
        return (guilds,mappings);
    }
    private async ValueTask<Dictionary<ushort,LocalPartyWorld.OnlinePeer>> OnlineMapAsync(CancellationToken token)
    {
        if(_world is null)return [];
        var result=new Dictionary<ushort,LocalPartyWorld.OnlinePeer>();
        // 副本内只隐藏城镇坐标，仍计入公会在线人数。邀请和创建确认继续只找城镇角色。
        foreach(var p in await _world.OnlinePeersAsync(token,includeDungeon:true))result[p.Actor]=p;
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
    private IReadOnlyList<P.MemberRow> Rows(LocalGuild guild,Dictionary<ushort,LocalPartyWorld.OnlinePeer> online)
    {
        long now=Now;
        return guild.Members.OrderBy(m=>m.Grade).ThenBy(m=>m.Name,StringComparer.Ordinal).Select(m=>
        {
            bool on=online.TryGetValue(m.Id,out var peer);
            return new P.MemberRow(m.Id,m.Name,m.Memo,m.Level,m.Job,m.Grow,m.Grade,on,on?peer!.Channel:P.OfflineChannel,
                on?0u:(uint)Math.Clamp(now-Math.Max(m.LastSeen,m.JoinedAt),1,uint.MaxValue),m.Representative);
        }).ToArray();
    }
    private static byte OnlineChannel(LocalGuild guild,Dictionary<ushort,LocalPartyWorld.OnlinePeer> online)
    {
        foreach(var member in guild.Members)
            if(online.TryGetValue(member.Id,out var peer))return peer.Channel;
        return 0;
    }
    private static byte[] MemberGrades(LocalGuild guild)
        =>P.MemberGrades(guild.Id,guild.Members.OrderBy(m=>m.Id).Select(m=>(m.Name,m.Grade)).ToArray());
    private static P.Management ManagementOf(LocalGuild g,int online,byte channel=0)
        =>new(g.Name,(ushort)g.Members.Count,(ushort)online,g.Notice,g.Level,g.Experience,g.Master?.Name??"",g.Promotion,
            // 客户端打开小组页时可能先查第 0 行；仅补齐显示，不在服务端授予职级 0 权限。
            Enumerable.Range(0,6).Select(i=>(i==0?LocalGuildRules.PermissionMask:g.PermissionsFor(i),g.GradeName(i))).ToArray(),
            LocalGuildRules.MemberLimit,g.JoinMode,g.Tags,IsMaster:true,GuildClass:g.GuildClass,
            GuildPoints:g.GuildPoints,TodayExperience:g.TodayExperience,PublicFunds:g.PublicFunds,GuildCrystal:g.GuildCrystal,
            CreatedAt:(uint)Math.Clamp(g.CreatedAt,0,uint.MaxValue),PromotionState:g.Facility(LocalGuildHallRules.GuardianStoneNpcId).UpgradeEndsAt>0?(byte)4:(byte)0,
            CurrentChannel:channel);

    private static P.HallNpcRow HallRow(LocalGuildFacility f)=>new(f.NpcId,f.Level,f.UpgradeEndsAt,f.ContractEndsAt);
    private static P.HallNpcRow[] HallRows(LocalGuild guild)
        =>guild.Facilities.OrderBy(f=>Array.IndexOf(LocalGuildHallRules.FacilityIds,f.NpcId)).Select(HallRow).ToArray();
    private static P.BenefitRow BenefitRow(LocalGuildBenefitEntry e)=>new(e.BenefitId,e.CountOrValue,e.ExpireAt);
    private static byte[] HallBenefits(LocalGuild guild,LocalGuildMember? member)
        =>P.BenefitInfoAll(guild.CommonBenefits.Select(BenefitRow).ToArray(),member?.Benefits.Select(BenefitRow).ToArray()??[]);
    // N1822：锁定/可买按当前契约和教官等级计算，不能把可买写进个人存档。
    private byte[] HallTrainerBuffs(LocalGuild guild,LocalGuildMember? member)
    {
        byte level=guild.ActiveTrainerLevel(Now);
        if(level==0||member is null)return P.EmptyTrainerBuffInfo();
        Span<byte> slots=stackalloc byte[LocalGuildHallRules.TrainerBuffSlots];
        for(int i=0;i<slots.Length;i++)
        {
            byte saved=member.TrainerBuffStates[i];
            var spec=LocalGuildHallRules.BenefitSpecs[5001u+(uint)i];
            slots[i]=spec.RequiredNpcLevel>level?(byte)0:saved is 2 or 3?saved:(byte)1;
        }
        return P.TrainerBuffInfo(slots);
    }
    private static P.ApplicantRow[] Applicants(LocalGuild guild)
        =>guild.Applications.Select(a=>new P.ApplicantRow(a.Id,a.Name,a.Job,a.Grow,a.Level,a.Message)).ToArray();
    private static byte[] CargoSnapshot(LocalGuild guild)
        =>P.Cargo(guild.CargoCapacity,guild.Cargo.Select(LocalAssetsModule.ItemView).ToArray());
    private async ValueTask PublishCargoAsync(uint guildId,ushort sender,CancellationToken token)
    {
        if(_world is null)return;
        var peers=await _world.OnlinePeersAsync(token);
        List<ushort> viewers=[];
        byte[] snapshot;
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.Find(guildId) is not {} guild)return;
            foreach(var peer in peers)
                if(peer.Actor!=sender&&guild.Can(peer.Actor,LocalGuildRules.Cargo)
                    &&Current(peer.Session,peer.Actor)?.OpenCargo==guildId)viewers.Add(peer.Actor);
            if(viewers.Count==0)return;
            snapshot=CargoSnapshot(guild);
        }
        finally{_gate.Release();}
        foreach(var actor in viewers)await _world.SendToActorAsync(actor,0,P.CargoNoticeOpcode,snapshot,token);
    }
    private byte[] PendingState(ushort actor)
        =>P.Membership(_registry.PendingOf(actor,out var pending) is not null&&pending is not null?Row(pending):null);
    private void ClearApplicants(List<Func<ValueTask>> after,LocalGuild guild,CancellationToken token)
    {
        foreach(var application in guild.Applications)after.Add(()=>PublishPendingAsync(application.Id,token));
    }
    private async ValueTask PublishPendingAsync(ushort actor,CancellationToken token)
    {
        if(_world is null)return;
        byte[] body;
        await _gate.WaitAsync(token);
        try{body=PendingState(actor);}finally{_gate.Release();}
        await _world.SendToActorAsync(actor,0,P.MembershipNoticeOpcode,body,token);
    }
    private async ValueTask PublishApplicationsAsync(uint guildId,CancellationToken token)
    {
        if(_world is null)return;
        byte[] body;
        ushort[] recipients;
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.Find(guildId) is not {} guild)return;
            recipients=guild.Members.Where(m=>guild.Can(m.Id,LocalGuildRules.Decide)).Select(m=>m.Id).ToArray();
            body=P.ApplyList(Applicants(guild));
        }
        finally{_gate.Release();}
        foreach(var actor in recipients)await _world.SendToActorAsync(actor,1,P.ApplyListOpcode,body,token);
    }

    // 在锁内快照，在线投递时不再枚举可变的公会名单。
    private sealed record GuildStatePackets(byte[] Label,byte[]? Management,byte[] Grade,byte[] Pending,
        byte[]? NpcAll,byte[]? Benefits,byte[]? TrainerBuff);
    private GuildStatePackets StatePackets(ushort actor,LocalGuild? guild,Dictionary<ushort,LocalPartyWorld.OnlinePeer> online)
    {
        var member=guild?.Member(actor);
        var management=guild is null?null:ManagementOf(guild,guild.Members.Count(m=>online.ContainsKey(m.Id)),OnlineChannel(guild,online));
        if(member is {PromotionPending:true})management=management! with {PromotionState=1};
        return new(P.ActorGuild(actor,guild?.Id??0,guild?.Name??""),
            management is null?null:P.ManagementState(management with {IsMaster=member?.Grade==LocalGuildRules.MasterGrade}),
            P.Grade(member?.Grade??100),PendingState(actor),
            guild is null?null:P.NpcInfoAll(HallRows(guild)),
            guild is null?null:HallBenefits(guild,member),
            guild is null?null:HallTrainerBuffs(guild,member));
    }
    private delegate ValueTask Sender(byte cls,ushort opcode,byte[] body,CancellationToken token);
    private static Sender ToContext(RouteContext context)
        =>(cls,opcode,body,token)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,0,body),token);
    private Sender ToActor(ushort actor)=>async(cls,opcode,body,token)=>await _world!.SendToActorAsync(actor,cls,opcode,body,token);
    private static async ValueTask SendIdentityAsync(Sender send,GuildStatePackets state,CancellationToken token)
    {
        await send(0,P.ActorGuildNoticeOpcode,state.Label,token);
        if(state.Management is not null)await send(0,P.ManagementNoticeOpcode,state.Management,token);
        await send(0,P.GradeNoticeOpcode,state.Grade,token);
    }
    private static async ValueTask SendStateAsync(Sender send,GuildStatePackets state,CancellationToken token)
    {
        await SendIdentityAsync(send,state,token);
        await send(0,P.MembershipNoticeOpcode,state.Pending,token);
        if(state.NpcAll is not null)
        {
            await send(0,P.NpcInfoAllNoticeOpcode,state.NpcAll,token);
            await send(0,P.BenefitInfoAllNoticeOpcode,state.Benefits!,token);
            await send(0,P.TrainerBuffNoticeOpcode,state.TrainerBuff!,token);
        }
    }

    private void QueueJoin(List<Func<ValueTask>> after,LocalGuild guild,ushort actor,string name,CancellationToken token,RouteContext? context=null)
    {
        var joined=P.Joined(guild.Id,guild.Name,actor,name);
        after.Add(()=>RefreshAsync(actor,guild.Id,token,context,joined));
        after.Add(()=>PublishGuildAsync(guild.Id,actor,token,(P.JoinedNoticeOpcode,joined)));
    }
    /// <summary>创建、入会、退出、开除或解散后，刷新角色本人并向同场景更新头顶公会名。</summary>
    private async ValueTask RefreshAsync(ushort actor,uint expectedGuild,CancellationToken token,RouteContext? context=null,byte[]? joined=null)
    {
        var online=await OnlineMapAsync(token);
        if(!online.TryGetValue(actor,out var peer)&&context is null)return;
        GuildStatePackets state;
        byte[]? grades=null;
        (ushort Opcode,byte[] Body)[] groups=[];
        await _gate.WaitAsync(token);
        try
        {
            var guild=_registry.Of(actor);
            if((guild?.Id??0)!=expectedGuild||context is not null&&Current(context.Session,actor) is null)return;
            if(guild is null)
            {
                _memberListOpened.TryRemove(actor,out _);
                if(peer is not null&&Current(peer.Session,actor) is {} current)current.OpenCargo=null;
            }
            state=StatePackets(actor,guild,online);
            if(guild is not null){groups=GroupLists(guild);grades=MemberGrades(guild);}
        }
        finally{_gate.Release();}
        var send=context is null?ToActor(actor):ToContext(context);
        if(expectedGuild==0)
        {
            if(_world is not null)await _world.LeaveGuildRosterAsync(actor,token);
            await send(0,P.ResetNoticeOpcode,[],token);
        }
        if(joined is not null)await send(0,P.JoinedNoticeOpcode,joined,token);
        await SendStateAsync(send,state,token);
        foreach(var (opcode,body) in groups)await send(0,opcode,body,token);
        if(grades is not null)await send(1,P.MemberGradesOpcode,grades,token);
        if(_world is not null&&peer is not null)
            await _world.SendToSceneAsync(peer.Session,0,P.ActorGuildNoticeOpcode,state.Label,token);
    }
    /// <summary>给公会内的其他在线成员同步变更和 N70/N127，已打开成员窗口的同步成员列表。</summary>
    private async ValueTask PublishGuildAsync(uint guildId,ushort skip,CancellationToken token,
        (ushort Opcode,byte[] Body)? change=null,ushort appointed=0,ushort formerMaster=0,byte editedGrade=0)
    {
        if(_world is null)return;
        var online=await OnlineMapAsync(token);
        P.GuildRow summary;
        byte[] management,masterManagement;
        byte[]? grades=null;
        IReadOnlyList<P.MemberRow> rows;
        Dictionary<ushort,byte[]> applicationUpdates=[];
        HashSet<ushort> closeCargo=[];
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.Find(guildId) is not {} guild)return;
            summary=Row(guild);
            rows=Rows(guild,online);
            if(rows.Any(m=>m.Online&&_memberListOpened.ContainsKey(m.Id)))grades=MemberGrades(guild);
            var model=ManagementOf(guild,rows.Count(m=>m.Online),rows.FirstOrDefault(m=>m.Online)?.Channel??0);
            masterManagement=P.ManagementState(model);
            management=P.ManagementState(model with {IsMaster=false});
            if(appointed!=0||editedGrade!=0)
            {
                byte[]? applications=null;
                foreach(var row in rows.Where(m=>m.Online&&(m.Id==appointed||m.Id==formerMaster||m.Grade==editedGrade)))
                {
                    // S352 替换客户端缓存。收到新权限的成员立即看到待审名单，失权者立即清空。
                    applicationUpdates[row.Id]=guild.Can(row.Id,LocalGuildRules.Decide)
                        ?applications??=P.ApplyList(Applicants(guild)):P.ApplyList([]);
                    if(!guild.Can(row.Id,LocalGuildRules.Cargo)&&Current(online[row.Id].Session,row.Id) is {} selection
                        &&selection.OpenCargo==guildId)
                    {
                        selection.OpenCargo=null;
                        closeCargo.Add(row.Id);
                    }
                }
            }
        }
        finally{_gate.Release();}
        foreach(var member in rows)
        {
            if(member.Id==skip||!member.Online||!_membersOf.TryGetValue(member.Id,out var membership)||membership.Id!=guildId)continue;
            if(change is {} notice)await _world.SendToActorAsync(member.Id,0,notice.Opcode,notice.Body,token);
            if(member.Id==appointed||member.Id==formerMaster)
                await _world.SendToActorAsync(member.Id,0,P.AppointmentNoticeOpcode,P.Grade(member.Grade),token);
            await _world.SendToActorAsync(member.Id,0,P.ManagementNoticeOpcode,
                member.Grade==LocalGuildRules.MasterGrade?masterManagement:management,token);
            await _world.SendToActorAsync(member.Id,0,P.GradeNoticeOpcode,P.Grade(member.Grade),token);
            if(applicationUpdates.TryGetValue(member.Id,out var list))
                await _world.SendToActorAsync(member.Id,1,P.ApplyListOpcode,list,token);
            if(closeCargo.Contains(member.Id))
                await _world.SendToActorAsync(member.Id,0,P.CargoNoticeOpcode,P.Cargo(0,[]),token);
            if(_memberListOpened.TryGetValue(member.Id,out var opcode))
            {
                await _world.RegisterGuildRosterAsync(online[member.Id].Session,member.Id,rows,token);
                if(grades is not null)await _world.SendToActorAsync(member.Id,1,P.MemberGradesOpcode,grades,token);
                await _world.SendToActorAsync(member.Id,1,opcode,P.MemberList(opcode,summary.Id,summary.Name,rows),token);
            }
        }
    }

    // ------------------------------------------------------------ 上下线
    private async ValueTask OnPresenceAsync(LocalPartyWorld.OnlinePeer peer,bool online)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=cts.Token;
        // 场景就绪后再取会籍。等待期间可能已经加入、退出公会或换到另一连接。
        if(online)await Task.Delay(TimeSpan.FromSeconds(1),token);
        var map=await OnlineMapAsync(token);
        if(online&&(!map.TryGetValue(peer.Actor,out var current)||current.Session!=peer.Session))return;
        if(!online&&map.ContainsKey(peer.Actor))return;
        if(!online)_memberListOpened.TryRemove(peer.Actor,out _);
        LocalGuild? guild;
        GuildStatePackets? packets=null;
        byte[]? grades=null;
        bool autoJoined=false;string autoJoinedName="";
        byte[]? hongbao=null;
        await _gate.WaitAsync(token);
        try
        {
            if(online)await RecoverDonationsAsync(token);
            if(!online&&_selections.TryGetValue(peer.Session,out var state)&&state.Key.Actor==peer.Actor)
                _selections.Remove(peer.Session);
            guild=_registry.Of(peer.Actor);
            var character=online?CharacterOf(peer):null;
            // GM 开启自动入会后，没有公会的角色一上线（进城）就加入目标公会。
            if(online&&guild is null&&character is not null&&_registry.State.AutoJoin)
            {
                try
                {
                    if(TryAutoJoinLocked(character,out var joined))
                    {
                        guild=joined;autoJoined=true;autoJoinedName=character.Name;
                        Commit();
                    }
                }
                catch(InvalidDataException e)
                {
                    _log.LogWarning(e,"GuildAutoJoinPresenceFailed {Actor}",peer.Actor);
                }
            }
            if(guild is not null)
            {
                if(character is not null)
                {
                    _registry.Touch(character,Now);
                    guild.Member(peer.Actor)!.AdventureLevel=LocalAdventureModule.Level(peer.Session);
                    guild.Attend(guild.Member(peer.Actor)!,_clock.GetUtcNow());
                }
                else if(guild.Member(peer.Actor) is {} m)m.LastSeen=Now;
                Commit();
            }
            if(online)packets=StatePackets(peer.Actor,guild,map);
            if(online&&guild is not null)
            {
                // 本人小组 ID 已由 Mode0 的 WithMembership 投影。打开小组页的 C1774 动作 11
                // 再生成 N1912/N1914，进城时不生成固定 13,324 字节的列表和成员索引。
                hongbao=HongbaoCount(guild,guild.Member(peer.Actor)!.Account);
                grades=MemberGrades(guild);
            }
        }
        finally{_gate.Release();}
        if(!online)
        {
            if(guild is not null)await PublishGuildAsync(guild.Id,peer.Actor,token);
            return;
        }
        if(autoJoined&&guild is not null)
            await _world!.SendToActorAsync(peer.Actor,0,P.JoinedNoticeOpcode,P.Joined(guild.Id,guild.Name,peer.Actor,autoJoinedName),token);
        await SendStateAsync(ToActor(peer.Actor),packets!,token);
        if(hongbao is not null)await _world!.SendToActorAsync(peer.Actor,0,P.HongbaoCountNoticeOpcode,hongbao,token);
        if(grades is not null)await _world!.SendToActorAsync(peer.Actor,1,P.MemberGradesOpcode,grades,token);
        // 同场景其他玩家由 LocalPartyWorld.Projection 在每次重建外观时同步 N283。
        if(guild is not null)await PublishGuildAsync(guild.Id,peer.Actor,token);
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
        if(!service.CargoTransfersEnabled)
        {
            owned.Remove(LocalGuildPackets.CargoPushOpcode);owned.Remove(LocalGuildPackets.CargoPopOpcode);
        }
        // 公会宣传栏 1445/1446/365 原由 LocalSocialModule 回空表，现由公会模块接管。
        foreach(var route in inner)
            if(!(route.Key.Direction==PacketDirection.ClientToServer&&route.Key.Class==1&&owned.Contains(route.Key.Opcode)))yield return route;
        var handler=new Handler(service);
        foreach(ushort opcode in owned)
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

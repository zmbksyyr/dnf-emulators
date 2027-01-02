using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalPartySettings(byte KindRaw,byte TitleStyle,byte Capacity,byte Difficulty,byte DetailRaw8,byte OptionsRaw)
{
    // 半团本队伍：类型 5 魔界、7 流放、8 黑鸦，模式按建队请求。
    public byte SemiRaidType {get;init;}
    public ushort SemiRaidMode {get;init;}
    public string Title {get;init;}="";
    public static LocalPartySettings FromCreate(LocalPartyCreateRequest request,string title)
        =>new(request.KindRaw,request.TitleStyle,request.Capacity,request.Difficulty,request.DetailRaw8,request.OptionsRaw){Title=title};
    /// <summary>半团本名册固定用无标题预设，与单人 N9 相同。</summary>
    public static LocalPartySettings SemiRaid(LocalPartyCreateRequest request)
        =>new(0,0,request.Capacity,5,0,0){SemiRaidType=request.SemiRaidType,SemiRaidMode=request.SemiRaidMode};
    internal LocalPartyPackets.RosterSettings Wire(byte capacity)
        =>new(KindRaw,TitleStyle,capacity,Difficulty,DetailRaw8,OptionsRaw){SemiRaidType=SemiRaidType,SemiRaidMode=SemiRaidMode,Title=Title};
}

public sealed record LocalPartyMemberView(byte Slot,ushort Actor,string Name);
public sealed record LocalPartyView(ushort Id,ushort LeaderActor,byte LeaderSlot,LocalPartySettings Settings,bool Implicit,
    IReadOnlyList<LocalPartyMemberView> Members);

public enum OrdinaryPartyCreateCheck { Allow,Reject }

/// <summary>
/// 跨会话的城镇在线世界与普通队伍 owner。会话本身的角色/资产仍由各 GameSession
/// 的串行命令维护；这里只拥有“谁在哪个频道/城镇/区域、和谁一队”这类多连接共享
/// 瞬态，所有变更在一把异步门内串行完成，出站统一走各连接已注册的有界发送委托。
/// 旧兼容单机路径不创建本服务。
/// </summary>
public sealed partial class LocalPartyWorld : IAsyncDisposable
{
    internal const int TownChannelId=LocalChannelCatalog.TownId;
    // 账号模式会从频道目录自动选择普通城镇（例如 30、34），19 只是主入口。
    private readonly HashSet<int> _townChannels=[TownChannelId];
    internal bool OrdinaryTown(int channelId)=>_townChannels.Contains(channelId);
    /// <summary>能组队的频道：普通城镇、四个半团本频道，以及按攻坚队分队的普通团本频道。</summary>
    public bool PartyChannel(int channelId)=>OrdinaryTown(channelId)||channelId is LocalChannelCatalog.EvildomWarId or LocalChannelCatalog.WeiyangId
        or LocalChannelCatalog.OculusId or LocalChannelCatalog.NativeOculusId or LocalChannelCatalog.ExileId or LocalChannelCatalog.BlackCrowId or LocalChannelCatalog.NormalFiendwarId||RaidChannel(channelId);
    /// <summary>团本频道的四人小队由攻坚队名册决定，不能自行邀请、踢人或转让。</summary>
    public static bool RaidChannel(int channelId)=>channelId is 45 or 50 or 67 or 76;
    // 引导团本和独立副本大厅只给本人投影智能队友，不能借此获得玩家互见或组队资格。
    internal static bool CompanionRaidChannel(int channelId)=>RaidChannel(channelId)
        ||channelId is LocalChannelCatalog.SirocoGuideId or LocalChannelCatalog.OzmaId;
    internal bool CompanionChannel(int channelId)=>PartyChannel(channelId)||CompanionRaidChannel(channelId)
        ||channelId is LocalChannelCatalog.EmpireArenaId or LocalChannelCatalog.WulingId
            or 72 or LocalChannelCatalog.DarkDimensionId or LocalChannelCatalog.AeternaId;
    private bool PrivateCompanionChannel(int channelId)=>!PartyChannel(channelId)&&CompanionChannel(channelId);
    private sealed class Peer(GameSession session,Func<byte[],CancellationToken,ValueTask> send,ILogger log)
    {
        public Guid Id {get;}=session.Id;
        public GameSession Session {get;}=session;
        public PeerOutbox Outbox {get;}=new(session,send,log);
        public IPAddress? RemoteAddress {get;set;}
        public string Account {get;set;}="";
        public ushort Actor {get;set;}
        public uint RoutingKey {get;set;}
        public int ChannelId {get;set;}=TownChannelId;
        public LocalCharacterView? View {get;set;}
        public byte[]? Profile {get;set;}
        // The player's own 0/2 mode1 (actor @26); forwarded to viewers after mode0.
        public byte[]? Binding {get;set;}
        public string Name {get;set;}="";
        public uint Town {get;set;}
        public byte Area {get;set;}
        public ushort X {get;set;}
        public ushort Y {get;set;}
        public byte Direction {get;set;}
        public byte State {get;set;}
        public bool Located {get;set;}
        public bool Ready {get;set;}
        public bool CompanionLocated {get;set;}
        public bool PresencePublished {get;set;}
        public bool Closed {get;set;}
        public uint PathMtu {get;set;}=512;
        public ushort ReportedUdpPort {get;set;}
        public ushort? PartyId {get;set;}
        public byte[]? LastPartySearch {get;set;}
        public long LastPartySearchAt {get;set;}
        public DuelRoom? Duel {get;set;}
        public ExpertStall? Stall {get;set;}
        public ExpertStall? VisitedStall {get;set;}
        public UpgradeRoom? LiveRoom {get;set;}
        public (ushort Sequence,LocalUpgradeFunds Amount)? LastUpgradeGift {get;set;}
        public string DirectoryKeyword {get;set;}="";
        // 队伍可以保留跨区身份，但只有已发送 N23 的角色才在城镇落地。
        public Dictionary<Guid,(ushort Actor,bool Placed)> Known {get;}=[];
        public CompanionWalk? CompanionTown {get;set;}
        public ushort? CompanionParty {get;set;}
        public StreetScene? Street {get;set;}
        public (ushort Actor,ushort Sequence,long At)? CompanionPrompt {get;set;}
        public int StreetPage {get;set;}=-1;
        public ushort NextStreetActor {get;set;}=0xefff;
        // 仅记录本连接已收到的公会名册，不给未打开名册的一方反向登记。
        public HashSet<Guid> GuildRoster {get;}=[];
        // 角色好友为单向关系，跨区只保留资料，不投影坐标。
        public HashSet<Guid> FriendRoster {get;}=[];
        // 对话窗以对方名字和区号为键。两端看到的区号可以不同，换角或断线即失效。
        public Dictionary<Guid,byte> ConversationRegions {get;}=[];
        // 组队副本：连接的路由上下文与串行信箱（在该连接自己的上下文里执行跟随进图/重放），
        // 以及当前所在的组队副本运行。
        public RouteContext? Context {get;set;}
        public System.Threading.Channels.Channel<Func<RouteContext,CancellationToken,ValueTask>>? Mailbox {get;set;}
        public PartyDungeonRun? Dungeon {get;set;}
        public bool WatchingSelector {get;set;}
        public byte Group=>LocalChannelInformationPackets.ServerGroup;
        public byte Channel=>checked((byte)ChannelId);
        public bool Current=>!Closed&&Actor!=0&&Profile is not null;
    }
    private sealed class Party(ushort id,Peer leader,LocalPartySettings settings,bool isImplicit)
    {
        public ushort Id {get;}=id;
        public Guid Leader {get;set;}=leader.Id;
        public readonly Peer?[] Slots=new Peer?[4];
        public LocalPartySettings Settings {get;set;}=settings;
        public bool Implicit {get;set;}=isImplicit;
        // 非 0 时是攻坚队（团队编号、小队序号）分出来的小队。
        public (uint Team,byte Squad) Raid {get;init;}
        public HashSet<(Guid Target,Guid Peer)> PublishedRoutes {get;}=[];
        public HashSet<Guid> ReservedLeaves {get;}=[];
        public IEnumerable<Peer> Members=>Slots.OfType<Peer>().Where(p=>!p.Closed&&p.Actor!=0&&p.Profile is not null);
        public int Capacity=>Math.Clamp((int)Settings.Capacity,1,4);
        public Peer? LeaderPeer=>Slots.OfType<Peer>().FirstOrDefault(p=>p.Id==Leader&&!p.Closed);
    }
    private sealed class Pending(Peer source,Peer target,Peer anchor,Party party,uint value0,ushort value1,uint value2)
    {
        public Peer Source {get;}=source;
        public Peer Target {get;}=target;
        public Peer Anchor {get;}=anchor;
        public Party Party {get;}=party;
        public uint Value0 {get;}=value0;
        public ushort Value1 {get;}=value1;
        public uint Value2 {get;}=value2;
        public long Created {get;}=System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private readonly LocalPartyOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly Dictionary<Guid,Peer> _peers=[];
    private readonly Dictionary<ushort,Guid> _byActor=[];
    private readonly Dictionary<ushort,Party> _parties=[];
    private readonly Dictionary<(Guid Source,Guid Target,byte Mode),Pending> _pending=[];
    private readonly HashSet<uint> _routingKeys=[];
    private readonly HashSet<string> _publicAreas;
    private readonly UdpProbeObservations? _observations;
    private readonly LocalPartyRelay? _relay;
    private readonly LocalPartyUdpProbe? _probe;
    /// <summary>TCP 中继的登记依据；固定路由键时无法区分连接，为空。</summary>
    public LocalRelayDirectory? RelayDirectory {get;}
    private ushort _nextParty=0x6000;
    private int _disposed;

    public bool UdpEnabled=>_relay is not null;
    internal string ProbeAddress=>_relay!.Advertise.ToString();
    public int ProbeFirstPort=>_probe?.Ports.FirstOrDefault()??0;
    public int ProbeSecondPort=>_probe?.Ports.Skip(1).FirstOrDefault()??0;

    public LocalPartyWorld(LocalPartyOptions options,ServerOptions server,ILogger log,LocalChannelCatalog? channels=null,TimeProvider? clock=null)
    {
        _clock=clock??TimeProvider.System;
        if(channels!=null)
            foreach(var entry in channels.Entries)
                if(entry.Type==22)_townChannels.Add(entry.Id);
        _options=options;_log=log;_publicAreas=new(options.PublicAreas,StringComparer.Ordinal);
        if(options.Enabled&&options.DynamicRoutingKey)RelayDirectory=new(options.RequireSameSourceAddress);
        if(options.Enabled&&options.EnableUdp)
        {
            _observations=new();
            var bind=options.BindAddress(server);var advertise=options.AdvertisedAddress(server);
            _relay=new LocalPartyRelay(bind,advertise,options.RelayPortBase,options.RelayPortCount,options.RequireSameSourceAddress,log,_observations);
            try
            {
                _probe=new LocalPartyUdpProbe(bind,options.ProbeFirstPort,options.ProbeSecondPort,log,_observations);
            }
            catch
            {
                _relay.Dispose();throw;
            }
            log.LogInformation("PartyWorldReady RelayBind={Bind} Advertise={Advertise} RelayPorts={Base}-{End} ProbePorts={P1},{P2}",
                bind,advertise,options.RelayPortBase,options.RelayPortBase+options.RelayPortCount-1,options.ProbeFirstPort,options.ProbeSecondPort);
        }
        else if(options.Enabled)
        {
            _observations=new();
            log.LogInformation("PartyWorldReady Udp=false");
        }
    }

    /// <summary>每个城镇连接唯一、非零的 NoPack 路由键；仅 ACL 入口调用。</summary>
    public uint AllocateRoutingKey()
    {
        lock(_routingKeys)
        {
            for(int attempt=0;attempt<1024;attempt++)
            {
                uint key=(uint)Random.Shared.Next(1,int.MaxValue);
                if(key==0||key==LocalEntryPackets.DefaultRoutingKey)continue;
                if(_routingKeys.Add(key))return key;
            }
            throw new InvalidOperationException("Native routing key allocation exhausted");
        }
    }
    public void ReleaseRoutingKey(uint key)
    {
        if(key==0||key==LocalEntryPackets.DefaultRoutingKey)return;
        lock(_routingKeys)_routingKeys.Remove(key);
        RelayDirectory?.Release(key);
    }

    public async ValueTask RegisterAsync(GameSession session,Func<byte[],CancellationToken,ValueTask> send,IPEndPoint? remote,
        int channelId,string account,uint routingKey,CancellationToken token,RouteContext? context=null)
    {
        RelayDirectory?.Bind(routingKey,remote?.Address);
        await _gate.WaitAsync(token);
        try
        {
            _log.LogDebug("PartyPeerRegister Session={Session} Account={Account} Remote={Remote}",session.Id,account,remote);
            if(_peers.TryGetValue(session.Id,out var previous))LeaveDungeonCore(previous);
            var peer=new Peer(session,send,_log){RemoteAddress=remote?.Address,Account=account,ChannelId=channelId,RoutingKey=routingKey,Context=context};
            _peers[session.Id]=peer;
            if(PartyChannel(channelId))StartMailbox(peer);
        }
        finally{_gate.Release();}
    }

    public async ValueTask DisconnectAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            await RemovePeerCoreAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    /// <summary>返回角色列表/切角/退出时清理当前场景与队伍，但保留连接注册。</summary>
    public async ValueTask ClearCharacterAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            await CancelTradeForAsync(peer,"CharacterCleared",token);
            RetirePendingFor(peer);
            LeaveDungeonCore(peer);
            await LeavePartyCoreAsync(peer,requested:false,sequence:0,kicked:false,deleteToLeaver:false,token);
            await RemoveFromSceneCoreAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    public async ValueTask<LocalPartyView?> PartyOfAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            return _peers.TryGetValue(session.Id,out var peer)&&PartyOfCore(peer) is {} party?Snapshot(party):null;
        }
        finally{_gate.Release();}
    }

    public async ValueTask<bool> PartyHasMultipleMembersAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            return _peers.TryGetValue(session.Id,out var peer)&&PartyOfCore(peer) is {} party&&party.Members.Count()>1;
        }
        finally{_gate.Release();}
    }

    public async ValueTask<bool> InPartyAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try {return _peers.TryGetValue(session.Id,out var peer)&&PartyOfCore(peer) is not null;}
        finally{_gate.Release();}
    }

    /// <summary>普通 C12 建队前的资格判断；保持单人 C12 与既有测试行为不变。</summary>
    public async ValueTask<OrdinaryPartyCreateCheck> CheckOrdinaryCreateAsync(GameSession session,LocalPartySettings settings,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed)return OrdinaryPartyCreateCheck.Allow;
            var party=PartyOfCore(peer);
            if(party is null)return OrdinaryPartyCreateCheck.Allow;
            if(party.Implicit)return party.Members.Count()==1?OrdinaryPartyCreateCheck.Allow:OrdinaryPartyCreateCheck.Reject;
            return party.Leader==peer.Id&&party.Settings==settings?OrdinaryPartyCreateCheck.Allow:OrdinaryPartyCreateCheck.Reject;
        }
        finally{_gate.Release();}
    }

    /// <summary>C12 成功后登记或刷新队伍。多人队或实际队号不同的单人队由世界发送 N9。</summary>
    public async ValueTask<bool> ApplyOrdinaryCreateAsync(GameSession session,LocalPartySettings settings,ushort partyIndex,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed)return false;
            var party=PartyOfCore(peer);
            if(party is null)
            {
                if(peer.Actor==0||peer.Profile is null)return false;
                // 原队长离队后旧队仍可使用他的角色号。重建时不能覆盖仍在副本或城镇的队伍。
                await HideCompanionRosterAsync(peer,token);
                party=new Party(_parties.ContainsKey(partyIndex)?AllocatePartyId():partyIndex,peer,settings,false);
                party.Slots[0]=peer;peer.PartyId=party.Id;_parties[party.Id]=party;
                _log.LogInformation("PartyC12Created Party={Party} Leader={Actor}",party.Id,peer.Actor);
            }
            else if(party.Implicit)
            {
                // 单人隐式队允许被正式建队替换；多人隐式队不能被改组。
                if(party.Members.Count()!=1)return true;
                RetirePendingFor(peer);
                if(partyIndex!=0&&!_parties.ContainsKey(partyIndex))
                {
                    _parties.Remove(party.Id);
                    foreach(var member in party.Slots.OfType<Peer>().ToArray())member.PartyId=null;
                    _relay?.Remove(party.Id);
                    party=new Party(partyIndex,peer,settings,false);
                    party.Slots[0]=peer;peer.PartyId=party.Id;_parties[party.Id]=party;
                }
                else
                {
                    party.Implicit=false;
                }
                _log.LogInformation("PartyC12ReplacedImplicit Party={Party} Leader={Actor}",party.Id,peer.Actor);
            }
            if(party.Leader!=peer.Id)
            {
                // 非队长 C12 已由 Check 拒绝；防御性返回 true 不发单人 N9。
                return party.Members.Count()>1;
            }
            party.Settings=settings;
            if(party.Members.Count()>1||party.Id!=partyIndex)
            {
                await PublishPartyAsync(party,0,token);
                return true;
            }
            await BroadcastDirectoryAsync(null,token);
            return false;
        }
        finally{_gate.Release();}
    }

    public async ValueTask EnterTownAsync(GameSession session,LocalCharacterView view,byte[] profile,CancellationToken token,byte[]? binding=null,ushort sequence=0)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed)return;
            await CancelTradeForAsync(peer,"EnterTown",token);
            bool actorChanged=peer.Actor!=view.Id;
            if(actorChanged||peer.Town!=view.Town||peer.Area!=view.Area)
            {
                await LeaveUpgradeRoomAsync(peer,token);
                await LeaveStallsAsync(peer,token);
            }
            if(actorChanged&&peer.Actor!=0)
            {
                RetirePendingFor(peer);
                LeaveDungeonCore(peer);
                await LeavePartyCoreAsync(peer,false,0,false,false,token);
                await RemoveFromSceneCoreAsync(peer,token);
            }
            if(actorChanged&&_byActor.TryGetValue(view.Id,out var other)&&other!=peer.Id)
            {
                // 同角色旧连接尚未清理时，先撤销旧 peer 的城镇身份与队伍关系。
                if(_peers.TryGetValue(other,out var stale))
                {
                    await CancelTradeForAsync(stale,"Reconnected",token);
                    RetirePendingFor(stale);
                    LeaveDungeonCore(stale);
                    stale.Closed=true;
                    await LeavePartyCoreAsync(stale,requested:false,sequence:0,kicked:false,deleteToLeaver:false,token);
                    await RemoveFromSceneCoreAsync(stale,token);
                }
            }
            peer.LastPartySearch=null;
            if(actorChanged)peer.DirectoryKeyword="";
            peer.Actor=view.Id;peer.View=view;peer.Profile=profile;peer.Name=NameOf(profile,view);
            peer.Binding=binding is {Length:>=40}&&BinaryPrimitives.ReadUInt16LittleEndian(binding.AsSpan(26))==view.Id?binding:null;
            peer.Town=view.Town;peer.Area=view.Area;peer.X=view.X;peer.Y=view.Y;
            peer.Direction=view.Direction;peer.State=view.AreaState;
            peer.Located=peer.Ready=PartyChannel(peer.ChannelId)||DuelChannel(peer.ChannelId);
            peer.CompanionLocated=PrivateCompanionChannel(peer.ChannelId);
            _byActor[peer.Actor]=peer.Id;
            // Reassign any private display number before a real N2 for this
            // newly online character can be published to its viewer.
            if(actorChanged)
                foreach(var viewer in _peers.Values)
                    if(viewer.CompanionTown is {} walk&&walk.Members.Any(m=>m.Actor==peer.Actor)
                        ||viewer.Street?.Rows.Any(r=>r.Member.Actor==peer.Actor)==true)
                        await RefreshCompanionTownAsync(viewer,token);
            if(DuelChannel(peer.ChannelId))
            {
                PublishPresence(peer);
                await ReconcileAroundAsync(peer,token);
                await DuelList(peer,token,sequence);
                return;
            }
            if(!peer.Located)
            {
                PublishPresence(peer);
                if(peer.CompanionLocated)await RefreshCompanionTownAsync(peer,token);
                return;
            }
            // Town user state for the player itself, as the reference server restores after 0/36.
            await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.UserStateOpcode,
                LocalPartyWorldPackets.UserState(peer.Actor,LocalPartyWorldPackets.TownState))],token);
            await ReconcileAroundAsync(peer,token);
            if(PublishPresence(peer)||!actorChanged)await BroadcastDirectoryAsync(peer,token);
            _log.LogInformation("PartyPeerEnterTown Session={Session} Actor={Actor} Town={Town}/{Area} Party={Party}",peer.Id,peer.Actor,peer.Town,peer.Area,peer.PartyId);
        }
        finally{_gate.Release();}
    }

    // 首次 C120 时已能投影场景，但会话仍在 TownLoading。待就绪后才发布上线通知，
    // 否则好友泵会将上线当作已过期事件，刚进城也收不到招募目录。
    private bool PublishPresence(Peer peer)
    {
        if(peer.PresencePublished||!Online(peer))return false;
        peer.PresencePublished=true;
        QueuePresence(peer.Actor,peer.Name,true);
        QueuePresence(peer,true);
        return true;
    }

    internal async ValueTask ConfirmPresenceAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            if(PublishPresence(peer)&&_parties.Values.Any(p=>!p.Implicit&&p.LeaderPeer?.ChannelId==peer.ChannelId))
                await BroadcastDirectoryAsync(peer,token);
            await RefreshCompanionTownAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    private ValueTask UpdatePrivateTownAsync(Peer peer,LocalCharacterView view,CancellationToken token)
    {
        peer.View=view;peer.Town=view.Town;peer.Area=view.Area;peer.X=view.X;peer.Y=view.Y;
        peer.Direction=view.Direction;peer.State=view.AreaState;peer.CompanionLocated=true;
        return RefreshCompanionTownAsync(peer,token);
    }

    public async ValueTask UpdateTownAsync(GameSession session,LocalCharacterView view,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed||peer.Profile is null)return;
            if(peer.Actor!=view.Id)return;
            if(PrivateCompanionChannel(peer.ChannelId))
            {
                await UpdatePrivateTownAsync(peer,view,token);
                return;
            }
            if(peer.Town!=view.Town||peer.Area!=view.Area)
            {
                await CloseSelectorCoreAsync(peer,token);
                await CancelTradeForAsync(peer,"AreaChanged",token);
                await LeaveUpgradeRoomAsync(peer,token);
                await LeaveStallsAsync(peer,token);
            }
            peer.View=view;peer.Town=view.Town;peer.Area=view.Area;peer.X=view.X;peer.Y=view.Y;
            peer.Direction=view.Direction;peer.State=view.AreaState;peer.Located=true;peer.Ready=true;
            var party=PartyOfCore(peer);
            HashSet<Peer>? refreshed=party is null?null:[];
            await ReconcileAroundAsync(peer,token,refreshed);
            if(party is {Settings.SemiRaidType:8} crow&&crow.Leader==peer.Id&&crow.Members.Count()>1)
                await PublishPartyAsync(crow,0,token);
            else if(party is not null&&refreshed is {Count:>0}&&VitalsBody(party) is {} vitals)
                foreach(var target in refreshed)
                    await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.VitalsNoticeOpcode,vitals)],token);
            _log.LogInformation("PartyPeerTownChanged Session={Session} Actor={Actor} Town={Town}/{Area}",peer.Id,peer.Actor,peer.Town,peer.Area);
        }
        finally{_gate.Release();}
    }

    public async ValueTask<bool> MoveAsync(GameSession session,byte[] seven,ushort sequence,CancellationToken token,bool companionsOnly=false)
    {
        if(seven.Length!=7)return false;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed||peer.Actor==0)return false;
            if(!peer.CompanionLocated&&(!peer.Ready||!peer.Located))return false;
            if(peer.Duel!=null)return false;
            peer.X=BinaryPrimitives.ReadUInt16LittleEndian(seven);
            peer.Y=BinaryPrimitives.ReadUInt16LittleEndian(seven[2..]);
            if(peer.CompanionLocated||companionsOnly)
            {
                await MoveCompanionTownAsync(peer,seven,token);
                return true;
            }
            byte[] body=new byte[9];BinaryPrimitives.WriteUInt16LittleEndian(body,peer.Actor);seven.CopyTo(body,2);
            foreach(var target in _peers.Values.Where(p=>p!=peer&&!p.Closed&&p.Ready&&p.Located&&p.Duel==null&&SameScene(peer,p)).ToArray())
                await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.PositionNoticeOpcode,body)],token);
            await MoveCompanionTownAsync(peer,seven,token);
            return true;
        }
        finally{_gate.Release();}
    }

    /// <summary>进入副本时把 actor 从城镇场景隐藏（保留队伍名册与身份），回归城镇由 C35 确认后重新加入。</summary>
    public async ValueTask SetInDungeonAsync(GameSession session,bool inDungeon,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed)return;
            if(PrivateCompanionChannel(peer.ChannelId))
            {
                peer.CompanionLocated=!inDungeon&&peer.Current;
                if(inDungeon)await ClearCompanionTownAsync(peer,token);
                else await RefreshCompanionTownAsync(peer,token);
                return;
            }
            if(inDungeon)
            {
                await ClearCompanionTownAsync(peer,token);
                peer.WatchingSelector=false;
                await CancelTradeForAsync(peer,"EnterDungeon",token);
                await LeaveUpgradeRoomAsync(peer,token);
                await LeaveStallsAsync(peer,token);
                RetirePendingFor(peer);
                if(!peer.Ready&&!peer.Located)return;
                // 同队队友保留彼此的角色对象：组队副本里客户端经中继按 actor 同步队友。
                foreach(var other in _peers.Values.Where(p=>p!=peer&&!p.Closed&&!SameParty(p,peer)).ToArray())
                {
                    // 公会名册依赖角色表。N3(1) 会移出城镇场景，N6 则会连名册绑定一起删除。
                    if(GuildRosterPeer(other,peer)&&other.Known.ContainsKey(peer.Id))
                    {
                        if(await SendFramesAsync(other,0,[(0,LocalPartyWorldPackets.UserStateOpcode,LocalDungeonPackets.State(peer.Actor))],token))
                            other.Known[peer.Id]=(peer.Actor,false);
                    }
                    else if(other.Known.Remove(peer.Id,out var knownPeer))
                        await SendFramesAsync(other,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(knownPeer.Actor))],token);
                }
                foreach(var known in peer.Known.Keys.ToArray())
                {
                    if(_peers.TryGetValue(known,out var mate)&&SameParty(mate,peer))continue;
                    if(mate is not null&&GuildRosterPeer(peer,mate))peer.Known[known]=(mate.Actor,false);
                    else peer.Known.Remove(known);
                }
                peer.Ready=false;peer.Located=false;
                // Only this actor left town. Preserve existing party identities and
                // fill missing ones without reconciling every pair in the channel.
                if(peer.Current&&PartyOfCore(peer) is {} party)
                    foreach(var mate in party.Members)
                        if(mate!=peer&&mate.Ready&&mate.Located&&!mate.Known.ContainsKey(peer.Id)
                            &&await SendFramesAsync(mate,0,Projection(peer,placed:false),token))
                            mate.Known[peer.Id]=(peer.Actor,false);
                _log.LogInformation("PartyPeerInDungeon Session={Session} Actor={Actor}",peer.Id,peer.Actor);
            }
            else
            {
                if(peer.Actor==0||peer.Profile is null||peer.View is null)return;
                peer.Ready=true;peer.Located=true;
                await RestoreGuildTownStateAsync(peer,token);
                await ReconcileAroundAsync(peer,token);
            }
        }
        finally{_gate.Release();}
    }

    // 只处理同局还有成员未通关的普通队。城镇落地仍由 C35 确认，C42 不提前显示回城角色。
    private async ValueTask<bool> SplitReturningMemberCoreAsync(Peer peer,CancellationToken token)
    {
        if(peer.Dungeon is not {} run||PartyOfCore(peer) is not {Raid.Team:0,Settings.SemiRaidType:0} party
            ||!party.Members.Any(m=>m!=peer&&m.Dungeon==run&&m.Session.Snapshot.Get<LocalDungeonState>()
                is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready,DungeonCleared:false}))return false;
        var removed=DeleteBody(party.Id,party.LeaderPeer?.Group??peer.Group,party.LeaderPeer?.Channel??peer.Channel);
        LeaveDungeonCore(peer,releaseLoads:false);
        // 留图端先拿到新名册、主机槽和移除通知，再释放首房 C37。退出者网络慢不能阻塞换主机。
        try{await LeavePartyCoreAsync(peer,requested:false,sequence:0,kicked:false,deleteToLeaver:false,token);}
        finally{ReleaseLoadsCore(run);}
        await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.RosterOpcode,removed)],token);
        return true;
    }

    internal async ValueTask DetachReturningMemberAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(_peers.TryGetValue(session.Id,out var peer)&&!peer.Closed)
                await SplitReturningMemberCoreAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    /// <summary>普通回城由 C35 确认，教程回城也可由阶段 31 后的 C120 确认。确认后重新加入城镇场景。</summary>
    public async ValueTask<bool> ReturnToTownAsync(GameSession session,LocalCharacterView view,CancellationToken token)
    {
        bool leftOrdinary=false;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed||peer.Actor==0||peer.Actor!=view.Id||peer.Profile is null)return false;
            if(PrivateCompanionChannel(peer.ChannelId))
            {
                await UpdatePrivateTownAsync(peer,view,token);
                return true;
            }
            peer.View=view;peer.Town=view.Town;peer.Area=view.Area;peer.X=view.X;peer.Y=view.Y;
            peer.Direction=view.Direction;peer.State=view.AreaState;peer.Ready=true;peer.Located=true;
            await RestoreGuildTownStateAsync(peer,token);
            // 只有多人跟随进图才建立 Dungeon。最后一人留图时要保留主机槽，落地后再明确删除旧队。
            if(peer.Dungeon is not null&&PartyOfCore(peer) is {Raid.Team:0,Settings.SemiRaidType:0} party
                &&!party.Members.Any(member=>member!=peer))
            {
                LeaveDungeonCore(peer);
                await LeavePartyCoreAsync(peer,requested:false,sequence:0,kicked:false,deleteToLeaver:true,token);
            }
            else if(!await SplitReturningMemberCoreAsync(peer,token))
            {
                LeaveDungeonCore(peer);
                await ReconcileAroundAsync(peer,token);
                await BroadcastDirectoryAsync(peer,token);
            }
            // 退图恢复期间 LocalPartyLeaveCommand 会拒绝，只在回城确认后清理 C12 的角色侧登记。
            await RefreshCompanionTownAsync(peer,token);
            leftOrdinary=peer.PartyId is null&&session.Snapshot.Get<LocalOrdinaryPartyState>() is {Active:true};
            _log.LogInformation("PartyPeerReturnedTown Session={Session} Actor={Actor} Town={Town}/{Area}",peer.Id,peer.Actor,peer.Town,peer.Area);
        }
        finally{_gate.Release();}
        // C12 建立的角色侧登记也要注销；不在世界锁内等待会话命令。
        if(leftOrdinary)await session.SubmitAsync(new LocalPartyLeaveCommand(0),token);
        return true;
    }

    public async ValueTask<bool> PathReportAsync(GameSession session,LocalPartyWorldPackets.PathReport report,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed)return false;
            peer.PathMtu=report.Mtu;peer.ReportedUdpPort=report.Port;
            if(peer.Duel is {} duel)_relay?.SeedFromProbe(duel.RelayId,peer.Id,report.Port);
            if(_relay is not null&&PartyOfCore(peer) is {} party)_relay.SeedFromProbe(party.Id,peer.Id,report.Port);
            await ReplyAsync(peer,LocalPartyWorldPackets.PathReportOpcode,sequence,LocalPartyWorldPackets.PathReportAccepted(),token);
            return true;
        }
        finally{_gate.Release();}
    }

    /// <summary>按角色名查找同频道在线玩家，供社交好友请求生成 0/274 行。</summary>
    public async ValueTask<(ushort Actor,string Name,bool SameArea)?> FindPeerByNameAsync(GameSession requester,string name,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(requester.Id,out var me)||!Usable(me))return null;
            var target=_peers.Values.FirstOrDefault(p=>Usable(p)&&string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
            if(target is null)return null;
            return (target.Actor,target.Name,SameScene(me,target));
        }
        finally{_gate.Release();}
    }

    public async ValueTask InviteAsync(GameSession session,LocalPartyWorldPackets.PeerRequest request,ushort sequence,CancellationToken token)
    {
        if(request.Mode is 0 or 15&&await TryCompanionInviteAsync(session,request,sequence,token))return;
        // 菜单不受影响；组队、决斗与交易邀请被对方屏蔽时按拒绝处理。
        var blockers=request.Mode==15?[]:await BlockersAsync(session,token);
        await _gate.WaitAsync(token);
        try
        {
            if(request.Mode==2)
            {
                if(_peers.TryGetValue(session.Id,out var inviter))
                    await RequestDuelInvitation(inviter,request,sequence,blockers,token);
                return;
            }
            if(!_peers.TryGetValue(session.Id,out var source)||!Usable(source)
                &&!(request.Mode==15&&DuelChannel(source.ChannelId)&&Online(source)&&source.Located))
            {
                if(_peers.TryGetValue(session.Id,out var invalid))await ReplyAsync(invalid,LocalPartyWorldPackets.InviteRequestOpcode,
                    sequence,LocalPartyWorldPackets.PeerRejected(19,request.Mode),token);
                return;
            }
            var target=FindActor(request.Target);
            bool eligibleTarget=target is not null&&target!=source&&(Usable(target)
                ||request.Mode==15&&DuelChannel(source.ChannelId)&&SameScene(source,target)&&Online(target)
                    &&(source.Duel==target.Duel||CanInviteToDuel(source,target)));
            if(eligibleTarget&&blockers.Contains(target!.Actor)){eligibleTarget=false;target=null;}
            if(request.Mode==15)
            {
                // Player menu: current NoPack/90CN references acknowledge C10 first,
                // then publish the 0/7 mode15 selection notice that opens the menu.
                // The ACK is the client's command barrier; without it the click only
                // reaches the server and no menu is shown.
                if(!eligibleTarget||source.ChannelId!=target!.ChannelId)
                {
                    await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,
                        LocalPartyWorldPackets.PeerRejected(3,request.Mode),token);
                    return;
                }
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,
                    LocalPartyWorldPackets.CommandAccepted(),token);
                if(!await RegisterRemoteActorAsync(source,target,token))return;
                await SendFramesAsync(source,sequence,[(0,LocalPartyWorldPackets.InviteNoticeOpcode,
                    LocalPartyWorldPackets.MenuNotice(request.Target,request.Value0,PartyOfCore(target)?.Id))],token);
                return;
            }
            if(request.Mode==LocalTradePackets.Kind)
            {
                await TradeRequestCoreAsync(source,target,request,sequence,token);
                return;
            }
            if(request.Mode!=0)
            {
                // 尚未确认的场景种类 3、附魔邀请等仍按原种类回失败，
                // 不能套组队种类，否则客户端提示“对方无法加入队伍”。目标不在时回 3（对方已离开）。
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,
                    LocalPartyWorldPackets.PeerRejected(eligibleTarget?(ushort)0x13:(ushort)3,request.Mode),token);
                return;
            }
            ExpirePending();
            // 从队员的角色菜单申请入队时，由现任队长收 N7、答 C11。
            // 先核对被点击者，再核对接收人，不能借队员绕过队长的屏蔽。
            if(!eligibleTarget||source.ChannelId!=target!.ChannelId||RaidChannel(source.ChannelId))
            {
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.PeerRejected(19,0),token);
                return;
            }
            if(PartyOfCore(source) is null&&PartyOfCore(target) is {} requested)
                target=requested.LeaderPeer;
            if(target is null||!Usable(target)||source.ChannelId!=target.ChannelId||blockers.Contains(target.Actor)
                ||!InviteAnchor(source,target,out var anchor,out var party))
            {
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.PeerRejected(19,0),token);
                return;
            }
            var key=(source.Id,target.Id,(byte)0);
            if(_pending.TryGetValue(key,out var previous))
            {
                if(System.Diagnostics.Stopwatch.GetElapsedTime(previous.Created)<TimeSpan.FromSeconds(1))
                {
                    await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                    return;
                }
                _pending.Remove(key);
            }
            if(_pending.Keys.Count(k=>k.Source==source.Id)>=4)
            {
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.PeerRejected(19,0),token);
                return;
            }
            if(party is null)
            {
                party=CreateImplicitParty(anchor);
                _log.LogInformation("PartyImplicitCreated Party={Party} Leader={Actor}",party.Id,anchor.Actor);
            }
            var pending=new Pending(source,target,anchor,party,request.Value0,request.Value1,request.Value2);
            _pending[key]=pending;
            var notices=new List<(byte,ushort,byte[])>();
            if(!target.Known.ContainsKey(source.Id)&&source.Profile is not null)
                notices.AddRange(Projection(source,placed:false));
            var sourceView=source.View;
            notices.Add((0,LocalPartyWorldPackets.InviteNoticeOpcode,
                LocalPartyWorldPackets.Invite(source.Actor,request.Value0,sourceView?.FatigueUsed??0,100,
                    sourceView?.Level??1,0)));
            if(!await SendFramesAsync(target,0,notices.ToArray(),token))
            {
                _pending.Remove(key);
                CleanupImplicitAfterDecline(pending);
                await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.PeerRejected(19,0),token);
                return;
            }
            if(notices.Any(n=>n.Item2==2))target.Known[source.Id]=(source.Actor,false);
            await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
            _log.LogInformation("PartyInviteSent Party={Party} Source={Source} Target={Target} Anchor={Anchor}",party.Id,source.Actor,target.Actor,anchor.Actor);
        }
        finally{_gate.Release();}
    }

    public async ValueTask AnswerAsync(GameSession session,LocalPartyWorldPackets.PeerAnswer answer,ushort sequence,CancellationToken token)
    {
        // 发起到应答期间名单可能已经变化。仅复核接收方对发起人的单向屏蔽。
        var blockers=answer.Mode is 0 or 2&&!answer.Refused&&BlockedBy is {} query
            ?await query(answer.Source,token):Array.Empty<ushort>();
        await _gate.WaitAsync(token);
        try
        {
            if(answer.Mode==2)
            {
                if(_peers.TryGetValue(session.Id,out var invited))
                    await AnswerDuelInvitation(invited,answer,sequence,blockers.Contains(invited.Actor),token);
                return;
            }
            if(!_peers.TryGetValue(session.Id,out var target)||!Usable(target))
            {
                if(_peers.TryGetValue(session.Id,out var invalid))
                    await ReplyAsync(invalid,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(answer.Mode),token);
                return;
            }
            if(answer.Mode!=0)
            {
                // 未支持的应答按种类回失败，不断开连接。
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(answer.Mode),token);
                return;
            }
            var source=FindActor(answer.Source);
            if(source is null||source==target||!Usable(source))
            {
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(answer.Mode),token);
                return;
            }
            ExpirePending();
            var key=(source.Id,target.Id,answer.Mode);
            if(!_pending.Remove(key,out var pending)||pending.Anchor!=source&&pending.Anchor!=target)
            {
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(answer.Mode),token);
                return;
            }
            if(answer.Refused||blockers.Contains(target.Actor))
            {
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,
                    answer.Refused?LocalPartyWorldPackets.AnswerAccepted(answer.Source,0):LocalPartyWorldPackets.AnswerRejected(0),token);
                // N8 (0x14344CAB0) 查不到拒绝者的 actor 就会跳过提示。
                // 跨区时临时补身份，不下发城镇坐标，提示后撤掉临时对象。
                var decline=new List<(byte,ushort,byte[])>();
                bool temporary=!source.Known.ContainsKey(target.Id);
                if(temporary)decline.AddRange(Projection(target,placed:false));
                decline.Add((0,LocalPartyWorldPackets.DeclineNoticeOpcode,LocalPartyWorldPackets.Decline(target.Actor)));
                if(temporary)decline.Add((0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(target.Actor)));
                await SendFramesAsync(source,0,decline,token);
                if(!SameScene(target,source)&&!GuildRosterPeer(target,source)&&!FriendRosterPeer(target,source)&&target.Known.Remove(source.Id))
                    await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(source.Actor))],token);
                CleanupImplicitAfterDecline(pending);
                return;
            }
            var party=pending.Party;
            if(!_parties.ContainsKey(party.Id)||!InviteAnchor(source,target,out var anchor,out var current)||current!=party||anchor!=pending.Anchor
                ||PartyOfCore(source) is not null&&PartyOfCore(source)!=party||PartyOfCore(target) is not null&&PartyOfCore(target)!=party)
            {
                CleanupImplicitAfterDecline(pending);
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(0),token);
                return;
            }
            var joining=anchor==source?target:source;
            if(PartyOfCore(joining) is not null)
            {
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(0),token);
                return;
            }
            int slot=Array.FindIndex(party.Slots,p=>p is null);
            if(slot<0||slot>=party.Capacity)
            {
                await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.PeerRejected(20,0),token);
                return;
            }
            party.Slots[slot]=joining;joining.PartyId=party.Id;
            if(_relay is not null)
            {
                var prospective=party.Slots.OfType<Peer>().ToArray();
                // 动态路由键时每个成员必须互异；关闭动态键时退化为同一固定键，
                // 仅要求非零。
                bool invalid=prospective.Any(p=>p.RoutingKey==0||p.RemoteAddress is null)
                    ||_options.DynamicRoutingKey&&prospective.Select(p=>p.RoutingKey).Distinct().Count()!=prospective.Length;
                if(invalid)
                {
                    party.Slots[slot]=null;joining.PartyId=null;
                    CleanupImplicitAfterDecline(pending);
                    await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(0),token);
                    _log.LogWarning("PartyTransportAdmissionDeferred Party={Party} Actor={Actor}",party.Id,joining.Actor);
                    return;
                }
                try {_relay.Sync(party.Id,RelayMembers(party));}
                catch(Exception e) when(e is IOException or System.Net.Sockets.SocketException)
                {
                    party.Slots[slot]=null;joining.PartyId=null;
                    CleanupImplicitAfterDecline(pending);
                    await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerRejected(0),token);
                    _log.LogWarning(e,"PartyTransportUnavailable Party={Party}",party.Id);
                    return;
                }
            }
            // 同时邀请多名队员时，第一人接受不能撤销队长发给其他人的邀请。
            ClearPendingFor(joining);
            if(party.Members.Count()>=party.Capacity)ClearPendingFor(anchor);
            await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalPartyWorldPackets.AnswerAccepted(answer.Source,0),token);
            await PublishPartyAsync(party,0,token);
            _log.LogInformation("PartyJoined Party={Party} Actor={Actor} Leader={Leader}",party.Id,joining.Actor,party.LeaderPeer?.Actor);
            await ReconcileAllAsync(token);
        }
        finally{_gate.Release();}
    }

    /// <summary>主动退队（C13）。调用方已提交并确认 Game 侧退队命令；本方法负责 ACK13、删除通知与剩余成员发布。</summary>
    public async ValueTask<bool> LeaveAsync(GameSession session,ushort expectedPartyId,byte group,byte channel,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed||PartyOfCore(peer) is not {} party||party.Id!=expectedPartyId||party.Raid.Team!=0)return false;
            await ReplyAsync(peer,13,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
            await LeavePartyCoreAsync(peer,requested:true,sequence,kicked:false,deleteToLeaver:true,token);
            return true;
        }
        finally{_gate.Release();}
    }

    /// <summary>半团本通关回城后离队：没有 C13 请求，只发删除通知并发布剩余成员。不在队伍里时返回 false。</summary>
    public async ValueTask<bool> LeaveFinishedAsync(GameSession session,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Closed||PartyOfCore(peer) is not {} party||party.Raid.Team!=0)return false;
            await LeavePartyCoreAsync(peer,requested:true,sequence,kicked:false,deleteToLeaver:true,token);
            return true;
        }
        finally{_gate.Release();}
    }

    /// <summary>单人 C12 队伍由旧路径发送 N9 删除后，清理本 owner 中对应的单人登记。</summary>
    public async ValueTask ForgetSoloPartyAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||PartyOfCore(peer) is not {} party||party.Members.Count()!=1)return;
            foreach(var member in party.Slots.OfType<Peer>().ToArray())member.PartyId=null;
            RetirePendingFor(peer);
            _parties.Remove(party.Id);_relay?.Remove(party.Id);party.PublishedRoutes.Clear();
            await BroadcastDirectoryAsync(null,token);
            if(peer.CompanionTown!=null)await RefreshCompanionRosterAsync(peer,token);
        }
        finally{_gate.Release();}
    }

    public async ValueTask KickAsync(GameSession session,byte slot,ushort sequence,CancellationToken token)
    {
        if(await TryManageCompanionsAsync(session,slot,0,sequence,token))return;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!Usable(peer))
            {
                if(_peers.TryGetValue(session.Id,out var invalid))await ReplyAsync(invalid,LocalPartyWorldPackets.KickOpcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return;
            }
            var party=PartyOfCore(peer);
            if(party is null||party.Raid.Team!=0||party.Leader!=peer.Id||slot>=4||party.Slots[slot] is not {} target||target==peer)
            {
                await ReplyAsync(peer,LocalPartyWorldPackets.KickOpcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return;
            }
            await ReplyAsync(peer,LocalPartyWorldPackets.KickOpcode,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
            byte group=party.LeaderPeer?.Group??peer.Group;byte channel=party.LeaderPeer?.Channel??peer.Channel;
            await SendFramesAsync(target,0,[
                (0,LocalPartyWorldPackets.KickNoticeOpcode,LocalPartyWorldPackets.KickNotice(slot)),
                (0,LocalPartyWorldPackets.RosterOpcode,DeleteBody(party.Id,group,channel))],token);
            await CloseSelectorCoreAsync(target,token);
            party.Slots[slot]=null;target.PartyId=null;ClearPendingFor(target);
            await RefreshCompanionTownAsync(target,token);
            RelayDirectory?.Leave(target.RoutingKey);
            if(_relay is not null){if(party.Members.Count()>=2)_relay.Sync(party.Id,RelayMembers(party));else _relay.Remove(party.Id);}
            await PublishPartyAsync(party,0,token);
            await ReconcileAllAsync(token);
            _log.LogInformation("PartyKicked Party={Party} Actor={Actor}",party.Id,target.Actor);
        }
        finally{_gate.Release();}
    }

    public async ValueTask LeaderAsync(GameSession session,byte slot,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!Usable(peer))
            {
                if(_peers.TryGetValue(session.Id,out var invalid))await ReplyAsync(invalid,LocalPartyWorldPackets.LeaderOpcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return;
            }
            var party=PartyOfCore(peer);
            if(party is null||party.Raid.Team!=0||party.Leader!=peer.Id||slot>=4||party.Slots[slot] is not {} target||target==peer)
            {
                await ReplyAsync(peer,LocalPartyWorldPackets.LeaderOpcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return;
            }
            await CloseSelectorCoreAsync(peer,token);
            party.Leader=target.Id;
            foreach(var member in party.Slots.OfType<Peer>().ToArray())ClearPendingFor(member);
            await PublishPartyAsync(party,0,token);
            _log.LogInformation("PartyLeaderChanged Party={Party} Leader={Actor} Slot={Slot}",party.Id,target.Actor,slot);
        }
        finally{_gate.Release();}
    }

    public async ValueTask RefreshVitalsAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!peer.Current||!SessionCurrent(peer))return;
            if(peer.CompanionParty!=null&&peer.PartyId==null&&peer.CompanionTown is {} walk)
            {
                await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.VitalsNoticeOpcode,CompanionVitals(peer,walk))],token);
                return;
            }
            if(PartyOfCore(peer) is not {} party||VitalsBody(party) is not {} vitals)return;
            await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.VitalsNoticeOpcode,vitals)],token);
        }
        finally{_gate.Release();}
    }

    public async ValueTask ChatAsync(GameSession session,byte mode,byte[] text,CancellationToken token,ushort sequence=0,byte[]? links=null,uint liveRoomId=0)
    {
        if(mode is 2 or 3&&links is not {Length:>0}
            &&await CompanionChatAsync(session,text,sequence,token))return;
        var blockers=await BlockersAsync(session,token);
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!peer.Current||!SessionCurrent(peer))return;
            bool linked=links is {Length:>0};
            ushort command=linked?LocalMegaphonePackets.LinkedRequest:LocalPartyWorldPackets.ChatOpcode;
            ushort noticeOpcode=linked?LocalPartyWorldPackets.LinkedChatNoticeOpcode:LocalPartyWorldPackets.ChatNoticeOpcode;
            if(!LocalPartyWorldPackets.IsChatMode(mode)||!OwnsChatLinks(session,links))
            {
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);
                return;
            }
            if(mode==LocalPartyWorldPackets.UpgradeRoomChatMode)
            {
                if(linked||peer.LiveRoom is not {} room||room.Master.Actor!=liveRoomId)
                {
                    await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);
                    return;
                }
                // N12 mode 53 在 0x14408B9E7 进入直播窗口，收件范围由服务端房间决定。
                var line=LocalPartyWorldPackets.Chat(mode,peer.Actor,peer.Group,text,EncodeName(peer.Name));
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                foreach(var member in room.Members)
                    if(Online(member)&&!blockers.Contains(member.Actor))
                        await SendFramesAsync(member,0,[(0,noticeOpcode,line)],token);
                return;
            }
            bool partyChat=mode is 2 or LocalPartyWorldPackets.PartyAlternateMode;
            bool channelChat=mode==LocalPartyWorldPackets.ChannelChatMode;
            var party=PartyOfCore(peer);
            var snapshot=session.Snapshot;
            var dungeon=snapshot.Get<LocalDungeonState>();
            // 三批成品服抓包中的聊天均无建队。城镇 mode3、命运单人副本 mode2
            // 本人先收到空姓名 N12，再收到 ACK17。副本中不向城镇旁观者转发。
            bool soloFate=mode==2&&party is null&&dungeon is {Phase:LocalDungeonPhase.Ready}
                &&snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalEntryRules.Owns(account,session.Id,session.Account)
                &&snapshot.Get<LocalFateState>()?.Current(account,dungeon)==true;
            if(mode==LocalPartyWorldPackets.SmallGroupChatMode)
            {
                // 带物品链接的小组聊天走另一种通知（N1911），正文结构还没核对。
                var group=SmallGroupMembersOf?.Invoke(peer.Actor)??[];
                if(linked||group.Count==0){await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);return;}
                var line=LocalPartyWorldPackets.SmallGroupMessage(peer.Actor,EncodeName(peer.Name),text);
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                foreach(var member in _peers.Values.Where(p=>p.Current&&group.Contains(p.Actor)).ToArray())
                    if(Online(member)&&!blockers.Contains(member.Actor))
                        await SendFramesAsync(member,0,[(0,LocalPartyWorldPackets.SmallGroupChatNoticeOpcode,line)],token);
                return;
            }
            if(mode is LocalPartyWorldPackets.GuildChatMode or LocalPartyWorldPackets.GuildChatLegacyMode)
            {
                var members=GuildChatPeers(peer);
                if(!members.Contains(peer))
                {
                    await SendFramesAsync(peer,sequence,[
                        (1,command,LocalPartyWorldPackets.ChatUnavailable()),
                        (0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine("加入公会后才能使用公会聊天。"))],token);
                    return;
                }
                // 两种公会输入模式统一用频道 6 转发；物品链接与普通聊天共用 N356。
                var message=LocalPartyWorldPackets.Chat(LocalPartyWorldPackets.GuildChatMode,peer.Actor,peer.Group,text,EncodeName(peer.Name),links);
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                foreach(var member in members)
                    if(Online(member)&&!blockers.Contains(member.Actor))
                        await SendFramesAsync(member,0,[(0,noticeOpcode,message)],token);
                return;
            }
            if(DuelChannel(peer.ChannelId))
            {
                if(!peer.Located||partyChat&&peer.Duel==null)
                {await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);return;}
                var audience=_peers.Values.Where(p=>p.ChannelId==peer.ChannelId&&Online(p)&&p.Located&&p.Duel==peer.Duel
                    &&p.Area==peer.Area&&(p==peer||!blockers.Contains(p.Actor))).ToArray();
                var message=LocalPartyWorldPackets.Chat(mode,peer.Actor,peer.Group,text,EncodeName(peer.Name),links);
                foreach(var viewer in audience)
                {
                    byte[] line=viewer==peer&&mode==3?LocalPartyWorldPackets.ChatEcho(mode,peer.Actor,peer.Group,text,links):message;
                    await SendFramesAsync(viewer,viewer==peer?sequence:(ushort)0,[(0,noticeOpcode,line)],token);
                }
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
                return;
            }
            if(!soloFate&&(partyChat?party is null:!Usable(peer)))
            {
                // 保留命运单人副本加载期的队聊行为。场景不可用时，区域/频道聊天仍需给发送人回执。
                if(partyChat&&!Usable(peer))return;
                await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.ChatUnavailable(),token);
                return;
            }
            bool echo=soloFate||mode==3&&party is null&&(dungeon is null or {Phase:LocalDungeonPhase.Idle});
            if(echo)
            {
                await SendFramesAsync(peer,sequence,[
                    (0,noticeOpcode,LocalPartyWorldPackets.ChatEcho(mode,peer.Actor,peer.Group,text,links)),
                    (1,command,LocalPartyWorldPackets.CommandAccepted())],token);
                if(soloFate)return;
            }
            // Native names stay in the client's GBK-compatible encoding; a UTF-8
            // re-encoding would both corrupt Chinese names and change the count.
            byte[] name=EncodeName(peer.Name);
            if(name.Length is <1 or >30)return;
            byte[] notice=LocalPartyWorldPackets.Chat(mode,peer.Actor,peer.Group,text,name,links);
            IEnumerable<Peer> targets=partyChat
                ?party!.Members.ToArray()
                :channelChat?_peers.Values.Where(p=>p.ChannelId==peer.ChannelId&&Usable(p)).ToArray()
                :_peers.Values.Where(p=>p==peer||SameScene(peer,p)).ToArray();
            foreach(var target in targets)
                if((!echo||target!=peer)&&(target==peer||!blockers.Contains(target.Actor))&&target.Current&&SessionCurrent(target))
                    await SendFramesAsync(target,0,[(0,noticeOpcode,notice)],token);
            if(!echo)await ReplyAsync(peer,command,sequence,LocalPartyWorldPackets.CommandAccepted(),token);
        }
        finally{_gate.Release();}
    }

    // The helpers below must be called under _gate.

    private static bool SessionCurrent(Peer p)=>SessionCurrent(p.Session,p.Actor,p.ChannelId);
    private static bool SessionCurrent(GameSession session,ushort actor,int channelId)
    {
        var snapshot=session.Snapshot;
        if(!snapshot.Active)return false;
        var account=snapshot.Get<LocalAccountSnapshot>();
        // 决斗频道始终保留 Selected；只有大厅投影已就绪，才发布真实的在线身份。
        if(DuelChannel(channelId))return account is {Phase:LocalEntryPhase.Selected,Selected:{} fighter}
            &&fighter.Id==actor&&snapshot.Get<LocalChannelState>() is {Ready:true,Kind:LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel};
        // 合成测试会话可以只有在线世界状态；真实会话必须仍是 TownReady 的同一角色，
        // 避免顶号/切角后的旧会话继续操作队伍。
        return account is null||account is {Phase:LocalEntryPhase.TownReady,Selected:{} selected}&&selected.Id==actor;
    }
    private bool Usable(Peer p)=>!DuelChannel(p.ChannelId)&&!p.Closed&&SessionCurrent(p)&&p.Actor!=0&&p.Profile is not null&&p.Located&&p.Ready;
    private bool CompanionUsable(Peer p)=>p.CompanionLocated?p.Current&&SessionCurrent(p):Usable(p);
    private Peer? FindActor(ushort actor)=>_byActor.TryGetValue(actor,out var id)&&_peers.TryGetValue(id,out var peer)?peer:null;
    private Party? PartyOfCore(Peer peer)=>peer.PartyId is {} id&&_parties.TryGetValue(id,out var party)&&party.Slots.OfType<Peer>().Any(p=>p.Id==peer.Id)?party:null;
    private LocalPartyView Snapshot(Party party)
    {
        var members=party.Slots.Select((p,slot)=>(p,slot)).Where(r=>r.p is not null&&!r.p.Closed&&r.p.Actor!=0&&r.p.Profile is not null)
            .Select(r=>new LocalPartyMemberView((byte)r.slot,r.p!.Actor,r.p.Name)).ToArray();
        var leader=party.Slots.OfType<Peer>().FirstOrDefault(p=>p.Id==party.Leader)??party.Slots.OfType<Peer>().FirstOrDefault();
        byte leaderSlot=(byte)Array.IndexOf(party.Slots,leader);
        return new(party.Id,leader?.Actor??0,leaderSlot,party.Settings,party.Implicit,members);
    }

    // 黑鸦开始框要求当前人数不少于名册里的人数上限。招募区按 4 人显示空位，走到等候区后改成实际人数。
    private static byte WireCapacity(Party party,Peer[] members)
        =>party.Settings is {SemiRaidType:8,SemiRaidMode:0}&&party.LeaderPeer is {Town:85,Area:2}
            ?(byte)Math.Clamp(members.Length,1,4):party.Settings.Capacity;

    private bool SameParty(Peer a,Peer b)=>a.PartyId is {} id&&b.PartyId==id;
    private bool PublicArea(Peer p)=>(_publicAreas.Count==0||_publicAreas.Contains($"{p.Town}/{p.Area}"));
    private bool SameScene(Peer a,Peer b)=>!a.Closed&&!b.Closed&&a.ChannelId==b.ChannelId&&a.Ready&&b.Ready&&a.Located&&b.Located
        &&a.Actor!=0&&b.Actor!=0&&a.Profile is not null&&b.Profile is not null&&a.Town==b.Town&&a.Area==b.Area
        &&a is not {Town:38,Area:1} // 赛丽亚房间按角色独立，队友和公开区域名单也不能覆盖。
        &&(a.Town!=LocalTownRules.GuildHall.Town||GuildMembersOf?.Invoke(a.Actor).Contains(b.Actor)==true)
        &&(DuelChannel(a.ChannelId)||(PublicArea(a)&&PublicArea(b))||SameParty(a,b));

    private static string NameOf(byte[] profile,LocalCharacterView view)
    {
        if(profile.Length>=151)
        {
            int length=BinaryPrimitives.ReadInt32LittleEndian(profile.AsSpan(147));
            if(length is >=1 and <=30&&151+length<=profile.Length)
            {
                try{return NameEncoding.GetString(profile,151,length);}catch{}
            }
        }
        return view.Name;
    }
    private static readonly Encoding NameEncoding=CreateNameEncoding();
    private static Encoding CreateNameEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
    }
    private static byte[] EncodeName(string name)=>NameEncoding.GetBytes(name);

    private byte[] Placement(Peer peer)
    {
        byte direction=peer.Direction is 0 or 1 or 5?peer.Direction:(byte)5;
        return new PacketWriter(13).U16(peer.Actor).U32(peer.Town).U8(peer.Duel==null?peer.Area:(byte)254).U16(peer.X).U16(peer.Y)
            .U8(direction).U8(peer.State).Bytes();
    }
    // 穿脱同时更新 Mode0 实物摘要及 Mode1 详情。单独切换动画只变动 Mode1。
    internal async ValueTask TitleChangedAsync(GameSession session,LocalCharacterView view,byte[] binding,CancellationToken token,byte[]? profile=null)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var me)||me.Actor!=view.Id||me.View is null||!me.Current)return;
            me.View=me.View with {CloneTitle=view.CloneTitle,Worn=view.Worn};
            if(profile!=null)me.Profile=profile;
            me.Binding=binding;
            (byte Class,ushort Opcode,byte[] Body)[] frames=profile is null?[(0,2,binding)]:[(0,2,profile),(0,2,binding)];
            foreach(var target in _peers.Values)
                if(target!=me&&SameScene(me,target)&&target.Known.ContainsKey(me.Id))
                    await SendFramesAsync(target,0,frames,token);
        }
        finally{_gate.Release();}
    }

    // Reference order: appearance (mode0), the player's own mode1 user info,
    // user state, placement. FreshRoot (same client build) always sends the
    // mode1 for town peers; without it the native peer stays half-initialized.
    private (byte Class,ushort Opcode,byte[] Body)[] Projection(Peer source,bool placed,bool inDungeon=false)
    {
        var frames=new List<(byte Class,ushort Opcode,byte[] Body)>{(0,2,source.Profile!)};
        if(source.Binding is not null)frames.Add((0,2,source.Binding));
        frames.Add((0,LocalPartyWorldPackets.UserStateOpcode,inDungeon?LocalDungeonPackets.State(source.Actor)
            :LocalPartyWorldPackets.UserState(source.Actor,LocalPartyWorldPackets.TownState)));
        if(placed)frames.Add((0,LocalPartyWorldPackets.AreaNoticeOpcode,Placement(source)));
        if(GuildLabelOf?.Invoke(source.Actor) is {} guild)
            frames.Add((0,LocalGuildPackets.ActorGuildNoticeOpcode,guild));
        if(placed&&StallView(source) is {} stall)
            frames.Add((0,LocalExpertJobPackets.StallNoticeOpcode,LocalExpertJobPackets.StallShown(stall)));
        return [..frames];
    }
    private static byte[] ActorBody(ushort actor)=>new PacketWriter(2).U16(actor).Bytes();
    private static byte[] DeleteBody(ushort party,byte group,byte channel)=>new PacketWriter(12).U16(1).U16(9999).U16(party)
        .U8(group).U8(channel).U8(0).U8(3).U16(0).Bytes();

    private async ValueTask ReconcileTownPeerAsync(Peer target,Peer source,bool same,bool party,CancellationToken token,HashSet<Peer>? refreshed)
    {
        // N6 会连队伍槽一起删除。普通换区用对方的真实 N23 移出/移入场景，
        // 保留已绑定的角色、队伍槽和中继。回城加载仍需走完整的角色投影。
        if(party&&refreshed is not null&&target.Known.TryGetValue(source.Id,out var mate))
        {
            if(!target.Located||!source.Located||same==mate.Placed)return;
            if(await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.AreaNoticeOpcode,Placement(source))],token))
            {
                target.Known[source.Id]=(source.Actor,same);
                refreshed.Add(target);
            }
            return;
        }
        bool roster=GuildRosterPeer(target,source)||FriendRosterPeer(target,source);
        if(!same&&target.Known.TryGetValue(source.Id,out var known))
        {
            if(roster&&!known.Placed)return;
            // 同队从公共区域进入私人房间时同样要撤掉旧坐标，再补未落地的队友身份。
            if(party&&(!known.Placed||!target.Located||!source.Located))return;
            target.Known.Remove(source.Id);
            await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(known.Actor))],token);
        }
        if((same||party||roster)&&await SendFramesAsync(target,0,Projection(source,placed:same,inDungeon:roster&&!party&&!source.Located),token))
            target.Known[source.Id]=(source.Actor,same);
    }
    private async ValueTask ReconcileAroundAsync(Peer peer,CancellationToken token,HashSet<Peer>? refreshed=null)
    {
        foreach(var other in _peers.Values.Where(p=>p!=peer&&!p.Closed&&p.Actor!=0&&p.Profile is not null).ToArray())
        {
            bool same=SameScene(peer,other);bool party=SameParty(peer,other);
            await ReconcileTownPeerAsync(other,peer,same,party,token,refreshed);
            await ReconcileTownPeerAsync(peer,other,same,party,token,refreshed);
        }
        await SendRoomListAsync(peer,token);
        await RefreshCompanionTownAsync(peer,token);
    }

    private async ValueTask ReconcileAllAsync(CancellationToken token)
    {
        var peers=_peers.Values.Where(p=>!p.Closed).ToArray();
        foreach(var target in peers)
        {
            foreach(var (sourceId,known) in target.Known.ToArray())
            {
                bool keep=_peers.TryGetValue(sourceId,out var source)&&!source.Closed
                    &&(SameScene(source,target)||SameParty(source,target)||!known.Placed&&(GuildRosterPeer(target,source)||FriendRosterPeer(target,source)));
                if(keep)continue;
                await SendFramesAsync(target,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(known.Actor))],token);
                target.Known.Remove(sourceId);
            }
        }
        foreach(var target in peers)
        {
            if(!target.Ready||!target.Located||target.Actor==0||target.Profile is null)continue;
            foreach(var source in peers)
            {
                if(source==target||source.Actor==0||source.Profile is null||target.Known.ContainsKey(source.Id))continue;
                if(SameScene(source,target))
                {
                    if(await SendFramesAsync(target,0,Projection(source,placed:true),token))
                        target.Known[source.Id]=(source.Actor,true);
                }
                else if(SameParty(source,target)||GuildRosterPeer(target,source)||FriendRosterPeer(target,source))
                {
                    await RegisterRemoteActorAsync(target,source,token);
                }
            }
        }
    }

    private async ValueTask RemoveFromSceneCoreAsync(Peer peer,CancellationToken token)
    {
        peer.CompanionLocated=false;
        await ClearCompanionTownAsync(peer,token);
        await LeaveUpgradeRoomAsync(peer,token);
        await LeaveDuel(peer,false,token);
        // 角色对象移除时客户端会一并撤掉摊位。
        peer.Stall=peer.VisitedStall=null;
        foreach(var other in _peers.Values.Where(p=>p!=peer&&!p.Closed).ToArray())
        {
            other.GuildRoster.Remove(peer.Id);
            other.FriendRoster.Remove(peer.Id);
            other.ConversationRegions.Remove(peer.Id);
            if(other.Known.Remove(peer.Id,out var known))
                await SendFramesAsync(other,0,[(0,LocalPartyWorldPackets.ActorRemoveOpcode,ActorBody(known.Actor))],token);
        }
        peer.GuildRoster.Clear();
        peer.FriendRoster.Clear();
        peer.ConversationRegions.Clear();
        peer.Known.Clear();
        if(peer.PresencePublished)
        {
            peer.PresencePublished=false;
            QueuePresence(peer.Actor,peer.Name,false);
            QueuePresence(peer,false);
        }
        if(peer.Actor!=0&&_byActor.TryGetValue(peer.Actor,out var owner)&&owner==peer.Id)_byActor.Remove(peer.Actor);
        peer.Actor=0;peer.Profile=null;peer.View=null;peer.Name="";peer.Ready=false;peer.Located=false;peer.Town=0;peer.Area=0;
        await ReconcileAllAsync(token);
    }

    private async ValueTask RemovePeerCoreAsync(Peer peer,CancellationToken token)
    {
        await CancelTradeForAsync(peer,"Disconnect",token);
        peer.Closed=true;
        LeaveDungeonCore(peer);
        peer.Mailbox?.Writer.TryComplete();
        await LeavePartyCoreAsync(peer,requested:false,sequence:0,kicked:false,deleteToLeaver:false,token);
        await RemoveFromSceneCoreAsync(peer,token);
        RetirePendingFor(peer);
        _peers.Remove(peer.Id);
        if(peer.Actor!=0&&_byActor.TryGetValue(peer.Actor,out var owner)&&owner==peer.Id)_byActor.Remove(peer.Actor);
        if(peer.RoutingKey!=0)ReleaseRoutingKey(peer.RoutingKey);
    }

    private Party CreateImplicitParty(Peer leader)
    {
        ushort id=AllocatePartyId();
        var party=new Party(id,leader,new LocalPartySettings(0,0,4,0,0,0),true);
        party.Slots[0]=leader;leader.PartyId=id;_parties[id]=party;
        return party;
    }
    private ushort AllocatePartyId()
    {
        for(int i=0;i<65534;i++)
        {
            ushort candidate=_nextParty;
            _nextParty=_nextParty==65534?(ushort)0x6000:(ushort)(_nextParty+1);
            if(candidate is 0 or ushort.MaxValue)continue;
            if(!_parties.ContainsKey(candidate)&&!_byActor.ContainsKey(candidate))return candidate;
        }
        throw new InvalidOperationException("Party identifiers exhausted");
    }

    private bool InviteAnchor(Peer source,Peer target,out Peer anchor,out Party? party)
    {
        anchor=source;party=PartyOfCore(source);
        if(party is not null)
        {
            if(PartyOfCore(target) is not null)return false;
            if(party.Leader!=source.Id||party.Members.Count()>=party.Capacity)return false;
            return true;
        }
        party=PartyOfCore(target);
        if(party is not null)
        {
            anchor=target;
            if(party.Leader!=target.Id||party.Members.Count()>=party.Capacity)return false;
            return true;
        }
        return true;
    }

    private void ExpirePending()
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        foreach(var key in _pending.Where(r=>System.Diagnostics.Stopwatch.GetElapsedTime(r.Value.Created,now)>TimeSpan.FromSeconds(_options.InvitationSeconds)).Select(r=>r.Key).ToArray())
            if(_pending.Remove(key,out var expired))CleanupImplicitAfterDecline(expired);
    }
    private void RetirePendingFor(Peer peer)
    {
        RetireDuelInvitations(peer);
        foreach(var key in _pending.Where(r=>r.Value.Source.Id==peer.Id||r.Value.Target.Id==peer.Id).Select(r=>r.Key).ToArray())
            if(_pending.Remove(key,out var pending)&&pending.Anchor!=peer)CleanupImplicitAfterDecline(pending);
    }
    private void ClearPendingFor(Peer peer) => RetirePendingFor(peer);

    private void CleanupImplicitAfterDecline(Pending pending)
    {
        var party=pending.Party;
        if(!party.Implicit||_parties.GetValueOrDefault(party.Id)!=party)return;
        if(party.Members.Count()!=1)return;
        if(_pending.Values.Any(p=>p.Party.Id==party.Id))return;
        foreach(var peer in party.Slots.OfType<Peer>())peer.PartyId=null;
        _parties.Remove(party.Id);
        _relay?.Remove(party.Id);
        party.PublishedRoutes.Clear();
    }

    private LocalRelayMember[] RelayMembers(Party party)=>party.Slots.OfType<Peer>()
        .Where(p=>!p.Closed&&p.Actor!=0&&p.Profile is not null)
        .Select(p=>new LocalRelayMember(p.Id,p.Actor,p.RemoteAddress)).ToArray();

    private static byte[]? VitalsBody(Party party)
    {
        // 留图端继续使用战斗血量，不能把城镇的 100% 当成本局剩余血量。
        if(party is {Raid.Team:0,Settings.SemiRaidType:0}&&party.Members.Any(m=>m.Dungeon is not null))return null;
        var rows=new List<LocalPartyVitalRow>();
        for(byte slot=0;slot<4;slot++)
        {
            if(party.Slots[slot] is {Current:true} member&&SessionCurrent(member))
                rows.Add(new(member.Actor,100,0,slot,0));
        }
        return rows.Count==0?null:LocalPartyWorldPackets.Vitals(rows);
    }

    private async ValueTask PublishPartyAsync(Party party,int depth,CancellationToken token)
    {
        await PublishPartyCoreAsync(party,depth,token);
        // 成员变化后同步寻找队伍目录；重发递归只在最外层广播一次。
        if(depth==0)await BroadcastDirectoryAsync(null,token);
    }

    // 团本频道的队伍目录归攻坚队列表，空的 0/9 快照会把小队一起隐藏。
    private bool DirectoryReceiver(Peer p)=>Usable(p)&&!RaidChannel(p.ChannelId);

    // 寻找队伍目录：参考台服 CGameManager::SendPartyList，频道内所有 C12 正式队伍
    // 组成一份 0/9 快照（邀请自动生成的隐式队不列，同台服 IsAutoCreated 过滤）。
    private byte[] DirectorySnapshot(int channelId,string keyword="")
    {
        var rosters=new List<byte[]>();
        foreach(var party in _parties.Values.OrderBy(p=>p.Id))
        {
            if(party.Implicit)continue;
            var members=party.Slots.Select((p,slot)=>(p,slot)).Where(r=>r.p is {Current:true}&&SessionCurrent(r.p)).ToArray();
            if(members.Length==0)continue;
            var leader=members.FirstOrDefault(r=>r.p!.Id==party.Leader);
            if(leader.p is null)leader=members[0];
            if(leader.p!.ChannelId!=channelId)continue;
            if(keyword.Length>0&&!party.Settings.Title.Contains(keyword,StringComparison.OrdinalIgnoreCase)
                &&!leader.p.Name.Contains(keyword,StringComparison.OrdinalIgnoreCase))continue;
            try
            {
                rosters.Add(LocalPartyPackets.Roster(party.Id,leader.p!.Group,leader.p.Channel,
                    party.Settings.Wire(party.Settings.Capacity),
                    members.Select(r=>new LocalPartyPackets.RosterMember((byte)r.slot,r.p!.Actor)).ToArray(),(byte)leader.slot));
            }
            catch(ProtocolException e){_log.LogWarning(e,"PartyDirectoryEntrySkipped Party={Party}",party.Id);}
        }
        return LocalPartyPackets.Directory(rosters);
    }

    /// <summary>向 only（为空时为城镇内所有就绪玩家）发送寻找队伍目录快照。调用方持有 _gate。</summary>
    private async ValueTask BroadcastDirectoryAsync(Peer? only,CancellationToken token)
    {
        var targets=only is null?_peers.Values.Where(DirectoryReceiver).ToArray():DirectoryReceiver(only)?[only]:[];
        // C1396 搜索结果是替换式快照。其他队伍发生变化时同样按当前角色的关键词推送。
        foreach(var channel in targets.GroupBy(p=>(p.ChannelId,p.DirectoryKeyword)))
        {
            var body=DirectorySnapshot(channel.Key.ChannelId,channel.Key.DirectoryKeyword);
            foreach(var target in channel)
                await SendDirectoryBodyAsync(target,body,token);
        }
    }

    private async ValueTask<bool> SendDirectoryBodyAsync(Peer peer,byte[] body,CancellationToken token)
    {
        if(!await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.RosterOpcode,body)],token))return false;
        if(peer.CompanionParty!=null)await RefreshCompanionRosterAsync(peer,token,directoryReset:true);
        return true;
    }

    // 好友、公会右键、交易和查看信息都引用本地角色表。未同屏时仅补资料，不发 N23；
    // 持有 _gate，离线或切图按 Known 正常清理。已同屏的目标不可重复注册。
    private async ValueTask<bool> RegisterRemoteActorAsync(Peer viewer,Peer subject,CancellationToken token)
    {
        if(viewer==subject||viewer.Known.ContainsKey(subject.Id))return true;
        bool inDungeon=!subject.Located&&!SameParty(viewer,subject)&&GuildRosterPeer(viewer,subject);
        if(!await SendFramesAsync(viewer,0,Projection(subject,placed:false,inDungeon:inDungeon),token))return false;
        viewer.Known[subject.Id]=(subject.Actor,false);
        return true;
    }

    /// <summary>查看信息：同频道目标须先登记角色资料，不能把异地角色放进当前场景。</summary>
    public async ValueTask<GameSession?> ViewableAsync(GameSession viewer,ushort actor,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(viewer.Id,out var source)||FindActor(actor) is not {} target
                ||!Online(source)||target.ChannelId!=source.ChannelId||!Online(target))return null;
            if(!Usable(target)&&!SameParty(source,target)
                &&!(DuelChannel(source.ChannelId)&&SameScene(source,target)&&source.Duel==target.Duel))return null;
            return await RegisterRemoteActorAsync(source,target,token)?target.Session:null;
        }
        finally{_gate.Release();}
    }

    /// <summary>C1396 寻找队伍：按关键词向请求者发送当前目录快照。推荐队伍收到 N9 后还会立即追发相同的类型 1，
    /// 传入 search 时只合并该连接的连续相同查询，不影响队伍实际变更时的广播、不同筛选条件及稍后手动刷新。</summary>
    public async ValueTask<bool> SendDirectoryAsync(GameSession session,CancellationToken token,string keyword="",byte[]? search=null)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!DirectoryReceiver(peer))return false;
            peer.DirectoryKeyword=keyword;
            if(search is not null)
            {
                long now=_clock.GetTimestamp();
                bool repeated=peer.LastPartySearch is {} previous&&previous.AsSpan().SequenceEqual(search)
                    &&_clock.GetElapsedTime(peer.LastPartySearchAt,now)<TimeSpan.FromSeconds(1);
                peer.LastPartySearchAt=now;
                if(repeated)return false;
                peer.LastPartySearch=search.ToArray();
            }
            return await SendDirectoryBodyAsync(peer,DirectorySnapshot(peer.ChannelId,keyword),token);
        }
        finally{_gate.Release();}
    }

    private async ValueTask PublishPartyCoreAsync(Party party,int depth,CancellationToken token)
    {
        if(depth>4)return;
        if(!_parties.TryGetValue(party.Id,out var current))return;
        // 剔除不可用成员并保留槽位号；单人队保留原 ID 与槽位。
        for(int slot=0;slot<4;slot++)
        {
            if(party.Slots[slot] is {} member&&(member.Closed||member.Actor==0||member.Profile is null))
            {
                party.Slots[slot]=null;member.PartyId=null;ClearPendingFor(member);
            }
        }
        var members=party.Slots.OfType<Peer>().ToArray();
        if(members.Length==0)
        {
            _relay?.Remove(party.Id);party.PublishedRoutes.Clear();_parties.Remove(party.Id);return;
        }
        bool leaderChanged=party.Slots.OfType<Peer>().All(p=>p.Id!=party.Leader);
        if(leaderChanged)party.Leader=members[0].Id;
        party.ReservedLeaves.RemoveWhere(id=>id==party.Leader||!members.Any(member=>member.Id==id));
        RelayDirectory?.Team(members.Select(m=>m.RoutingKey).ToArray());
        if(members.Length==1)
        {
            _relay?.Remove(party.Id);party.PublishedRoutes.Clear();
        }
        else if(_relay is not null)
        {
            try {_relay.Sync(party.Id,RelayMembers(party));}
            catch(Exception e) when(e is IOException or System.Net.Sockets.SocketException)
            {
                _log.LogWarning(e,"PartyTransportSyncFailed Party={Party}",party.Id);
            }
        }
        // 1) 补齐每个接收者尚未创建的队友身份；已存在的演员不重放。
        foreach(var target in members)
            foreach(var source in members.Where(p=>p!=target&&!target.Known.ContainsKey(p.Id)))
                if(await SendFramesAsync(target,0,Projection(source,placed:false),token))target.Known[source.Id]=(source.Actor,false);
        foreach(var member in members)await HideCompanionRosterAsync(member,token);
        var failed=await SendPartyStateAsync(party,members,token);
        foreach(var member in members)
            await RefreshCompanionTownAsync(member,token);
        if(failed.Count>0)
        {
            foreach(var member in failed)
                for(int slot=0;slot<4;slot++)if(party.Slots[slot]==member){party.Slots[slot]=null;member.PartyId=null;ClearPendingFor(member);}
            if(_relay is not null){if(party.Members.Count()>=2)_relay.Sync(party.Id,RelayMembers(party));else _relay.Remove(party.Id);}
            await PublishPartyAsync(party,depth+1,token);
        }
    }

    private async ValueTask<List<Peer>> SendPartyStateAsync(Party party,Peer[] members,CancellationToken token)
    {
        byte leaderSlot=(byte)Array.IndexOf(party.Slots,party.Slots.OfType<Peer>().First(p=>p.Id==party.Leader));
        var roster=LocalPartyPackets.Roster(party.Id,members[0].Group,members[0].Channel,
            party.Settings.Wire(WireCapacity(party,members)),
            members.Select(m=>new LocalPartyPackets.RosterMember((byte)Array.IndexOf(party.Slots,m),m.Actor)).ToArray(),leaderSlot);
        var vitals=VitalsBody(party);
        // 2) 全队端点表屏障：所有接收者的 0/11 先发，再发任何 0/9。
        if(_relay is not null&&members.Length>=2)
        {
            party.PublishedRoutes.RemoveWhere(r=>members.All(m=>m.Id!=r.Target)||members.All(m=>m.Id!=r.Peer));
            var notices=new List<(Peer Target,(Guid PeerId,ushort Actor)[] Peers,byte[] Body)>();
            foreach(var target in members)
            {
                var additions=members.Where(p=>p!=target&&!party.PublishedRoutes.Contains((target.Id,p.Id))).ToArray();
                if(additions.Length==0)continue;
                var rows=additions.Select(p=>new LocalPartyEndpointRow(p.Actor,_relay.Advertise,
                    checked((ushort)_relay.Endpoint(party.Id,target.Id,p.Id)),p.RoutingKey,p.PathMtu,100)).ToArray();
                try{notices.Add((target,additions.Select(p=>(p.Id,p.Actor)).ToArray(),LocalPartyWorldPackets.Endpoints(rows)));}
                catch(ProtocolException e){_log.LogWarning(e,"PartyEndpointsUnavailable Party={Party}",party.Id);}
            }
            foreach(var notice in notices)
            {
                if(await SendFramesAsync(notice.Target,0,[(0,LocalPartyWorldPackets.EndpointOpcode,notice.Body)],token))
                    foreach(var peer in notice.Peers)party.PublishedRoutes.Add((notice.Target.Id,peer.PeerId));
            }
        }
        // 3) 队伍名册与血蓝条。只有正式成员变更的发布流程会剔除失败者。
        var failed=new List<Peer>();
        foreach(var target in members)
        {
            // 0/11 之后客户端按端点表建立连接，并用 0/26 指定 UDP host/队长槽位；
            // 普通队退到仅一人留图也要重设主机槽，不能继续等待已经回城的队长。
            var batch=new List<(byte Class,ushort Opcode,byte[] Body)>
            {
                (0,LocalPartyWorldPackets.RosterOpcode,roster)
            };
            if((_relay is not null&&members.Length>=2)
                ||(target.Dungeon is not null&&members.Length==1&&party is {Raid.Team:0,Settings.SemiRaidType:0}))
                batch.Add((0,LocalPartyWorldPackets.LeaderNoticeOpcode,LocalPartyWorldPackets.LeaderSlot(leaderSlot)));
            if(vitals is not null&&SessionCurrent(target))batch.Add((0,LocalPartyWorldPackets.VitalsNoticeOpcode,vitals));
            if(!await SendFramesAsync(target,0,batch,token))
                failed.Add(target);
        }
        return failed;
    }

    private async ValueTask LeavePartyCoreAsync(Peer peer,bool requested,ushort sequence,bool kicked,bool deleteToLeaver,CancellationToken token)
    {
        if(PartyOfCore(peer) is not {} party)return;
        await CloseSelectorCoreAsync(peer,token);
        if(deleteToLeaver&&!peer.Closed)
        {
            byte group=party.LeaderPeer?.Group??peer.Group;byte channel=party.LeaderPeer?.Channel??peer.Channel;
            await SendFramesAsync(peer,0,[(0,LocalPartyWorldPackets.RosterOpcode,DeleteBody(party.Id,group,channel))],token);
        }
        int slot=Array.IndexOf(party.Slots,peer);
        if(slot>=0)party.Slots[slot]=null;
        peer.PartyId=null;ClearPendingFor(peer);
        if(requested||deleteToLeaver)await RefreshCompanionTownAsync(peer,token);
        RelayDirectory?.Leave(peer.RoutingKey);
        foreach(var member in party.Slots.OfType<Peer>().ToArray())ClearPendingFor(member);
        if(_relay is not null){if(party.Members.Count()>=2)_relay.Sync(party.Id,RelayMembers(party));else _relay.Remove(party.Id);}
        await PublishPartyAsync(party,0,token);
        await ReconcileAllAsync(token);
        if(requested)_log.LogInformation("PartyLeft Party={Party} Actor={Actor} Kicked={Kicked}",party.Id,peer.Actor,kicked);
    }

    // 世界锁内只确认已接收这一组帧。TCP 发送队列满时只让该连接排队。
    private static ValueTask ReplyAsync(Peer target,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
    {
        if(!token.IsCancellationRequested)
            _=target.Outbox.Post([PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body)]);
        return ValueTask.CompletedTask;
    }

    private static ValueTask<bool> SendFramesAsync(Peer target,ushort sequence,IReadOnlyList<(byte Class,ushort Opcode,byte[] Body)> frames,CancellationToken token)
    {
        if(token.IsCancellationRequested)return ValueTask.FromResult(false);
        byte[][] packets=new byte[frames.Count][];
        for(int i=0;i<frames.Count;i++)
        {
            var frame=frames[i];
            packets[i]=PacketCodec.EncodeGame(PacketDirection.ServerToClient,frame.Class,frame.Opcode,sequence,frame.Body);
        }
        var delivery=target.Outbox.Post(packets);
        return ValueTask.FromResult(!delivery.IsCompleted||delivery.Result);
    }

    public ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref _disposed,1)!=0)return ValueTask.CompletedTask;
        _loadedRuns.Clear();
        _presence.Writer.TryComplete();
        _probe?.Dispose();
        _relay?.Dispose();
        _gate.Dispose();
        return new(FlushDuelRecordsAsync(CancellationToken.None));
    }
}

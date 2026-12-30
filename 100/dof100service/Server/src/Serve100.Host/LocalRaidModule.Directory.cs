using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    // A directory belongs to one server. Sessions, including reconnects, are keyed by
    // account + selected character, never by a client-supplied actor number alone.
    private static readonly ConditionalWeakTable<ILocalEntryStore,Directory> Worlds=new();
    private static readonly ConditionalWeakTable<GameSession,Peer> Connected=new();
    private sealed class Peer(Directory directory,RouteContext context,LocalAccountSnapshot owner)
    {
        public readonly Directory Directory=directory;
        public readonly RouteContext Context=context;
        public readonly string Account=owner.Account;
        public readonly LocalRaidMember Actor=Member(owner.Selected!);
        public ushort Id=>Actor.Actor;
        public int Channel=>Context.ChannelId;
        public byte Type=>Channel switch {45=>2,50=>3,67=>6,_=>(byte)7};
        public bool Waiting;
        public uint Offer;
        public long? SelfLeaveAt;
        public volatile Lobby? Team;
        public bool Live=>Context.Session.Snapshot is {Active:true} snapshot
            &&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
            &&account.Account==Account&&c.Id==Id&&account.OwnerGuid==Context.Session.Id;
        public bool Free=>Live&&Team is null&&Context.Session.Snapshot.Get<LocalRaidState>() is null or {Key:0}
            &&Context.Session.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle};
        public ValueTask Send(ushort op,byte[] body,ushort sequence=0,byte kind=0)=>
            Context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,sequence,body),CancellationToken.None);
    }
    private sealed class Seat
    {
        public Seat(Peer peer):this(peer.Account,peer.Actor){Online=peer;}
        public Seat(string account,LocalRaidMember actor){Account=account;Actor=actor;}
        public readonly string Account;
        public readonly LocalRaidMember Actor;
        public Peer? Online;
        public byte Squad;
        public byte Clears;
        public long Expires;
        public Guid CompletedMovie;
        public readonly List<LocalRaidCredit> Pending=[];
        public bool Owns(Peer p)=>Account==p.Account&&Actor.Actor==p.Id;
    }
    private sealed class Lobby
    {
        public Lobby(Peer leader,LocalRaidState state):this(leader.Channel,state,[new(leader)]){}
        public Lobby(int channel,LocalRaidState state,List<Seat> seats){Channel=channel;State=state;Seats=seats;}
        public LocalRaidState State;
        public uint Key=>State.Key;
        public readonly int Channel;
        public int Capacity=>Channel switch {45=>8,67=>16,_=>12};
        public readonly List<Seat> Seats;
        public readonly Dictionary<byte,int> Orders=[];
        public LocalRaidRoom[] Rooms=[];
        public Seat Leader=>Seats[0];
        public Peer[] Active=>Seats.Select(x=>x.Online).OfType<Peer>().Where(p=>p.Live).ToArray();
        public bool Accepts(Peer p)=>p.Free&&p.Channel==Channel&&State.Timer==null&&Leader.Online is {Live:true}
            &&Seats.Count<Capacity&&!Seats.Any(s=>s.Actor.Actor==p.Id||s.Account==p.Account);
        public LocalRaidSeat[] Rows()
        {
            var counts=new byte[5];
            return Seats.Where(s=>s.Online!=null).Select(s=>
            {
                var snapshot=s.Online!.Context.Session.Snapshot;
                var ozma=State.ValidOzma?snapshot.Get<LocalRaidState>():null;
                var pattern=ozma==null?null:snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.OzmaPatterns;
                return new LocalRaidSeat(s.Actor,s.Squad,s.Squad==0?(byte)0:counts[s.Squad]++,
                    s.Squad>0&&counts[s.Squad]==1,s.Clears,
                    SanityLevel:pattern?.Ruin??0,HpLevel:pattern?.Despair??0,DamageLevel:pattern?.Terror??0,
                    Current:ozma?.Sanity??0,Maximum:ozma?.SanityLimit??0,Transformed:ozma?.Sanity==0?(byte)1:(byte)0);
            }).ToArray();
        }
        public LocalRaidListing Listing()=>new(Key,Request(State),Rows()[0],State.Timer is null?(byte)0:(byte)2,State.BoardPhase);
        public volatile (RouteContext Context,ushort Actor)[] View=[];
        public volatile byte[] RosterBody=[];
        public volatile byte[] DirectoryBody=[];
        public volatile LocalRaidTitleOfficers? Officers;
        public LocalRaidTitleOfficers CaptureOfficers()=>TitleOfficers(State.Instance,
            Leader.Online is {Live:true}?Leader.Actor.Actor:(ushort)0,
            Seats.Where(s=>s.Online is {Live:true}).Select(s=>(s.Actor.Actor,s.Squad)));
        public void Refresh()
        {
            View=Active.Select(p=>(p.Context,p.Id)).ToArray();
            Officers=State.TitleOpening?.Retained(CaptureOfficers());
            RosterBody=Members(Key,Rows());DirectoryBody=Records([Listing()]);
        }
    }
    // 与 Rows 和 SyncRaidSquadsAsync 使用同一座位顺序，只承认仍有同伴的已分配小队。
    internal static LocalRaidTitleOfficers TitleOfficers(Guid instance,ushort commander,IEnumerable<(ushort Actor,byte Squad)> seats)
    {
        var officers=new ushort[5];
        foreach(var squad in seats.Where(s=>s.Squad is >=1 and <=4).GroupBy(s=>s.Squad))
            if(squad.Count()>=2)officers[squad.Key]=squad.First().Actor;
        return new(instance,commander,officers[1],officers[2],officers[3],officers[4]);
    }
    internal static LocalRaidTitleOfficers? CurrentOfficers(RouteContext context)=>Shared(context)?.Officers;
    private static LocalRaidCreateRequest Request(LocalRaidState raid)
    {
        var o=raid.Options!;return new(o.Raid,o.Title,o.Option0,o.Option1,o.Option2,o.Filter);
    }
    private static Lobby? Shared(RouteContext context)=>Connected.TryGetValue(context.Session,out var p)&&p.Live?p.Team:null;
    internal static IReadOnlyList<(RouteContext Context,ushort Actor)> OnlineMembers(RouteContext context)=>
        Shared(context)?.View??(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} c?[(context,c.Id)]:[]);
    internal static byte[] RosterBytes(RouteContext context,LocalRaidState raid,bool started)
        =>Shared(context) is {} team&&team.Key==raid.Key&&team.RosterBody.Length!=0?team.RosterBody:
            Roster(raid.Key,Request(raid),Member(context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!),started);
    internal static byte[] DirectoryBytes(RouteContext context,LocalRaidState raid)
        =>Shared(context) is {} team&&team.Key==raid.Key&&team.DirectoryBody.Length!=0?team.DirectoryBody:
            Records([new(raid.Key,Request(raid),new(Member(context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!)),2,raid.BoardPhase)]);
    public static async ValueTask RefreshRosterAsync(RouteContext context)
    {
        if(Connected.TryGetValue(context.Session,out var p)&&p.Team is {} team)
            await p.Directory.Republish(p,team);
    }
    public static async ValueTask EnterDirectoryAsync(ILocalEntryStore store,RouteContext context)
    {
        if(context.ChannelId is 45 or 50 or 67 or 76 or 78&&Worlds.TryGetValue(store,out var directory))await directory.Connect(context);
    }
    public static async ValueTask ExitDirectoryAsync(ILocalEntryStore store,GameSession session,bool disconnect)
    {
        if(Worlds.TryGetValue(store,out var directory)&&Connected.TryGetValue(session,out var p))await directory.Remove(p,disconnect);
    }

    private sealed record Invite(Lobby Team,Peer From,Peer To,uint Token,byte[]? ApplicationRow,long Until)
    {
        public bool Application=>ApplicationRow!=null;
    }
    private sealed partial class Directory(SqliteStateStore store,TimeProvider time)
    {
        // 在线世界：同一小队两人以上在线时，由它发队伍名册、联机端点并带队进图。
        public LocalPartyWorld? World;
        private readonly SemaphoreSlim gate=new(1,1);
        private readonly Dictionary<Guid,Peer> peers=[];
        private readonly Dictionary<uint,Lobby> lobbies=[];
        // 同一服务进程内的引导营地换线。只留服务器已开战的状态，不登记到多人招募和小队列表。
        private readonly Dictionary<(string Account,ushort Actor),LocalRaidState> guideCamps=[];
        private readonly List<Invite> invitations=[];
        private long Now=>time.GetUtcNow().ToUnixTimeSeconds();
        private IEnumerable<Peer> Same(Peer peer)=>peers.Values.Where(p=>p.Channel==peer.Channel&&p.Live);
        public static async ValueTask Notify(Peer p,ushort op,byte[] body)
        {
            if(!p.Live)return;
            try{await p.Send(op,body);}
            catch(Exception ex) when(ex is OperationCanceledException or IOException or ObjectDisposedException or System.Threading.Channels.ChannelClosedException){}
        }
        public async ValueTask Republish(Peer peer,Lobby team)
        {
            await gate.WaitAsync();
            try{if(peer.Team==team)await Publish(team);}
            finally{gate.Release();}
        }
        public async ValueTask Connect(RouteContext context)
        {
            await gate.WaitAsync();
            try
            {
                if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c} owner
                    ||!LocalRaid.Eligible(context.ChannelId switch {45=>LocalChannelKind.Fiendwar,50=>LocalChannelKind.Prey,67=>LocalChannelKind.Siroco,_=>LocalChannelKind.Ozma},c))return;
                if(peers.TryGetValue(context.Session.Id,out var prior))
                {
                    if(prior.Live)return;
                    await Drop(prior,false);
                }
                await Restore();
                await Expire();
                var p=new Peer(this,context,owner);
                peers.Add(context.Session.Id,p);Connected.Add(context.Session,p);
                if(p.Channel!=78)await Snapshot(p,true);
                if(p.Channel is 76 or 78&&guideCamps.TryGetValue((p.Account,p.Id),out var saved))
                {
                    // 0325→0330：保留原团的低 16 位和服务器组，名册中的频道由 78 变 76。
                    uint key=(saved.Key&0xff00ffffu)|((uint)p.Channel<<16);
                    var timer=saved.Timer!;
                    var camp=saved with {Key=key,ResumedGuide=true,Timer=timer with {Reported=timer.Elapsed(time)}};
                    if(!lobbies.ContainsKey(key)&&await Bind(p,camp,true,true))
                    {
                        guideCamps.Remove((p.Account,p.Id));
                        await Area(p);
                        return;
                    }
                }
                if(p.Channel==78)return;
                var returning=lobbies.Values.FirstOrDefault(t=>t.Channel==p.Channel&&t.Seats.Any(s=>s.Online==null&&s.Owns(p)&&s.Expires>Now));
                if(returning==null)return;
                p.Offer=returning.Key;
                foreach(var notice in RejoinNotices(p.Offer,p.Type,LocalChannelInformationPackets.ServerGroup,(byte)p.Channel))
                    await Notify(p,notice.Opcode,notice.Body);
            }
            finally{gate.Release();}
        }
        public async ValueTask Remove(Peer peer,bool disconnect)
        {
            await gate.WaitAsync();
            try{await Drop(peer,disconnect);}
            finally{gate.Release();}
        }
        private async ValueTask Drop(Peer p,bool disconnect)
        {
            if(!peers.Remove(p.Context.Session.Id))return;
            Connected.Remove(p.Context.Session);
            var snapshot=p.Context.Session.Snapshot;
            if(disconnect&&p.Team==null&&p.Channel is 76 or 78
                &&snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==p.Id
                &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting}
                &&snapshot.Get<LocalRaidState>() is {ValidOzma:true,Guide.Normal:false,Finished:false,Timer:{Running:true} timer} camp
                &&timer.Elapsed(time)<camp.Limit)
                guideCamps[(p.Account,p.Id)]=camp;
            await WaitingFor(p,false);
            await Cancel(i=>i.From==p||i.To==p);
            if(p.Team is not {} team)return;
            var seat=team.Seats.Single(s=>s.Online==p);
            seat.Online=null;p.Team=null;
            // siroco.etc 与 ozma.etc 的 [DISCONN MEMBER WAIT TIME] 均为 300 秒。
            if(disconnect)
            {
                var movie=LocalRaidCardsModule.CompletedRun(p.Context.Session);
                if(movie!=Guid.Empty)seat.CompletedMovie=movie;
                seat.Expires=Now+300;
            }
            else team.Seats.Remove(seat);
            await Retain(team);
            await Positions(team);
        }
        private async ValueTask Retain(Lobby team,Peer? leaving=null)
        {
            if(team.Seats.All(s=>s.Online==null))
            {
                if(team.Seats.Count==0){lobbies.Remove(team.Key);await Persist(team);}
                team.View=[];await Cancel(i=>i.Team==team);
                await Squads(team);
                foreach(var p in peers.Values.Where(p=>p.Channel==team.Channel))await Notify(p,RosterOpcode,Removed(team.Key));
                return;
            }
            if(team.Leader.Online==null&&team.Seats.FindIndex(s=>s.Online!=null) is >0 and var next)
                (team.Seats[0],team.Seats[next])=(team.Seats[next],team.Seats[0]);
            await Publish(team);
            // 空团已向全频道移除。仍有人在线时，仅退出者需要清除本团名册。
            if(leaving!=null)await Notify(leaving,RosterOpcode,Removed(team.Key));
        }
        private async ValueTask Expire()
        {
            foreach(var row in guideCamps.Where(x=>x.Value.Timer!.Elapsed(time)>=x.Value.Limit).ToArray())
                guideCamps.Remove(row.Key);
            await Cancel(i=>i.Until<=Now||!i.From.Live||!i.To.Live);
            foreach(var team in lobbies.Values.ToArray())
            {
                if(team.Seats.RemoveAll(s=>s.Online==null&&s.Expires<=Now)==0)continue;
                foreach(var peer in peers.Values.Where(p=>p.Offer==team.Key&&!team.Seats.Any(s=>s.Owns(p))))
                    peer.Offer=0;
                await Retain(team);
            }
        }
        private async ValueTask Cancel(Predicate<Invite> condition)
        {
            foreach(var item in invitations.FindAll(condition))
            {
                invitations.Remove(item);
                if(item.ApplicationRow is not {} row)continue;
                // 同一申请可同时投递多个团。撤下时只改原始 78 字节中的移除位。
                var removed=(byte[])row.Clone();
                removed[51]=1;
                await Notify(item.To,ApplicantOpcode,removed);
            }
        }
        private async ValueTask WaitingFor(Peer p,bool active)
        {
            if(p.Waiting==active)return;p.Waiting=active;
            foreach(var watcher in Same(p))
            {
                if(watcher.Context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})continue;
                await Notify(watcher,WaitingChangeOpcode,WaitingChanged(p.Id,p.Type,active));
                await Notify(watcher,WaitingListOpcode,WaitingRows(p));
            }
        }
        private async ValueTask Publish(Lobby team)
        {
            team.Refresh();
            await Persist(team);
            foreach(var p in peers.Values.Where(p=>p.Channel==team.Channel))
            {
                await Notify(p,ListOpcode,team.DirectoryBody);
                await Notify(p,RosterOpcode,Updated(team.Listing()));
                if(p.Team==team)await Notify(p,RosterOpcode,team.RosterBody);
            }
            await Squads(team);
        }
        private ValueTask Squads(Lobby team)=>World is null?ValueTask.CompletedTask:World.SyncRaidSquadsAsync(team.Key,
            team.Seats.Where(s=>s.Squad!=0&&s.Online is {Live:true}).GroupBy(s=>s.Squad)
                .ToDictionary(g=>g.Key,g=>(IReadOnlyList<GameSession>)g.Select(s=>s.Online!.Context.Session).ToArray()),CancellationToken.None);
        private static async ValueTask<bool> Bind(Peer p,LocalRaidState state,bool joining=false,bool rejoin=false)
        {
            var result=await p.Context.Session.SubmitAsync(new LocalRaidBind(joining?0:state.Key,state,p.Id,rejoin),CancellationToken.None);
            return result.Outcome is LocalRaidOutcome {Status:"Bound"};
        }
        private async ValueTask Area(Peer p)
        {
            var snap=p.Context.Session.Snapshot;
            if(snap.Get<LocalChannelState>()?.Position is not {} point||snap.Get<LocalAccountSnapshot>()?.Selected is not {} c)return;
            var actor=LocalEntryModule.View(c) with {Town=(byte)point.Town,Area=checked((byte)point.Area),X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notify(p,23,LocalEntryPackets.Area(actor));await Notify(p,24,LocalEntryPackets.Town(actor));
            await Notify(p,CountersOpcode,Counters());
            if(World is not null&&LocalPartyWorld.CompanionRaidChannel(p.Channel))await World.UpdateTownAsync(p.Context.Session,actor,CancellationToken.None);
        }
    }
}

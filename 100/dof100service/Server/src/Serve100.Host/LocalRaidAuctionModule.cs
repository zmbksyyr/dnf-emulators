using System.Collections.Concurrent;
using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static class LocalRaidAuctionModule
{
    // ozma.etc [MOVIE END TIME] = 16 21 110 21. The second field is the final movie.
    private const int FinalMovieSeconds=21;
    private sealed class View(Guid session,DateTimeOffset visibleUntil)
    {
        public readonly Guid Session=session;
        public readonly DateTimeOffset VisibleUntil=visibleUntil;
        public bool Completed,Watching;
    }
    private sealed class Room(Guid run)
    {
        public readonly Guid Run=run;
        public readonly SemaphoreSlim Gate=new(1);
        public LocalRaidAuction? Sale;
        public readonly Dictionary<ushort,(string Account,RouteContext Context)> Seats=[];
        public readonly List<LocalRaidOffer?> Closed=[];
        public readonly Dictionary<ushort,View> Views=[];
        public bool PreviewOpened;
    }
    private static readonly ConcurrentDictionary<Guid,Room> Auctions=new();

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(BidOpcode,new ParseBodyProbe(body=>ReadBid(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,BidOpcode),new Handler());
    }

    private static bool Camp(RouteContext context,Guid run)
    {
        var snapshot=context.Session.Snapshot;
        return snapshot.Active&&snapshot.Get<LocalRaidState>() is {Finished:true} raid&&LocalRaidAuction.Held(raid)&&
            raid.LastRun==run&&snapshot.Get<LocalChannelState>() is {Ready:true,Position.Area:2}&&
            snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle};
    }
    private static ValueTask Send(RouteContext context,ushort seq,ushort op,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,op==BidOpcode?(byte)1:(byte)0,op,seq,body),token);

    internal static ValueTask BeforeCardsAsync(RouteContext context,ushort sequence,CancellationToken token)
        =>SyncCardsAsync(context,sequence,false,token);
    internal static ValueTask AfterCardsAsync(RouteContext context,ushort sequence,CancellationToken token)
        =>SyncCardsAsync(context,sequence,true,token);

    private static async ValueTask SyncCardsAsync(RouteContext context,ushort sequence,bool completed,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {} raid||!LocalRaidAuction.Held(raid)||
            snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account||!Camp(context,raid.LastRun))return;
        var now=DateTimeOffset.UtcNow;
        foreach(var pair in Auctions)
            if(pair.Value.Sale is {} prior&&prior.Deadline.AddHours(1)<now)Auctions.TryRemove(pair.Key,out _);
        var room=Auctions.GetOrAdd(raid.LastRun,run=>new(run));
        await room.Gate.WaitAsync(token);
        try
        {
            if(room.Sale==null)
            {
                var effect=await context.Session.SubmitAsync(new LocalRaidAuctionCommand(room.Run),token);
                if(effect.Outcome is not LocalRaidAuctionOutcome {Status:"Drawn"} draw)
                {Auctions.TryRemove(room.Run,out _);return;}
                foreach(var member in LocalRaidModule.OnlineMembers(context))
                {
                    var peer=member.Context.Session.Snapshot;
                    if(peer.Get<LocalRaidState>()?.LastRun!=room.Run||peer.Get<LocalAccountSnapshot>() is not {Selected:{} who} owner||
                        peer.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(owner)||
                        !assets.Receipts.ContainsKey(LocalRaidAuction.ClearKey(raid)))continue;
                    room.Seats[who.Id]=(owner.Account,member.Context);
                }
                room.Sale=new(draw.Lots,DateTimeOffset.UtcNow.AddSeconds(FinalMovieSeconds));
            }
            var sale=room.Sale;
            if(sale.Finished||!room.Seats.TryGetValue(actor.Id,out var seat)||seat.Account!=account.Account)return;
            if(!room.Views.TryGetValue(actor.Id,out var view)||view.Session!=context.Session.Id)
            {
                // N588 reads both lists when the final card panel is constructed.
                await Notice(AuctionItemsOpcode,AuctionItems(sale.Lots.Select(item=>(item.Template.TemplateId,item.Count)).ToArray()));
                await Notice(AuctionJoinOpcode,AuctionJoin(room.Seats.Keys.Select(id=>(id,true)).ToArray()));
                var until=completed?view?.VisibleUntil??now:DateTimeOffset.UtcNow.AddSeconds(FinalMovieSeconds);
                room.Views[actor.Id]=view=new(context.Session.Id,until);
                room.Seats[actor.Id]=(account.Account,context);
            }
            view.Completed|=completed;
            if(room.PreviewOpened&&completed&&now>=view.VisibleUntil)
                await ShowPreviewAsync(room,view,context,sequence,token);
            ValueTask Notice(ushort opcode,byte[] body)=>Send(context,sequence,opcode,body,token);
        }
        finally{room.Gate.Release();}
    }

    private static async ValueTask ShowPreviewAsync(Room room,View view,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(view.Watching)return;
        var sale=room.Sale!;
        await Notice(StateOpcode,AuctionState(AuctionScene.Preview));
        // N2067 advances the client's cursor. Replay earlier lots on a fresh connection.
        for(byte i=0;i<room.Closed.Count;i++)
        {
            await Start(context,sequence,sale.Lots[i],token);
            await Notice(BidOpcode,ResultBody(i,room.Closed[i]));
            await Notice(StateOpcode,AuctionState(AuctionScene.Intermission));
        }
        if(sale.Open)
        {
            await Start(context,sequence,sale.Current,token);
            if(sale.Leader is {} leader)await Notice(BidOpcode,Leading(sale.Index,leader));
        }
        view.Watching=true;
        ValueTask Notice(ushort opcode,byte[] body)=>Send(context,sequence,opcode,body,token);
    }

    private static byte[] Leading(byte index,LocalRaidOffer offer)=>
        AuctionUpdate(offer.Actor,offer.Name,index,offer.Gold,AuctionStatus.Leading);
    private static byte[] ResultBody(byte index,LocalRaidOffer? winner)=>winner is null?
        AuctionUpdate(0,"",index,0,AuctionStatus.Unsold):AuctionUpdate(winner.Actor,winner.Name,index,winner.Gold,AuctionStatus.Sold);
    private static async ValueTask Start(RouteContext context,ushort seq,LocalRaidLot lot,CancellationToken token)
    {
        await Send(context,seq,StateOpcode,AuctionState(AuctionScene.Bidding),token);
        await Send(context,seq,AuctionStartOpcode,AuctionStart(lot.Template.TemplateId,lot.Opening),token);
    }
    private static IEnumerable<RouteContext> Watching(Room room)=>room.Seats.Where(pair=>
        room.Views.GetValueOrDefault(pair.Key) is {Watching:true} view&&view.Session==pair.Value.Context.Session.Id&&Camp(pair.Value.Context,room.Run))
        .Select(pair=>pair.Value.Context);

    public static ValueTask PulseAsync(RouteContext context,CancellationToken token)=>PulseAsync(context,DateTimeOffset.UtcNow,token);
    internal static async ValueTask PulseAsync(RouteContext context,DateTimeOffset now,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalRaidState>() is not {} raid||!Auctions.TryGetValue(raid.LastRun,out var room)||
            room.Sale is not {Finished:false})return;
        await room.Gate.WaitAsync(token);
        try
        {
            if(!room.PreviewOpened)
            {
                var end=room.Sale.Deadline;
                if(now<end)return;
                // Wait for the active card panels, up to the additional movie + 12s grace used by 3060.
                if(now<end.AddSeconds(FinalMovieSeconds+12)&&room.Views.Any(pair=>
                    (!pair.Value.Completed||now<pair.Value.VisibleUntil)&&Camp(room.Seats[pair.Key].Context,room.Run)))return;
                room.PreviewOpened=true;
                room.Sale=room.Sale with {Deadline=now.AddSeconds(30)};
            }
            foreach(var (id,view) in room.Views)
                if(!view.Watching&&now>=view.VisibleUntil&&Camp(room.Seats[id].Context,room.Run))
                    await ShowPreviewAsync(room,view,room.Seats[id].Context,0,token);
            var sale=room.Sale;
            var next=sale.Advance(now);
            if(next==sale)return;
            if(next.Open)
            {
                room.Sale=next;
                foreach(var peer in Watching(room))await Start(peer,0,next.Current,token);
                return;
            }
            var winner=sale.Leader;
            if(winner!=null&&!await Settle(room,new(room.Run,sale.Index,sale.Current,winner,raid.ValidSiroco),token))winner=null;
            room.Sale=next;
            room.Closed.Add(winner);
            if(winner!=null)
            {
                foreach(var seat in room.Seats)
                {
                    var peer=seat.Value.Context;
                    var snapshot=peer.Session.Snapshot;
                    if(!Camp(peer,room.Run))continue;
                    if(seat.Key==winner.Actor)await Send(peer,0,13,LocalAssetsModule.BagPacket(snapshot.Get<LocalAssetsSnapshot>()!),token);
                }
            }
            foreach(var peer in Watching(room))
            {
                await Send(peer,0,BidOpcode,ResultBody(sale.Index,winner),token);
                await Send(peer,0,StateOpcode,AuctionState(next.Finished?AuctionScene.Finished:AuctionScene.Intermission),token);
                if(winner!=null)
                {
                    var page=LocalMailboxRules.Project(peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox);
                    if(page.Unread>0)await Send(peer,0,99,LocalMailPackets.AlarmCount(page.Unread),token);
                }
            }
        }
        finally{room.Gate.Release();}
    }

    // Keep the winner's debit, prize and every share in the same SQLite commit.
    private static async Task<bool> Settle(Room room,LocalRaidSale sale,CancellationToken token)
    {
        var seats=room.Seats.ToArray();
        if(seats.Any(peer=>!Camp(peer.Value.Context,room.Run)))return false;
        var commands=seats.Select(_=>new LocalRaidAuctionCommand(room.Run,true)).ToArray();
        var tasks=seats.Select((peer,i)=>peer.Value.Context.Session.SubmitAsync(commands[i])).ToArray();
        LocalRaidAdmission[]? saved=null;
        try
        {
            var inputs=new LocalRaidAdmission[seats.Length];
            ILocalRaidAuctionStore? store=null;
            for(int i=0;i<seats.Length;i++)
            {
                var ready=commands[i].Ready.Task;
                if(await Task.WhenAny(ready,tasks[i]).WaitAsync(token)!=ready)return false;
                var side=await ready;
                store??=side.Store;
                if(store!=side.Store||side.Seat.Account.Account!=seats[i].Value.Account||
                    side.Seat.Account.Selected!.Id!=seats[i].Key)return false;
                inputs[i]=side.Seat;
            }
            saved=await store!.SettleRaidAuctionAsync(sale,inputs,token);
            return true;
        }
        catch(Exception error)when(error is InvalidDataException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {
            await seats[0].Value.Context.RecordResultAsync("LocalRaidAuctionRejected",error.Message);
            return false;
        }
        finally
        {
            for(int i=0;i<seats.Length;i++)commands[i].Release.TrySetResult(saved?[i]);
            await Task.WhenAll(tasks);
        }
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (bool Manual,int Gold) offer;
            try{offer=ReadBid(packet.Body);}
            catch(ProtocolException){return await Refuse();}
            var snapshot=context.Session.Snapshot;
            if(snapshot.Get<LocalRaidState>() is not {} raid||!Auctions.TryGetValue(raid.LastRun,out var room))return await Refuse();
            await room.Gate.WaitAsync(token);
            try
            {
                snapshot=context.Session.Snapshot;
                if(!Camp(context,room.Run)||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} owner||
                    snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(owner)||
                    room.Views.GetValueOrDefault(actor.Id) is not {Watching:true} view||view.Session!=context.Session.Id||
                    room.Sale?.Bid(actor.Id,actor.Name,offer.Manual,offer.Gold,assets.Gold,DateTimeOffset.UtcNow) is not {} next)
                    return await Refuse();
                room.Sale=next;
                foreach(var peer in Watching(room))await Send(peer,peer==context?packet.Sequence:(ushort)0,BidOpcode,
                    Leading(next.Index,next.Leader!),token);
                return new("LocalRaidBidLeading");
            }
            finally{room.Gate.Release();}

            async ValueTask<RouteResult> Refuse()
            {
                await Send(context,packet.Sequence,BidOpcode,Rejected(),token);
                return new("LocalRaidBidRefused");
            }
        }
    }
}

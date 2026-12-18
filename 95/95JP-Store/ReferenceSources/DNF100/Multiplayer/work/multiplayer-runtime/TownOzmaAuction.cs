using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private sealed class OzmaAuction(NativeOzmaBidding service,NativeRaidLaunch launch,NativeOzmaFinalClear final)
    {
        internal readonly NativeOzmaBidding Service=service;
        internal readonly NativeRaidLaunch Launch=launch;
        internal readonly NativeOzmaFinalClear Final=final;
        internal NativeRaidAuctionLot? Lot;
        internal TaskCompletionSource? Pending;
        internal readonly Queue<(byte Lot,MirrorPeer Bidder,byte[] Body)> WaitingBids=[];
        internal NativeRaidAuctionPlan? Plan;
        internal bool PlanFailed;
        internal bool PreviewOpen;
        internal readonly List<(NativeRaidAuctionLot Lot,int Price)> Settlements=[];
        internal readonly Dictionary<Guid,OzmaAuctionView> Views=[];
    }

    private sealed class OzmaAuctionView { internal int Started,Settled; internal bool WindowShown,WaitingForCards; }

    private async Task BeginOzmaAuction(RaidLobby lobby,NativeRaidLaunch launch,NativeOzmaFinalClear final)
    {
        if(lobby.Auction is not null||raidStartHandoff?.Bidding is not {} bidding||final.Clear.Chaos==0||final.Eligible.Length==0)return;
        var auction=new OzmaAuction(bidding,launch,final);
        lobby.Auction=auction;
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            auction.Plan=await bidding.Escrow.PrepareClearedAuction(final.Clear.Raid,final.Clear.Chaos,final.Eligible,
                bidding.FeeBasisPoints,deadline.Token);
        }
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {diagnostic(new{kind="ozma-auction-plan-deferred",lobby.Key,error=error.GetType().Name});}
        _=RunOzmaAuction(lobby,auction);
    }

    private async Task RunOzmaAuction(RaidLobby lobby,OzmaAuction auction)
    {
        var bidding=auction.Service;
        Guid raid=auction.Final.Clear.Raid;
        try
        {
            var plan=auction.Plan??await bidding.Escrow.PrepareClearedAuction(raid,auction.Final.Clear.Chaos,auction.Final.Eligible,
                bidding.FeeBasisPoints,CancellationToken.None);
            if(plan is null)throw new InvalidDataException("Ozma auction could not load the completed raid roster");
            if(auction.Plan is null)
            {
                await gate.WaitAsync();
                try
                {
                    auction.Plan=plan;
                    await ShowRaidRewardMovies(lobby,auction.Launch,2,lobby.Members);
                }
                finally{gate.Release();}
            }
            // The card panel reads the list when it opens. Scene 8 opens a
            // different window and must wait for the full final card scene.
            var movieEnds=DateTimeOffset.UtcNow.AddSeconds(auction.Launch.OzmaFirstPhase!.FinalMovieSeconds);
            await WaitUntil(movieEnds);
            Task[] cardWindows;
            await gate.WaitAsync();
            try
            {
                cardWindows=OzmaAuctionPlayers(lobby,auction).Select(member=>lobby.RaidRewardMovies.GetValueOrDefault(member.Id))
                    .Where(movie=>movie is {Phase:2,Settled:false}).Select(movie=>movie!.PresentationEnded.Task).ToArray();
            }
            finally{gate.Release();}
            if(cardWindows.Length>0)
                await Task.WhenAny(Task.WhenAll(cardWindows),Task.Delay(TimeSpan.FromSeconds(auction.Launch.OzmaFirstPhase.FinalMovieSeconds+12)));
            await gate.WaitAsync();
            try
            {
                auction.PreviewOpen=true;
                foreach(var member in OzmaAuctionPlayers(lobby,auction))
                    await SyncOzmaAuction(lobby,auction,member);
            }
            finally{gate.Release();}

            DateTimeOffset opens=DateTimeOffset.UtcNow.AddSeconds(bidding.Rules.StartDelay);
            if(plan.OpensAt>opens)opens=plan.OpensAt;
            for(byte index=0;index<plan.Lots.Length;index++)
            {
                await WaitUntil(opens);
                var lot=await bidding.Escrow.OpenLot(raid,index,CancellationToken.None);
                if(lot is null)throw new InvalidDataException("Ozma auction lot did not open");
                if(!lot.Closed)
                {
                    await gate.WaitAsync();
                    try
                    {
                        auction.Lot=lot;
                        foreach(var member in OzmaAuctionPlayers(lobby,auction))
                            await SyncOzmaAuction(lobby,auction,member);
                    }
                    finally{gate.Release();}
                    lot=await CloseOzmaBids(auction);
                }
                var result=await SettleOzmaLot(bidding.Escrow,lot);
                opens=DateTimeOffset.UtcNow.AddSeconds(bidding.Rules.BreakTime);
                Dictionary<ushort,ushort> unread=[];
                if(result.PrizeMail.HasValue)
                {
                    var recipients=auction.Final.Eligible.Where(s=>result.Dividends>0||s.Actor==lot.WinnerActor).ToArray();
                    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try{unread=await bidding.Escrow.UnreadMail(recipients,deadline.Token);}
                    catch(Exception error)when(error is IOException or OperationCanceledException or System.Text.Json.JsonException)
                    {diagnostic(new{kind="ozma-auction-mail-alarm-deferred",raid,lot.Index,error=error.GetType().Name});}
                }
                await gate.WaitAsync();
                try
                {
                    auction.Settlements.Add((lot,result.Gold));
                    foreach(var member in OzmaAuctionPlayers(lobby,auction))
                    {
                        await SyncOzmaAuction(lobby,auction,member);
                        if(unread.TryGetValue(member.Actor,out var count)&&count>0)
                        {
                            byte[] alarm=new byte[2];
                            BinaryPrimitives.WriteUInt16LittleEndian(alarm,count);
                            await Send(member,[(99,alarm)]);
                        }
                    }
                    diagnostic(new{kind="ozma-auction-lot-settled",lobby.Key,raid,lot.Index,lot.Template,result.Gold,result.Dividends});
                }
                finally{gate.Release();}
            }
        }
        catch(Exception error)
        {
            await gate.WaitAsync();
            try
            {
                auction.Lot=null;
                if(auction.Plan is null)
                {
                    auction.PlanFailed=true;
                    await ShowRaidRewardMovies(lobby,auction.Launch,2,lobby.Members);
                }
            }
            finally{gate.Release();}
            diagnostic(new{kind="ozma-auction-service-failed",lobby.Key,raid,error=error.GetType().Name});
        }
    }

    // The original client advances a local cursor on every N2067. Reconstruct
    // that cursor from settled lots when a qualified character reconnects.
    private async Task SyncOzmaAuction(RaidLobby lobby,OzmaAuction auction,MirrorPeer member)
    {
        if(!auction.PreviewOpen||auction.Plan is not {} plan||!OzmaAuctionPlayers(lobby,auction).Contains(member)||
           lobby.RaidRewardMovies.GetValueOrDefault(member.Id) is not {Phase:2} movie||
           member.AssetHandoff is not null)return;
        if(!auction.Views.TryGetValue(member.Id,out var view))
        {
            if(auction.Settlements.Count==plan.Lots.Length)return;
            if(!await Send(member,OzmaAuctionItems(auction,plan)))return;
            auction.Views[member.Id]=view=new();
        }
        if(!view.WindowShown)
        {
            var visibleUntil=movie.ShownAt.AddSeconds(auction.Launch.OzmaFirstPhase!.FinalMovieSeconds);
            if(DateTimeOffset.UtcNow<visibleUntil)
            {
                if(!view.WaitingForCards)
                {
                    view.WaitingForCards=true;
                    _=AfterCards();
                }
                return;
            }
            if(!await Send(member,[RaidBiddingClient100Wire.SceneChange(RaidBiddingClient100Wire.Scene.Preview)]))return;
            view.WindowShown=true;
            diagnostic(new{kind="ozma-auction-preview-sent",lobby.Key,member.Actor,lots=plan.Lots.Length});

            async Task AfterCards()
            {
                await WaitUntil(visibleUntil);
                await gate.WaitAsync();
                try
                {
                    view.WaitingForCards=false;
                    if(!member.Closed&&RaidOf(member)==lobby&&lobby.Auction==auction&&
                       auction.Views.GetValueOrDefault(member.Id)==view&&lobby.RaidRewardMovies.GetValueOrDefault(member.Id)==movie)
                        await SyncOzmaAuction(lobby,auction,member);
                }
                finally{gate.Release();}
            }
        }
        while(view.Settled<auction.Settlements.Count)
        {
            var (closed,price)=auction.Settlements[view.Settled];
            if(!await StartLot(closed))return;
            var status=closed.WinnerActor.HasValue?RaidBiddingClient100Wire.BidStatus.Sold:RaidBiddingClient100Wire.BidStatus.Unsold;
            await ReplyOzmaBid(member,RaidBiddingClient100Wire.BidUpdate(closed.WinnerActor??0,closed.WinnerName,closed.Index,price,0,price,status));
            if(!await Send(member,[RaidBiddingClient100Wire.SceneChange(closed.Index+1==plan.Lots.Length?
                RaidBiddingClient100Wire.Scene.Finished:RaidBiddingClient100Wire.Scene.Intermission)]))return;
            view.Settled++;
        }
        if(auction.Lot is {} active&&view.Started<=active.Index&&await StartLot(active)&&active.WinnerActor is {} winner)
            await ReplyOzmaBid(member,RaidBiddingClient100Wire.BidUpdate(winner,active.WinnerName,active.Index,active.Gold,0,active.Gold,RaidBiddingClient100Wire.BidStatus.Leading));

        async Task<bool> StartLot(NativeRaidAuctionLot lot)
        {
            if(view.Started>lot.Index)return true;
            if(view.Started!=lot.Index||!await Send(member,[RaidBiddingClient100Wire.SceneChange(RaidBiddingClient100Wire.Scene.Bidding),
                (RaidBiddingClient100Wire.StartOpcode,RaidBiddingClient100Wire.Start(lot.Template,0,lot.OpeningGold))]))return false;
            view.Started++;
            diagnostic(new{kind="ozma-auction-start-sent",lobby.Key,member.Actor,lot.Index,lot.Template});
            return true;
        }
    }

    private static (ushort Opcode,byte[] Body)[] OzmaAuctionItems(OzmaAuction auction,NativeRaidAuctionPlan plan)=>
        [(RaidBiddingClient100Wire.ItemsOpcode,RaidBiddingClient100Wire.Items(plan.Lots.Select(lot=>lot.Item).ToArray())),
         (RaidBiddingClient100Wire.JoinStateOpcode,RaidBiddingClient100Wire.JoinState(auction.Final.Eligible
             .Select(seat=>new RaidBiddingClient100Wire.Participant(seat.Actor,true)).ToArray()))];

    private async Task<NativeRaidAuctionLot> CloseOzmaBids(OzmaAuction auction)
    {
        while(true)
        {
            DateTimeOffset deadline;
            Task? pending;
            await gate.WaitAsync();
            try
            {
                var lot=auction.Lot??throw new InvalidDataException("Open Ozma auction lost its lot");
                deadline=lot.Deadline;
                pending=auction.Pending?.Task;
                if(pending is null&&deadline<=DateTimeOffset.UtcNow)
                {
                    auction.Lot=null;
                    return lot;
                }
            }
            finally{gate.Release();}
            if(pending is not null)await pending;
            else await WaitUntil(deadline);
        }
    }

    private static async Task<NativeRaidAuctionSettlement> SettleOzmaLot(NativeRaidBiddingEscrow escrow,NativeRaidAuctionLot lot)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                if(await escrow.Settle(lot.Raid,lot.Index,CancellationToken.None) is {} result)return result;
            }
            catch(Exception error)when(attempt<4&&error is IOException or OperationCanceledException){}
            if(attempt==4)throw new IOException("Ozma auction settlement is awaiting recovery");
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    private bool TryOzmaBid(RaidLobby lobby,MirrorPeer bidder,byte[] body)
    {
        if(raidStartHandoff is not {} handoffService||lobby.Auction is not {Lot:{} lot} auction||
           lot.Deadline<=DateTimeOffset.UtcNow||auction.Views.GetValueOrDefault(bidder.Id)?.Started!=lot.Index+1)return false;
        RaidBiddingClient100Wire.BidRequest request;
        try{request=RaidBiddingClient100Wire.ReadBid(body);}
        catch(InvalidDataException){return false;}
        if(auction.Pending is not null)
        {
            if(!OzmaAuctionPlayers(lobby,auction).Contains(bidder))return false;
            if(!auction.WaitingBids.Any(row=>row.Bidder.Id==bidder.Id))
            {
                auction.WaitingBids.Enqueue((lot.Index,bidder,body.ToArray()));
                diagnostic(new{kind="ozma-auction-bid-queued",lobby.Key,lot.Index,actor=bidder.Actor,request.Gold});
            }
            return true;
        }
        if(!CanBidOzma(lobby,auction,bidder)||bidder.Actor==lot.WinnerActor)
        {
            diagnostic(new{kind="ozma-auction-bid-refused",lobby.Key,lot.Index,actor=bidder.Actor,request.Gold,
                reason=bidder.Actor==lot.WinnerActor?"already-leading":"unavailable"});
            return false;
        }
        if(auction.Service.Rules.Client.MinimumOffer(lot.OpeningGold,lot.Gold) is not {} minimum||
           request.Gold<minimum||!request.Manual&&request.Gold!=minimum)
        {
            diagnostic(new{kind="ozma-auction-bid-refused",lobby.Key,lot.Index,actor=bidder.Actor,request.Gold,
                current=lot.Gold,reason="stale-price"});
            return false;
        }
        if(Wallet(bidder) is not {} bidderOwner)return false;

        var previous=OzmaAuctionPlayers(lobby,auction).FirstOrDefault(member=>member.Actor==lot.WinnerActor&&CanBidOzma(lobby,auction,member));
        var previousOwner=previous is not null?Wallet(previous):null;
        MirrorPeer[] players=previousOwner.HasValue?[bidder,previous!]:[bidder];
        var previousGold=players.Select(member=>NativeGoldSnapshot.Amount(member.TradeInventory.Rows.Single(slot=>slot.Key==0).Value)).ToArray();
        var released=players.Select(_=>new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transfers=new NativeAssetHandoff[players.Length];
        NativeRaidBidReceipt? receipt=null;
        Guid operation=Guid.NewGuid();
        for(int i=0;i<players.Length;i++)
        {
            int index=i;
            transfers[i]=new(players[i],async token=>{
                released[index].SetResult();
                await resume.Task.WaitAsync(token);
            },(binding,inventory)=>Install(index,binding,inventory),diagnostic,
               holdPublication:true,raidCamp:handoffService.Camp,expectedCampBattle:auction.Launch.Receipt.Battle.Id);
        }
        auction.Pending=pending;
        for(int i=0;i<players.Length;i++)players[i].AssetHandoff=transfers[i];
        diagnostic(new{kind="ozma-auction-bid-pending",lobby.Key,lot.Index,actor=bidder.Actor,request.Gold});
        foreach(var transfer in transfers)transfer.Start();
        _=Run();
        return true;

        NativeRaidWalletOwner? Wallet(MirrorPeer member)
        {
            NativeTradeSelection selected;
            try{selected=handoffService.Owners.SelectedOwner(member);}
            catch(InvalidDataException){return null;}
            if(!auction.Final.Eligible.Contains(selected)||member.Profile is not {} profile)return null;
            // N2 self-profile validated by TownMirror.Server, with the
            // character's level after its variable-width name and job bytes.
            int level=profile[153+(int)BinaryPrimitives.ReadUInt32LittleEndian(profile.AsSpan(147))];
            var limits=auction.Service.CarryLimits;
            return level<limits.Length&&limits[level]>0?new(member.Id,selected,limits[level],ReadNativeUpgrade:true):null;
        }

        async Task Install(int index,byte[] binding,byte[] bag)
        {
            var next=new NativeTradeInventorySnapshot();
            next.Observe(13,bag);
            var goldRow=NativeGoldSnapshot.Read(13,bag,null);
            await gate.WaitAsync();
            try
            {
                var member=players[index];
                if(member.AssetHandoff!=transfers[index]||!Current(member))
                    throw new InvalidDataException("Ozma auction selection changed during wallet reload");
                // Only the wallet belongs to the bid receipt. The other slots
                // in this authenticated full reload may include a concurrent reward.
                long? expectedGold=null;
                if(receipt is not null)
                {
                    int? committed=index==0?receipt.BidderBalance:receipt.PreviousBalance;
                    int delta=index==0?-receipt.Debited:receipt.WalletRefund;
                    expectedGold=committed??((long)previousGold[index]+delta);
                }
                if(!next.Ready||goldRow is null||expectedGold.HasValue&&NativeGoldSnapshot.Amount(goldRow)!=expectedGold.Value)
                {
                    diagnostic(new{kind="ozma-auction-wallet-mismatch",actor=member.Actor,operation,expectedGold,
                        actualGold=goldRow is null?(uint?)null:NativeGoldSnapshot.Amount(goldRow),snapshotReady=next.Ready});
                    throw new InvalidDataException("Ozma auction reloaded a wallet that differs from the bid receipt");
                }
                member.Binding=binding.ToArray();
                member.TradeInventory.Observe(13,bag);
                member.InspectEquipment=new(member.Actor,member.Binding,member.CreatureLevels);
                member.InspectEquipment.ObserveBag(13,bag);
                member.GoldRow=goldRow;
            }
            finally{gate.Release();}
        }

        async Task Run()
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                await Task.WhenAll(released.Select(release=>release.Task)).WaitAsync(stop.Token);
                receipt=await auction.Service.Escrow.Bid(operation,lot,bidderOwner,request,previousOwner,stop.Token);
                resume.SetResult();
                await Task.WhenAll(transfers.Select(transfer=>transfer.Completion)).WaitAsync(stop.Token);
                await gate.WaitAsync();
                try
                {
                    if(receipt is not null)auction.Lot=receipt.Lot;
                    for(int i=0;i<players.Length;i++)
                    {
                        var member=players[i];
                        await Send(member,[(13,member.TradeInventory.Body())]);
                        transfers[i].ReleasePublication();
                        if(member.AssetHandoff==transfers[i])member.AssetHandoff=null;
                    }
                    if(receipt is null){await RefuseOzmaBid(bidder);return;}
                    await PublishOzmaBid(lobby,auction,RaidBiddingClient100Wire.BidUpdate(bidder.Actor,receipt.Lot.WinnerName,lot.Index,receipt.Debited,0,
                        receipt.Lot.Gold,RaidBiddingClient100Wire.BidStatus.Leading));
                    diagnostic(new{kind="ozma-auction-bid-accepted",lobby.Key,operation,lot.Index,actor=bidder.Actor,
                        receipt.Debited,receipt.WalletRefund,mailedRefund=receipt.RefundMail.HasValue});
                }
                finally{gate.Release();}
            }
            catch(Exception error)
            {
                foreach(var transfer in transfers)transfer.Abort("Ozma native wallet handoff failed");
                // A lost SQL response can still mean the deposit committed.
                // Re-read the durable quote before accepting another bid.
                try
                {
                    var stored=await auction.Service.Escrow.OpenLot(lot.Raid,lot.Index,CancellationToken.None);
                    await gate.WaitAsync();
                    try{auction.Lot=stored??lot;}
                    finally{gate.Release();}
                }
                catch(Exception recovery)when(recovery is IOException or OperationCanceledException)
                {
                    await gate.WaitAsync();
                    try{auction.Lot=null;}
                    finally{gate.Release();}
                }
                diagnostic(new{kind="ozma-auction-wallet-handoff-failed",lobby.Key,operation,error=error.GetType().Name,
                    stages=transfers.Select(transfer=>transfer.Stage)});
            }
            finally
            {
                await gate.WaitAsync();
                try
                {
                    if(auction.Pending==pending)auction.Pending=null;
                    pending.TrySetResult();
                    while(auction.Pending is null&&auction.WaitingBids.TryDequeue(out var offer))
                    {
                        if(offer.Bidder.Closed||RaidOf(offer.Bidder)!=lobby)continue;
                        if(lobby.Auction!=auction||auction.Lot?.Index!=offer.Lot||!TryOzmaBid(lobby,offer.Bidder,offer.Body))
                            await RefuseOzmaBid(offer.Bidder);
                    }
                }
                finally{gate.Release();}
            }
        }
    }

    private bool CanBidOzma(RaidLobby lobby,OzmaAuction auction,MirrorPeer member)=>
        member.NativeCommand is not null&&member.AssetHandoff is null&&member.TradeInventory.Ready&&member.Area==2&&member.RaidCamp is {Area:1} camp&&
        camp.Battle==auction.Launch.Receipt.Battle.Id&&
        CurrentRaidSeat(lobby,auction.Launch.Receipt,member)&&!member.InRaidDungeon;

    private MirrorPeer[] OzmaAuctionPlayers(RaidLobby lobby,OzmaAuction auction)=>
        lobby.Members.Where(member=>CurrentRaidSeat(lobby,auction.Launch.Receipt,member,allowAssetHandoff:true)&&
            auction.Final.Eligible.Any(seat=>seat.Actor==member.Actor&&seat.Mid==member.NativeRoutingKey&&seat.Slot==member.SelectionSlot)).ToArray();

    private async Task PublishOzmaBid(RaidLobby lobby,OzmaAuction auction,byte[] body)
    {
        foreach(var member in OzmaAuctionPlayers(lobby,auction).Where(m=>auction.Views.GetValueOrDefault(m.Id)?.Started==auction.Lot?.Index+1))
            await ReplyOzmaBid(member,body);
    }

    private Task RefuseOzmaBid(MirrorPeer member)=>ReplyOzmaBid(member,RaidBiddingClient100Wire.NoActiveAuction());

    private async Task ReplyOzmaBid(MirrorPeer member,byte[] body)
    {
        if(member.Reply is not {} reply||member.Closed)return;
        try{await reply(RaidBiddingClient100Wire.BidOpcode,body);}
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            member.Closed=true;member.Ready=false;member.Disconnect?.Invoke();
            diagnostic(new{kind="ozma-auction-delivery-failed",member.Id,error=error.GetType().Name});
        }
    }

    private static Task WaitUntil(DateTimeOffset time)
    {
        var delay=time-DateTimeOffset.UtcNow;
        return delay>TimeSpan.Zero?Task.Delay(delay):Task.CompletedTask;
    }
}

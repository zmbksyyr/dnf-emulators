using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private sealed class RaidRewardMovie(int phase,DateTimeOffset? shownAt=null)
    {
        internal int Phase {get;}=phase;
        internal DateTimeOffset ShownAt {get;}=shownAt??DateTimeOffset.UtcNow;
        internal readonly TaskCompletionSource Completed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource PresentationEnded=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Settled=>Completed.Task.IsCompletedSuccessfully;
        internal bool SkipSent,CheckFirstAward,ClientReported;
        internal NativeAssetHandoff? Transfer;
    }

    private void CheckUnclaimedTownRaidAwards(MirrorPeer peer)
    {
        if(raidStartHandoff is not {RaidRewardSettlement:{} store,Camp:{Channel:67 or 76} camp} service||
           peer.RaidAwardRecoveryGeneration==peer.SelectionGeneration||!Available())return;
        NativeTradeSelection owner;
        try{owner=service.Owners.SelectedOwner(peer);}
        catch(InvalidDataException){return;}
        var generation=peer.SelectionGeneration;
        peer.RaidAwardRecoveryGeneration=generation;
        _=Recover();

        bool Available()=>RaidTradeTown(peer)&&peer.TradeInventory.Ready&&CanStartAssetHandoff(peer)&&
            RaidOf(peer) is null&&PartyOf(peer) is null&&!goldTrades.ContainsKey(peer.Id);

        async Task Recover()
        {
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var outstanding=await store.ReadUnclaimedRaidAwards(owner,camp.Channel,timeout.Token);
                if(outstanding.Length==0)return;
                NativeAssetHandoff transfer;
                int restored=0;
                await gate.WaitAsync();
                try
                {
                    if(!Current(peer)||peer.SelectionGeneration!=generation)return;
                    if(!Available()){peer.RaidAwardRecoveryGeneration=null;return;}
                    var expansion=peer.TradeInventory.Expansion;
                    transfer=BeginAssetHandoff(peer,async token=>
                    {
                        foreach(var award in outstanding)
                        {
                            var result=await store.SettleRaidReward(award.Receipt,award.Phase,new(peer.Id,owner),expansion,token,
                                reason=>diagnostic(new{kind="raid-reward-recovery-deferred",owner.Actor,award.Receipt.Instance,award.Phase,reason}));
                            if(result is not null)restored++;
                        }
                    },publishInventory:true);
                }
                finally{gate.Release();}
                await transfer.Completion;
                await gate.WaitAsync();
                try
                {
                    if(Current(peer)&&peer.SelectionGeneration==generation&&restored>0&&transfer.ReloadedRaidMaterials is {} materials)
                        await Send(peer,[(13,materials)]);
                }
                finally{gate.Release();}
                diagnostic(new{kind="raid-reward-recovery-finished",owner.Actor,found=outstanding.Length,restored});
            }
            catch(Exception error)
            {
                diagnostic(new{kind="raid-reward-recovery-failed",owner.Actor,error=error.GetType().Name});
            }
        }
    }

    private async Task ShowRaidRewardMovies(RaidLobby lobby,NativeRaidLaunch launch,int phase,IEnumerable<MirrorPeer> audience)
    {
        if(raidStartHandoff?.RaidRewardSettlement is not {} settlement||phase==1&&lobby.BoardStatus.Phase>0)return;
        var deferred=phase==2&&lobby.Auction is {Plan:null,PlanFailed:false} auctionPending?
            OzmaAuctionPlayers(lobby,auctionPending):[];
        var ready=audience.Where(peer=>!deferred.Contains(peer)&&AtRaidRewardCamp(lobby,launch,peer)&&
            (lobby.RaidRewardMovies.GetValueOrDefault(peer.Id) is not {} prior||prior.Phase<phase&&prior.Transfer is null)&&
            SceneReady(peer)).ToArray();
        if(ready.Length==0)return;
        if(!lobby.RaidRewardPlans.TryGetValue(phase,out var plans))
        {
            if(lobby.PendingRewardCardReads.Contains(phase))return;
            plans=await ReadPlans();
            if(plans is null)
            {
                lobby.PendingRewardCardReads.Add(phase);
                _=RetryPendingCards();
                return;
            }
            lobby.RaidRewardPlans.Add(phase,plans);
        }
        var packets=new List<(ushort Opcode,byte[] Body)>{(RaidRewardCards100Wire.Movie,RaidRewardCards100Wire.PhaseMovie(phase,launch.Receipt.Channel,plans.ClearSeconds))};
        packets.AddRange(RewardCardPackets(lobby,launch,plans.Cards));
        if(lobby.BoardStatus.Phase<=phase-1)
        {
            byte stage=checked((byte)(phase-1));
            if(lobby.BoardStatus.State!=5)lobby.BoardStatus=(3,stage);
            packets.Add((LateRaidBoard100.StateOpcode,LateRaidBoard100.State(3,stage)));
        }
        foreach(var member in ready)
        {
            bool ozmaFinal=phase==2&&launch.OzmaFirstPhase is not null;
            if(ozmaFinal&&!await RestoreFinalCardRoster())continue;
            if(phase==2&&lobby.Auction is {Plan:{} plan} auction&&!auction.Views.ContainsKey(member.Id)&&
               OzmaAuctionPlayers(lobby,auction).Contains(member))
            {
                if(!await Send(member,OzmaAuctionItems(auction,plan)))continue;
                auction.Views[member.Id]=new();
            }
            if(await Send(member,packets))
            {
                bool checkFirst=phase==2&&lobby.RaidRewardMovies.GetValueOrDefault(member.Id)?.Settled!=true;
                var movie=new RaidRewardMovie(phase){CheckFirstAward=checkFirst};
                lobby.RaidRewardMovies[member.Id]=movie;
                if(ozmaFinal)_=WatchFinalCards();
                diagnostic(new{kind="raid-reward-movie-presented",lobby.Key,member.Actor,phase,cards=plans.Cards.Length});

                async Task WatchFinalCards()
                {
                    var duration=TimeSpan.FromSeconds(Math.Max(1,launch.OzmaFirstPhase!.FinalMovieSeconds));
                    bool here()=>Current(member)&&RaidOf(member)==lobby&&lobby.Admission==launch&&
                        lobby.RaidRewardMovies.GetValueOrDefault(member.Id)==movie&&AtRaidRewardCamp(lobby,launch,member);
                    try
                    {
                        await WaitUntil(movie.ShownAt+duration+TimeSpan.FromSeconds(2));
                        bool replay=false;
                        await gate.WaitAsync();
                        try
                        {
                            if(movie.Settled||movie.Transfer is not null||!here())return;
                            if(!movie.ClientReported&&await RestoreFinalCardRoster())
                            {
                                replay=await Send(member,packets);
                                if(replay)diagnostic(new{kind="ozma-final-cards-reissued",lobby.Key,member.Actor});
                            }
                        }
                        finally{gate.Release();}
                        if(replay)await Task.Delay(duration+TimeSpan.FromSeconds(1));
                        await gate.WaitAsync();
                        try
                        {
                            if(!movie.Settled&&movie.Transfer is null&&member.AssetHandoff is null&&here())
                                await CompleteRaidRewardMovie(lobby,launch,member,null);
                        }
                        finally{gate.Release();}
                    }
                    catch(Exception error){diagnostic(new{kind="ozma-final-card-recovery-deferred",lobby.Key,member.Actor,error=error.GetType().Name});}
                    finally{movie.PresentationEnded.TrySetResult();}
                }
            }

            Task<bool> RestoreFinalCardRoster()
            {
                // The phase-two N588 reader resolves the player's raid key in
                // the directory before it opens the Ozma result window.
                var records=raidLobbies.Values.Where(r=>r.Members.Count>0&&r.Leader.RaidChannel==member.RaidChannel)
                    .Select(RaidRecord).ToArray();
                return Send(member,[(RaidClient100LobbyPackets.List,RaidClient100LobbyPackets.Records(records)),
                    (RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Members(lobby.Key,
                        lobby.Members.Select(m=>RaidMember(lobby,m)).ToArray()))]);
            }
        }

        bool SceneReady(MirrorPeer member)
        {
            if(member.RewardCampLoad is not {} scene)return true;
            bool final=phase==2&&launch.OzmaFirstPhase is not null;
            var earliest=scene.ReturnedAt.AddSeconds(final?2:0);
            var deadline=scene.ReturnedAt.AddSeconds(final?6:1);
            var now=DateTimeOffset.UtcNow;
            if(now>=deadline||now>=earliest&&scene.Loaded.Task.IsCompleted)return true;
            if(lobby.PendingRewardScenes.Add((member.Id,phase)))_=AfterCampLoad();
            return false;

            async Task AfterCampLoad()
            {
                await WaitUntil(earliest);
                var wait=deadline-DateTimeOffset.UtcNow;
                if(wait>TimeSpan.Zero)await Task.WhenAny(scene.Loaded.Task,Task.Delay(wait));
                await gate.WaitAsync();
                try
                {
                    lobby.PendingRewardScenes.Remove((member.Id,phase));
                    if(RaidOf(member)==lobby&&lobby.Admission==launch&&Current(member))
                        await ShowRaidRewardMovies(lobby,launch,phase,[member]);
                }
                catch(Exception error){diagnostic(new{kind="raid-reward-camp-publication-failed",lobby.Key,member.Actor,phase,error=error.GetType().Name});}
                finally{gate.Release();}
            }
        }

        async Task<RaidRewardPresentation100?> ReadPlans()
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try{return await settlement.ReadRaidRewardCards(launch.Receipt,phase,deadline.Token);}
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                diagnostic(new{kind="raid-reward-cards-pending",lobby.Key,phase,error=error.GetType().Name});
                return null;
            }
        }

        async Task RetryPendingCards()
        {
            try
            {
                for(int attempt=0;attempt<4;attempt++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    var saved=await ReadPlans();
                    await gate.WaitAsync();
                    try
                    {
                        if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch)return;
                        if(saved is null)continue;
                        lobby.RaidRewardPlans.Add(phase,saved);
                        await ShowRaidRewardMovies(lobby,launch,phase,lobby.Members);
                        return;
                    }
                    finally{gate.Release();}
                }
                diagnostic(new{kind="raid-reward-cards-unavailable",lobby.Key,phase});
            }
            catch(Exception error){diagnostic(new{kind="raid-reward-publication-failed",lobby.Key,phase,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try{lobby.PendingRewardCardReads.Remove(phase);}
                finally{gate.Release();}
            }
        }
    }

    private IEnumerable<(ushort Opcode,byte[] Body)> RewardCardPackets(RaidLobby lobby,NativeRaidLaunch launch,RaidPlannedReward100[] plans)
    {
        var active=lobby.Members.Where(member=>member.Profile is not null&&CurrentRaidSeat(lobby,launch.Receipt,member))
            .ToDictionary(member=>member.Actor);
        var roster=plans.Where(plan=>active.ContainsKey(plan.Owner.Actor))
            .Select(plan=>(Plan:plan,Member:RaidMember(lobby,active[plan.Owner.Actor]))).ToArray();
        if(roster.Length==0)yield break;
        bool ozma=launch.Receipt.Channel==76;
        var party=roster.Where(row=>row.Plan.Currency is not null).Select(row=>{
            var coin=row.Plan.Currency!;
            return new RaidRewardCards100Wire.CardMember(row.Member.Actor,row.Member.Name,0,0,
                [new(0,coin.Template,checked((ushort)coin.Quantity),Extra:ozma?0u:2u)]);
        }).ToArray();
        if(party.Length>0&&!ozma)yield return (RaidRewardCards100Wire.Cards,RaidRewardCards100Wire.WriteCards(1,party));
        var group=roster.Select(row=>new RaidRewardCards100Wire.CardMember(row.Member.Actor,row.Member.Name,0,checked((byte)row.Plan.CardStyle),
            row.Plan.Items.Select(item=>new RaidRewardCards100Wire.CardItem(0,item.Template,checked((ushort)item.Quantity))).ToArray())).ToArray();
        yield return (RaidRewardCards100Wire.Cards,RaidRewardCards100Wire.WriteCards(3,group));
        if(party.Length>0&&ozma)yield return (RaidRewardCards100Wire.Cards,RaidRewardCards100Wire.WriteCards(0,party));
    }

    private bool AtRaidRewardCamp(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer peer,bool updating=false)=>
        peer is {Area:2,InRaidDungeon:false,TradeInventory.Ready:true}&&
        peer.RaidCamp is {Area:1} camp&&camp.Battle==launch.Receipt.Battle.Id&&CurrentRaidSeat(lobby,launch.Receipt,peer,updating);

    private async Task CompleteRaidRewardMovie(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer peer,byte[]? report)
    {
        const ushort opcode=RaidRewardCards100Wire.MovieReport;
        var received=report is not null;
        var action=received?RaidRewardCards100Wire.ReadMovieAction(report):RaidRewardCards100Wire.MovieAction.Completed;
        if(raidStartHandoff is not {RaidRewardSettlement:{} settlement} service||
           !lobby.RaidRewardMovies.TryGetValue(peer.Id,out var movie)||action is null||
           !AtRaidRewardCamp(lobby,launch,peer,peer.AssetHandoff is not null&&peer.AssetHandoff==movie.Transfer))
        {if(received)await RaidFailure(peer,opcode);return;}
        if(received)movie.ClientReported=true;
        if(movie.Settled){if(received)await peer.Reply!(opcode,[1]);return;}
        if(action==RaidRewardCards100Wire.MovieAction.Skip)
        {
            await peer.Reply!(opcode,[1]);
            if(!movie.SkipSent&&await Send(peer,[(RaidRewardCards100Wire.SkipMovie,[])]))
            {
                movie.SkipSent=true;
                diagnostic(new{kind="raid-reward-movie-skip",lobby.Key,peer.Actor,movie.Phase});
            }
            return;
        }
        if(movie.Transfer is not null)return; // The original completion gets its reply after native reload.
        NativeTradeSelection owner;
        try{owner=service.Owners.SelectedOwner(peer);}
        catch(InvalidDataException){if(received)await RaidFailure(peer,opcode);return;}
        if(!launch.Receipt.Roster.Contains(owner)){if(received)await RaidFailure(peer,opcode);return;}

        var before=peer.TradeInventory.Copy();
        NativeRaidSettlementResult? result=null;
        NativeAssetHandoff transfer=null!;
        byte[]? mainDelta=null;
        bool publishFullBag=false;
        var generation=peer.SelectionGeneration;
        transfer=new(peer,async token=>{
            var native=transfer.RaidPreflightInventory??throw new InvalidDataException("Raid reward preflight omitted the native bag");
            if(movie.CheckFirstAward)
            {
                await settlement.SettleRaidReward(launch.Receipt,1,new(peer.Id,owner),native.Expansion,token,
                    reason=>diagnostic(new{kind="raid-first-reward-deferred",lobby.Key,owner.Actor,reason}));
                publishFullBag=true;
            }
            for(int attempt=0;attempt<3;attempt++)
            {
                result=await settlement.SettleRaidReward(launch.Receipt,movie.Phase,new(peer.Id,owner),native.Expansion,token,
                    reason=>diagnostic(new{kind="raid-reward-deferred",lobby.Key,owner.Actor,movie.Phase,attempt=attempt+1,reason}));
                if(result is not null)break;
                if(attempt<2)await Task.Delay(200*(attempt+1),token);
            }
        },Install,diagnostic,holdPublication:true,raidCamp:service.Camp,expectedCampBattle:launch.Receipt.Battle.Id,
            verifyRaidReselectBeforeCommit:true);
        peer.AssetHandoff=transfer;
        movie.Transfer=transfer;
        transfer.Start();
        _=Publish();

        bool SameRecipient()=>peer.AssetHandoff==transfer&&Current(peer)&&peer.SelectionGeneration==generation&&
            RaidOf(peer)==lobby&&lobby.Admission==launch&&lobby.RaidRewardMovies.GetValueOrDefault(peer.Id)==movie;

        async Task Install(byte[] binding,byte[] bag)
        {
            var next=new NativeTradeInventorySnapshot();
            next.Observe(13,bag);
            var native=transfer.RaidPreflightInventory!;
            if(!settlement.MatchesRaidRewardReload(native,next,result))
            {
                if(result is null||!settlement.ContainsRaidAward(next,result)||native.Expansion!=next.Expansion)
                    throw new InvalidDataException("Raid reward reload disagrees with its committed award rows");
                // Both full bags came from authenticated reselects of this character. The
                // receipt owns only its award rows. Refresh everything the native host returned.
                publishFullBag=true;
            }
            publishFullBag|=!before.Same(native);
            if(result?.Currency is {Slot:{} slot} coin&&
               (transfer.ReloadedRaidMaterials is not {} raw||!RaidMaterialInventory100Wire.Read(raw)
                   .Contains(new((ushort)slot,coin.Template,coin.Balance))))
                throw new InvalidDataException("Raid reward reloaded a different account material slot");
            await gate.WaitAsync();
            try
            {
                if(!SameRecipient())throw new InvalidDataException("Raid reward selection changed during native reload");
                peer.Binding=binding.ToArray();
                peer.TradeInventory.Observe(13,bag);
                peer.InspectEquipment=new(peer.Actor,peer.Binding,peer.CreatureLevels);
                peer.InspectEquipment.ObserveBag(13,bag);
                peer.GoldRow=NativeGoldSnapshot.Read(13,bag,null);
                if(!publishFullBag&&result is {Main.Length:>0})
                {
                    var rows=next.Rows.ToDictionary();
                    mainDelta=new byte[3+153*result.Main.Length];
                    BinaryPrimitives.WriteUInt16LittleEndian(mainDelta.AsSpan(1),checked((ushort)result.Main.Length));
                    for(int i=0;i<result.Main.Length;i++)
                        rows[(ushort)result.Main[i].Slot].CopyTo(mainDelta,3+153*i);
                }
            }
            finally{gate.Release();}
        }

        async Task Publish()
        {
            try
            {
                await transfer.Completion;
                await gate.WaitAsync();
                try
                {
                    if(!SameRecipient())throw new InvalidDataException("Raid reward recipient left before publication");
                    if(result is null)
                    {
                        if(received)await RaidFailure(peer,opcode);
                        diagnostic(new{kind="raid-reward-unclaimed",lobby.Key,peer.Actor,movie.Phase});
                    }
                    else
                    {
                        if(received)await peer.Reply!(opcode,[1]);
                        var notices=new List<(ushort Opcode,byte[] Body)>();
                        if(publishFullBag)notices.Add((13,peer.TradeInventory.Body()));
                        else if(mainDelta is not null)notices.Add((14,mainDelta));
                        if(result.Currency is {} currency)
                        {
                            if(transfer.ReloadedRaidMaterials is {} materials)notices.Add((13,materials));
                            notices.Add((RaidRewardCards100Wire.FirstNotice,
                                RaidRewardCards100Wire.Limit(currency.Template,currency.AccountEarned,currency.AccountLimit)));
                            notices.Add((RaidRewardCards100Wire.SecondNotice,
                                RaidRewardCards100Wire.Limit(currency.Template,currency.CharacterEarned,currency.CharacterLimit)));
                        }
                        if(lobby.BoardStatus==(5,movie.Phase-1))
                        {
                            // A Sirocco player can finish the cards after the intermission
                            // has opened. Close this player's movie, then restore the board.
                            byte phase=checked((byte)(movie.Phase-1));
                            notices.Add((LateRaidBoard100.StateOpcode,LateRaidBoard100.State(4,phase)));
                            notices.Add((LateRaidBoard100.StateOpcode,LateRaidBoard100.State(5,phase)));
                        }
                        else if(lobby.BoardStatus.Phase<=movie.Phase-1&&lobby.BoardStatus.State!=5)
                            notices.Add((LateRaidBoard100.StateOpcode,LateRaidBoard100.State(4,checked((byte)(movie.Phase-1)))));
                        if(!await Send(peer,notices))throw new IOException("Raid reward publication failed");
                        movie.Completed.TrySetResult();
                        movie.PresentationEnded.TrySetResult();
                        string kind=launch.Receipt.Channel==76?"ozma-reward-settled":"sirocco-reward-settled";
                        diagnostic(new{kind,lobby.Key,peer.Actor,movie.Phase,result.Container,result.Currency?.Granted,publishFullBag,clientReported=received});
                    }
                    transfer.ReleasePublication();
                    if(peer.AssetHandoff==transfer)peer.AssetHandoff=null;
                    movie.Transfer=null;
                    if(movie.Phase==2&&lobby.Auction is {} auction)
                        await SyncOzmaAuction(lobby,auction,peer);
                    if(movie.Phase==1&&(launch.OzmaFirstPhase?.FinalResult is not null||lobby.RaidRewardPlans.ContainsKey(2)))
                        await ShowRaidRewardMovies(lobby,launch,2,[peer]);
                }
                finally{gate.Release();}
            }
            catch(Exception error)
            {
                transfer.Abort("Raid reward settlement failed");
                await gate.WaitAsync();
                try{if(movie.Transfer==transfer)movie.Transfer=null;}
                finally{gate.Release();}
                diagnostic(new{kind="raid-reward-settlement-failed",lobby.Key,launch.Receipt.Channel,peer.Actor,movie.Phase,transfer.Stage,error=error.GetType().Name});
            }
        }
    }
}

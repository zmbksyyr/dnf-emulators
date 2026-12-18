using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal sealed record NativeTownAuction(NativeAuctionEscrow Escrow,NativeGoldTradeStore Owners,NativePostgres Database,
    NativeTradeItemCatalog Catalog,uint Deposit,int TaxPercent,TimeSpan SweepInterval)
{
    internal async Task Sweep(Action<object> log,CancellationToken token)
    {
        using var timer=new PeriodicTimer(SweepInterval);
        try
        {
            while(await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    int returned=(await Escrow.ExpireDue(32,token)).Count;
                    if(returned>0)log(new{kind="town-auction-expiry",returned});
                }
                catch(Exception e)when(!token.IsCancellationRequested&&e is IOException or InvalidDataException or TimeoutException or OperationCanceledException)
                {log(new{kind="town-auction-expiry-error",error=e.GetType().Name});}
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
}

internal sealed partial class TownMirror
{
    private readonly HashSet<(Guid Peer,ushort Reply)> auctionQueries=[];
    private readonly HashSet<(Guid Peer,ushort Reply)> frozenAuctionQueries=[];
    private readonly Dictionary<Guid,object> auctionPriceQueries=[];

    private async Task<bool> AuctionCommand(NativeTownAuction market,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode==NativeAuctionWire.AveragePrice&&peer.Reply is {} averageReply&&EconomyRoom(peer)&&peer.AuthenticatedTrade)
        {
            if(!NativeAuctionWire.TryReadOrdinaryAverage(body,out int item))return false;
            var request=new object();
            auctionPriceQueries[peer.Id]=request;
            ulong generation=peer.SelectionGeneration;
            _=PublishAverage();
            return true;
            async Task PublishAverage()
            {
                byte[] response=[0,0xd2,0];
                try
                {
                    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    int price=await market.Escrow.AveragePrice(item,deadline.Token);
                    response=NativeAuctionWire.AverageReply(price>0?price:market.Catalog.AuctionPriceFloor(item));
                }
                catch(Exception error)when(error is IOException or InvalidDataException or OperationCanceledException
                    or System.Reflection.TargetInvocationException or KeyNotFoundException)
                {
                    diagnostic(new{kind="town-auction-average-failed",peer.Id,item,error=error.GetType().Name});
                }
                await gate.WaitAsync();
                try
                {
                    if(auctionPriceQueries.GetValueOrDefault(peer.Id)!=request)return;
                    auctionPriceQueries.Remove(peer.Id);
                    if(Current(peer)&&generation==peer.SelectionGeneration)
                        await averageReply(opcode,response);
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
                {diagnostic(new{kind="town-auction-average-delivery-failed",peer.Id,error=error.GetType().Name});}
                finally{gate.Release();}
            }
        }
        if(NativeAuctionWire.IsListingQuery(opcode))return await AuctionQuery(market,peer,opcode,body);
        if(!NativeAuctionWire.IsMutation(opcode))return false;
        if(peer.Reply is null)return false;
        if(!CanStartAssetHandoff(peer)||!peer.AuthenticatedTrade||!peer.TradeInventory.Ready||peer.GoldRow is null||
            goldTrades.ContainsKey(peer.Id))
        {
            await peer.Reply(opcode,NativeAuctionWire.MutationReply(opcode,false));return true;
        }
        NativeTradeSelection owner;
        Func<CancellationToken,Task<int?>> submit;
        int expansion=peer.TradeInventory.Expansion;
        Guid operation=Guid.NewGuid();
        try
        {
            owner=market.Owners.SelectedOwner(peer);
            switch(opcode)
            {
                case NativeAuctionWire.Register:
                    var register=NativeAuctionWire.ReadRegistration(body);
                    byte[]? row=peer.TradeInventory.Rows.FirstOrDefault(item=>item.Key==register.SourceSlot).Value;
                    if(!register.ValidPrice||register.SourceList!=0||register.SourceSlot<3||row is null||
                       BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(2))!=register.Item)
                        throw new InvalidDataException("Auction source does not match the visible bag");
                    byte[] quote=row.ToArray();
                    submit=async token=>(await market.Escrow.Register(operation,peer.Id,owner,expansion,register,null,market.Deposit,token,quote))?.Item;
                    break;
                case NativeAuctionWire.Withdraw:
                    var key=NativeAuctionWire.ReadWithdrawal(body);
                    submit=async token=>(await market.Escrow.Withdraw(operation,peer.Id,owner,expansion,key,token))?.Item;
                    break;
                default:
                    var purchase=NativeAuctionWire.ReadPurchase(opcode,body);
                    submit=async token=>await market.Escrow.Buy(operation,peer.Id,owner,expansion,purchase,market.TaxPercent,token) is null?null:purchase.Item;
                    break;
            }
        }
        catch(InvalidDataException)
        {
            await peer.Reply(opcode,NativeAuctionWire.MutationReply(opcode,false));return true;
        }

        NativeItemInventory? expected=null;
        int? template=null;
        var priorBag=peer.TradeInventory.Copy();
        NativeAssetHandoff handoff;
        try{handoff=BeginAssetHandoff(peer,async token=>
        {
            template=await submit(token);
            if(template is not null)expected=await NativeItemTransaction.Capture(owner.Actor,expansion,market.Database.Execute,token,owner);
        },publishInventory:false);}
        catch(InvalidOperationException)
        {
            await peer.Reply(opcode,NativeAuctionWire.MutationReply(opcode,false));return true;
        }
        _=Publish(handoff);
        return true;

        async Task Publish(NativeAssetHandoff completed)
        {
            try
            {
                await completed.Completion;
                await gate.WaitAsync();
                try
                {
                    if(!Current(peer)||peer.AssetHandoff!=completed||completed.ReloadedInventory is not {} inventory)
                        throw new InvalidOperationException("Auction lost its restored native character");
                    if(template is {} item)VerifyAuctionBag(market.Catalog,expected!,peer.TradeInventory,item);
                    await peer.Reply(opcode,NativeAuctionWire.MutationReply(opcode,template.HasValue));
                    var updates=new List<(ushort Opcode,byte[] Body)>{(13,inventory)};
                    if(template is {} changed&&AuctionBagDelta(priorBag,peer.TradeInventory,changed) is {} delta)
                        updates.Add((14,delta));
                    if(!await Send(peer,updates))throw new IOException("Auction could not publish the restored native inventory");
                    completed.ReleasePublication();
                    if(peer.AssetHandoff==completed)peer.AssetHandoff=null;
                    diagnostic(new{kind="town-auction-applied",peer.Id,actor=owner.Actor,opcode,committed=template.HasValue});
                }
                finally{gate.Release();}
            }
            catch(Exception error)
            {
                completed.Abort("auction settlement failed");
                diagnostic(new{kind="town-auction-disconnected",peer.Id,actor=owner.Actor,opcode,error=error.GetType().Name});
            }
        }
    }

    private static byte[]? AuctionBagDelta(NativeTradeInventorySnapshot before,NativeTradeInventorySnapshot after,int item)
    {
        static bool Relevant(KeyValuePair<ushort,byte[]> row,int template)=>row.Key==0||
            BinaryPrimitives.ReadInt32LittleEndian(row.Value.AsSpan(2))==template;
        var old=before.Rows.Where(row=>Relevant(row,item)).ToDictionary(row=>row.Key,row=>row.Value);
        var now=after.Rows.ToDictionary(row=>row.Key,row=>row.Value);
        var slots=old.Keys.Union(after.Rows.Where(row=>Relevant(row,item)).Select(row=>row.Key)).Order().ToArray();
        var rows=new List<byte[]>();
        foreach(ushort slot in slots)
        {
            if(now.TryGetValue(slot,out var row))
            {
                if(!old.TryGetValue(slot,out var other)||!row.AsSpan().SequenceEqual(other))rows.Add(row);
            }
            else if(old.ContainsKey(slot))
            {
                var removed=new byte[153];
                BinaryPrimitives.WriteUInt16LittleEndian(removed,slot);
                BinaryPrimitives.WriteInt32LittleEndian(removed.AsSpan(2),-1);
                rows.Add(removed);
            }
        }
        if(rows.Count==0)return null;
        var body=new byte[3+153*rows.Count];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),checked((ushort)rows.Count));
        for(int i=0;i<rows.Count;i++)rows[i].CopyTo(body,3+153*i);
        return body;
    }

    private async Task<bool> AuctionQuery(NativeTownAuction market,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(peer.Reply is not {} reply||!EconomyRoom(peer)||!peer.AuthenticatedTrade)return false;
        ushort replyOpcode=NativeAuctionWire.ListingReplyOpcode(opcode);
        var key=(peer.Id,replyOpcode);
        NativeAuctionQuery query;
        NativeTradeSelection owner;
        try
        {
            query=NativeAuctionWire.ReadListingQuery(opcode,body);
            owner=market.Owners.SelectedOwner(peer);
        }
        catch(InvalidDataException error)
        {
            diagnostic(new{kind="town-auction-query-refused",peer.Id,actor=peer.Actor,opcode,reason=error.Message});
            await reply(replyOpcode,NativeAuctionWire.ListingFailure());return true;
        }
        if(!auctionQueries.Add(key))return true;
        ulong generation=peer.SelectionGeneration;
        _=Read();
        return true;

        async Task Read()
        {
            byte[] response;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(7));
                var page=await market.Escrow.List(owner,query,deadline.Token);
                response=NativeAuctionWire.ListingReply(query,page,market.Catalog);
            }
            catch(Exception error)
            {
                diagnostic(new{kind="town-auction-list-failed",peer.Id,opcode,error=error.GetType().Name});
                response=NativeAuctionWire.ListingFailure();
            }
            await gate.WaitAsync();
            try
            {
                if(EconomyRoom(peer)&&peer.SelectionGeneration==generation&&peer.Actor==owner.Actor&&peer.AssetHandoff is null)
                    await reply(replyOpcode,response);
            }
            catch(IOException error)
            {
                diagnostic(new{kind="town-auction-list-disconnected",peer.Id,opcode,error=error.GetType().Name});
            }
            finally {auctionQueries.Remove(key);gate.Release();}
        }
    }

    private void QueueAuctionQueryAfterRestore(NativeTownAuction market,MirrorPeer peer,NativeAssetHandoff handoff,
        ushort opcode,byte[] body)
    {
        var key=(peer.Id,NativeAuctionWire.ListingReplyOpcode(opcode));
        if(!frozenAuctionQueries.Add(key))return;
        ulong generation=peer.SelectionGeneration;
        _=Publish();
        async Task Publish()
        {
            bool released=true;
            try{await handoff.PublicationReleased;}
            catch(OperationCanceledException){released=false;}
            await gate.WaitAsync();
            try
            {
                frozenAuctionQueries.Remove(key);
                if(released&&Current(peer)&&peer.SelectionGeneration==generation&&
                   (peer.AssetHandoff is null||peer.AssetHandoff==handoff&&!handoff.BlocksClient))
                    await AuctionQuery(market,peer,opcode,body);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
            {diagnostic(new{kind="town-auction-queued-query-failed",peer.Id,opcode,error=error.GetType().Name});}
            finally{gate.Release();}
        }
    }

    private static void VerifyAuctionBag(NativeTradeItemCatalog catalog,NativeItemInventory expected,
        NativeTradeInventorySnapshot actual,int item)
    {
        var expectedWallet=expected.View.Items.Single(stock=>stock.Slot==0&&stock.List==0);
        var expectedRows=expected.View.Items.Where(stock=>stock.List==0&&stock.Item==item).ToDictionary(stock=>stock.Slot);
        var actualRows=actual.Rows.Where(row=>BinaryPrimitives.ReadInt32LittleEndian(row.Value.AsSpan(2))==item).ToArray();
        if(!actual.Ready||actualRows.Length!=expectedRows.Count||
           NativeGoldSnapshot.Amount(actual.Rows.Single(row=>row.Key==0).Value)!=BinaryPrimitives.ReadUInt32LittleEndian(expectedWallet.Bytes.AsSpan(5))||
           actualRows.Any(row=>!expectedRows.TryGetValue(checked((short)row.Key),out var expectedStock)||
               !row.Value.SequenceEqual(catalog.MainRow(expectedStock.Slot,expectedStock.Bytes,
                   expectedStock.Variants is null?null:Convert.FromHexString(expectedStock.Variants)))))
            throw new InvalidDataException("Auction reloaded a different native item or wallet");
    }
}

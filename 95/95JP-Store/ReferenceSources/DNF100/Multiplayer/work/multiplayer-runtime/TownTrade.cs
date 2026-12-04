using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal sealed record ReservedGoldTradeSide(Guid Connection,uint Mid,ushort Actor,ushort Slot,uint Before,uint Offered);
internal sealed record ReservedGoldTradeTicket(Guid Operation,ReservedGoldTradeSide First,ReservedGoldTradeSide Second)
{
    internal NativeItemTransaction? Items {get;init;}
}

internal sealed partial class TownMirror
{
    // Reserved actors only while native client and production ownership acceptance remain incomplete.
    private sealed class GoldTrade(MirrorPeer first,MirrorPeer second)
    {
        internal readonly Guid Id=Guid.NewGuid();
        internal readonly MirrorPeer[] Peers=[first,second];
        internal readonly ushort[] Actors=[first.Actor,second.Actor];
        internal readonly ushort[] Slots=[first.SelectionSlot!.Value,second.SelectionSlot!.Value];
        internal readonly ulong[] SelectionGenerations=[first.SelectionGeneration,second.SelectionGeneration];
        internal readonly byte[][] Before=[first.GoldRow!.ToArray(),second.GoldRow!.ToArray()];
        internal readonly uint[] Gold=new uint[2];
        internal readonly bool[] Locked=new bool[2],Confirmed=new bool[2];
        internal readonly CancellationTokenSource Stop=new();
        internal bool Committing;
        internal Task Work=Task.CompletedTask;
        internal NativeTradeOfferBook? Items;
        internal NativeItemTransaction? ItemTransaction;
        internal int Index(MirrorPeer peer)=>peer==Peers[0]?0:peer==Peers[1]?1:throw new InvalidOperationException("Foreign trade peer");
    }
    private readonly Dictionary<Guid,GoldTrade> goldTrades=[];

    // The original ACK19 reader consumes both container IDs and a u32 after its error code.
    internal static byte[] TradeMoveRejected(ReadOnlySpan<byte> request)=>[0,4,0,request[0],request[11],0,0,0,0];

    private static async ValueTask<bool> RejectFinanceCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        byte[]? failure=opcode switch
        {
            10 when PeerSelection.TryRead(body,out var selection)&&selection.Mode==1=>[0,19,0],
            11 when body.Length>=7&&body[2]==1=>[0,19,0,1],
            19 when body.Length>=12&&(body[0]==4||body[11]==4)=>TradeMoveRejected(body),
            24 when body.Length==4=>[0,1,0],
            _ when NativeAuctionWire.IsMutation(opcode)=>NativeAuctionWire.MutationReply(opcode,false),
            _ when NativeAuctionWire.IsListingQuery(opcode)||opcode==NativeAuctionWire.OwnBids=>NativeAuctionWire.ListingFailure(),
            _=>null
        };
        if(failure is null)return false;
        if(peer.Reply is {} reply)await reply(NativeAuctionWire.ListingReplyOpcode(opcode),failure);
        return true;
    }

    private bool RaidTradeTown(MirrorPeer p)=>raidStartHandoff?.Camp is {Channel:67 or 76} camp&&p.AuthenticatedTrade&&
        RaidIdentity(p)&&Current(p)&&p.Ready&&p.Located&&p.NativeRaidKey is null&&!p.InRaidDungeon&&p.RaidCamp is null&&
        p.Town==camp.Town&&(p.Area==camp.From||p.Area==camp.To)&&RaidOf(p)?.Admission is null;
    private bool SameRaidTradeTowns(MirrorPeer first,MirrorPeer second)=>first.RaidChannel==second.RaidChannel&&RaidTradeTown(first)&&RaidTradeTown(second);
    private bool TradeAdmitted(MirrorPeer peer)=>reservedGoldTradeCommit is not null&&
        (enableSharedDungeonDiagnostics&&(IsReservedProfilePeer(peer)||peer.AuthenticatedTrade)||RaidTradeTown(peer));
    private bool ReservedGoldTradePeer(MirrorPeer peer)=>TradeAdmitted(peer)&&CanStartAssetHandoff(peer)&&peer.SelectionSlot is not null&&peer.GoldRow is not null&&
        (NativeAssetHandoff.SupportsScene(peer.Town,peer.Area)||RaidTradeTown(peer));
    private static bool SameTradeSelection(GoldTrade trade,int index)
    {
        var peer=trade.Peers[index];
        return peer.Actor==trade.Actors[index]&&peer.SelectionSlot==trade.Slots[index]&&peer.SelectionGeneration==trade.SelectionGenerations[index];
    }
    private bool TradeLocationValid(MirrorPeer first,MirrorPeer second)=>
        SameRaidTradeTowns(first,second)||(Same(first,second)||OtherTownRoom(first,second))&&
        NativeAssetHandoff.SupportsScene(first.Town,first.Area)&&NativeAssetHandoff.SupportsScene(second.Town,second.Area);
    private bool TradeCurrent(GoldTrade trade)=>trade.Peers.All(p=>Current(p)&&goldTrades.GetValueOrDefault(p.Id)==trade)&&TradeLocationValid(trade.Peers[0],trade.Peers[1])&&
        Enumerable.Range(0,2).All(i=>SameTradeSelection(trade,i)&&trade.Peers[i].GoldRow is {} row&&row.AsSpan().SequenceEqual(trade.Before[i])&&
            (trade.Items is null||trade.Items.Current(i,trade.Peers[i].TradeInventory)));

    private async Task<bool> AcceptGoldTrade(MirrorPeer first,MirrorPeer second,PendingInvite invitation)
    {
        if(!ReservedGoldTradePeer(first)||!ReservedGoldTradePeer(second)||first.Reply is null||second.Reply is null||
           goldTrades.ContainsKey(first.Id)||goldTrades.ContainsKey(second.Id)||first.AssetHandoff is not null||second.AssetHandoff is not null||
           RosterFrozen(first)||RosterFrozen(second)||!TradeLocationValid(first,second))
        {await second.Reply!(11,[0,19,0,1]);await Send(first,[(16,new byte[2])]);return false;}
        var trade=new GoldTrade(first,second);
        if(openItemTrade is not null){
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try{trade.Items=await openItemTrade(first,second,deadline.Token);}
            catch(Exception error){await second.Reply(11,[0,19,0,1]);await Send(first,[(16,new byte[2])]);diagnostic(new{kind="reserved-item-trade-open-refused",error=error.GetType().Name,reason=error is InvalidDataException?error.Message:null});return false;}
        }
        goldTrades[first.Id]=goldTrades[second.Id]=trade;ClearPending(first);ClearPending(second);
        var accepted=new byte[12];BinaryPrimitives.WriteUInt16LittleEndian(accepted,second.Actor);accepted[2]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(accepted.AsSpan(3),invitation.Token);
        BinaryPrimitives.WriteUInt32LittleEndian(accepted.AsSpan(8),checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        try
        {
            if(!await Send(first,[(8,accepted)])){await CancelGoldTrade(trade);return false;}
            await second.Reply(11,ResponseAck(first.Actor,1));
            diagnostic(new{kind="reserved-trade-open",trade=trade.Id,first=first.Actor,second=second.Actor});return true;
        }
        catch{await CancelGoldTrade(trade);throw;}
    }

    private async Task<bool> TradeCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(!goldTrades.TryGetValue(peer.Id,out var trade))
        {
            if(TradeAdmitted(peer)&&opcode==19&&body.Length>=12&&(body[0]==4||body[11]==4)&&peer.Reply is {} moveReply)
            {
                await moveReply(19,TradeMoveRejected(body));
                return true;
            }
            if(TradeAdmitted(peer)&&opcode==24&&body.Length==4&&
               body[0] is 1 or 5&&body.AsSpan(1).IndexOfAnyExcept((byte)0)<0&&peer.Reply is not null)
            {
                await peer.Reply(24,[0,1,0]);
                return true;
            }
            return false;
        }
        if(trade.Committing)return true;
        if(!TradeCurrent(trade))
        {
            await CancelGoldTrade(trade);
            if(opcode==24&&peer.Reply is not null){await peer.Reply(24,[0,1,0]);return true;}
            if(opcode==19&&body.Length>=12&&(body[0]==4||body[11]==4))
            {await peer.Reply!(19,TradeMoveRejected(body));return true;}
            return false;
        }
        int index=trade.Index(peer);var other=trade.Peers[1-index];
        if(opcode==19&&body.Length>=12&&(body[0]==4||body[11]==4))
        {
            if(U16(body,1)!=0||U32(body,3)!=0){
                string reason=trade.Locked[index]?"Quote is locked":"Trade inventory unavailable";
                if(trade.Locked[index]||trade.Items is null||!trade.Items.TryMove(index,body,out var itemAck,out var notice,out reason))
                {
                    diagnostic(new{kind="reserved-trade-offer-refused",trade=trade.Id,actor=peer.Actor,from=body[0],to=body[11],
                        slot=U16(body,1),item=U32(body,3),amount=U32(body,7),reason});
                    await peer.Reply!(19,TradeMoveRejected(body));
                }
                else{
                    await peer.Reply!(19,itemAck);
                    if(!await Send(other,[(15,notice)]))await CancelGoldTrade(trade);
                }
                return true;
            }
            uint amount=U32(body,7);bool withdraw=body[0]==4;
            bool shape=body.Length==32&&(withdraw?body[11]==0:body[0]==0&&body[11]==4)&&U16(body,1)==0&&U32(body,3)==0&&U16(body,12)==0&&U32(body,14)==0&&
                body.AsSpan(28).IndexOfAnyExcept((byte)0)<0;
            uint balance=NativeGoldSnapshot.Amount(trade.Before[index]);
            bool valid=shape&&amount>0&&!trade.Locked[index]&&
                (withdraw?amount<=trade.Gold[index]:(ulong)trade.Gold[index]+amount<=balance);
            if(!valid){await peer.Reply!(19,TradeMoveRejected(body));return true;}
            trade.Gold[index]=withdraw?trade.Gold[index]-amount:trade.Gold[index]+amount;
            var ack=new byte[11];ack[0]=1;ack[1]=body[0];BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4),amount);ack[8]=body[11];
            await peer.Reply!(19,ack);
            if(!await Send(other,[(15,NativeGoldSnapshot.Offer(trade.Before[index],trade.Gold[index]))]))await CancelGoldTrade(trade);
            return true;
        }
        if(opcode==24)
        {
            // C24 使用该版本的四字节分组编码，不沿用其他命令的八字节填充。
            if(body.Length!=4||body.AsSpan(1).IndexOfAnyExcept((byte)0)>=0){await peer.Reply!(24,[0,1,0]);return true;}
            byte state=body[0];
            if(state is not (1 or 5)){await peer.Reply!(24,[1]);await CancelGoldTrade(trade);return true;}
            if(state==5)
            {
                if(trade.Confirmed[index]){await peer.Reply!(24,[0,1,0]);return true;}
                bool changed=!trade.Locked[index];trade.Locked[index]=true;await peer.Reply!(24,[1]);
                if(changed)
                {
                    if(!await Send(other,[(17,TradeState(peer.Actor,5))])){await CancelGoldTrade(trade);return true;}
                    // 100 的注册完成通知为 N642，95 的 N655 是其他处理器。
                    if(trade.Locked.All(x=>x))foreach(var target in trade.Peers)if(!await Send(target,[(642,Array.Empty<byte>())])){await CancelGoldTrade(trade);break;}
                }
                return true;
            }
            if(!trade.Locked.All(x=>x)||trade.Confirmed[index]){await peer.Reply!(24,[0,1,0]);return true;}
            trade.Confirmed[index]=true;await peer.Reply!(24,[1]);
            // 参考 ServerS5A9 的本人确认通知；100 ACK24 成功分支同样直接返回，不会更新本人状态。
            foreach(var target in new[]{peer,other})
                if(!await Send(target,[(17,TradeState(peer.Actor,1))])){await CancelGoldTrade(trade);return true;}
            if(trade.Confirmed.All(x=>x))
            {
                if(Enumerable.Range(0,2).Any(i=>(ulong)NativeGoldSnapshot.Amount(trade.Before[i])-trade.Gold[i]+trade.Gold[1-i]>int.MaxValue))
                {await CancelGoldTrade(trade);return true;}
                try{trade.ItemTransaction=trade.Items?.Freeze();}
                catch(Exception error)when(error is InvalidDataException or NotSupportedException){await CancelGoldTrade(trade);return true;}
                trade.Committing=true;trade.Stop.CancelAfter(TimeSpan.FromSeconds(14));
                trade.Work=Task.Run(()=>CommitGoldTrade(trade));
            }
            return true;
        }
        // The native inventory notifications also invalidate the frozen quote
        // if an unrelated command changes the bag or wallet.
        if(opcode is 3 or 4 or 7 or 15 or 16 or 19 or 36 or 38 or 42 or 43)
            await CancelGoldTrade(trade);
        return false;
    }

    private async Task CommitGoldTrade(GoldTrade trade)
    {
        var native=new List<NativeAssetHandoff>();
        try
        {
            var ready=new[]{new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)};
            var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await gate.WaitAsync(trade.Stop.Token);
            try
            {
                if(!TradeCurrent(trade)||trade.Peers.Any(peer=>!CanStartAssetHandoff(peer)))
                    throw new InvalidOperationException("Trade participants cannot release their native town state");
                foreach(var peer in trade.Peers)
                    if(dungeonSessions.TryGetValue(peer.Id,out var run)&&!run.TryCloseReturned("trade after dungeon return"))
                        throw new InvalidOperationException("Trade participant is still in a dungeon transition");
                for(int i=0;i<2;i++)
                {
                    int index=i;
                    native.Add(BeginAssetHandoff(trade.Peers[i],async token=>{ready[index].SetResult();await resume.Task.WaitAsync(token);},publishInventory:false));
                }
            }
            finally{gate.Release();}
            await Task.WhenAll(ready.Select(x=>x.Task)).WaitAsync(trade.Stop.Token);
            await gate.WaitAsync(trade.Stop.Token);try{if(!TradeCurrent(trade))throw new InvalidOperationException("Trade native release identity changed");}finally{gate.Release();}
            var ticket=new ReservedGoldTradeTicket(trade.Id,Side(0),Side(1)){Items=trade.ItemTransaction};
            bool committed=await reservedGoldTradeCommit!(ticket,trade.Stop.Token).WaitAsync(trade.Stop.Token);
            resume.SetResult();await Task.WhenAll(native.Select(h=>h.Completion)).WaitAsync(trade.Stop.Token);
            await gate.WaitAsync(trade.Stop.Token);try
            {
                for(int i=0;i<2;i++)
                {
                    var peer=trade.Peers[i];uint expected=NativeGoldSnapshot.Amount(trade.Before[i]);
                    if(committed)expected=checked(expected-trade.Gold[i]+trade.Gold[1-i]);
                    if(!Current(peer)||!SameTradeSelection(trade,i)||goldTrades.GetValueOrDefault(peer.Id)!=trade||peer.GoldRow is null||NativeGoldSnapshot.Amount(peer.GoldRow)!=expected)
                        throw new InvalidOperationException("Committed trade native inventory differs");
                    trade.ItemTransaction?.VerifyReloaded(peer.Actor,native[i].ReloadedInventory!,committed);
                }
                foreach(var peer in trade.Peers)goldTrades.Remove(peer.Id);
                // N18 先结束交易视图，随后用原生重载的主背包校正本人资产。
                for(int i=0;i<2;i++)if(!await Send(trade.Peers[i],[(committed?(ushort)18:(ushort)16,
                    (committed?trade.Items?.Finish(i):trade.Items?.Cancel(i))??new byte[2]),(13,native[i].ReloadedInventory!)]))
                    throw new IOException("Trade final publication failed");
                for(int i=0;i<native.Count;i++)
                {
                    native[i].ReleasePublication();
                    if(trade.Peers[i].AssetHandoff==native[i])trade.Peers[i].AssetHandoff=null;
                }
                diagnostic(new{kind=committed?"reserved-trade-committed":"reserved-trade-rejected",trade=trade.Id,first=trade.Actors[0],second=trade.Actors[1]});
            }finally{gate.Release();}
        }
        catch(Exception error)
        {
            if(native.Count==0)
            {
                await gate.WaitAsync();
                try{trade.Committing=false;await CancelGoldTrade(trade);}
                finally{gate.Release();}
                diagnostic(new{kind="reserved-trade-settlement-refused",trade=trade.Id,error=error.GetType().Name,reason=error is InvalidOperationException?error.Message:null});
                return;
            }
            // 提交结果未知时不补发、不伪造取消成功；断开后依持久回执恢复。
            trade.Stop.Cancel();foreach(var handoff in native)handoff.Abort("trade settlement failed");
            foreach(var peer in trade.Peers)peer.Disconnect?.Invoke();
            await gate.WaitAsync();try{foreach(var peer in trade.Peers)if(goldTrades.GetValueOrDefault(peer.Id)==trade)goldTrades.Remove(peer.Id);}finally{gate.Release();}
            diagnostic(new{kind="reserved-trade-disconnected",trade=trade.Id,error=error.GetType().Name,
                reason=error is InvalidOperationException or InvalidDataException?error.Message:null});
        }
        finally{trade.Stop.CancelAfter(Timeout.InfiniteTimeSpan);}
        ReservedGoldTradeSide Side(int i)=>new(trade.Peers[i].Id,trade.Peers[i].NativeRoutingKey,trade.Actors[i],trade.Slots[i],NativeGoldSnapshot.Amount(trade.Before[i]),trade.Gold[i]);
    }

    private async Task CancelGoldTrade(GoldTrade trade)
    {
        if(trade.Committing){trade.Stop.Cancel();foreach(var peer in trade.Peers)peer.Disconnect?.Invoke();return;}
        foreach(var peer in trade.Peers)if(goldTrades.GetValueOrDefault(peer.Id)==trade)goldTrades.Remove(peer.Id);
        foreach(var peer in trade.Peers.Where(p=>!p.Closed))
        {
            var rows=new List<(ushort Opcode,byte[] Body)>{(16,trade.Items?.Cancel(trade.Index(peer))??new byte[2])};
            if(trade.Items is not null){if(peer.TradeInventory.Ready)rows.Add((13,peer.TradeInventory.Body()));else peer.Disconnect?.Invoke();}
            else if(peer.GoldRow is {} row)rows.Add((14,NativeGoldSnapshot.Delta(row)));
            await Send(peer,rows);
        }
        diagnostic(new{kind="reserved-trade-cancelled",trade=trade.Id});
    }
    private async Task CancelGoldTrade(MirrorPeer peer){if(goldTrades.TryGetValue(peer.Id,out var trade))await CancelGoldTrade(trade);}
    private static byte[] TradeState(ushort actor,byte state)=>[(byte)actor,(byte)(actor>>8),state];
}

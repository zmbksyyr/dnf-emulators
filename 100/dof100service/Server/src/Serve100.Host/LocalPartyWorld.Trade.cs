using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 城镇玩家交易。交易栏只记“背包第几格、几件、金币多少”，物品在成交前不离开背包（同 act4）；
/// 双方确认后两侧会话各自停住，经 <see cref="ILocalTradeStore"/> 在同一 SQLite 事务里互换，
/// 任何一步不成整笔取消、什么都不用退。取消、断线、切区、进副本、回选角都会结束交易。
/// </summary>
public sealed partial class LocalPartyWorld
{
    private sealed class Trade(Peer inviter,Peer acceptor)
    {
        public readonly Peer[] Side=[inviter,acceptor];
        public readonly byte[] State=new byte[2];
        public readonly SortedDictionary<ushort,LocalTradeOfferItem>[] Offers=[new(),new()];
        public readonly uint[] Gold=new uint[2];
        public bool Committing {get;set;}
        public int SideOf(Peer peer)=>Side[0]==peer?0:1;
        public LocalTradeOffer Offer(int side)=>new([..Offers[side].Values],Gold[side]);
    }
    // 37.9.13 客户端顺序：第一个按钮发 5（准备）→ 双方准备后服务端发 0/642 → “交易”按钮发 1 → 双方都为 1 即成交。3 按最终确认接受。
    private const byte TradeUnlocked=0,TradeConfirmed=1,TradeCancel=2,TradeFinalConfirm=3,TradeUnlockBoth=4,TradeReady=5;
    private readonly Dictionary<Guid,Trade> _trades=[];
    private readonly Dictionary<(Guid Source,Guid Target),(uint Cookie,long Created)> _tradeInvites=[];

    /// <summary>成交持久化；为空时交易请求一律按“无法交易”拒绝。</summary>
    public ILocalTradeStore? TradeStore {get;init;}
    /// <summary>PVF 交易限制/重量来源（与玩家邮件共用的预热策略）。</summary>
    public ILocalPlayerMailPolicy? TradePolicy {get;init;}
    private bool TradeAvailable=>TradeStore is not null&&TradePolicy is not null;
    private static bool TradeInTown(Peer source,Peer target)=>source.ChannelId==target.ChannelId
        &&source.Dungeon is null&&target.Dungeon is null;

    // C10 种类 1。调用方持有 _gate。
    private async ValueTask TradeRequestCoreAsync(Peer source,Peer? target,LocalPartyWorldPackets.PeerRequest request,ushort sequence,CancellationToken token)
    {
        async ValueTask Fail(ushort error)=>await ReplyAsync(source,LocalPartyWorldPackets.InviteRequestOpcode,sequence,
            LocalPartyWorldPackets.PeerRejected(error,LocalTradePackets.Kind),token);
        if(!TradeAvailable){await Fail(LocalTradePackets.ErrorUnavailable);return;}
        if(target is null||target==source||!Usable(target)){await Fail(LocalTradePackets.ErrorGone);return;}
        if(!TradeInTown(source,target)){await Fail(LocalTradePackets.ErrorUnavailable);return;}
        // 自己挂着的旧交易（客户端关窗没发取消时）先结束，再发起新的。
        if(_trades.TryGetValue(source.Id,out var stale))await CancelTradeCoreAsync(stale,"NewRequest",token);
        if(_trades.ContainsKey(target.Id)){await Fail(LocalTradePackets.ErrorBusy);return;}
        if(!await RegisterRemoteActorAsync(target,source,token)){await Fail(LocalTradePackets.ErrorGone);return;}
        ExpireTradeInvites();
        _tradeInvites[(source.Id,target.Id)]=(request.Value0,System.Diagnostics.Stopwatch.GetTimestamp());
        uint created=source.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Created??0;
        if(!await SendFramesAsync(target,0,[(0,LocalTradePackets.InviteNoticeOpcode,LocalTradePackets.Invite(source.Actor,request.Value0,created))],token))
        {
            _tradeInvites.Remove((source.Id,target.Id));await Fail(LocalTradePackets.ErrorGone);return;
        }
        // 同台服 dispatch_sig_4 case 1：交易请求成功不回 ACK10，只有失败才回。外网实测回 ACK10 `01` 后
        // 发起方约 8 秒后断线（疑似客户端交易等待状态被提前结束），不再照组队的命令屏障做法回成功。
        _log.LogInformation("TradeInviteSent Source={Source} Target={Target}",source.Actor,target.Actor);
    }

    /// <summary>C11 种类 1（交易应答）。组队应答仍走 <see cref="AnswerAsync"/>。</summary>
    public async ValueTask TradeAnswerAsync(GameSession session,LocalTradePackets.Answer answer,ushort sequence,CancellationToken token)
    {
        // N7 发出后，受邀人仍可把发起人加入黑名单。查库不能占用世界锁。
        var blockers=!answer.Refused&&BlockedBy is {} query
            ?await query(answer.Source,token):Array.Empty<ushort>();
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var target))return;
            if(!Usable(target))
            {
                if(!answer.Refused)await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,
                    LocalPartyWorldPackets.PeerRejected(LocalTradePackets.ErrorUnavailable,LocalTradePackets.Kind),token);
                return;
            }
            await TradeAnswerCoreAsync(target,answer,sequence,blockers.Contains(target.Actor),token);
        }
        finally{_gate.Release();}
    }

    // C11 种类 1。调用方持有 _gate。
    private async ValueTask TradeAnswerCoreAsync(Peer target,LocalTradePackets.Answer answer,ushort sequence,bool blocked,CancellationToken token)
    {
        async ValueTask Fail(ushort error)=>await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,
            LocalPartyWorldPackets.PeerRejected(error,LocalTradePackets.Kind),token);
        var source=FindActor(answer.Source);
        ExpireTradeInvites();
        if(source is null||source==target||!_tradeInvites.Remove((source.Id,target.Id)))
        {
            if(!answer.Refused)await Fail(LocalTradePackets.ErrorGone);
            return;
        }
        if(answer.Refused||blocked)
        {
            // 主动拒绝只告诉邀请人。接受时发现屏蔽还需结束受邀人的等待。
            if(blocked)await Fail(LocalTradePackets.ErrorUnavailable);
            if(Usable(source))await ReplyAsync(source,LocalPartyWorldPackets.InviteAnswerOpcode,0,
                LocalPartyWorldPackets.PeerRejected(LocalTradePackets.ErrorRefused,LocalTradePackets.Kind),token);
            _log.LogInformation("TradeInviteRefused Source={Source} Target={Target}",source.Actor,target.Actor);
            return;
        }
        if(!TradeAvailable||!Usable(source)){await Fail(LocalTradePackets.ErrorGone);return;}
        if(_trades.ContainsKey(source.Id)||_trades.ContainsKey(target.Id)){await Fail(LocalTradePackets.ErrorBusy);return;}
        if(!TradeInTown(source,target)){await Fail(LocalTradePackets.ErrorUnavailable);return;}
        if(!await RegisterRemoteActorAsync(source,target,token)){await Fail(LocalTradePackets.ErrorGone);return;}
        var trade=new Trade(source,target);
        _trades[source.Id]=trade;_trades[target.Id]=trade;
        RetireTradeInvitesFor(source);RetireTradeInvitesFor(target);
        uint created=target.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Created??0;
        if(!await SendFramesAsync(source,0,[(0,LocalTradePackets.AcceptNoticeOpcode,LocalTradePackets.Accepted(target.Actor,answer.Cookie,1,created))],token))
        {
            _trades.Remove(source.Id);_trades.Remove(target.Id);await Fail(LocalTradePackets.ErrorGone);return;
        }
        await ReplyAsync(target,LocalPartyWorldPackets.InviteAnswerOpcode,sequence,LocalTradePackets.AnswerAccepted(source.Actor,1),token);
        _log.LogInformation("TradeOpened Inviter={Inviter} Acceptor={Acceptor}",source.Actor,target.Actor);
    }

    public async ValueTask<bool> InTradeAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try{return _peers.TryGetValue(session.Id,out var peer)&&_trades.ContainsKey(peer.Id);}
        finally{_gate.Release();}
    }

    /// <summary>C19 中源或目标是交易栏（list 4）的移动。返回 false 表示这不是交易移动、调用方照常处理。</summary>
    public async ValueTask<bool> TradeMoveAsync(GameSession session,EquipmentMoveRequest move,ushort sequence,CancellationToken token)
    {
        bool into=move.DestinationList==LocalTradePackets.TradeList&&move.SourceList==0;
        bool outOf=move.SourceList==LocalTradePackets.TradeList&&move.DestinationList==0;
        if(move.SourceList!=LocalTradePackets.TradeList&&move.DestinationList!=LocalTradePackets.TradeList)return false;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return false;
            async ValueTask Reject(string reason)
            {
                await ReplyAsync(peer,19,sequence,LocalAssetsPackets.MoveRejected(move.SourceList,move.DestinationList),token);
                _log.LogInformation("TradeMoveRejected Actor={Actor} Reason={Reason}",peer.Actor,reason);
            }
            if(!_trades.TryGetValue(peer.Id,out var trade)||trade.Committing||!Usable(peer)||!(into||outOf)){await Reject("NoTrade");return true;}
            int me=trade.SideOf(peer);var other=trade.Side[1-me];
            if(trade.State[me]!=TradeUnlocked){await Reject("Locked");return true;}
            var assets=peer.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null){await Reject("NoAssets");return true;}
            byte[] ack;byte[] notice;
            if(into&&move.SourceSlot==LocalTradePackets.GoldSlot)
            {
                long total=(long)trade.Gold[me]+move.Count;
                if(move.Count==0||total>assets.Gold||total>uint.MaxValue){await Reject("Gold");return true;}
                trade.Gold[me]=(uint)total;
                ack=LocalAssetsPackets.MoveAccepted(0,LocalTradePackets.GoldSlot,move.Count,LocalTradePackets.TradeList,LocalTradePackets.GoldSlot);
                notice=LocalTradePackets.Gold(trade.Gold[me]);
            }
            else if(into)
            {
                var row=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==move.SourceSlot);
                if(row is null||move.SourceInstance!=0&&move.SourceInstance!=row.Template.TemplateId){await Reject("Source");return true;}
                var tradable=LocalTradeRules.Tradable(row,TradePolicy!);
                if(tradable!=LocalTradeError.None){await Reject(tradable.ToString());return true;}
                long offered=trade.Offers[me].Values.Where(o=>o.Slot==row.Slot).Sum(o=>(long)o.Count);
                uint take=row.Template.Kind==LocalItemKind.Stackable?(uint)Math.Min(Math.Max(move.Count,1u),row.Count-offered):1;
                if(offered>=row.Count||take==0||trade.Offers[me].Count>=LocalTradeRules.MaximumItems){await Reject("Count");return true;}
                ushort slot=move.DestinationSlot is >=LocalTradePackets.FirstItemSlot and <=LocalTradePackets.LastItemSlot
                    &&!trade.Offers[me].ContainsKey(move.DestinationSlot)?move.DestinationSlot
                    :(ushort)Enumerable.Range(LocalTradePackets.FirstItemSlot,LocalTradePackets.LastItemSlot-LocalTradePackets.FirstItemSlot+1)
                        .FirstOrDefault(n=>!trade.Offers[me].ContainsKey((ushort)n),0);
                if(slot==0){await Reject("TradeFull");return true;}
                trade.Offers[me][slot]=new(row,take);
                ack=LocalAssetsPackets.MoveAccepted(0,row.Slot,take,LocalTradePackets.TradeList,slot);
                var view=LocalAssetsModule.ItemView(row) with {Slot=slot};
                if(row.Template.Kind==LocalItemKind.Stackable)view=view with {CountOrQuality=take};
                notice=LocalTradePackets.Item(ItemCore.Widen(LocalAssetsPackets.ItemRow(view)));
            }
            else if(move.SourceSlot==LocalTradePackets.GoldSlot)
            {
                if(trade.Gold[me]==0){await Reject("NoGold");return true;}
                ack=LocalAssetsPackets.MoveAccepted(LocalTradePackets.TradeList,LocalTradePackets.GoldSlot,trade.Gold[me],0,LocalTradePackets.GoldSlot);
                trade.Gold[me]=0;notice=LocalTradePackets.Gold(0);
            }
            else
            {
                if(!trade.Offers[me].Remove(move.SourceSlot,out var offer)){await Reject("EmptyTradeSlot");return true;}
                ack=LocalAssetsPackets.MoveAccepted(LocalTradePackets.TradeList,move.SourceSlot,offer.Count,0,offer.Slot);
                notice=LocalTradePackets.Cleared(move.SourceSlot);
            }
            await ReplyAsync(peer,19,sequence,ack,token);
            await SendFramesAsync(other,0,[(0,LocalTradePackets.ItemNoticeOpcode,notice)],token);
            // 交易栏一变，双方的锁定都作废（台服 regist_item/remove_item 同样清零两侧状态）。
            if(trade.State[1-me]!=TradeUnlocked)
            {
                trade.State[0]=trade.State[1]=TradeUnlocked;
                await BroadcastTradeStateAsync(trade,token);
            }
            return true;
        }
        finally{_gate.Release();}
    }

    /// <summary>C24 交易状态。</summary>
    public async ValueTask TradeStateAsync(GameSession session,byte state,ushort sequence,CancellationToken token)
    {
        Trade? commit=null;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer))return;
            async ValueTask Reply(byte[] body)=>await ReplyAsync(peer,LocalTradePackets.StateOpcode,sequence,body,token);
            if(!_trades.TryGetValue(peer.Id,out var trade)){await Reply(LocalTradePackets.StateRejected(0x11));return;}
            if(trade.Committing){await Reply(LocalTradePackets.StateRejected(LocalTradePackets.StateErrorBadState));return;}
            int me=trade.SideOf(peer);
            switch(state)
            {
                case TradeCancel:
                    await Reply(LocalTradePackets.StateAccepted());
                    await CancelTradeCoreAsync(trade,"Client",token);
                    return;
                case TradeUnlocked:
                case TradeUnlockBoth:
                    if(state==TradeUnlockBoth)trade.State[0]=trade.State[1]=TradeUnlocked;else trade.State[me]=TradeUnlocked;
                    // 一侧解锁后，对方已按下的“交易”退回准备。
                    if(trade.State[1-me]==TradeConfirmed)trade.State[1-me]=TradeReady;
                    await Reply(LocalTradePackets.StateAccepted());
                    await BroadcastTradeStateAsync(trade,token);
                    return;
                case TradeReady:
                    // 重复按下视为已准备，不能当成最终确认。
                    if(trade.State[me]!=TradeUnlocked){await Reply(LocalTradePackets.StateAccepted());return;}
                    if(TradeDryRun(trade) is {} failure)
                    {
                        await Reply(LocalTradePackets.StateRejected(failure.Error));
                        _log.LogInformation("TradeLockRejected Actor={Actor} Error={Error} Reason={Reason}",peer.Actor,failure.Error,failure.Reason);
                        return;
                    }
                    trade.State[me]=TradeReady;
                    await Reply(LocalTradePackets.StateAccepted());
                    await BroadcastTradeStateAsync(trade,token);
                    // 双方都准备好才揭示对方物品并点亮“交易”按钮。
                    if(trade.State[1-me]!=TradeUnlocked)
                        foreach(var side in trade.Side.Where(p=>!p.Closed))
                            await SendFramesAsync(side,0,[(0,LocalTradePackets.RevealNoticeOpcode,Array.Empty<byte>())],token);
                    return;
                case TradeConfirmed:
                case TradeFinalConfirm:
                    if(trade.State[0]==TradeUnlocked||trade.State[1]==TradeUnlocked)
                    {await Reply(LocalTradePackets.StateRejected(LocalTradePackets.StateErrorBadState));return;}
                    trade.State[me]=TradeConfirmed;
                    await Reply(LocalTradePackets.StateAccepted());
                    if(trade.State[1-me]!=TradeConfirmed){await BroadcastTradeStateAsync(trade,token);return;}
                    trade.Committing=true;commit=trade;
                    break;
                default:
                    await Reply(LocalTradePackets.StateRejected(LocalTradePackets.StateErrorFailed));
                    return;
            }
        }
        finally{_gate.Release();}
        if(commit is not null)await CommitTradeAsync(commit,token);
    }

    // 锁定前用两侧当前快照试算一次，提前给出“对方背包放不下/负重不足”等错误。调用方持有 _gate。
    private (ushort Error,string Reason)? TradeDryRun(Trade trade)
    {
        var a=trade.Side[0].Session.Snapshot;var b=trade.Side[1].Session.Snapshot;
        if(a.Get<LocalAccountSnapshot>() is not {} accountA||a.Get<LocalAssetsSnapshot>() is not {} assetsA
            ||b.Get<LocalAccountSnapshot>() is not {} accountB||b.Get<LocalAssetsSnapshot>() is not {} assetsB)return (LocalTradePackets.StateErrorFailed,"Snapshot is missing");
        try
        {
            LocalTradeRules.Plan(accountA,Align(accountA,assetsA),trade.Offer(0),accountB,Align(accountB,assetsB),trade.Offer(1),TradePolicy!,Guid.NewGuid);
            return null;
        }
        catch(LocalTradeRejectedException ex)
        {
            return (ex.Error is LocalTradeError.ReceiverFull or LocalTradeError.ReceiverWeight or LocalTradeError.ReceiverGoldLimit
                ?LocalTradePackets.StateErrorBagFull:LocalTradePackets.StateErrorFailed,$"{ex.Error}: {ex.Message}");
        }
        catch(Exception ex) when(ex is InvalidDataException or LocalEntryLeaseException or OverflowException)
        {return (LocalTradePackets.StateErrorFailed,$"{ex.GetType().Name}: {ex.Message}");}
        // 走路保存坐标只推进角色修订号，不改背包，所以把快照对齐到当前修订号；成交时会重读并与库核对。
        static LocalAssetsSnapshot Align(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
            =>account.Selected is {} character&&character.Id==assets.CharacterId?assets with {Revision=character.Revision}:assets;
    }

    // 不持有 _gate：两侧会话停住 → 单事务互换 → 发布 → 回到 _gate 内收尾。
    private async ValueTask CommitTradeAsync(Trade trade,CancellationToken token)
    {
        var a=trade.Side[0];var b=trade.Side[1];
        var offerA=trade.Offer(0);var offerB=trade.Offer(1);
        var job=new LocalTradeCommit();
        // 停住命令不随某个连接的收包取消；会话退役时由会话自身取消。
        var parkA=a.Session.SubmitAsync(new LocalTradeParkCommand(job,0),CancellationToken.None);
        var parkB=b.Session.SubmitAsync(new LocalTradeParkCommand(job,1),CancellationToken.None);
        bool committed=false;string reason="Parked";
        var placed=new (ushort TradeSlot,ushort BagSlot)[][]{[],[]};
        try
        {
            var parked=await job.WaitParkedAsync(TimeSpan.FromSeconds(5));
            if(parked[0] is {} pa&&parked[1] is {} pb)
            {
                try
                {
                    var (ra,rb)=await TradeStore!.CommitTradeAsync(new(pa.Account,pa.Assets,offerA),new(pb.Account,pb.Assets,offerB),CancellationToken.None);
                    placed=[LocalTradeRules.Placed(pa.Assets,ra.Assets,trade.Offers[1]),LocalTradeRules.Placed(pb.Assets,rb.Assets,trade.Offers[0])];
                    job.Complete(ra,rb);committed=true;
                }
                catch(LocalTradeRejectedException ex){reason=ex.Error.ToString();}
                catch(Exception ex) when(ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException or OverflowException)
                {reason=ex.GetType().Name;_log.LogWarning(ex,"TradeCommitFailed Inviter={A} Acceptor={B}",a.Actor,b.Actor);}
            }
        }
        finally{if(!committed)job.Abort();}
        LocalTradeOutcome? outcomeA=null,outcomeB=null;
        try{outcomeA=(await parkA).Outcome as LocalTradeOutcome;}catch(Exception ex) when(ex is OperationCanceledException or TimeoutException){}
        try{outcomeB=(await parkB).Outcome as LocalTradeOutcome;}catch(Exception ex) when(ex is OperationCanceledException or TimeoutException){}
        // 收尾不随请求取消：交易登记必须清掉，否则两人会一直处于“交易中”。
        token=CancellationToken.None;
        await _gate.WaitAsync(token);
        try
        {
            if(_trades.TryGetValue(a.Id,out var ta)&&ta==trade)_trades.Remove(a.Id);
            if(_trades.TryGetValue(b.Id,out var tb)&&tb==trade)_trades.Remove(b.Id);
            foreach(var (peer,outcome) in new[]{(a,outcomeA),(b,outcomeB)})
            {
                if(peer.Closed)continue;
                var assets=outcome?.Assets??peer.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var frames=new List<(byte,ushort,byte[])>{committed
                    ?((byte)0,LocalTradePackets.FinishNoticeOpcode,LocalTradePackets.Finished(placed[peer==a?0:1]))
                    :((byte)0,LocalTradePackets.CancelNoticeOpcode,LocalTradePackets.Closed())};
                // 收到的物品由 0/18 展示，不再发文字。
                if(committed)LocalItemGainNoticeModule.Settle(peer.Session);
                if(assets is not null)frames.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                await SendFramesAsync(peer,0,frames,token);
            }
            if(committed)_log.LogInformation("TradeCommitted Inviter={A} Acceptor={B} GoldA={GoldA} GoldB={GoldB} ItemsA={ItemsA} ItemsB={ItemsB}",
                a.Actor,b.Actor,offerA.Gold,offerB.Gold,offerA.Items.Length,offerB.Items.Length);
            else _log.LogInformation("TradeCommitAborted Inviter={A} Acceptor={B} Reason={Reason}",a.Actor,b.Actor,reason);
        }
        finally{_gate.Release();}
    }

    private async ValueTask BroadcastTradeStateAsync(Trade trade,CancellationToken token)
    {
        var frames=trade.Side.Select((p,i)=>((byte)0,LocalTradePackets.StateNoticeOpcode,
            LocalTradePackets.State(p.Actor,trade.State[i]))).ToArray();
        foreach(var peer in trade.Side.Where(p=>!p.Closed))await SendFramesAsync(peer,0,frames,token);
    }

    /// <summary>结束交易：两侧发 0/16 并用 0/13 刷新背包（交易栏只是虚拟占位，背包本就没动）。调用方持有 _gate。</summary>
    private async ValueTask CancelTradeCoreAsync(Trade trade,string reason,CancellationToken token)
    {
        if(trade.Committing)return;
        foreach(var peer in trade.Side)
            if(_trades.TryGetValue(peer.Id,out var current)&&current==trade)_trades.Remove(peer.Id);
        foreach(var peer in trade.Side.Where(p=>!p.Closed&&p.Actor!=0))
        {
            var frames=new List<(byte,ushort,byte[])>{(0,LocalTradePackets.CancelNoticeOpcode,LocalTradePackets.Closed())};
            if(peer.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
            {
                try{frames.Add((0,13,LocalAssetsModule.BagPacket(assets)));}catch(ProtocolException){}
            }
            await SendFramesAsync(peer,0,frames,token);
        }
        _log.LogInformation("TradeCancelled Inviter={A} Acceptor={B} Reason={Reason}",trade.Side[0].Actor,trade.Side[1].Actor,reason);
    }
    private async ValueTask CancelTradeForAsync(Peer peer,string reason,CancellationToken token)
    {
        RetireTradeInvitesFor(peer);
        if(_trades.TryGetValue(peer.Id,out var trade))await CancelTradeCoreAsync(trade,reason,token);
    }
    private void ExpireTradeInvites()
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        foreach(var key in _tradeInvites.Where(r=>System.Diagnostics.Stopwatch.GetElapsedTime(r.Value.Created,now)>TimeSpan.FromSeconds(_options.InvitationSeconds)).Select(r=>r.Key).ToArray())
            _tradeInvites.Remove(key);
    }
    private void RetireTradeInvitesFor(Peer peer)
    {
        foreach(var key in _tradeInvites.Keys.Where(k=>k.Source==peer.Id||k.Target==peer.Id).ToArray())_tradeInvites.Remove(key);
    }
}

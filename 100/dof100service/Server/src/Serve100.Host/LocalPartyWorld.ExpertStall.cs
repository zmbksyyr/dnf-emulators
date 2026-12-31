using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>副职业摊位服务需要的计算与存储。</summary>
public sealed record LocalExpertServices(LocalExpertJobPlanner Planner,ILocalExpertServiceStore Store);
/// <summary>一次摊位服务的结果；Error 非 0 表示没有成交。</summary>
public sealed record LocalExpertServiceReply(LocalExpertResult? Result,LocalAssetsSnapshot? Assets,LocalCharacter? Owner,ushort Error=0,string? Reason=null);

/// <summary>
/// 分解师和附魔师的城镇摊位。摊位只存在于在线世界：换区、进副本、切角、断线、放弃副职业或机器耐久用完就收摊。
/// 客人使用时两侧会话各自停住，费用、材料、耐久和经验在同一事务里写入。
/// </summary>
public sealed partial class LocalPartyWorld
{
    private sealed class ExpertStall(ushort owner,LocalExpertStallRequest request)
    {
        public ushort Owner {get;}=owner;
        public LocalExpertStallRequest Request {get;}=request;
        public byte[] Shown {get;set;}=[];
    }
    public LocalExpertServices? ExpertServices {get;init;}

    private static byte StallKind(byte job)=>job==1?LocalExpertJobPackets.EnchantStall:LocalExpertJobPackets.DisassemblyStall;
    private static LocalCharacter? CharacterOf(Peer peer)
        =>peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} c&&c.Id==peer.Actor?c:null;
    // 副职业已换或耐久用完时返回空，调用方据此收摊或不显示。
    private LocalExpertStallView? StallView(Peer peer)
    {
        if(peer.Stall is not {} stall||ExpertServices is not {} services||CharacterOf(peer) is not {} character)return null;
        var state=LocalExpertJobRules.State(character.Gameplay);
        if(state.Job is not (1 or 3)||StallKind(state.Job)!=stall.Request.Kind||state.Endurance<1)return null;
        var table=services.Planner.Catalog.Table(state.Job);
        return new(stall.Request.Kind,peer.Actor,checked((byte)LocalExpertJobRules.Grade(state,character.Level,table)),peer.Town,peer.Area,
            stall.Request.X,stall.Request.Y,stall.Request.Fee,LocalExpertJobRules.CardGrades(state,character.Level,table));
    }
    // 摊主自己和已经看见摊主的玩家。
    private async ValueTask BroadcastStallAsync(Peer peer,ushort opcode,byte[] body,CancellationToken token)
    {
        foreach(var target in _peers.Values.Where(p=>!p.Closed&&(p==peer||p.Known.TryGetValue(peer.Id,out var known)&&known.Placed)).ToArray())
            await SendFramesAsync(target,0,[(0,opcode,body)],token);
    }
    private async ValueTask CloseStallCoreAsync(Peer peer,CancellationToken token)
    {
        if(peer.Stall is null)return;
        peer.Stall=null;
        await BroadcastStallAsync(peer,LocalExpertJobPackets.StallRemoveOpcode,LocalExpertJobPackets.StallRemoved(peer.Actor),token);
        _log.LogInformation("ExpertStallClosed Actor={Actor}",peer.Actor);
    }
    private async ValueTask LeaveStallsAsync(Peer peer,CancellationToken token)
    {
        peer.VisitedStall=null;
        await CloseStallCoreAsync(peer,token);
    }

    /// <summary>C590。返回拒绝原因，成功为空。</summary>
    public async ValueTask<string?> OpenStallAsync(GameSession session,LocalExpertStallRequest request,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(ExpertServices is not {} services||!_peers.TryGetValue(session.Id,out var peer)||!Usable(peer)||peer.Dungeon is not null)return "这里不能摆摊。";
            if(peer.Stall is not null)return "摊位已经打开。";
            if(_trades.ContainsKey(peer.Id))return "交易中不能摆摊。";
            byte job=request.Kind==LocalExpertJobPackets.EnchantStall?(byte)1:(byte)3;
            if(CharacterOf(peer) is not {} character||LocalExpertJobRules.State(character.Gameplay) is not {} state||state.Job!=job)return "当前副职业不能摆这种摊位。";
            if(state.Endurance<1)return "机器耐久不足，请先维修。";
            uint limit=services.Planner.Catalog.Table(job).StallCharge;
            if(request.Fee>limit)return $"摊位费用不能超过 {limit} 金币。";
            peer.Stall=new(peer.Actor,request);peer.VisitedStall=null;
            peer.Stall.Shown=LocalExpertJobPackets.StallShown(StallView(peer)!,request.PlacementToken);
            await ReplyAsync(peer,LocalExpertJobPackets.StallOpenOpcode,sequence,LocalExpertJobPackets.StallOpened(),token);
            await BroadcastStallAsync(peer,LocalExpertJobPackets.StallNoticeOpcode,peer.Stall.Shown,token);
            _log.LogInformation("ExpertStallOpened Actor={Actor} Kind={Kind} Fee={Fee} Town={Town}/{Area}",peer.Actor,request.Kind,request.Fee,peer.Town,peer.Area);
            return null;
        }
        finally{_gate.Release();}
    }

    /// <summary>C591。返回拒绝原因，成功为空。</summary>
    public async ValueTask<string?> VisitStallAsync(GameSession session,ushort actor,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!Usable(peer))return "这里不能使用摊位。";
            peer.VisitedStall=null;
            var owner=FindActor(actor);
            if(owner is null||owner!=peer&&!SameScene(peer,owner)||StallView(owner) is not {} view)return "摊位已经关闭。";
            if(owner!=peer&&peer.Stall is not null)return "请先收起自己的摊位。";
            peer.VisitedStall=owner.Stall;
            await ReplyAsync(peer,LocalExpertJobPackets.StallVisitOpcode,sequence,LocalExpertJobPackets.StallVisited(view,owner==peer,
                (uint)LocalExpertJobRules.State(CharacterOf(owner)!.Gameplay).Endurance),token);
            return null;
        }
        finally{_gate.Release();}
    }

    /// <summary>C592。没有回包；没开摊时也回撤摊通知，让客户端清掉自己的残留摊位。</summary>
    public async ValueTask CloseStallAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Actor==0)return;
            peer.VisitedStall=null;
            if(peer.Stall is not null)await CloseStallCoreAsync(peer,token);
            else await SendFramesAsync(peer,0,[(0,LocalExpertJobPackets.StallRemoveOpcode,LocalExpertJobPackets.StallRemoved(peer.Actor))],token);
        }
        finally{_gate.Release();}
    }

    /// <summary>摊主自己的副职业变化后：耐久用完或职业已放弃就收摊，等级或可用卡片变化就刷新显示。</summary>
    public async ValueTask RefreshStallAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try{if(_peers.TryGetValue(session.Id,out var peer))await RefreshStallCoreAsync(peer,token);}
        finally{_gate.Release();}
    }
    private async ValueTask RefreshStallCoreAsync(Peer peer,CancellationToken token)
    {
        if(peer.Stall is not {} stall)return;
        if(StallView(peer) is not {} view){await CloseStallCoreAsync(peer,token);return;}
        byte[] shown=LocalExpertJobPackets.StallShown(view,stall.Request.PlacementToken);
        if(shown.AsSpan().SequenceEqual(stall.Shown))return;
        stall.Shown=shown;
        await BroadcastStallAsync(peer,LocalExpertJobPackets.StallUpdateOpcode,LocalExpertJobPackets.StallUpdated(view),token);
    }

    /// <summary>客人用摊主的机器分解或附魔。摊主的背包、副职业与外观刷新在这里发送，客人的回包由调用方发送。</summary>
    public async ValueTask<LocalExpertServiceReply> UseStallAsync(GameSession session,LocalExpertCommand request,CancellationToken token)
    {
        static LocalExpertServiceReply Fail(string reason,ushort error=20)=>new(null,null,null,error,reason);
        Peer customer,owner;ExpertStall stall;
        await _gate.WaitAsync(token);
        try
        {
            if(ExpertServices is null||!_peers.TryGetValue(session.Id,out var me)||!Usable(me)||me.Dungeon is not null)return Fail("这里不能使用摊位。");
            if(FindActor(request.Owner) is not {Stall:{} open} seller||seller==me||!ReferenceEquals(me.VisitedStall,open)
                ||!SameScene(me,seller)||StallView(seller) is null)return Fail("摊位已经关闭。");
            // 双方都不能同时在交易或经营，否则两笔停住会互相等待。
            if(me.Stall is not null)return Fail("请先收起自己的摊位。");
            if(_trades.ContainsKey(me.Id)||_trades.ContainsKey(seller.Id))return Fail("交易中不能使用摊位。");
            customer=me;owner=seller;stall=open;
        }
        finally{_gate.Release();}

        var job=new LocalTradeCommit();
        var parkCustomer=customer.Session.SubmitAsync(new LocalTradeParkCommand(job,0),CancellationToken.None);
        var parkOwner=owner.Session.SubmitAsync(new LocalTradeParkCommand(job,1),CancellationToken.None);
        LocalExpertServicePlan? plan=null;bool committed=false;
        var failure=Fail("摊主正忙，请稍后再试。");
        try
        {
            var parked=await job.WaitParkedAsync(TimeSpan.FromSeconds(5));
            if(parked[0] is {} a&&parked[1] is {} b)
            {
                try
                {
                    // 等待期间摊主可能已经收摊。
                    if(!ReferenceEquals(owner.Stall,stall))failure=Fail("摊位已经关闭。");
                    else
                    {
                        plan=ExpertServices.Planner.PlanService(a.Account,a.Assets,b.Account,b.Assets,request,stall.Request.Fee);
                        var saved=await ExpertServices.Store.CommitExpertServiceAsync(plan,CancellationToken.None);
                        job.Complete(saved.Customer,saved.Owner);committed=true;
                    }
                }
                catch(LocalExpertException ex){failure=Fail(ex.Message,ex.Code);}
                catch(Exception ex) when(ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException or OverflowException)
                {
                    failure=Fail(ex is InvalidDataException?ex.Message:"保存失败，请稍后再试。");
                    _log.LogWarning(ex,"ExpertServiceFailed Customer={Customer} Owner={Owner}",customer.Actor,owner.Actor);
                }
            }
        }
        finally{if(!committed)job.Abort();}
        LocalTradeOutcome? mine=null,theirs=null;
        try{mine=(await parkCustomer).Outcome as LocalTradeOutcome;}catch(Exception ex) when(ex is OperationCanceledException or TimeoutException){}
        try{theirs=(await parkOwner).Outcome as LocalTradeOutcome;}catch(Exception ex) when(ex is OperationCanceledException or TimeoutException){}
        if(!committed||plan is null)return failure;
        _log.LogInformation("ExpertServiceCommitted Customer={Customer} Owner={Owner} Action={Action} Fee={Fee} Success={Success}",
            customer.Actor,owner.Actor,request.Action,stall.Request.Fee,plan.Result.Succeeded);
        // 已经成交，后续通知不随客人的请求取消。
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if(!owner.Closed&&theirs is {Assets:{} assets,Account.Selected:{} character})
            {
                var frames=new List<(byte,ushort,byte[])>{(0,13,LocalAssetsModule.BagPacket(assets)),
                    (0,LocalExpertJobPackets.DetailsOpcode,LocalExpertJobModule.Details(ExpertServices.Planner.Catalog,character))};
                if(owner.Context is {} context)frames.Add((0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(character))));
                await SendFramesAsync(owner,0,frames,CancellationToken.None);
                await RefreshStallCoreAsync(owner,CancellationToken.None);
            }
        }
        finally{_gate.Release();}
        return new(plan.Result,mine?.Assets??plan.Customer.After,plan.Owner.Character);
    }
}

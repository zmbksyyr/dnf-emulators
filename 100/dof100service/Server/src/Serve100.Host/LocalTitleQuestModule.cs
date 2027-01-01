using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using P=Serve100.Protocol.LocalTitleQuestPackets;

namespace Serve100.Host;

public sealed class LocalTitleQuestModule(Func<ImmutableArray<LocalTitleRule>> load,TimeProvider? time=null,LocalPartyWorld? world=null):IFrameHandler
{
    private readonly Lazy<FrozenDictionary<uint,LocalTitleRule>> _rules=new(()=>load().ToFrozenDictionary(r=>r.Quest));

    private readonly TimeProvider _clock=time??TimeProvider.System;
    private sealed record TownStay(ushort Character,long Epoch,int Channel,long Start);
    private readonly ConditionalWeakTable<GameSession,TownStay> _stays=new();

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Observe(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Observer(route.Value,this)):route;
    }

    private sealed class Observer(IFrameHandler inner,LocalTitleQuestModule titles):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot;
            var result=packet is {Class:1,Opcode:33,Body.Length:>=4}
                &&titles._rules.Value.TryGetValue(BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(2)),out var rule)
                &&(!rule.CounterBosses.IsDefaultOrEmpty||!rule.EventActors.IsDefaultOrEmpty)
                ?await titles.CounterAsync(rule,packet,context,token)
                :await inner.HandleAsync(packet,context,token);
            await titles.AfterAsync(before,packet,context,token);
            return result;
        }
    }

    private async ValueTask<RouteResult> CounterAsync(LocalTitleRule rule,WirePacket packet,RouteContext context,CancellationToken token)
    {
        var dto=LocalQuestsPackets.ReadTrigger(packet.Body);
        var result=LocalGameplayStatus.Rejected;
        byte[] reply=LocalQuestsPackets.Rejected(7);
        if(dto is {Trigger:0,Increment:0}&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} hero
            &&!ImportedCell(context.Session,hero,rule.Category,rule.Slot))
        {
            var command=new LocalTitleQuestCommand(rule,1,packet.Sequence){CounterEvent=true};
            var effect=await context.Session.SubmitAsync(command,token);
            if(effect.Outcome is not LocalTitleQuestOutcome outcome||outcome.Result==LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Title counter lost its owner");
            result=outcome.Result;
            if(result is LocalGameplayStatus.Progressed or LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged)
                reply=LocalQuestsPackets.Triggered(dto.Id,LocalTitleQuestRules.Remaining(outcome.Account.Selected!,rule));
        }
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,reply),token);
        return new("LocalTitleCounter"+result);
    }

    // 计时依附当前连接，切角色、进副本、换频道均丢弃。用单调时钟，正常心跳也会检查到期。
    private bool TownDue(RouteContext context,SessionSnapshot state,LocalAccountSnapshot account,LocalCharacter hero)
    {
        if(account.Phase!=LocalEntryPhase.TownReady||state.Get<LocalDungeonState>()?.Current(account)==true
            ||state.Get<LocalArcadeState>() is {Closed:false} room&&room.BelongsTo(account)
            ||context.ChannelId is LocalChannelCatalog.FreeDuelId or LocalChannelCatalog.RankedDuelId
            ||!_rules.Value.TryGetValue(6595,out var rule)||rule.Disabled||hero.Level<rule.MinimumLevel
            ||rule.Data is not [1,-1,>0 and var ms,-1]||LocalTitleQuestRules.Remaining(hero,rule)==0)
        {
            _stays.Remove(context.Session);
            return false;
        }
        if(!_stays.TryGetValue(context.Session,out var stay)||stay.Character!=hero.Id
            ||stay.Epoch!=account.Epoch||stay.Channel!=context.ChannelId)
        {
            _stays.AddOrUpdate(context.Session,new(hero.Id,account.Epoch,context.ChannelId,_clock.GetTimestamp()));
            return false;
        }
        return _clock.GetElapsedTime(stay.Start)>=TimeSpan.FromMilliseconds(ms);
    }

    internal static async ValueTask ReviewAsync(RouteContext context,LocalCharacter hero,bool inventory,bool due,CancellationToken token)
    {
        var review=await context.Session.SubmitAsync(new LocalTitleReviewCommand(hero.Id,hero.Revision,inventory,due),token);
        if(review.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.LeaseLost})
            throw new ProtocolException("Title review owner retired");
        if(review.Outcome is LocalTitleQuestOutcome {Result:LocalGameplayStatus.PersistenceFailure})
            await context.RecordResultAsync("LocalTitleReviewPersistenceFailure",null);
    }

    private async ValueTask AfterAsync(SessionSnapshot before,WirePacket packet,RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        var state=session.Snapshot;
        if(state.Get<LocalAccountSnapshot>() is not {Selected:{Gameplay.Initialized:true} hero} account
            ||!LocalEntryRules.Owns(account,session.Id))
        {
            _stays.Remove(session);
            return;
        }
        var previous=before.Get<LocalAccountSnapshot>();
        var old=previous?.Selected;
        bool due=TownDue(context,state,account,hero);
        if(account.Phase!=LocalEntryPhase.TownReady)return;
        bool entering=previous?.Phase!=LocalEntryPhase.TownReady||old?.Id!=hero.Id||previous.Epoch!=account.Epoch;
        var assets=state.Get<LocalAssetsSnapshot>();
        var prior=before.Get<LocalAssetsSnapshot>();
        bool inventory=entering||old!.Level!=hero.Level||old.Gameplay.SpecialAssets.Items!=hero.Gameplay.SpecialAssets.Items
            ||assets!=null&&assets.Current(account)&&(prior==null||prior.Items!=assets.Items||prior.Weapons!=assets.Weapons);
        if(inventory||due||hero.Gameplay.PendingTitleSections is {Count:>0}&&LocalMailboxRules.ActiveCount(hero.Gameplay.Mailbox)<100)
        {
            await ReviewAsync(context,hero,inventory,due,token);
            if(session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} updated||updated.Id!=hero.Id)return;
            hero=updated;
        }
        // 团员的进度可能由另一会话的结算提交，下一次心跳也要看到这种变更。
        if(!entering&&_imports.TryGetValue(session,out var shown)&&shown.Character==hero.Id
            &&shown.LastProgress!=old!.Gameplay.TitleQuestRemaining)
            old=old with {Gameplay=old.Gameplay with {TitleQuestRemaining=shown.LastProgress}};
        // 首次进城和同连接重选已有完整称号簿推送。技能扣晶在下次称号刷新中展示。
        if(entering||ReferenceEquals(old,hero)||old!.Gameplay.TitleQuestRemaining==hero.Gameplay.TitleQuestRemaining
            &&old.Gameplay.Quests.Cleared==hero.Gameplay.Quests.Cleared&&old.Level==hero.Level
            &&old.Gameplay.Progression.GrowType==hero.Gameplay.Progression.GrowType)return;
        var changed=new SortedSet<int>();
        var book=Book(session,hero);
        foreach(var rule in _rules.Value.Values)
        {
            ushort remaining=LocalTitleQuestRules.Remaining(hero,rule);
            if(rule.Quest==6532&&remaining>0||remaining==LocalTitleQuestRules.Remaining(old,rule)||Owned(book,rule))continue;
            changed.Add(rule.Category);
        }
        book.LastProgress=hero.Gameplay.TitleQuestRemaining;
        if(changed.Count==0)return;
        ValueTask Push(ushort op,int? category=null)=>context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient,0,op,packet.Sequence,Project(session,hero,category)),token);
        foreach(int category in changed)await Push(P.Category,category);
        await Push(P.List);
    }

    // 迁移档已有的称号也必须保留，否则刷新整页时会被新记录覆盖。
    private sealed record Imported(ushort Character,Dictionary<(int Category,ushort Slot),byte[]> Rows)
    {
        public ImmutableDictionary<uint,ushort>? LastProgress {get;set;}
    }
    private readonly ConditionalWeakTable<GameSession,Imported> _imports=new();
    private Imported Book(GameSession session,LocalCharacter character)
    {
        if(_imports.TryGetValue(session,out var existing)&&existing.Character==character.Id)return existing;
        var book=new Imported(character.Id,[]){LastProgress=character.Gameplay.TitleQuestRemaining};
        foreach(var page in LocalTitleBookPackets.Build(character.Id))
        {
            int category=BinaryPrimitives.ReadInt32LittleEndian(page.AsSpan(3));
            for(int pos=11;pos<page.Length;pos+=22)
            {
                var row=page.AsSpan(pos,22);
                book.Rows[(category,BinaryPrimitives.ReadUInt16LittleEndian(row))]=row.ToArray();
            }
        }
        _imports.AddOrUpdate(session,book);
        return book;
    }

    private static bool Owned(Imported book,LocalTitleRule rule)
        =>book.Rows.TryGetValue((rule.Category,rule.Slot),out var row)&&BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==rule.Item;

    public bool ImportedCell(GameSession session,LocalCharacter character,int category,ushort cell)
        =>Book(session,character).Rows.ContainsKey((category,cell));

    public ImmutableHashSet<uint> ImportedQuests(GameSession session,LocalCharacter hero)
    {
        var book=Book(session,hero);
        return _rules.Value.Values.Where(r=>Owned(book,r)).Select(r=>r.Quest).ToImmutableHashSet();
    }

    public byte[] Project(GameSession session,LocalCharacter character,int? category=null)
    {
        var book=Book(session,character);
        if(category is null)
        {
            book.LastProgress=character.Gameplay.TitleQuestRemaining;
            return P.Progress(id=>_rules.Value.TryGetValue(id,out var rule)
                ?Owned(book,rule)?(ushort)0:LocalTitleQuestRules.Remaining(character,rule):null);
        }
        var entries=new SortedDictionary<ushort,byte[]>();
        foreach(var (key,row) in book.Rows)
            if(key.Category==category)entries[key.Slot]=row;
        foreach(var (key,item) in character.Gameplay.StoredTitles)
            if(key/256==category)
            {
                var cell=(ushort)(key%256);
                entries.TryAdd(cell,P.Physical(cell,LocalAssetsModule.ItemView(item),item.Attributes.ExpiresAt));
            }
        foreach(var rule in _rules.Value.Values)
            if(rule.Category==category&&!entries.ContainsKey(rule.Slot)&&LocalTitleQuestRules.OnShelf(character,rule))
                entries.Add(rule.Slot,P.Entry(rule.Slot,rule.Item));
        return P.Book(category.Value,entries);
    }

    internal ValueTask RefreshTitleAsync(RouteContext context,LocalCharacter hero,ushort sequence,CancellationToken token,
        bool worn=false,bool replay=false)
        =>LocalActorProjection.TitleAsync(context,hero,sequence,replay?null:world,worn,token);

    private async ValueTask<RouteResult> CloneAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        uint id;
        try{id=P.ReadClone(packet.Body);}
        catch(ProtocolException ex)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,P.Clone,packet.Sequence,P.CloneResult(null)),token);
            return new("LocalCloneTitleRejected",ex.Message);
        }
        async ValueTask<RouteResult> Reply(uint? item,string status)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,P.Clone,packet.Sequence,P.CloneResult(item)),token);
            return new("LocalCloneTitle"+status,$"item={id}");
        }
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} hero)
            return await Reply(null,"Rejected");
        var imported=id==0?ImmutableDictionary<int,uint>.Empty:Book(context.Session,hero).Rows
            .Where(p=>p.Key.Slot<256).ToImmutableDictionary(p=>p.Key.Category*256+p.Key.Slot,
                p=>BinaryPrimitives.ReadUInt32LittleEndian(p.Value.AsSpan(2)));
        var effect=await context.Session.SubmitAsync(new LocalCloneTitleCommand(hero.Id,hero.Revision,id,imported),token);
        var outcome=effect.Outcome as LocalTitleQuestOutcome??throw new ProtocolException("Missing clone title outcome");
        if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Clone title owner retired");
        // 先更新装备详情和城镇可见对象，再让本人的动画回调刷新显示。
        if(outcome.Result==LocalGameplayStatus.Completed)
            await RefreshTitleAsync(context,outcome.Account.Selected!,packet.Sequence,token);
        return await Reply(outcome.Result is LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged?id:null,outcome.Status);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(packet.Opcode==P.Clone)return await CloneAsync(packet,context,token);
        if(packet.Body.Length!=8)return new("NativeTitleQuestMalformed");
        var (id,count)=P.Read(packet.Body);
        ValueTask Send(byte cls,ushort op,byte[] body)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
        if(_rules.Value.TryGetValue(id,out var rule)&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} selected)
        {
            var book=Book(context.Session,selected);
            bool imported=Owned(book,rule);
            if(!imported&&book.Rows.ContainsKey((rule.Category,rule.Slot)))
            {
                await Send(1,P.Report,P.Result(id,null));
                return new("LocalTitleQuestRejected",$"quest={id}");
            }
            var report=new LocalTitleQuestCommand(rule,count,packet.Sequence){ImportedFor=imported?selected.Id:null};
            var result=await context.Session.SubmitAsync(report,token);
            var outcome=result.Outcome as LocalTitleQuestOutcome??throw new ProtocolException("Missing title quest outcome");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Title quest owner retired");
            if(outcome.Result is LocalGameplayStatus.Progressed or LocalGameplayStatus.Completed or LocalGameplayStatus.Unchanged)
            {
                var character=outcome.Account.Selected!;
                ushort remaining=imported?(ushort)0:LocalTitleQuestRules.Remaining(character,rule);
                await Send(1,P.Report,P.Result(id,remaining));
                await Send(0,P.Category,Project(context.Session,character,rule.Category));
                await Send(0,P.List,Project(context.Session,character));
                return new("LocalTitleQuest"+outcome.Result,$"quest={id} remaining={remaining}");
            }
            if(outcome.Result==LocalGameplayStatus.PersistenceFailure)
            {
                await Send(1,P.Report,P.Result(id,null));
                return new("LocalTitleQuestPersistenceFailure",$"quest={id}");
            }
        }
        await Send(1,P.Report,P.Result(id,null));
        return new("LocalTitleQuestRejected",$"quest={id}");
    }
}

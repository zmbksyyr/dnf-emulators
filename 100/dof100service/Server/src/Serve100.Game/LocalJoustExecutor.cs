using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalJoustStore:ILocalAssetsStore
{
    Task<LocalJoustState> ReadJoustAsync(LocalAccountSnapshot account,CancellationToken token);
    Task SaveJoustAsync(LocalAccountSnapshot account,LocalJoustState state,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareJoustAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,LocalJoustState state,bool wager,CancellationToken token);
}

public sealed record LocalJoustCommand(ushort Op,LocalJoustWager? Wager=null):SessionCommand;
public sealed record LocalJoustFireworkCommand(ushort Slot):SessionCommand;
public sealed record LocalJoustFireworkTimer(ushort Actor,long Epoch,long Ready):IModuleState;
public sealed record LocalJoustFireworkOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalJoustFireworkTimer? Timer=null,bool Awarded=false,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account==null?[]:[Account,Assets!,Timer!];
}
public sealed record LocalJoustView(ushort Actor,long Epoch,long Season,long Opens,int Phase,long Next,
    LocalJoustWager? Previous=null,long At=0):IModuleState
{
    public uint Created {get;init;}
    public Guid Owner {get;init;}
    public bool Current(LocalAccountSnapshot account)=>Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&account.Selected is {} actor&&Actor==actor.Id&&Created==actor.Created;
}
public sealed record LocalJoustOutcome(string Status,LocalJoustState? Book=null,LocalJoustView? View=null,
    bool Stage=false,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>View==null?[]:Account==null?[View]:[View,Account,Assets!];
}

public sealed class LocalJoustExecutor(ILocalJoustStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,Func<int>? fireworkRoll=null):ICommandExecutor
{
    private async ValueTask<CommandEffect> FireworkAsync(LocalJoustFireworkCommand use,CommandContext context,CancellationToken token)
    {
        static CommandEffect Refuse(string why)=>new("LocalJoustFirework",new LocalJoustFireworkOutcome("Rejected",Reason:why));
        var instant=clock?.Invoke()??DateTimeOffset.UtcNow;
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}||!LocalEntryRules.Owns(account,context.SessionId)
            ||context.Snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||!LocalFestivalCalendar.Active(2365,instant.ToUnixTimeSeconds())||LocalSideEvents.InEventInn(actor)
            ||actor.Gameplay.Progression.Hp==0)
            return Refuse("活动期间请在赛丽亚房间外的城镇使用骑士马战爆竹。");
        long ms=instant.ToUnixTimeMilliseconds();
        if(context.Snapshot.Get<LocalJoustFireworkTimer>() is {} timer&&timer.Actor==actor.Id&&timer.Epoch==account.Epoch&&ms<timer.Ready)
            return Refuse("爆竹正在冷却。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var source=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==use.Slot);
            if(source?.Template.TemplateId!=490009180||source.Count==0||!LocalItemQuickSlots.OpenInventory(source,before)
                ||items.Get(490009190) is not {TemplateId:490009190} box)return Refuse("请核对爆竹位置和礼盒资料。");
            // chn_490009180.stk [chn random image percent]. Check both outcomes before rolling.
            LocalAssetDebit debit=new(source.InstanceId,1,source);
            var empty=LocalAssetsRules.Consume(account,before,debit);
            var reward=LocalAssetsRules.PlanChange(account,before,[debit],[LocalGiftBoxRules.Grant(box,1,instant)],new());
            bool awarded=(fireworkRoll?.Invoke()??Random.Shared.Next(100000))>=80000;
            var after=awarded?reward:empty;
            var write=await store.PrepareGameplayChangeAsync(account,before,actor,after,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,after);
                var success=new CommandEffect("LocalJoustFirework",new LocalJoustFireworkOutcome("Used",write.ProposedAccount,
                    write.ProposedAssets,new(actor.Id,account.Epoch,ms+800),awarded));
                return new("LocalJoustFirework",Prepared:new LocalDungeonPreparedEffect(write,success,Refuse("保存失败。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Refuse("角色状态已变化。");}
        catch(LocalEntryPersistenceException){return Refuse("保存失败。");}
        catch(InvalidDataException){return Refuse("请检查道具锁和消耗品栏的空位。");}
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalJoustFireworkCommand firework)return await FireworkAsync(firework,context,token);
        if(command is not LocalJoustCommand request)return await inner.ExecuteAsync(command,context,token);
        LocalJoustView? retry=null;
        CommandEffect Reject(string reason)=>new("LocalJoust",new LocalJoustOutcome("Invalid",View:retry,Reason:reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}||!LocalEntryRules.Owns(account,context.SessionId)
            ||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Reject("请在城镇参与骑士大竞猜。");
        try
        {
            var instant=clock?.Invoke()??DateTimeOffset.UtcNow;
            long now=instant.ToUnixTimeSeconds(),ms=instant.ToUnixTimeMilliseconds();
            long season=LocalFestivalCalendar.Get(2365).StartUnix??1;
            bool active=LocalFestivalCalendar.Active(2365,now)&&actor.Level>=50;
            var prior=context.Snapshot.Get<LocalJoustView>();
            if(prior?.Current(account)!=true||request.Op==120)prior=null;
            LocalJoustView Recovery()=>prior is null
                ?new(actor.Id,account.Epoch,season,0,0,now+5){Created=actor.Created,Owner=account.OwnerGuid}
                :prior with {Next=now+5};
            if(request.Op is 120 or 1715)retry=Recovery();
            bool manual=request.Op is 1285 or 1286 or 1287;
            if(manual&&!active)return Reject("活动开放期间达到 50 级可参与。");
            if((request.Op==1286)!=(request.Wager!=null))return Reject("支援格式错误。");
            var before=await store.ReadJoustAsync(account,token);
            // Close the shared race before delivering to one character. A full mailbox must
            // leave a durable prize for this winner without blocking the following round.
            if(!before.Settled&&before.Race?.Phase(now)==4)
            {
                retry=Recovery();
                var settled=LocalJoustRules.Visit(before,now,season,false);
                await store.SaveJoustAsync(account,settled,token);
                before=await store.ReadJoustAsync(account,token);
            }
            if(before.Pending.ContainsKey(before.Player))retry=Recovery();
            bool show=active&&(request.Op==1285||prior is {Opens:>0});
            var book=LocalJoustRules.Visit(before,now,season,show&&request.Op is 1285 or 1715);
            var race=book.Race;
            bool same=race!=null&&prior?.Opens==race.Opens&&prior.Season==book.Season;
            int phase=race?.Phase(now)??0;
            bool stage=!same||phase!=prior!.Phase;
            LocalJoustView view=new(actor.Id,account.Epoch,book.Season,show?race?.Opens??0:0,phase,
                show&&race!=null?race.Next(now):race is {First:>0}&&!book.Settled&&book.Own().Sum()>0?race.First+95:0,
                same?prior!.Previous:null,same?prior!.At:0){Created=actor.Created,Owner=account.OwnerGuid};
            // S1287 returns only history. It never publishes a roster or acknowledges a
            // phase transition, so it cannot authorize a C1286 against a different race.
            if(request.Op==1287&&prior!=null)view=prior;
            bool replay=request.Wager!=null&&same&&prior!.Previous==request.Wager&&ms>=prior.At&&ms-prior.At<1500;
            if(request.Wager!=null&&(!show||!same||prior!.Phase!=1||phase!=1||book.Season!=season))
                return Reject("本场已截止或场次已变化，请重新打开竞猜。");
            if((request.Wager==null||replay)&&!book.Pending.ContainsKey(book.Player))
            {
                if(!ReferenceEquals(before,book))await store.SaveJoustAsync(account,book,token);
                return new("LocalJoust",new LocalJoustOutcome(replay?"Replayed":"Ready",book,view,stage));
            }

            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            LocalItemTemplate Template(uint id)=>items.Get(id) is {} t&&t.TemplateId==id?t:
                throw new InvalidDataException("未加载骑士马战物品资料。");
            var mailbox=actor.Gameplay.Mailbox;
            void Mail(string key,string title,string text,uint item,uint amount)
            {
                var delivery=LocalMailboxRules.DeliverSideEvent(actor.Id,mailbox,key,
                    new("艾莉亚",title,text,0,[LocalGiftBoxRules.Grant(Template(item),amount,instant)]),instant);
                if(!delivery.Created)throw new InvalidDataException("本次奖励已寄出。");
                mailbox=delivery.Next;
            }

            var prize=book.Pending.GetValueOrDefault(book.Player);
            if(prize!=null)
            {
                Mail($"event:2365:win:{prize.Season}:{prize.Opens}:{prize.Number}","骑士马战大竞猜",
                    $"第 {prize.Number} 场支援的骑士获胜，请收取骑士大晶体 ×{prize.Count}。",490009181,prize.Count);
                var pending=new Dictionary<string,LocalJoustPrize>(book.Pending);
                pending.Remove(book.Player);
                book=book with {Pending=pending};
            }
            ImmutableArray<LocalAssetDebit> debit=[];
            string key=$"event:2365:result:{prize?.Season}:{prize?.Opens}:{prize?.Number}";
            if(request.Wager is {} wager&&!replay)
            {
                _=Template(490009181);
                _=Template(490009190);
                var support=LocalJoustRules.Support(book,wager,assets,now);
                book=support.Book;
                debit=[support.Debit];
                view=view with {Previous=wager,At=ms,Next=book.Race!.Next(now)};
                key=$"event:2365:bet:{book.Season}:{race!.Opens}:{race.Number}:{book.Own().Sum()}";
                Mail(key,"骑士马战爆竹",$"第 {race.Number} 场支援已登记，请收取骑士马战爆竹 ×{wager.Amount}。",490009180,(uint)wager.Amount);
            }
            if(assets.Receipts.ContainsKey(key))return Reject("本次操作已处理。");
            var next=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var after=LocalAssetsRules.PlanChange(account,assets,debit,[],new(),
                new(key,request.Wager?.ToString()??"result",$"{prize?.Count??0}:{request.Wager?.Amount??0}"),next);
            var write=await store.PrepareJoustAsync(account,assets,next,after,book,!debit.IsEmpty,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,next,after,write.ProposedAccount,write.ProposedAssets);
                // GameSession forbids publishing any state on a failed COMMIT.
                var rollback=new CommandEffect("LocalJoust",new LocalJoustOutcome("Invalid",Reason:"支援未保存。"));
                return new("LocalJoust",Prepared:new Prepared(write,new("Changed",book,view,stage,write.ProposedAccount,
                    write.ProposedAssets),rollback));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("赛程已刷新，请重新打开。");}
        catch(LocalEntryPersistenceException){return Reject("保存失败，请重试。");}
        catch(InvalidDataException e){return Reject(e.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalJoustOutcome result,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalJoust",result);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return failure;}
        }
        public void Dispose()=>write.Dispose();
    }
}

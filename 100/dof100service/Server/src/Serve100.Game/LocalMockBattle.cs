using System.Buffers.Binary;
using System.Collections.Immutable;
using static Serve100.Game.MonsterMockBattleCN;

namespace Serve100.Game;

public sealed record LocalMockBattleQuery:SessionCommand;
public sealed record LocalMockBattleCommand(byte[] Body):SessionCommand;
public sealed record LocalMockBattleEnter(WorldDef World,int ModeParam):SessionCommand;
public sealed record LocalMockBattleSettle(Run Run,bool Won):SessionCommand;
public sealed record LocalMockBattlePotion(ushort Slot,Guid Instance):SessionCommand;
public sealed record LocalMockBattleBuy(uint Item,uint Quantity,uint Shop,uint Npc):SessionCommand;
public sealed record LocalMockBattleData(string? Previous,MockBattleBook Book,MockBattleBook[] Opponents);
public sealed record LocalMockMatches(long Epoch,ushort Character,MockOpponent[] Candidates,
    MockOpponent? Friend=null,MockOpponent? Rank=null):IModuleState;

public interface ILocalMockBattleStore
{
    Task<LocalMockBattleData> ReadMockBattleAsync(LocalAccountSnapshot account,bool opponents,CancellationToken token);
    Task SaveMockBattleAsync(LocalAccountSnapshot account,string? previous,MockBattleBook book,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareMockBattleAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,string? previous,MockBattleBook book,CancellationToken token);
}

public sealed record LocalMockBattleOutcome(bool Accepted,LocalAccountSnapshot Account,MockBattleBook? Book=null,Run? Run=null,
    string? Reason=null,LocalMockBattlePlan? Plan=null,LocalAssetsSnapshot? Assets=null,LocalAssetsSnapshot? Before=null,
    LocalDungeonState? Scene=null,LocalMockMatches? Matches=null):IModuleOutcome
{
    public string Status=>Accepted?"Applied":"Rejected";
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Accepted)return [];
            var changes=ImmutableArray.CreateBuilder<IModuleState>();
            if(Assets!=null){changes.Add(Account);changes.Add(Assets);}
            if(Scene!=null)changes.Add(Scene);
            if(Matches!=null)changes.Add(Matches);
            return changes.ToImmutable();
        }
    }
}

public sealed class LocalMockBattleExecutor(ILocalMockBattleStore store,ILocalAssetsStore inventory,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public static int Day(long seconds)=>checked((int)((seconds+7200)/86400));
    public static IEnumerable<uint> RewardTemplates=>Achievements.Concat(DailyAchievements).Select(a=>a.RewardItem)
        .Concat(Worlds.SelectMany(w=>new[]{w.Beginning,w.Duplicate,w.Hidden}).SelectMany(r=>r.Items).Select(g=>g.ItemId))
        .Concat(NolanShopGoods.Select(g=>g.ItemId)).Concat(ItemBoosters.Select(b=>b.ItemId))
        .Concat(RewardBoxes.SelectMany(b=>b.Entries).Select(g=>g.ItemId)).Append(EventCoin).Distinct();

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalMockBattleQuery or LocalMockBattleCommand or LocalMockBattleEnter or LocalMockBattleSettle or LocalMockBattlePotion or LocalMockBattleBuy))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var dungeon=context.Snapshot.Get<LocalDungeonState>();
        const string module="LocalMockBattle";
        CommandEffect Reject(string reason,LocalMockBattlePlan? error=null)=>new(module,new LocalMockBattleOutcome(false,account,Reason:reason,Plan:error));
        if(account.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId))return Reject("No current character");
        if(command is not LocalMockBattleSettle&&(!LocalFestivalCalendar.Active(Event)||account.Phase!=LocalEntryPhase.TownReady||
            dungeon is {Phase:not LocalDungeonPhase.Idle}||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel))
            return Reject("Activity closed or character outside town");
        try
        {
            var time=clock?.Invoke()??DateTimeOffset.UtcNow;
            long now=time.ToUnixTimeSeconds();
            int cmd=command is LocalMockBattleCommand {Body.Length:65} c?BinaryPrimitives.ReadInt32LittleEndian(c.Body.AsSpan(13)):-1;
            var data=await store.ReadMockBattleAsync(account,cmd is 7 or 8 or 10,token);
            var book=data.Book.EnsureReady(Day(now),now,actor.Name,Random.Shared);
            var matches=context.Snapshot.Get<LocalMockMatches>();
            if(matches==null||matches.Epoch!=account.Epoch||matches.Character!=actor.Id)matches=new(account.Epoch,actor.Id,[]);
            var before=context.Snapshot.Get<LocalAssetsSnapshot>();
            LocalMockBattlePlan? plan=null;
            Run? run=null;
            LocalDungeonState? scene=null;
            (uint ItemId,int Count)[] grants=[];
            uint cost=0,quantity=1;
            long gold=0;
            Guid? exact=null;
            switch(command)
            {
                case LocalMockBattleCommand request:
                    plan=LocalMockBattleRules.Apply(book,request.Body,account.Account,actor.Name,data.Opponents,Random.Shared);
                    if(plan.Result!=0)return Reject($"C1760 rejected: {plan.Result}",plan);
                    matches=cmd switch
                    {
                        7=>matches with {Candidates=plan.Candidates!},
                        8=>matches with {Friend=plan.Opponent},
                        10=>matches with {Rank=plan.Opponent},
                        _=>matches
                    };
                    book=plan.Book;
                    grants=plan.Grants;
                    cost=plan.Cost;
                    break;
                case LocalMockBattleEnter enter:
                    var opponent=enter.World.Type switch
                    {
                        "pvp" when enter.ModeParam is >=1 and <=3=>matches.Candidates.ElementAtOrDefault(enter.ModeParam-1),
                        "friendly pvp"=>matches.Friend,"rank pvp"=>matches.Rank,_=>null
                    };
                    run=LocalMockBattleDungeon.Begin(book,account.Account,actor.Id,enter.World,enter.ModeParam,opponent);
                    if(run==null)return Reject("Deck, opponent, stamina or stage unavailable");
                    scene=LocalMockBattleDungeon.Scene(account,run);
                    book=book with {ActiveRun=scene.RunId,Revision=checked(book.Revision+1)};
                    matches=matches with {Rank=null};
                    break;
                case LocalMockBattleSettle settle:
                    run=settle.Run;
                    if(dungeon==null||!ReferenceEquals(dungeon.MockBattle,run)||run.Settled||run.Character!=actor.Id||
                        run.Account!=account.Account||book.ActiveRun==Guid.Empty||book.ActiveRun!=dungeon.RunId||
                        settle.Won&&(!run.EnemyActorIds.SetEquals(run.KilledEnemies)||run.KilledPlayers.SetEquals(run.PlayerActorIds)))
                        return Reject("No new verified battle result");
                    (book,grants)=LocalMockBattleDungeon.Settle(book,run,settle.Won,now);
                    book=book with {ActiveRun=Guid.Empty};
                    break;
                case LocalMockBattlePotion potion:
                    if(before==null||!before.Current(account)||LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&
                        r.Slot==potion.Slot&&r.InstanceId==potion.Instance) is not {} source||
                        source.Template.TemplateId is not (StaminaPotion5 or StaminaPotion20)||book.ActionPoint>=999)
                        return Reject("Stamina item unavailable");
                    cost=source.Template.TemplateId;
                    exact=source.InstanceId;
                    book=book with {ActionPoint=Math.Min(999,book.ActionPoint+(cost==StaminaPotion20?20:5)),Revision=checked(book.Revision+1)};
                    break;
                case LocalMockBattleBuy buy:
                    if(!NolanShopIds.Contains(buy.Shop)||buy.Npc!=NolanNpc||FindShopGood(buy.Item) is not {} good||
                        buy.Quantity is 0 or >10||ShopTierForRank(book.RankPoint)<good.MinShopTier)
                        return Reject("Nolan shop item or rank invalid");
                    int count=(int)buy.Quantity;
                    var weekly=new Dictionary<string,int>(book.ShopWeekly);
                    var total=new Dictionary<uint,int>(book.ShopAccumulate);
                    string key=$"{Day(now)/7}:{buy.Item}";
                    bool week=good.LimitKind=="weekly";
                    int purchased=(week?weekly.GetValueOrDefault(key):total.GetValueOrDefault(buy.Item))+count;
                    if(purchased>good.LimitCount)return Reject("Nolan purchase limit reached");
                    if(week)weekly[key]=purchased;else total[buy.Item]=purchased;
                    book=book with {ShopWeekly=weekly,ShopAccumulate=total,Revision=checked(book.Revision+1)};
                    grants=[(buy.Item,count)];
                    cost=good.Currency;
                    quantity=checked((uint)good.Price*buy.Quantity);
                    if(cost==0)gold=-(long)quantity;
                    break;
            }
            var result=new LocalMockBattleOutcome(true,account,book,run,Plan:plan,Scene:scene,Matches:matches);
            if(cost==0&&grants.Length==0)
            {
                if(command is not LocalMockBattleQuery&&(data.Previous==null||book.Revision!=data.Book.Revision))
                    await store.SaveMockBattleAsync(account,data.Previous,book,token);
                return new(module,result);
            }
            if(before==null||!before.Current(account))before=await inventory.ReadAssetsAsync(account,token);
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            if(cost!=0)
            {
                foreach(var row in LocalItemRules.All(before).Where(x=>x.Location is 0 or 45&&x.Template.TemplateId==cost&&
                    !x.Attributes.Locked&&(exact==null||exact==x.InstanceId)).OrderByDescending(x=>x.Location))
                {
                    uint used=Math.Min(row.Count,quantity);
                    debits.Add(new(row.InstanceId,used,row));
                    quantity-=used;
                    if(quantity==0)break;
                }
                if(quantity!=0)return Reject("Insufficient event material");
            }
            var items=grants.Select(g=>
            {
                var template=templates.Get(g.ItemId)??throw new InvalidDataException($"Missing mock battle item {g.ItemId}");
                if(g.ItemId is EventCoin or MonsterCoin or >=490018567 and <=490018571)
                    template=template with {AccountCommonInventory=true};
                return LocalGiftBoxRules.Grant(template,checked((uint)g.Count),time);
            }).ToImmutableArray();
            var after=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),items,new(Gold:gold));
            var write=await store.PrepareMockBattleAsync(account,before,after,data.Previous,book,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,after);
                return new(module,Prepared:new CommitBattle(write,result with {Account=write.ProposedAccount,Assets=write.ProposedAssets,Before=before},
                    Reject("Mock battle transaction rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException ex){return Reject("Persistence: "+ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
    }
    private sealed class CommitBattle(IPreparedLocalAssetsWrite write,LocalMockBattleOutcome result,CommandEffect rollback):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalMockBattle",result);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return rollback;}
        }
        public void Dispose()=>write.Dispose();
    }
}

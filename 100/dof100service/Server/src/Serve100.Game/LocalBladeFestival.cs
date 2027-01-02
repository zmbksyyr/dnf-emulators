using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalBladeBook(ushort Character=0,byte InitialLevel=0,int LoginDay=0,bool Guide=false,int Experience=0)
{
    public ImmutableSortedDictionary<int,int> Progress {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public ImmutableSortedDictionary<int,int> Claimed {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public bool Member(LocalCharacter? actor)=>actor!=null&&actor.Id==Character&&LocalBladeStory.IsBlade(actor);
}

// 只缓存报名身份。击杀期间不查玩家库，进度始终由提交事务中的最新账本决定。
public sealed record LocalBladeRegistration(Guid Owner,long Epoch,ushort Character):IModuleState
{
    public bool Active(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&
        account.Selected is {} actor&&actor.Id==Character&&LocalBladeStory.IsBlade(actor)&&LocalFestivalCalendar.Active(368);
}

public static partial class LocalBladeFestivalRules
{
    private enum Kind { Login,Level,Clear,Elite,Normal,Hunt,Acquire,Disassemble,Group }
    private sealed record Mission(int Id,int Category,Kind Type,int[] Conditions,int[] Tiers)
    {
        public int Goal=>Tiers[^4];
        public bool Open(LocalBladeBook book)=>Category!=4||book.InitialLevel<100;
    }
    public static IEnumerable<uint> RewardTemplates=>Table.SelectMany(row=>row.Tiers.Chunk(4).Select(tier=>(uint)tier[2]))
        .Concat(Milestones.Select(p=>p.Item)).Distinct();

    // 一次领奖同时写入任务档位、经验和跨过的所有里程碑。跨过同一经验值的两个奖品各有独立邮件键。
    public static IEnumerable<LocalFestivalPrize> ExperiencePrizes(int before,int after)
    {
        foreach(var (experience,item,count) in Milestones)
            if(before<experience&&experience<=after)
                yield return new($"event:851:exp:{experience}:{item}",item,count);
    }

    public static LocalBladeBook Register(LocalBladeBook book,LocalCharacter actor)
    {
        if(!LocalBladeStory.IsBlade(actor)||actor.Level is <1 or >100||book.Character!=0&&book.Character!=actor.Id)
            throw new InvalidDataException("Only one Blade character can participate per account");
        return book.Character==actor.Id?book:new(actor.Id,actor.Level);
    }

    public static LocalBladeBook Visit(LocalBladeBook book,LocalCharacter actor,int day)
    {
        if(!book.Member(actor))return book;
        foreach(var row in Table)
        {
            if(!row.Open(book))continue;
            if(row.Type==Kind.Level)book=Set(book,row,actor.Level);
            if(row.Type==Kind.Login&&day>book.LoginDay)
                book=Set(book,row,book.Progress.GetValueOrDefault(row.Id)+1) with {LoginDay=day};
        }
        return book;
    }

    private static LocalBladeBook Set(LocalBladeBook book,Mission row,int value)
    {
        value=Math.Min(row.Goal,value);
        return value<=book.Progress.GetValueOrDefault(row.Id)?book:book with {Progress=book.Progress.SetItem(row.Id,value)};
    }

    public static bool Area(uint dungeon)=>dungeon is >=400001401 and <=400001550;
    internal static bool Named(uint code)=>Table.Any(m=>m.Type==Kind.Hunt&&m.Conditions.Contains((int)code));
    public static bool Counts(LocalActivityFact fact)=>Area(fact.Dungeon)||fact.Type==LocalActivityFacts.BladeDisassembly;
    public static LocalBladeBook Apply(LocalBladeBook book,IEnumerable<LocalActivityFact> facts)
    {
        foreach(var fact in facts)
        {
            if(!Counts(fact))continue;
            foreach(var row in Table)
            {
                bool count=row.Type switch
                {
                    Kind.Clear=>fact.Type==LocalActivityFacts.DungeonClear,
                    Kind.Hunt=>fact.Type==LocalActivityFacts.BladeMonster&&row.Conditions.Contains(fact.Amount),
                    Kind.Elite=>fact.Type==LocalActivityFacts.BladeMonster&&fact.Amount is not (407003273 or 407003274 or 407003275)
                        &&Table.Any(m=>m.Type==Kind.Hunt&&m.Conditions.Contains(fact.Amount)),
                    Kind.Normal=>fact.Type==LocalActivityFacts.BladeNormal,
                    Kind.Acquire=>fact.Type==LocalActivityFacts.BladeGear,
                    Kind.Disassemble=>fact.Type==LocalActivityFacts.BladeDisassembly,
                    _=>false
                };
                if(count)book=Set(book,row,book.Progress.GetValueOrDefault(row.Id)+(row.Type==Kind.Disassemble?fact.Amount:1));
            }
        }
        return book;
    }

    public static (LocalBladeBook Book,LocalFestivalPrize Prize) Claim(LocalBladeBook book,int id)
    {
        if((uint)id>=Table.Length||book.Character==0)throw new InvalidDataException("Unknown Blade mission or character");
        var row=Table[id];
        int step=book.Claimed.GetValueOrDefault(id);
        if(!row.Open(book)||(uint)step>=row.Tiers.Length/4||book.Progress.GetValueOrDefault(id)<row.Tiers[step*4])
            throw new InvalidDataException("Blade mission tier not reached or already claimed");
        book=book with {Claimed=book.Claimed.SetItem(id,step+1),Experience=book.Experience+row.Tiers[step*4+1]};
        foreach(var group in Table.Where(m=>m.Type==Kind.Group&&m.Conditions.Contains(id)))
            book=Set(book,group,group.Conditions.Sum(index=>book.Claimed.GetValueOrDefault(index)));
        return (book,new($"event:851:{id}:{step}",(uint)row.Tiers[step*4+2],(uint)row.Tiers[step*4+3]));
    }
}

public enum LocalBladeFestivalAction { Roster,Visit,Register,Guide,Claim }
public sealed record LocalBladeFestivalCommand(LocalBladeFestivalAction Action,int Value=0):SessionCommand;
public sealed record LocalBladeFestivalOutcome(string Status,LocalAccountSnapshot Account,LocalBladeBook? Book=null,
    LocalAssetsSnapshot? Assets=null,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Book is null?[]:
        Assets is {} assets?[Account,assets,new LocalBladeRegistration(Account.OwnerGuid,Account.Epoch,Book.Character)]:
        [new LocalBladeRegistration(Account.OwnerGuid,Account.Epoch,Book.Character)];
}
public interface ILocalBladeFestivalStore:ILocalAssetsStore
{
    Task<(string? Previous,LocalBladeBook Book)> ReadBladeBookAsync(LocalAccountSnapshot owner,CancellationToken token);
    Task SaveBladeBookAsync(LocalAccountSnapshot owner,string? previous,LocalBladeBook book,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareBladeBookAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter next,LocalAssetsSnapshot after,string? previous,LocalBladeBook book,CancellationToken token);
}

public sealed class LocalBladeFestivalExecutor(ILocalBladeFestivalStore store,ILocalItemTemplates items,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalDeleteCommand or LocalBladeFestivalCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(command is LocalDeleteCommand d&&(!LocalFestivalCalendar.Active(368)||d.DisplayIndex>=account.Characters.Length
            ||!LocalBladeStory.IsBlade(account.Characters[d.DisplayIndex])))return await inner.ExecuteAsync(command,context,token);
        CommandEffect Invalid(string reason)=>command is LocalDeleteCommand
            ?new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.DeleteRejected,account,FailurePhase:reason))
            :new("LocalBladeFestival",new LocalBladeFestivalOutcome("Invalid",account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||!LocalFestivalCalendar.Active(368))
            return Invalid("Inactive Blade event");
        try
        {
            var (previous,old)=await store.ReadBladeBookAsync(account,token);
            if(command is LocalDeleteCommand delete)
                return old.Character==account.Characters[delete.DisplayIndex].Id?Invalid("Blade event participant")
                    :await inner.ExecuteAsync(command,context,token);
            var request=(LocalBladeFestivalCommand)command;
            var book=old;
            var actor=account.Selected;
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            bool town=account.Phase==LocalEntryPhase.TownReady&&actor!=null
                &&context.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
                &&context.Snapshot.Get<LocalChannelState>()?.Kind is null or LocalChannelKind.Town;
            if(request.Action==LocalBladeFestivalAction.Register)
            {
                // 精灵版新建流程回送 S5 的 ID，即使与别的角色下标重合也优先匹配本次候选。
                // 已有角色的指定请求仍使用当前名单下标。
                var target=account.NewBladeCandidateId!=0&&request.Value==account.NewBladeCandidateId
                    ?account.Characters.FirstOrDefault(c=>c.Id==request.Value)
                    :(uint)request.Value<account.Characters.Length?account.Characters[request.Value]:null;
                if(target==null)return Invalid("Unknown character");
                if(!LocalEntryRules.CanManageRoster(account)&&(!town||actor!.Id!=target.Id))return Invalid("Invalid registration phase");
                book=LocalBladeFestivalRules.Register(old,target);
            }
            if(request.Action!=LocalBladeFestivalAction.Roster&&actor!=null&&book.Member(actor))
                book=LocalBladeFestivalRules.Visit(book,actor,LocalFestivalAttendanceRules.Day(now));
            if(request.Action is LocalBladeFestivalAction.Guide or LocalBladeFestivalAction.Claim&&(!town||!book.Member(actor)))
                return Invalid("Requires the registered Blade character in town");
            if(request.Action==LocalBladeFestivalAction.Guide)
            {
                if(request.Value is not (0 or 1))return Invalid("Unknown guide preference");
                book=book with {Guide=request.Value==1};
            }
            if(request.Action!=LocalBladeFestivalAction.Claim)
            {
                if(book!=old)await store.SaveBladeBookAsync(account,previous,book,token);
                return new("LocalBladeFestival",new LocalBladeFestivalOutcome(book==old?"Unchanged":"Changed",account,book));
            }
            var (updated,prize)=LocalBladeFestivalRules.Claim(book,request.Value);
            var prizes=LocalBladeFestivalRules.ExperiencePrizes(book.Experience,updated.Experience).Prepend(prize).ToArray();
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            var mailbox=actor!.Gameplay.Mailbox;
            foreach(var reward in prizes)
            {
                if(items.Get(reward.Item) is not {} item||item.TemplateId!=reward.Item)return Invalid("Missing Blade reward "+reward.Item);
                mailbox=LocalMailboxRules.DeliverAttendance(actor.Id,mailbox,reward.Key,"刃影之歌",
                    LocalGiftBoxRules.Grant(item,reward.Count,now),now);
            }
            var next=actor with {Gameplay=actor.Gameplay with {Mailbox=mailbox}};
            var after=LocalAssetsRules.PlanChange(account,assets,[],[],new(),
                new(prize.Key,$"character={actor.Id}",string.Join(',',prizes.Select(p=>$"{p.Item}:{p.Count}"))),next);
            var write=await store.PrepareBladeBookAsync(account,assets,next,after,previous,updated,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,next,after,write.ProposedAccount,write.ProposedAssets);
                return new("LocalBladeFestival",Prepared:new Prepared(write,
                    new("Changed",write.ProposedAccount,updated,write.ProposedAssets),Invalid("Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid("Account changed");}
        catch(LocalEntryPersistenceException e){return Invalid(e.Phase);}
        catch(InvalidDataException e){return Invalid(e.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalBladeFestivalOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalBladeFestival",outcome);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return failure;}
        }
        public void Dispose()=>write.Dispose();
    }
}

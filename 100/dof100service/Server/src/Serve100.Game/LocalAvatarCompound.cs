using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAvatarCompoundCommand(ushort Sequence,ushort Source,ushort First,uint FirstTemplate,
    ushort Second,uint SecondTemplate,uint Product,ushort Ability,byte RandomStyle,byte Kind):SessionCommand;
public sealed record LocalAvatarCompoundInput(LocalSpecialTemplate Template,byte Grade,bool Allowed,bool IsClone=false);
public sealed record LocalAvatarCompoundPool(uint BaseRate,uint AdvancedRate,ImmutableArray<LocalAvatarBoxProduct> Rare,
    ImmutableArray<uint> Weights,ImmutableArray<LocalAvatarBoxProduct> Ordinary)
{public bool Memory {get;init;}}
public interface ILocalAvatarCompoundCatalog
{
    LocalItemTemplate? Source(uint id);
    byte? SourceKind(byte job,uint id);
    LocalAvatarCompoundInput? Input(uint id);
    LocalAvatarCompoundPool? Pool(byte job,ushort part);
    LocalAvatarCompoundPool? Pool(byte job,ushort part,uint source)=>Pool(job,part);
}
public sealed record LocalAvatarCompoundPlan(LocalAvatarCompoundCommand Request,long Time,int Roll,int StyleRoll,
    uint Seed0,uint Seed1,LocalCharacter Character,LocalAssetsSnapshot Assets,ILocalAvatarCompoundCatalog Catalog);
public enum LocalAvatarCompoundStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAvatarCompoundReplay(Guid Owner,long Epoch,int Character,LocalAvatarCompoundCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalAvatarCompoundOutcome(LocalAvatarCompoundStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalSpecialAsset> Products=default,string? Reason=null,LocalAvatarCompoundReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAvatarCompoundStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalAvatarCompoundRules
{
    // Official CN 2019-06-18 table: https://dnf.qq.com/cp/a20190618golden/.
    // PVF rare rate + advanced-input count * upper rare rate, in 1/10000.
    // Each rare row has its OWN probability; these are mutually exclusive extra gifts.
    public static ImmutableArray<int> Rates(LocalAvatarCompoundPool pool,byte kind,int advanced)
    {
        if(advanced is <0 or >2||kind is not (0 or 1 or 5)||pool.BaseRate>10000||pool.AdvancedRate>10000
            ||(pool.Memory?kind!=0||pool.Weights.Length is <1 or >16||pool.Weights.Any(x=>x==0)
                :pool.Weights.Length!=3||!pool.Weights.Order().SequenceEqual(new uint[]{200,300,500})))
            throw new InvalidDataException("Compound probabilities require bounded PVF rates and the verified rare categories");
        uint rate=pool.BaseRate+checked((uint)advanced)*pool.AdvancedRate;
        if(kind==1)rate=checked(rate+200); // Official golden boost: two percentage points, shared across rare weights.
        if(pool.Memory)
        {
            // 回忆合成器使用相对权重。按累计权重分配，保留职业表给出的总概率。
            long total=pool.Weights.Sum(x=>(long)x),weight=0;
            if(rate>10000)throw new InvalidDataException("Compound probabilities exceed one hundred percent");
            int previous=0;
            var result=ImmutableArray.CreateBuilder<int>(pool.Weights.Length);
            foreach(uint w in pool.Weights)
            {
                weight+=w;
                int cutoff=checked((int)(weight*rate*10/total));
                result.Add(cutoff-previous);
                previous=cutoff;
            }
            return result.MoveToImmutable();
        }
        // Scale 100000 resolves .375%/.625% exactly; never round the published rows.
        var rates=pool.Weights.Select(w=>checked((int)(rate*w/100))+(kind==5?w switch{500=>4000,300=>2800,200=>2200,_=>0}:0)).ToImmutableArray();
        if(rates.Sum()>100000)throw new InvalidDataException("Compound probabilities exceed one hundred percent");
        return rates;
    }
    public static LocalAvatarCompoundPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarCompoundCommand request,
        ILocalAvatarCompoundCatalog catalog,long time,int roll,int styleRoll,uint seed0,uint seed1)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new LocalEntryLeaseException();
        if(account.Phase!=LocalEntryPhase.TownReady||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||character.Job>15||time<=0||roll is <0 or >=100000||styleRoll is <0 or >=100000||request.First==request.Second
            ||request.Ability is >=255 and not ushort.MaxValue||request.RandomStyle!=(request.Product==1?1:0)||request.Product is 0 or uint.MaxValue)
            throw new InvalidDataException("Compound requires a living town character and a supported explicit style");
        var source=LocalAvatarCraftMaterials.Source(before,request.Source);
        uint sourceId=source.Template.TemplateId;
        if(catalog.SourceKind(character.Job,sourceId)!=request.Kind)throw new InvalidDataException("Compound kind does not match its source resource");
        var expected=catalog.Source(sourceId)??throw new InvalidDataException("Compound source resource is unavailable");
        var debit=LocalAvatarCraftMaterials.Debit(character,before,source,expected,1,time);
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        var first=LocalAvatarCraftMaterials.Avatar(character,request.First,request.FirstTemplate,catalog.Input,time);
        var second=LocalAvatarCraftMaterials.Avatar(character,request.Second,request.SecondTemplate,catalog.Input,time);
        if(first.InstanceId==second.InstanceId||first.Template.WornSlot!=second.Template.WornSlot)
            throw new InvalidDataException("Compound requires two different avatars of the same part");
        long? firstEnd=first.Attributes.ExpiresAt,secondEnd=second.Attributes.ExpiresAt;
        if(firstEnd.HasValue!=secondEnd.HasValue)throw new InvalidDataException("Compound avatar lifetimes cannot be mixed");
        // 两件限时装扮按本次事务的同一时刻相加。核心与存档均保存绝对到期秒数。
        long lifetime=firstEnd is {} a&&secondEnd is {} b?checked((a-time)+(b-time)):0;
        if(lifetime>0&&lifetime>int.MaxValue-time)throw new InvalidDataException("Compound lifetime exceeds the native deadline");
        var pool=catalog.Pool(character.Job,first.Template.WornSlot,sourceId)??throw new InvalidDataException("Compound part catalog is unavailable");
        var ordinary=request.Product==1&&!pool.Ordinary.IsDefaultOrEmpty?pool.Ordinary[checked(styleRoll*pool.Ordinary.Length/100000)]
            :pool.Ordinary.SingleOrDefault(x=>x.Template.TemplateId==request.Product)
            ??throw new InvalidDataException("Compound output is not in the native selectable styles");
        int advanced=(catalog.Input(request.FirstTemplate)!.Grade==2?1:0)+(catalog.Input(request.SecondTemplate)!.Grade==2?1:0);
        var rates=Rates(pool,request.Kind,advanced);int rareIndex=-1,threshold=0;
        for(int i=0;i<rates.Length;i++){threshold+=rates[i];if(roll<threshold){rareIndex=i;break;}}
        var products=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        // C99 的 FFFF 表示未指定，取该职业、该款式的第一个可用属性，显式属性仍逐项校验。
        ushort ability=request.Ability;
        if(ability==ushort.MaxValue)
            ability=ordinary.Abilities.Where(x=>(x.Value&(1<<character.Job))!=0).Select(x=>(ushort)x.Key).DefaultIfEmpty(ushort.MaxValue).Min();
        LocalSpecialAssetGrant Grant(LocalAvatarBoxProduct product,uint seed)
        {
            if(product.Template.WornSlot!=first.Template.WornSlot)throw new InvalidDataException("Compound output part is invalid");
            byte choice=LocalAvatarCraftMaterials.Ability(product,character.Job,ability);
            if(lifetime>0)product=product with {Template=product.Template with {RelativeLifetimeSeconds=checked((uint)lifetime)}};
            return LocalGiftSpecialRewards.Avatar(product,choice,DateTimeOffset.FromUnixTimeSeconds(time),seed);
        }
        products.Add(Grant(ordinary,seed0));
        if(rareIndex>=0)products.Add(Grant(pool.Rare[rareIndex],seed1));
        var remaining=state.Items.Where(x=>x.InstanceId!=first.InstanceId&&x.InstanceId!=second.InstanceId).ToImmutableArray();
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay with {SpecialAssets=state with {Items=remaining}},products.ToImmutable());
        var nextCharacter=character with {Gameplay=profile};
        var next=LocalAssetsRules.PlanChange(account,before,[debit],[],new(),nextCharacter:nextCharacter);
        return new(request,time,roll,styleRoll,seed0,seed1,nextCharacter,next,catalog);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.Time,plan.Roll,plan.StyleRoll,plan.Seed0,plan.Seed1);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Compound plan differs from its frozen complete input and output");
    }
}
public sealed class LocalAvatarCompoundExecutor(ILocalAssetsStore store,ILocalAvatarCompoundCatalog catalog,ICommandExecutor inner,
    Func<int>? roll=null,Func<uint>? seed=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAvatarCompoundCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAvatarCompoundStatus status,string? reason=null)=>new("LocalAvatarCompound",new LocalAvatarCompoundOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAvatarCompoundStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalAvatarCompoundStatus.Rejected,"Compound requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalAvatarCompoundReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.Character==account.Selected!.Id&&replay.Request==request&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalAvatarCompoundStatus.Replay,"Compound already committed");
            int Draw()=>(roll??(()=>RandomNumberGenerator.GetInt32(100000)))();
            uint Seed()=>(seed??(()=>(uint)RandomNumberGenerator.GetInt32(1,999999999)))();
            var plan=LocalAvatarCompoundRules.Plan(account,assets,request,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Draw(),Draw(),Seed(),Seed());
            var write=await store.PrepareAvatarCompoundAsync(account,assets,plan,token);
            try
            {
                var actual=write.ProposedAccount.Selected??throw new InvalidDataException("Compound preparation omitted its selected character");
                if(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(plan.Character.Gameplay,actual.Gameplay))
                    throw new InvalidDataException("Compound preparation changed a complete special asset");
                if(!LocalItemRules.SameProfile(actual.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets},plan.Character.Gameplay))
                    throw new InvalidDataException("Compound preparation changed unrelated gameplay facts");
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character with {Gameplay=actual.Gameplay},plan.Assets);
                var next=write.ProposedAccount;var proposed=write.ProposedAssets;
                var old=account.Selected!.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId).ToHashSet();
                var products=next.Selected!.Gameplay.SpecialAssets.Items.Where(x=>!old.Contains(x.InstanceId)).OrderBy(x=>x.Slot).ToImmutableArray();
                var success=new CommandEffect("LocalAvatarCompound",new LocalAvatarCompoundOutcome(LocalAvatarCompoundStatus.Used,next,proposed,products,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected.Id,request,proposed.Revision,proposed.AccountRevision)));
                return new("LocalAvatarCompound",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAvatarCompoundStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAvatarCompoundStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAvatarCompoundStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAvatarCompoundStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAvatarCompoundStatus.Rejected,"Compound value exceeds supported bounds");}
    }
}

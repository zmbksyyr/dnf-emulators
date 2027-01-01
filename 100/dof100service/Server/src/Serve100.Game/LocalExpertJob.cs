using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    /// <summary>对应成品服 native_character_doc 的 subjob。放弃后仍保留放弃次数。</summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalExpertJobState? ExpertJob {get;init;}
}

public sealed record LocalExpertJobState(byte Job,int Experience,int Grade,int Endurance,ImmutableArray<uint> Recipes,byte Abandoned)
{
    public static LocalExpertJobState Empty {get;}=new(0,0,0,0,[],0);
}

public sealed record LocalExpertRoute(byte Job,ushort Skill,ImmutableArray<ushort> Quests)
{
    public ushort Start=>Quests[0];
    public ushort Final=>Quests[^1];
}
public sealed record LocalExpertFormula(uint Recipe,byte Job,int Rank,bool Enchant,ImmutableArray<LocalQuestItemRequirement> Inputs,
    uint Product,uint Count,uint Crystal,uint Crystals);
/// <summary>BonusGroup/BigWinGroup 是附加产物、大成功表的组号（不是品级），0 表示没有。BigWinRate 是大成功的百分比。</summary>
public sealed record LocalExpertExtract(uint Product,double Scale,int BonusGroup,int BigWinGroup,double BigWinRate=0);
/// <summary>组内按等级区间和权重抽一种。Rate 在分解机表里是数量除数，提取器表里是数量乘数。</summary>
public sealed record LocalExpertBonus(int Group,int Low,int High,uint Item,int Weight,double Rate);
public sealed record LocalExpertTool(byte Job,int Level,int Rank);
/// <summary>Souls 是公共分解表给该品级的灵魂产物（史诗必出史诗灵魂），分解师的分解机与 NPC 分解共用。</summary>
public sealed record LocalExpertEquipment(int Rarity,int Level,double Value)
{
    /// <summary>PVF 的 [grade]，没有写时等于佩戴等级；分解机的附加产物按它取数量。</summary>
    public int Grade {get;init;}=Level;
    public Func<Random?,IReadOnlyDictionary<uint,uint>>? Souls {get;init;}
    public (uint Item,uint Count)? Independent {get;init;}
}

/// <summary>character/expertjob/*.exj 的单职业规则。</summary>
public sealed record LocalExpertJobTable(byte Job)
{
    public ImmutableArray<int> Thresholds {get;init;}=[];
    public ImmutableArray<uint> GiveUpCosts {get;init;}=[];
    public ImmutableArray<(int Rank,uint Recipe)> AutoRecipes {get;init;}=[];
    public ImmutableArray<(uint Price,int Endurance)> Machines {get;init;}=[];
    public ImmutableArray<uint> UpgradeCosts {get;init;}=[];
    public int InitialEndurance {get;init;}
    public int BaseConstant {get;init;}=150;
    public int BonusDivisor {get;init;}
    public ImmutableDictionary<uint,(int Minimum,int Maximum)> ToolExperience {get;init;}=ImmutableDictionary<uint,(int,int)>.Empty;
    public ImmutableDictionary<(uint Tool,int Rarity),LocalExpertExtract> Extraction {get;init;}=ImmutableDictionary<(uint,int),LocalExpertExtract>.Empty;
    public ImmutableDictionary<(int Grade,int Rarity),LocalExpertExtract> Disassembly {get;init;}=ImmutableDictionary<(int,int),LocalExpertExtract>.Empty;
    public ImmutableArray<LocalExpertBonus> Bonuses {get;init;}=[];
    public ImmutableArray<LocalExpertBonus> BigWins {get;init;}=[];
    public (int Minimum,int Maximum) DisassemblyExperience {get;init;}=(0,1);
    /// <summary>[disjoint self service]：用自己的分解机分解稀有以上装备时，按百分比额外得到分解机零件。</summary>
    public (double Rate,uint Item,uint Count) SelfServicePart {get;init;}
    public ImmutableArray<uint> GiveUpItems {get;init;}=[];
    public uint StallCharge {get;init;}=10000;
    /// <summary>附魔成功率：等级 → 各卷轴（与 CardRecipes 同序）的百分比及经验区间。</summary>
    public ImmutableDictionary<int,(ImmutableArray<int> Rates,int Minimum,int Maximum)> CardRates {get;init;}=ImmutableDictionary<int,(ImmutableArray<int>,int,int)>.Empty;
    public ImmutableArray<(uint Recipe,int Rank,int Rarity)> CardRecipes {get;init;}=[];
    public ImmutableDictionary<uint,uint> CardBeads {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    /// <summary>制作经验：配方等级减自身等级 → 成功率、经验区间。</summary>
    public ImmutableDictionary<int,(int Rate,int Minimum,int Maximum)> CompoundRates {get;init;}=ImmutableDictionary<int,(int,int,int)>.Empty;
    public ImmutableDictionary<uint,(int Minimum,int Maximum)> ProductExperience {get;init;}=ImmutableDictionary<uint,(int,int)>.Empty;
}

public interface ILocalExpertJobCatalog
{
    LocalExpertJobTable Table(byte job);
    LocalExpertFormula? Formula(uint recipe);
    LocalExpertTool? Tool(uint item);
    LocalExpertEquipment Equipment(uint template);
    /// <summary>卡片的品级；不是怪物卡片时为空。</summary>
    int? CardRarity(uint item);
}

public static class LocalExpertJobRules
{
    public const int MinimumLevel=20,MaximumRank=11;
    public static ImmutableArray<LocalExpertRoute> Routes {get;}=
    [
        new(1,191,[2702,11007,11019,11009]),new(2,193,[2708,11013,11014,11015]),
        new(3,194,[2710,10020,10021]),new(4,192,[2712,11016,11017,11018])
    ];
    private static readonly ImmutableDictionary<ushort,LocalExpertRoute> ByQuest=Routes.SelectMany(r=>r.Quests.Select(q=>(q,r))).ToImmutableDictionary(x=>x.q,x=>x.r);
    public static LocalExpertRoute? Route(ushort quest)=>ByQuest.GetValueOrDefault(quest);
    public static bool IsSkill(ushort id)=>id is >=191 and <=194;
    public static LocalExpertJobState State(LocalGameplayProfile profile)=>profile.ExpertJob??LocalExpertJobState.Empty;

    public static int RankLimit(int level)=>level<MinimumLevel?0:Math.Min(MaximumRank,(level/10-1)*2);
    public static int Rank(LocalExpertJobState state,int level,LocalExpertJobTable table)
        =>state.Job==0?0:Math.Min(RankLimit(level),1+table.Thresholds.Count(x=>state.Experience>=x));
    // 附魔师机器随等级自动提升，分解师机器需付费升级。
    public static int Grade(LocalExpertJobState state,int level,LocalExpertJobTable table)
        =>state.Job switch{1=>Math.Max(1,Math.Max(state.Grade,Rank(state,level,table))),3=>Math.Max(1,state.Grade),_=>0};
    public static int Capacity(int grade,LocalExpertJobTable table)=>table.Machines[Math.Clamp(grade,1,table.Machines.Length)-1].Endurance;
    public static ImmutableArray<uint> Recipes(LocalExpertJobState state,int level,LocalExpertJobTable table)
    {
        int rank=Rank(state,level,table);
        return state.Recipes.Concat(table.AutoRecipes.Where(x=>x.Rank<=rank).Select(x=>x.Recipe)).Distinct().Order().Take(255).ToImmutableArray();
    }
    /// <summary>已学卷轴能处理的卡片品级，附魔师的机器和摊位都要显示。</summary>
    public static byte[] CardGrades(LocalExpertJobState state,int level,LocalExpertJobTable table)
    {
        if(state.Job!=1)return [];
        int rank=Rank(state,level,table);var known=Recipes(state,level,table);
        return table.CardRecipes.Where(x=>x.Rank<=rank&&known.Contains(x.Recipe)).Select(x=>checked((byte)x.Rarity)).Distinct().Order().ToArray();
    }
    /// <summary>按缺损比例收费，不足 1 金币进位。</summary>
    public static uint RepairPrice(uint price,int endurance,int full)
        =>checked(price-(uint)((ulong)Math.Clamp(endurance,0,full)*price/(uint)full));
    public static LocalExpertJobState Gain(LocalExpertJobState state,int level,LocalExpertJobTable table,int amount)
    {
        int limit=RankLimit(level);
        if(amount<=0||limit<1)return state;
        int cap=table.Thresholds[Math.Min(limit,table.Thresholds.Length)-1];
        return state with {Experience=Math.Max(state.Experience,(int)Math.Min(cap,(long)state.Experience+amount))};
    }

    public static string? AcceptanceIssue(LocalCharacter character,ushort quest)
    {
        if(Route(quest) is not {} route)return null;
        byte current=State(character.Gameplay).Job;
        return route.Start==quest?current==0?null:"Character already has an expert job"
            :current==route.Job?null:"Expert job quest belongs to another profession";
    }
    public static LocalCharacter Learn(LocalCharacter character,ushort quest)
    {
        if(Route(quest) is not {} route||route.Start!=quest)return character;
        if(AcceptanceIssue(character,quest) is {} issue)throw new InvalidDataException(issue);
        bool machine=route.Job is 1 or 3;
        return character with {Gameplay=character.Gameplay with {ExpertJob=
            new(route.Job,0,machine?1:0,machine?300:0,[],State(character.Gameplay).Abandoned)}};
    }
    /// <summary>最后一个任务要求亲手做一次；进度只由服务端确认过的操作写入。</summary>
    public static LocalCharacter Practice(LocalCharacter character)
    {
        var route=Routes.SingleOrDefault(r=>r.Job==State(character.Gameplay).Job);
        var quests=character.Gameplay.Quests;
        if(route is null||!quests.Active.TryGetValue(route.Final,out var active)||active.Remaining is not [>0])return character;
        return character with {Gameplay=character.Gameplay with {Quests=quests with {Active=quests.Active.SetItem(route.Final,active with {Remaining=[0]})}}};
    }

    public static ImmutableArray<LocalAssetDebit> Take(LocalAssetsSnapshot assets,IEnumerable<LocalQuestItemRequirement> inputs,uint times=1)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var input in inputs.GroupBy(x=>x.Template))
        {
            ulong left=checked((ulong)input.Sum(x=>(long)x.Count)*times);
            foreach(var row in LocalItemRules.All(assets).Where(x=>x.Location==0&&x.Template.TemplateId==input.Key&&!x.Attributes.Locked
                &&!(x.Attributes.ExpiresAt is {} end&&end<=now)).OrderBy(x=>x.Slot))
            {
                uint take=(uint)Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));left-=take;
                if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException("副职业材料不足。");
        }
        return debits.ToImmutable();
    }
}

public enum LocalExpertAction {Produce,Learn,Repair,EnchanterRepair,Upgrade,GiveUp,Enchant,Extract,SelfDisassemble}
public sealed record LocalExpertCommand(LocalExpertAction Action):SessionCommand
{
    // C408 单件提取携带副职业号。C26 批量提取沿用原格式，无此字段。
    public byte ExtractionJob {get;init;}
    public ushort Sequence {get;init;}
    public uint Recipe {get;init;}
    public ushort Count {get;init;}
    public ushort Slot {get;init;}
    public ushort Other {get;init;}
    /// <summary>自助分解和附魔使用的机器主人；不是自己时走摊位服务。</summary>
    public ushort Owner {get;init;}
    public uint Npc {get;init;}
    public ImmutableArray<ushort> Slots {get;init;}=[];
}
public sealed record LocalExpertResult(uint Item=0,uint Quantity=0,uint Successes=0,uint Failed=0,int Experience=0,bool Succeeded=true)
{
    public ImmutableArray<(ushort Slot,uint Template,uint Granted)> Rewards {get;init;}=[];
    public Guid Enchanted {get;init;}
    /// <summary>分解件数与史诗碎片，和产物在同一事务入账。</summary>
    public LocalExpertDisassembly? Disassembly {get;init;}
}
public sealed record LocalExpertDisassembly(int Count,ImmutableDictionary<uint,uint> Pieces,int BladeCount=0);
public sealed record LocalExtractionReplay(Guid Owner,long Epoch,ushort Character,ImmutableArray<ushort> Recent):IModuleState;
public sealed record LocalExpertOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,LocalExpertResult? Result=null,
    string? Reason=null,ushort Error=19):IModuleOutcome
{
    public LocalExtractionReplay? Replay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Status!="Applied"||Account is null||Assets is null?[]:
        Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
/// <summary>玩家可读的拒绝原因与客户端错误码。</summary>
public sealed class LocalExpertException(string message,ushort code=19):Exception(message){public ushort Code=>code;}

public sealed class LocalExpertJobExecutor(ILocalAssetsStore store,ILocalExpertJobCatalog catalog,ILocalEquipmentCraftCatalog crafting,
    Func<uint,LocalItemTemplate?> templates,Action<LocalCharacter,uint> requireNpc,ICommandExecutor inner,Random? random=null,
    Func<uint,Random,(uint Piece,uint Count)?>? pieces=null):ICommandExecutor
{
    private readonly LocalExpertJobPlanner _planner=new(catalog,crafting,templates,requireNpc,random,pieces);

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalExpertCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string status,string? reason=null,ushort code=19)=>new("LocalExpertJob",new LocalExpertOutcome(status,Reason:reason,Error:code));
        if(context.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account||!LocalEntryRules.Owns(account,context.SessionId))return Fail("Lease");
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail("Rejected","副职业操作只能在城镇进行。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            LocalExtractionReplay? replay=null;
            if(request.ExtractionJob!=0)
            {
                if(context.Snapshot.Get<LocalFateState>()?.Current(account)==true)
                    return Fail("Rejected","当前场景不能进行提取。");
                var prior=context.Snapshot.Get<LocalExtractionReplay>();
                ImmutableArray<ushort> recent=prior?.Owner==account.OwnerGuid&&prior.Epoch==account.Epoch&&prior.Character==character.Id
                    ?prior.Recent:[];
                if(recent.Contains(request.Sequence))return new("LocalExpertJob",new LocalExpertOutcome("Replay",Assets:before));
                if(recent.Length>=16)recent=recent.RemoveAt(0);
                replay=new(account.OwnerGuid,account.Epoch,character.Id,recent.Add(request.Sequence));
            }
            var (nextCharacter,next,result)=_planner.Plan(account,character,before,request);
            var write=result.Enchanted!=Guid.Empty
                ?await store.PrepareExpertEnchantAsync(account,before,nextCharacter,next,result.Enchanted,token)
                :result.Disassembly is {} disassembly?await store.PrepareExpertDisassemblyAsync(account,before,nextCharacter,next,disassembly,token)
                :await store.PrepareGameplayChangeAsync(account,before,nextCharacter,next,token);
            try{return new("LocalExpertJob",Prepared:new Prepared(write,account,before,nextCharacter,next,result,replay));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail("Lease");}
        catch(LocalEntryPersistenceException ex){return Fail("Persistence",ex.Phase);}
        catch(LocalExpertException ex){return Fail("Rejected",ex.Message,ex.Code);}
        catch(InvalidDataException ex){return Fail("Rejected",ex.Message);}
        catch(OverflowException){return Fail("Rejected","数量超出上限。");}
    }

    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
            LocalAssetsSnapshot planned,LocalExpertResult result,LocalExtractionReplay? replay)
        {
            _write=write;
            LocalPreparedGameplayProof.Validate(write,account,before,character,planned);
            Success=new("LocalExpertJob",new LocalExpertOutcome("Applied",write.ProposedAccount,write.ProposedAssets,result){Replay=replay});
        }
        public CommandEffect? Commit()
        {
            try{_write.Commit();return null;}
            catch(LocalEntryPersistenceException ex){Dispose();return new("LocalExpertJob",new LocalExpertOutcome("Persistence",Reason:ex.Phase));}
        }
        public void Dispose()=>_write.Dispose();
    }
}

public sealed record LocalExpertServiceSide(LocalAccountSnapshot Account,LocalAssetsSnapshot Before,LocalCharacter Character,LocalAssetsSnapshot After);
/// <summary>别人用摊主的机器：两侧变化要么一起写入，要么都不写。</summary>
public sealed record LocalExpertServicePlan(LocalExpertServiceSide Customer,LocalExpertServiceSide Owner,LocalExpertResult Result);
public interface ILocalExpertServiceStore
{
    Task<(LocalTradeSideResult Customer,LocalTradeSideResult Owner)> CommitExpertServiceAsync(LocalExpertServicePlan plan,CancellationToken token);
}

/// <summary>副职业操作的纯计算，不访问存储。</summary>
public sealed class LocalExpertJobPlanner(ILocalExpertJobCatalog catalog,ILocalEquipmentCraftCatalog crafting,
    Func<uint,LocalItemTemplate?> templates,Action<LocalCharacter,uint> requireNpc,Random? random=null,
    Func<uint,Random,(uint Piece,uint Count)?>? pieces=null)
{
    public ILocalExpertJobCatalog Catalog=>catalog;
    private int Next(int low,int high)=>random?.Next(low,high)??RandomNumberGenerator.GetInt32(low,high);
    private bool Chance(double percent)=>percent>0&&Next(0,1_000_000)<percent*10_000;

    private LocalAssetGrant Grant(uint item,uint count)
    {
        var template=templates(item)??throw new LocalExpertException("产物资源不可用。");
        return LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UtcNow,template.Kind==LocalItemKind.Stackable?0:(uint)Next(1,999_999_999)) with {Detail=[]};
    }
    private static LocalItemAsset At(LocalAssetsSnapshot assets,ushort slot)
        =>LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==slot)??throw new LocalExpertException("所选背包格是空的。");
    private static LocalAssetsSnapshot Change(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter target,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,long gold=0,ushort shortage=22)
    {
        if(gold<0&&before.Gold+gold<0)throw new LocalExpertException("金币不足。",shortage);
        try{return LocalAssetsRules.PlanChange(account,before,debits,grants,new(Gold:gold),nextCharacter:target);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason){throw new LocalExpertException("背包空间不足。");}
    }

    public (LocalCharacter Character,LocalAssetsSnapshot Assets,LocalExpertResult Result) Plan(LocalAccountSnapshot account,LocalCharacter character,
        LocalAssetsSnapshot before,LocalExpertCommand request)
    {
        var state=LocalExpertJobRules.State(character.Gameplay);
        if(state.Job is <1 or >4)throw new LocalExpertException("尚未学习副职业。");
        var table=catalog.Table(state.Job);
        int rank=LocalExpertJobRules.Rank(state,character.Level,table);
        LocalCharacter With(LocalExpertJobState value,bool practice=false)
        {
            var next=character with {Gameplay=character.Gameplay with {ExpertJob=value}};
            return practice?LocalExpertJobRules.Practice(next):next;
        }

        switch(request.Action)
        {
            case LocalExpertAction.Learn:
            {
                var source=At(before,request.Slot);
                if(source.Template.TemplateId!=request.Recipe||catalog.Formula(request.Recipe) is not {} formula)throw new LocalExpertException("该物品不是可学习的副职业配方。");
                if(formula.Job!=state.Job)throw new LocalExpertException("该配方属于其他副职业。");
                if(formula.Rank>rank)throw new LocalExpertException($"需要副职业 {formula.Rank} 级才能学习。");
                var known=LocalExpertJobRules.Recipes(state,character.Level,table);
                if(known.Contains(request.Recipe))throw new LocalExpertException("已经学会该配方。");
                if(known.Length>=255)throw new LocalExpertException("已学配方数量达到上限。");
                var next=With(state with {Recipes=state.Recipes.Add(request.Recipe)});
                return (next,Change(account,before,next,[new(source.InstanceId,1,source)],[]),new(request.Recipe,1));
            }
            case LocalExpertAction.Produce:
            {
                if(request.Count is <1 or >999)throw new LocalExpertException("不支持的制作数量或催化剂。");
                if(request.Other!=ushort.MaxValue)
                    return ProduceBead(account,before,character,request,state,table,rank);
                if(catalog.Formula(request.Recipe) is not {Product:>0} formula||formula.Job!=state.Job
                    ||!LocalExpertJobRules.Recipes(state,character.Level,table).Contains(request.Recipe))throw new LocalExpertException("尚未学会该配方。");
                if(formula.Rank>rank)throw new LocalExpertException($"需要副职业 {formula.Rank} 级才能制作。");
                var inputs=formula.Inputs;
                if(formula.Crystal!=0)inputs=inputs.Add(new(formula.Crystal,formula.Crystals));
                var progress=state;
                uint made=0;
                for(int i=0;i<request.Count;i++)
                {
                    int current=LocalExpertJobRules.Rank(progress,character.Level,table);
                    (int rate,int low,int high)=table.ProductExperience.TryGetValue(request.Recipe,out var fixedGain)?(100,fixedGain.Minimum,fixedGain.Maximum)
                        :table.CompoundRates.TryGetValue(Math.Max(-2,formula.Rank-current),out var row)?row:(100,0,0);
                    if(Chance(rate))made++;
                    progress=LocalExpertJobRules.Gain(progress,character.Level,table,Next(low,high+1));
                }
                var next=With(progress,practice:state.Job is 2 or 4);
                uint amount=checked(made*formula.Count);
                var assets=Change(account,before,next,LocalExpertJobRules.Take(before,inputs,request.Count),made==0?[]:[Grant(formula.Product,amount)]);
                return (next,assets,new(formula.Product,amount,made,request.Count-made,progress.Experience-state.Experience));
            }
            case LocalExpertAction.Enchant:
            {
                var work=Enchant(before,request,state,table,rank,character.Level);
                var next=With(work.Progress,work.Result.Succeeded);
                return (next,work.Apply(Change(account,before,next,work.Debits,work.Grants)),work.Result);
            }
            case LocalExpertAction.Repair or LocalExpertAction.EnchanterRepair or LocalExpertAction.Upgrade:
            {
                // C236/C240 只属于分解机，C603 只属于附魔机。
                byte owner=request.Action==LocalExpertAction.EnchanterRepair?(byte)1:(byte)3;
                if(state.Job!=owner||table.Machines.IsEmpty)throw new LocalExpertException("当前副职业没有对应的机器。");
                int grade=LocalExpertJobRules.Grade(state,character.Level,table),full=LocalExpertJobRules.Capacity(grade,table);
                if(request.Action==LocalExpertAction.Upgrade)
                {
                    if(grade>=rank||grade>=table.UpgradeCosts.Length)throw new LocalExpertException("分解机等级不能高于副职业等级。");
                    var upgraded=With(state with {Grade=grade+1,Endurance=LocalExpertJobRules.Capacity(grade+1,table)});
                    return (upgraded,Change(account,before,upgraded,[],[],-(long)table.UpgradeCosts[grade]),new());
                }
                if(state.Endurance>=full)throw new LocalExpertException("机器耐久已满。");
                var repaired=With(state with {Grade=grade,Endurance=full});
                uint price=LocalExpertJobRules.RepairPrice(table.Machines[Math.Min(grade,table.Machines.Length)-1].Price,state.Endurance,full);
                return (repaired,Change(account,before,repaired,[],[],-(long)price),new());
            }
            case LocalExpertAction.GiveUp:
            {
                if(state.Abandoned==byte.MaxValue)throw new LocalExpertException("放弃次数已达上限。",19);
                uint price=table.GiveUpCosts[Math.Min(state.Abandoned,table.GiveUpCosts.Length-1)];
                var quests=character.Gameplay.Quests;
                var ids=LocalExpertJobRules.Routes.SelectMany(x=>x.Quests).ToArray();
                var next=character with {Gameplay=character.Gameplay with {ExpertJob=LocalExpertJobState.Empty with {Abandoned=(byte)(state.Abandoned+1)},
                    Quests=quests with {Active=quests.Active.RemoveRange(ids),Cleared=quests.Cleared.RemoveRange(ids)}}};
                // 脚本点名的提取器随副职业收回，否则反复就职能白拿。
                var returned=LocalItemRules.All(before).Where(x=>x.Location==0&&table.GiveUpItems.Contains(x.Template.TemplateId)).ToArray();
                if(returned.Any(x=>x.Attributes.Locked))throw new LocalExpertException("请先解除副职业提取器的锁定。",19);
                return (next,Change(account,before,next,returned.Select(x=>new LocalAssetDebit(x.InstanceId,x.Count,x)).ToImmutableArray(),[],-(long)price,10),new());
            }
            default:
            {
                bool self=request.Action==LocalExpertAction.SelfDisassemble;
                uint tool=0;
                if(self)RequireMachine(state,request);
                else
                {
                    if(request.Npc!=0)requireNpc(character,request.Npc);
                    if(request.ExtractionJob!=0&&(request.ExtractionJob!=state.Job||request.Slots.Length!=1||request.Npc!=0))
                        throw new LocalExpertException("请使用当前副职业的单件提取器。");
                    var source=At(before,request.Slot);
                    tool=source.Template.TemplateId;
                    if(source.Count!=1||source.Template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120,StackLimit:1}
                        ||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalEquipmentCraftRules.Available(source)
                        ||!LocalItemRules.PlainCore(source)||request.Slots.Contains(source.Slot)
                        ||catalog.Tool(tool) is not {} definition||definition.Job!=state.Job)
                        throw new LocalExpertException("当前副职业不能使用该提取器，或提取器已被锁定。");
                    if(character.Level<definition.Level||rank<definition.Rank)throw new LocalExpertException($"需要角色 {definition.Level} 级、副职业 {definition.Rank} 级才能使用该提取器。");
                }
                int grade=LocalExpertJobRules.Grade(state,character.Level,table);
                var work=Dismantle(character,before,request.Slots,table,grade,tool,part:self);
                var progress=LocalExpertJobRules.Gain(state,character.Level,table,work.Experience);
                if(self)progress=progress with {Grade=grade,Endurance=progress.Endurance-request.Slots.Length};
                var next=With(progress,practice:self);
                var assets=Change(account,before,next,work.Debits,work.Grants);
                if(self)next=LocalTitleItemEvents.Disassembled(next,before,assets);
                var rewards=self?Placed(assets,work.Grants):Extracted(before,assets);
                return (next,assets,new(Experience:progress.Experience-state.Experience)
                    {Rewards=rewards,Disassembly=self?new(request.Slots.Length,work.Pieces,work.BladeCount):null});
            }
        }
    }

    /// <summary>客人付费使用摊主的机器：材料、装备和费用由客人出，耐久与经验记在摊主身上。</summary>
    public LocalExpertServicePlan PlanService(LocalAccountSnapshot customer,LocalAssetsSnapshot customerAssets,LocalAccountSnapshot owner,
        LocalAssetsSnapshot ownerAssets,LocalExpertCommand request,uint fee)
    {
        if(customer.Account==owner.Account||customer.Selected is not {} buyer||owner.Selected is not {} expert)throw new LocalExpertException("不能使用这个摊位。");
        var state=LocalExpertJobRules.State(expert.Gameplay);
        byte job=request.Action switch{LocalExpertAction.SelfDisassemble=>3,LocalExpertAction.Enchant=>1,_=>0};
        if(job==0||state.Job!=job)throw new LocalExpertException("摊位已经关闭。");
        var table=catalog.Table(state.Job);
        if(fee>table.StallCharge)throw new LocalExpertException("摊位费用无效。");
        int grade=LocalExpertJobRules.Grade(state,expert.Level,table);
        LocalExpertJobState progress;LocalAssetsSnapshot received;LocalExpertResult result;long total;
        if(job==3)
        {
            RequireMachine(state,request);
            var work=Dismantle(buyer,customerAssets,request.Slots,table,grade,0,part:false);
            total=(long)fee*request.Slots.Length;
            progress=LocalExpertJobRules.Gain(state,expert.Level,table,work.Experience) with {Grade=grade,Endurance=state.Endurance-request.Slots.Length};
            received=Change(customer,customerAssets,buyer,work.Debits,work.Grants,-total,19);
            buyer=LocalTitleItemEvents.Disassembled(buyer,customerAssets,received);
            result=new(Experience:progress.Experience-state.Experience){Rewards=Placed(received,work.Grants),Disassembly=new(request.Slots.Length,work.Pieces,work.BladeCount)};
        }
        else
        {
            var work=Enchant(customerAssets,request,state,table,LocalExpertJobRules.Rank(state,expert.Level,table),expert.Level);
            total=fee;progress=work.Progress;result=work.Result;
            received=work.Apply(Change(customer,customerAssets,buyer,work.Debits,work.Grants,-total,19));
        }
        var worked=expert with {Gameplay=expert.Gameplay with {ExpertJob=progress}};
        return new(new(customer,customerAssets,buyer,received),new(owner,ownerAssets,worked,Change(owner,ownerAssets,worked,[],[],total)),result);
    }

    private static void RequireMachine(LocalExpertJobState state,LocalExpertCommand request)
    {
        if(state.Job!=3)throw new LocalExpertException("只有分解师可以使用自己的分解机。");
        if(request.Slots.IsDefaultOrEmpty||state.Endurance<request.Slots.Length)throw new LocalExpertException("分解机耐久不足，请先维修。",22);
    }
    private static ImmutableArray<(ushort Slot,uint Template,uint Granted)> Placed(LocalAssetsSnapshot assets,ImmutableArray<LocalAssetGrant> grants)
        =>grants.Select(x=>(LocalItemRules.All(assets).Where(r=>r.Location==0&&r.Template.TemplateId==x.Template.TemplateId)
            .OrderByDescending(r=>r.Slot).First().Slot,x.Template.TemplateId,x.Count)).ToImmutableArray();

    private static ImmutableArray<(ushort Slot,uint Template,uint Granted)> Extracted(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        // 客户端对原堆叠做加法。多个同名堆叠分摊奖励时要分别回传实际增量。
        var gains=LocalAssetMutations.Granted(before,after);
        if(gains.Length is <1 or >255||gains.Any(g=>g.Location!=0))
            throw new LocalExpertException("提取产物无法放入背包。");
        return gains.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToImmutableArray();
    }
    private sealed record DismantleWork(ImmutableArray<LocalAssetDebit> Debits,ImmutableArray<LocalAssetGrant> Grants,int Experience,ImmutableDictionary<uint,uint> Pieces,int BladeCount);
    // tool 为 0 时使用 grade 级分解机，否则使用该提取器。
    private DismantleWork Dismantle(LocalCharacter actor,LocalAssetsSnapshot before,ImmutableArray<ushort> slots,LocalExpertJobTable table,int grade,uint tool,bool part)
    {
        if(slots.IsDefaultOrEmpty||slots.Length>56||slots.Distinct().Count()!=slots.Length)throw new LocalExpertException("分解选择无效。");
        bool machine=tool==0;
        int gain=0,bladeCount=0;
        var rewards=new Dictionary<uint,uint>();
        void Add(uint item,uint count)=>rewards[item]=checked(rewards.GetValueOrDefault(item)+count);
        var fragments=ImmutableDictionary.CreateBuilder<uint,uint>();
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(ushort slot in slots)
        {
            var row=At(before,slot);
            if(slot is <9 or >64||row.Count!=1||row.Template.Kind==LocalItemKind.Stackable||row.Attributes.DisjointRestricted)
                throw new LocalExpertException("请从装备背包选择允许分解的装备。");
            if(row.Attributes.Locked)throw new LocalExpertException("所选装备已锁定，请先解除锁定。");
            if(row.Attributes.Amalgamation!=0)throw new LocalExpertException("融合过的装备不能分解，请先分离。");
            // C235 与 NPC 普通分解一样销毁整个实例；提取器仍保留原限制。
            if(!machine&&(!LocalItemQuickSlots.OpenInventory(row,before)||!LocalEquipmentCraftRules.Available(row)
                ||row.Attributes.Binding!=0||row.Attributes.Forge!=0||row.Attributes.AmplificationType!=0
                ||row.Attributes.AmplificationValue!=0||row.Raw119.Length!=119||(row.Raw119[19]&128)!=0))
                throw new LocalExpertException("提取器不能处理锁定、过期、封装、锻造或增幅装备。");
            if(machine&&LocalBladeEquipment.Contains(row.Template.TemplateId)&&LocalBladeStory.IsBlade(actor)&&LocalFestivalCalendar.Active(368))
            {
                debits.Add(new(row.InstanceId,1,row));
                bladeCount++;
                Add(LocalBladeEquipment.Badge,1);
                gain+=Next(table.DisassemblyExperience.Minimum,table.DisassemblyExperience.Maximum+1);
                continue;
            }
            var item=catalog.Equipment(row.Template.TemplateId);
            var rule=machine?table.Disassembly.GetValueOrDefault((Math.Min(grade,1+table.Disassembly.Keys.Max(x=>x.Grade))-1,item.Rarity))
                :table.Extraction.GetValueOrDefault((tool,item.Rarity));
            if(rule is null)throw new LocalExpertException("该品级的装备没有对应的提取产物。");
            debits.Add(new(row.InstanceId,1,row));
            if(machine)
            {
                double value=Math.Max(1,Math.Floor(item.Value*(100+table.BonusDivisor)/100));
                Add(rule.Product,(uint)Math.Max(1,Math.Floor(value*rule.Scale/table.BaseConstant)));
                bool big=Chance(rule.BigWinRate);
                if(Pick(big?table.BigWins:table.Bonuses,big?rule.BigWinGroup:rule.BonusGroup,item.Grade) is {Rate:>0} bonus)
                    Add(bonus.Item,(uint)Math.Max(1,Math.Floor(item.Grade/bonus.Rate)));
                // 机器和 NPC 分解一样给灵魂与史诗碎片；提取器只出提取产物。
                if(item.Souls is {} souls)foreach(var soul in souls(random))Add(soul.Key,soul.Value);
                if(item.Independent is {} extra)Add(extra.Item,extra.Count);
                if(pieces?.Invoke(row.Template.TemplateId,random??Random.Shared) is {} fragment)
                    fragments[fragment.Piece]=checked(fragments.GetValueOrDefault(fragment.Piece)+fragment.Count);
                if(part&&item.Rarity>1&&table.SelfServicePart is {Item:>0} spare&&Chance(spare.Rate))Add(spare.Item,spare.Count);
            }
            else
            {
                Add(rule.Product,checked((uint)Math.Max(1,Math.Floor(item.Value*rule.Scale/table.BaseConstant))));
                // 先用提取表第八列判定大成功，再按装备等级和权重从对应组取一项。
                bool big=Chance(rule.BigWinRate);
                int group=big?rule.BigWinGroup:rule.BonusGroup;
                if(group!=0)
                {
                    var bonus=Pick(big?table.BigWins:table.Bonuses,group,item.Grade)
                        ??throw new LocalExpertException("缺少对应品级的提取奖励。");
                    Add(bonus.Item,checked((uint)Math.Max(1,Math.Floor(item.Grade*bonus.Rate))));
                }
            }
            var experience=machine?table.DisassemblyExperience:table.ToolExperience.GetValueOrDefault(tool);
            gain+=Next(experience.Minimum,experience.Maximum+1);
        }
        return new(debits.ToImmutable(),rewards.Select(x=>Grant(x.Key,x.Value)).ToImmutableArray(),gain,fragments.ToImmutable(),bladeCount);
    }
    private LocalExpertBonus? Pick(ImmutableArray<LocalExpertBonus> rows,int group,int level)
    {
        var pool=rows.Where(x=>group!=0&&x.Group==group&&level>=x.Low&&level<=x.High).ToArray();
        if(pool.Length==0)return null;
        int pick=Next(0,pool.Sum(x=>x.Weight));
        return pool.First(x=>(pick-=x.Weight)<0);
    }

    private sealed record EnchantWork(ImmutableArray<LocalAssetDebit> Debits,ImmutableArray<LocalAssetGrant> Grants,LocalExpertJobState Progress,
        LocalExpertResult Result,uint Card,byte Stage)
    {
        public LocalAssetsSnapshot Apply(LocalAssetsSnapshot assets)
        {
            if(Result.Enchanted==Guid.Empty)return assets;
            var rows=LocalItemRules.All(assets).ToList();
            int at=rows.FindIndex(x=>x.InstanceId==Result.Enchanted);
            rows[at]=LocalEquipmentCraftRules.WithAttributes(rows[at],rows[at].Attributes with {Enchantment=Card,EnchantUpgradeCount=Stage,RandomTitleEnchant=0});
            return LocalItemRules.WithItems(assets,rows);
        }
    }
    // C238 制作宝珠：第三个 U16 是客户端选中的卡片槽，而不是必须为 FFFF 的催化剂。
    // 复用 C593 的宝珠分支，让同一套品级/卷轴/材料/卡片结算同时服务两个入口；C238 不消耗附魔机耐久。
    private (LocalCharacter Character,LocalAssetsSnapshot Assets,LocalExpertResult Result) ProduceBead(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalExpertCommand request,
        LocalExpertJobState state,LocalExpertJobTable table,int rank)
    {
        if(request.Count!=1)throw new LocalExpertException("宝珠制作一次只能制作1个。");
        if(state.Job!=1)throw new LocalExpertException("只有附魔师可以制作宝珠。");
        var card=At(before,request.Other);
        if(catalog.CardRarity(card.Template.TemplateId) is null)
            throw new LocalExpertException("请放入怪物卡片。");
        uint recipe=request.Recipe;
        if(catalog.Formula(recipe) is not {Enchant:true} || table.CardRecipes.All(x=>x.Recipe!=recipe))
            throw new LocalExpertException("该卡片没有可用的附魔资料。");
        var formula=catalog.Formula(recipe)??throw new LocalExpertException("该配方不可用。");
        if(!formula.Enchant||formula.Crystal==0||formula.Crystals==0)
            throw new LocalExpertException("该配方不是宝珠制作配方。");
        var crystal=LocalItemRules.All(before).FirstOrDefault(x=>x.Location==0&&x.Template.TemplateId==formula.Crystal
            &&x.Count>=formula.Crystals&&LocalItemQuickSlots.OpenInventory(x,before))
            ??throw new LocalExpertException("缺少制作宝珠所需的催化剂。");
        var enchant=Enchant(before,new LocalExpertCommand(LocalExpertAction.Enchant)
            {Recipe=recipe,Slot=request.Other,Other=crystal.Slot},state,table,rank,character.Level,useMachine:false);
        var next=character with {Gameplay=character.Gameplay with {ExpertJob=enchant.Progress}};
        LocalAssetsSnapshot assets;
        try{assets=LocalAssetsRules.PlanChange(account,before,enchant.Debits,enchant.Grants,new(Gold:0),
            receipt:null,nextCharacter:next,preferQuickSlots:false);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason){throw new LocalExpertException("背包空间不足。");}
        uint bead=table.CardBeads.GetValueOrDefault(card.Template.TemplateId);
        uint quantity=enchant.Grants.Aggregate(0u,(total,row)=>total+row.Count);
        return (next,assets,new LocalExpertResult(bead,quantity,enchant.Result.Successes,enchant.Result.Failed,
            0,enchant.Result.Succeeded));
    }
    // before 是出卡片和材料的一方，state/table/rank/level 是附魔师本人。
    private EnchantWork Enchant(LocalAssetsSnapshot before,LocalExpertCommand request,LocalExpertJobState state,LocalExpertJobTable table,int rank,int level,bool useMachine=true)
    {
        if(state.Job!=1)throw new LocalExpertException("只有附魔师可以附魔。");
        int column=table.CardRecipes.ToList().FindIndex(x=>x.Recipe==request.Recipe);
        if(column<0||catalog.Formula(request.Recipe) is not {} formula||!LocalExpertJobRules.Recipes(state,level,table).Contains(request.Recipe))
            throw new LocalExpertException("尚未学会对应的附魔卷轴。",7);
        if(useMachine&&state.Endurance<1)throw new LocalExpertException("附魔机耐久不足，请先维修。",22);
        if(!table.CardRates.TryGetValue(rank,out var odds)||column>=odds.Rates.Length||odds.Rates[column]<=0)throw new LocalExpertException("副职业等级不足。",7);
        if(request.Slot==request.Other)throw new LocalExpertException("附魔选择重复。");
        var card=At(before,request.Slot);var target=At(before,request.Other);
        if(catalog.CardRarity(card.Template.TemplateId) is null)(card,target)=(target,card);
        if(catalog.CardRarity(card.Template.TemplateId) is not {} rarity)throw new LocalExpertException("请放入怪物卡片。");
        if(rarity!=table.CardRecipes[column].Rarity)throw new LocalExpertException("卡片品级与所选卷轴不符。");
        if(card.Attributes.Locked||target.Attributes.Locked)throw new LocalExpertException("所选物品已锁定，请先解除锁定。");
        uint cardId=card.Template.TemplateId;
        if(!table.CardBeads.TryGetValue(cardId,out uint bead))throw new LocalExpertException("该卡片没有可用的附魔资料。");
        byte stage=card.Attributes.EnchantUpgradeCount;
        var ranked=stage==0?null:crafting.FindEnchant(bead);
        if(!LocalEquipmentCraftRules.Available(card)||card.Raw119[18]!=stage||stage>0&&
            (card.Count!=1||ranked is null||ranked.CardTemplateId!=cardId||!ranked.UpgradeLevels.Contains(stage)))
            throw new LocalExpertException("卡片升级资料无效。");
        bool success=Chance(odds.Rates[column]);
        var progress=useMachine?(state with {Endurance=state.Endurance-1}):state;
        if(success)progress=LocalExpertJobRules.Gain(progress,level,table,Next(odds.Minimum,odds.Maximum+1));
        var debits=LocalExpertJobRules.Take(before,formula.Inputs);
        // 失败时只损耗材料和机器耐久；没有原版抓包能证明卡片会消失，保留卡片。
        if(success)debits=debits.Add(new(card.InstanceId,1,card));
        var result=new LocalExpertResult(cardId,1,success?1u:0,success?0u:1,progress.Experience-state.Experience,success);
        if(target.Template.TemplateId==formula.Crystal)
        {
            // 卡片加灵魂精髓：制作可交易的宝珠。
            if(success)debits=debits.AddRange(LocalExpertJobRules.Take(before,[new(formula.Crystal,formula.Crystals)]));
            var product=success?Grant(bead,1):null;
            if(product!=null&&ranked!=null)
                product=LocalMonsterCardRules.RankedGrant(product,stage,ranked.UpgradeLevels.Max());
            return new(debits,product==null?[]:[product],progress,result,cardId,stage);
        }
        var definition=crafting.FindEnchant(bead)??throw new LocalExpertException("该卡片没有可用的附魔资料。");
        crafting.PrepareUse(target.Template.TemplateId,bead);
        if(definition.CardTemplateId!=cardId||!LocalEquipmentCraftRules.Available(target)||!LocalEquipmentCraftRules.UpgradeShape(target)
            ||crafting.FindEquipment(target.Template.TemplateId) is not {} equipment
            ||!equipment.CanEnchant
            ||!definition.EquipmentTypes.Contains(equipment.EquipmentType,StringComparer.OrdinalIgnoreCase)
            ||!definition.TargetTemplateIds.IsEmpty&&!definition.TargetTemplateIds.Contains(equipment.TemplateId)
            ||!definition.LimitedTemplateIds.IsEmpty&&!definition.LimitedTemplateIds.Contains(equipment.TemplateId))
            throw new LocalExpertException("该卡片不能附魔到所选装备。",10);
        return new(debits,[],progress,success?result with {Enchanted=target.InstanceId}:result,cardId,stage);
    }
}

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
/// <summary>BonusGroup/BigWinGroup 是附加产物、大成功表的组号（不是品级），0 表示没有。</summary>
public sealed record LocalExpertExtract(uint Product,double Scale,int BonusGroup,int BigWinGroup);
/// <summary>组内按等级区间和权重抽一种，命中率为百分比。</summary>
public sealed record LocalExpertBonus(int Group,int Low,int High,uint Item,int Weight,double Rate);
public sealed record LocalExpertTool(byte Job,int Level,int Rank);
/// <summary>Souls 是公共分解表给该品级的灵魂产物（史诗必出史诗灵魂），分解师的分解机与 NPC 分解共用。</summary>
public sealed record LocalExpertEquipment(int Rarity,int Level,double Value)
{
    public Func<Random?,IReadOnlyDictionary<uint,uint>>? Souls {get;init;}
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
    public (int Level,uint Item,uint Count) RepairKit {get;init;}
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

public enum LocalExpertAction {Produce,Learn,Repair,KitRepair,Upgrade,GiveUp,Enchant,Extract,SelfDisassemble}
public sealed record LocalExpertCommand(LocalExpertAction Action):SessionCommand
{
    public uint Recipe {get;init;}
    public ushort Count {get;init;}
    public ushort Slot {get;init;}
    public ushort Other {get;init;}
    public uint Npc {get;init;}
    public ImmutableArray<ushort> Slots {get;init;}=[];
}
public sealed record LocalExpertResult(uint Item=0,uint Quantity=0,uint Successes=0,uint Failed=0,int Experience=0,bool Succeeded=true)
{
    public ImmutableArray<(ushort Slot,uint Template,uint Granted)> Rewards {get;init;}=[];
    public Guid Enchanted {get;init;}
}
public sealed record LocalExpertOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,LocalExpertResult? Result=null,
    string? Reason=null,ushort Error=20):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Status=="Applied"&&Account is not null&&Assets is not null?[Account,Assets]:[];
}
/// <summary>玩家可读的拒绝原因与客户端错误码。</summary>
public sealed class LocalExpertException(string message,ushort code=20):Exception(message){public ushort Code=>code;}

public sealed class LocalExpertJobExecutor(ILocalAssetsStore store,ILocalExpertJobCatalog catalog,ILocalEquipmentCraftCatalog crafting,
    Func<uint,LocalItemTemplate?> templates,Action<LocalCharacter,uint> requireNpc,ICommandExecutor inner,Random? random=null):ICommandExecutor
{
    private int Next(int low,int high)=>random?.Next(low,high)??RandomNumberGenerator.GetInt32(low,high);
    private bool Chance(double percent)=>percent>0&&Next(0,1_000_000)<percent*10_000;

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalExpertCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string status,string? reason=null,ushort code=20)=>new("LocalExpertJob",new LocalExpertOutcome(status,Reason:reason,Error:code));
        if(context.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account||!LocalEntryRules.Owns(account,context.SessionId))return Fail("Lease");
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail("Rejected","副职业操作只能在城镇进行。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            var (nextCharacter,next,result)=Plan(account,character,before,request);
            var write=result.Enchanted!=Guid.Empty
                ?await store.PrepareExpertEnchantAsync(account,before,nextCharacter,next,result.Enchanted,token)
                :await store.PrepareGameplayChangeAsync(account,before,nextCharacter,next,token);
            try{return new("LocalExpertJob",Prepared:new Prepared(write,account,before,nextCharacter,next,result));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail("Lease");}
        catch(LocalEntryPersistenceException ex){return Fail("Persistence",ex.Phase);}
        catch(LocalExpertException ex){return Fail("Rejected",ex.Message,ex.Code);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason){return Fail("Rejected","背包空间不足。");}
        catch(InvalidDataException ex){return Fail("Rejected",ex.Message);}
        catch(OverflowException){return Fail("Rejected","数量超出上限。");}
    }

    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
            LocalAssetsSnapshot planned,LocalExpertResult result)
        {
            _write=write;
            LocalPreparedGameplayProof.Validate(write,account,before,character,planned);
            Success=new("LocalExpertJob",new LocalExpertOutcome("Applied",write.ProposedAccount,write.ProposedAssets,result));
        }
        public CommandEffect? Commit()
        {
            try{_write.Commit();return null;}
            catch(LocalEntryPersistenceException ex){Dispose();return new("LocalExpertJob",new LocalExpertOutcome("Persistence",Reason:ex.Phase));}
        }
        public void Dispose()=>_write.Dispose();
    }

    private LocalAssetGrant Grant(uint item,uint count)
    {
        var template=templates(item)??throw new LocalExpertException("产物资源不可用。");
        return LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UtcNow,template.Kind==LocalItemKind.Stackable?0:(uint)Next(1,999_999_999)) with {Detail=[]};
    }
    private static LocalItemAsset At(LocalAssetsSnapshot assets,ushort slot)
        =>LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==slot)??throw new LocalExpertException("所选背包格是空的。");
    private static uint Held(LocalAssetsSnapshot assets,uint template)
        =>(uint)Math.Min(uint.MaxValue,LocalItemRules.All(assets).Where(x=>x.Location==0&&x.Template.TemplateId==template).Sum(x=>(long)x.Count));

    private (LocalCharacter Character,LocalAssetsSnapshot Assets,LocalExpertResult Result) Plan(LocalAccountSnapshot account,LocalCharacter character,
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
        LocalAssetsSnapshot Change(LocalCharacter target,ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,long gold=0)
        {
            if(gold<0&&before.Gold+gold<0)throw new LocalExpertException("金币不足。",19);
            return LocalAssetsRules.PlanChange(account,before,debits,grants,new(Gold:gold),nextCharacter:target);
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
                return (next,Change(next,[new(source.InstanceId,1,source)],[]),new(request.Recipe,1));
            }
            case LocalExpertAction.Produce:
            {
                if(request.Count is <1 or >999||request.Other!=ushort.MaxValue)throw new LocalExpertException("不支持的制作数量或催化剂。");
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
                var assets=Change(next,LocalExpertJobRules.Take(before,inputs,request.Count),made==0?[]:[Grant(formula.Product,amount)]);
                return (next,assets,new(formula.Product,amount,made,request.Count-made,progress.Experience-state.Experience));
            }
            case LocalExpertAction.Enchant:return Enchant(account,character,before,request,state,table,rank,With,Change);
            case LocalExpertAction.Repair or LocalExpertAction.KitRepair or LocalExpertAction.Upgrade:
            {
                if(state.Job is not (1 or 3)||table.Machines.IsEmpty)throw new LocalExpertException("当前副职业没有机器。",22);
                int grade=LocalExpertJobRules.Grade(state,character.Level,table),full=LocalExpertJobRules.Capacity(grade,table);
                if(request.Action==LocalExpertAction.Upgrade)
                {
                    if(state.Job!=3||grade>=rank||grade>=table.UpgradeCosts.Length)throw new LocalExpertException("分解机等级不能高于副职业等级。",22);
                    var upgraded=With(state with {Grade=grade+1,Endurance=LocalExpertJobRules.Capacity(grade+1,table)});
                    return (upgraded,Change(upgraded,[],[],-(long)table.UpgradeCosts[grade]),new());
                }
                if(state.Endurance>=full)throw new LocalExpertException("机器耐久已满。",22);
                var repaired=With(state with {Grade=grade,Endurance=full});
                if(request.Action==LocalExpertAction.Repair)
                    return (repaired,Change(repaired,[],[],-(long)table.Machines[Math.Min(grade,table.Machines.Length)-1].Price),new());
                if(table.RepairKit is not {Item:>0} kit||character.Level<kit.Level)throw new LocalExpertException("当前不能使用维修道具。",22);
                return (repaired,Change(repaired,LocalExpertJobRules.Take(before,[new(kit.Item,kit.Count)]),[]),new());
            }
            case LocalExpertAction.GiveUp:
            {
                if(state.Abandoned==byte.MaxValue)throw new LocalExpertException("放弃次数已达上限。",10);
                uint price=table.GiveUpCosts[Math.Min(state.Abandoned,table.GiveUpCosts.Length-1)];
                var quests=character.Gameplay.Quests;
                var ids=LocalExpertJobRules.Routes.SelectMany(x=>x.Quests).ToArray();
                var next=character with {Gameplay=character.Gameplay with {ExpertJob=LocalExpertJobState.Empty with {Abandoned=(byte)(state.Abandoned+1)},
                    Quests=quests with {Active=quests.Active.RemoveRange(ids),Cleared=quests.Cleared.RemoveRange(ids)}}};
                return (next,Change(next,[],[],-(long)price),new());
            }
            default:
            {
                bool self=request.Action==LocalExpertAction.SelfDisassemble;
                if(request.Slots.IsDefaultOrEmpty||request.Slots.Length>56||request.Slots.Distinct().Count()!=request.Slots.Length)throw new LocalExpertException("分解选择无效。");
                uint tool=0;
                if(self)
                {
                    if(state.Job!=3)throw new LocalExpertException("只有分解师可以使用自己的分解机。");
                    if(state.Endurance<request.Slots.Length)throw new LocalExpertException("分解机耐久不足，请先维修。",22);
                }
                else
                {
                    if(request.Npc!=0)requireNpc(character,request.Npc);
                    var source=At(before,request.Slot);
                    tool=source.Template.TemplateId;
                    if(source.Count!=1||catalog.Tool(tool) is not {} definition||definition.Job!=state.Job)throw new LocalExpertException("当前副职业不能使用该提取器。");
                    if(character.Level<definition.Level||rank<definition.Rank)throw new LocalExpertException($"需要角色 {definition.Level} 级、副职业 {definition.Rank} 级才能使用该提取器。");
                }
                int grade=LocalExpertJobRules.Grade(state,character.Level,table),gain=0;
                var rewards=new Dictionary<uint,uint>();
                void Add(uint item,uint count)=>rewards[item]=checked(rewards.GetValueOrDefault(item)+count);
                var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
                foreach(ushort slot in request.Slots)
                {
                    var row=At(before,slot);
                    if(slot is <9 or >64||row.Count!=1||row.Template.Kind==LocalItemKind.Stackable||row.Attributes.DisjointRestricted)
                        throw new LocalExpertException("请从装备背包选择允许分解的装备。");
                    // C235 与 NPC 普通分解一样销毁整个实例；提取器仍保留原限制。
                    if(!self&&(row.Attributes.Forge!=0||row.Attributes.AmplificationType!=0||row.Attributes.AmplificationValue!=0))
                        throw new LocalExpertException("提取器不能处理锻造或增幅装备。");
                    var item=catalog.Equipment(row.Template.TemplateId);
                    var rule=self?table.Disassembly.GetValueOrDefault((Math.Min(grade,1+table.Disassembly.Keys.Max(x=>x.Grade))-1,item.Rarity))
                        :table.Extraction.GetValueOrDefault((tool,item.Rarity));
                    if(rule is null)throw new LocalExpertException("该品级的装备没有对应的提取产物。");
                    debits.Add(new(row.InstanceId,1,row));
                    Add(rule.Product,(uint)Math.Max(1,Math.Floor(item.Value*rule.Scale/table.BaseConstant)));
                    foreach(var (rows,group,scaled) in new[]{(table.Bonuses,rule.BonusGroup,true),(table.BigWins,rule.BigWinGroup,false)})
                    {
                        var pool=rows.Where(x=>group!=0&&x.Group==group&&item.Level>=x.Low&&item.Level<=x.High).ToArray();
                        if(pool.Length==0)continue;
                        int pick=Next(0,pool.Sum(x=>x.Weight));
                        var bonus=pool.First(x=>(pick-=x.Weight)<0);
                        if(!Chance(bonus.Rate))continue;
                        Add(bonus.Item,scaled&&table.BonusDivisor>0?(uint)Math.Max(1,item.Level/table.BonusDivisor):1);
                    }
                    // 提取器只出提取产物；自己的分解机和 NPC 分解一样给灵魂。
                    if(self&&item.Souls is {} souls)foreach(var soul in souls(random))Add(soul.Key,soul.Value);
                    var experience=self?table.DisassemblyExperience:table.ToolExperience.GetValueOrDefault(tool);
                    gain+=Next(experience.Minimum,experience.Maximum+1);
                }
                var progress=LocalExpertJobRules.Gain(state,character.Level,table,gain);
                if(self)progress=progress with {Grade=grade,Endurance=progress.Endurance-request.Slots.Length};
                var next=With(progress,practice:self);
                var assets=Change(next,debits.ToImmutable(),rewards.Select(x=>Grant(x.Key,x.Value)).ToImmutableArray());
                if(self)next=LocalTitleItemEvents.Disassembled(next,before,assets);
                var projected=rewards.Select(x=>(LocalItemRules.All(assets).Where(r=>r.Location==0&&r.Template.TemplateId==x.Key)
                    .OrderByDescending(r=>r.Slot).First().Slot,x.Key,x.Value)).ToImmutableArray();
                return (next,assets,new(Experience:progress.Experience-state.Experience){Rewards=projected});
            }
        }
    }

    private (LocalCharacter,LocalAssetsSnapshot,LocalExpertResult) Enchant(LocalAccountSnapshot account,LocalCharacter character,LocalAssetsSnapshot before,
        LocalExpertCommand request,LocalExpertJobState state,LocalExpertJobTable table,int rank,Func<LocalExpertJobState,bool,LocalCharacter> with,
        Func<LocalCharacter,ImmutableArray<LocalAssetDebit>,ImmutableArray<LocalAssetGrant>,long,LocalAssetsSnapshot> change)
    {
        if(state.Job!=1)throw new LocalExpertException("只有附魔师可以附魔。");
        int column=table.CardRecipes.ToList().FindIndex(x=>x.Recipe==request.Recipe);
        if(column<0||catalog.Formula(request.Recipe) is not {} formula||!LocalExpertJobRules.Recipes(state,character.Level,table).Contains(request.Recipe))
            throw new LocalExpertException("尚未学会对应的附魔卷轴。",7);
        if(state.Endurance<1)throw new LocalExpertException("附魔机耐久不足，请先维修。",22);
        if(!table.CardRates.TryGetValue(rank,out var odds)||column>=odds.Rates.Length||odds.Rates[column]<=0)throw new LocalExpertException("副职业等级不足。",7);
        if(request.Slot==request.Other)throw new LocalExpertException("附魔选择重复。");
        var card=At(before,request.Slot);var target=At(before,request.Other);
        if(catalog.CardRarity(card.Template.TemplateId) is null)(card,target)=(target,card);
        if(catalog.CardRarity(card.Template.TemplateId) is not {} rarity)throw new LocalExpertException("请放入怪物卡片。");
        if(rarity!=table.CardRecipes[column].Rarity)throw new LocalExpertException("卡片品级与所选卷轴不符。");
        uint cardId=card.Template.TemplateId;
        if(!table.CardBeads.TryGetValue(cardId,out uint bead))throw new LocalExpertException("该卡片没有可用的附魔资料。");
        bool success=Chance(odds.Rates[column]);
        var progress=state with {Endurance=state.Endurance-1};
        if(success)progress=LocalExpertJobRules.Gain(progress,character.Level,table,Next(odds.Minimum,odds.Maximum+1));
        var next=with(progress,success);
        var debits=LocalExpertJobRules.Take(before,formula.Inputs);
        // 失败时只损耗材料和机器耐久；没有原版抓包能证明卡片会消失，保留卡片。
        if(success)debits=debits.Add(new(card.InstanceId,1,card));
        var result=new LocalExpertResult(cardId,1,success?1u:0,success?0u:1,progress.Experience-state.Experience,success);
        if(target.Template.TemplateId==formula.Crystal)
        {
            // 卡片加灵魂精髓：制作可交易的宝珠。
            if(success)debits=debits.AddRange(LocalExpertJobRules.Take(before,[new(formula.Crystal,formula.Crystals)]));
            return (next,change(next,debits,success?[Grant(bead,1)]:[],0),result);
        }
        var definition=crafting.FindEnchant(bead)??throw new LocalExpertException("该卡片没有可用的附魔资料。");
        crafting.PrepareUse(target.Template.TemplateId,bead);
        if(definition.CardTemplateId!=cardId||!LocalEquipmentCraftRules.Ordinary(target with {Attributes=target.Attributes with {MagicSeal=null}})
            ||crafting.FindEquipment(target.Template.TemplateId) is not {} equipment
            ||!definition.EquipmentTypes.Contains(equipment.EquipmentType,StringComparer.OrdinalIgnoreCase)
            ||!definition.TargetTemplateIds.IsEmpty&&!definition.TargetTemplateIds.Contains(equipment.TemplateId)
            ||!definition.LimitedTemplateIds.IsEmpty&&!definition.LimitedTemplateIds.Contains(equipment.TemplateId)
            ||target.Attributes.Durability==0&&target.Template.MaximumDurability>0)throw new LocalExpertException("该卡片不能附魔到所选装备。",10);
        var assets=change(next,debits,[],0);
        if(success)
        {
            var rows=LocalItemRules.All(assets).ToList();
            int at=rows.FindIndex(x=>x.InstanceId==target.InstanceId);
            rows[at]=LocalEquipmentCraftRules.WithAttributes(rows[at],rows[at].Attributes with {Enchantment=cardId,EnchantUpgradeCount=0});
            assets=LocalItemRules.WithItems(assets,rows);
            result=result with {Enchanted=target.InstanceId};
        }
        return (next,assets,result);
    }
}

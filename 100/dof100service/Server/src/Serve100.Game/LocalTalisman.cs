using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>runebook.etc 的一件符文或护石。Family：0 符文，1 护石，2 圣痕护石。</summary>
public sealed record LocalRuneEntry(uint Template,byte Family,byte Rarity,byte Job,byte Grow,int Skill,int Level,byte Camp)
{
    public bool Rune=>Family==0;
    public bool Own(LocalCharacter character)=>Job==character.Job&&Grow==LocalTalismanRules.Branch(character);
    public bool Wearable(LocalCharacter character)=>Own(character)&&character.Level>=Level;
}
public sealed record LocalRuneCompoundRule(byte Family,byte Mode,byte Rarity,int Count,int Price,int UpgradeRate,int OwnRate);
public sealed record LocalRuneDrawRule(byte Family,int Mode,int OwnRate,ImmutableArray<(byte Rarity,int Weight)> Rarities);
public sealed record LocalRuneBox(uint Template,byte Family,int Mode);

public interface ILocalTalismanCatalog
{
    LocalTalismanRules Rules {get;}
    /// <summary>只解析这一件道具，不触发整本符文表的读取。</summary>
    LocalRuneBox? Box(uint template);
    int EquipmentRarity(uint template);
}

/// <summary>列表 46：护石 0..79，符文 80..319，符文孔 320..328。列表 3：护石 34..36。</summary>
public sealed record LocalTalismanRow(byte List,ushort Slot,uint Template,string Instance,ImmutableArray<byte> Sockets,bool Locked=false)
{
    public const ushort FirstRune=80,FirstSocket=320,LastSocket=328,FirstWorn=34,LastWorn=36;
    public bool Worn=>List==3;
    public bool Socketed=>List==46&&Slot>=FirstSocket;
    public ushort ParentSlot=>(ushort)(FirstWorn+(Slot-FirstSocket)/3);
    public bool Valid=>Template is >0 and <uint.MaxValue&&!string.IsNullOrEmpty(Instance)&&!Sockets.IsDefault&&Sockets.Length==8
        &&(List==46?Slot<=LastSocket:List==3&&Slot is >=FirstWorn and <=LastWorn);
    public bool Same(LocalTalismanRow other)=>List==other.List&&Slot==other.Slot&&Template==other.Template&&Locked==other.Locked
        &&Instance==other.Instance&&Sockets.AsSpan().SequenceEqual(other.Sockets.AsSpan());
}
public sealed record LocalTalismanChange(ImmutableArray<LocalTalismanRow> Remove,ImmutableArray<LocalTalismanRow> Put);
public interface ILocalTalismanStore
{
    Task<(ImmutableArray<LocalTalismanRow> Rows,LocalAssetsSnapshot? Assets)> ReadTalismanRowsAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareTalismanChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalTalismanChange change,CancellationToken token);
}
/// <summary>会话里的护石快照，只用于角色投影；写入始终以存档行为准。</summary>
public sealed record LocalTalismanState(Guid Owner,long Epoch,int Character,ImmutableArray<LocalTalismanRow> Rows):IModuleState
{
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==Owner&&account.Epoch==Epoch&&account.Selected?.Id==Character;
}

public enum LocalTalismanAction { Inventory,Open,Move,Sort,Socket,Unsocket,Compound,AutoCompound,Refine,Retune,Exchange,Upgrade,Select }
public sealed record LocalTalismanSelection(LocalGiftBoxDefinition Box,byte Category,byte Subcategory);
public sealed record LocalTalismanCommand(LocalTalismanAction Action):SessionCommand
{
    public LocalTalismanSelection? Selection {get;init;}
    public byte Family {get;init;}
    public byte Mode {get;init;}
    public bool IncludeOwn {get;init;}
    public int Rarity {get;init;}
    public ImmutableArray<ushort> Slots {get;init;}=[];
    public uint Template {get;init;}
    public uint Target {get;init;}
    public ushort? ToolSlot {get;init;}
    public uint Tool {get;init;}
    // 移动：目标槽 FFFF 表示由服务器找空位。
    public byte SourceList {get;init;}
    public byte DestinationList {get;init;}
    public bool ReverseUnequip {get;init;}
}
public sealed record LocalTalismanAward(LocalTalismanRow Row,bool Upgraded);
public sealed record LocalTalismanOutcome(string Status,string? Reason=null,LocalTalismanState? State=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,ImmutableArray<LocalTalismanAward> Awards=default,
    ushort Destination=0):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>State is null?[]:Account is not null&&Assets is not null?[Account,Assets,State]:[State];
}
public sealed record LocalTalismanPlan(LocalTalismanChange Change,LocalAssetsSnapshot Next,ImmutableArray<LocalTalismanAward> Awards,ushort Destination=0);

/// <summary>规则拒绝。Message 直接作为公告发给玩家。</summary>
public sealed class LocalTalismanException(string message):Exception(message);

public sealed partial class LocalTalismanRules
{
    public const uint NightDust=10317419,Cordierite=10312876,RefineShard=490014022,Retuner=10317421,
        RuneCompounder=10317914,StigmaCompounder=10317913,StigmaSelectionBox=490019755;
    private readonly ImmutableDictionary<uint,LocalRuneEntry> _entries;
    private readonly Dictionary<(byte,byte),LocalRuneEntry[]> _pools;
    private readonly Dictionary<(byte,byte,byte),LocalRuneCompoundRule> _compound;
    private readonly Dictionary<(byte,int),LocalRuneDrawRule> _draws;
    private readonly Dictionary<int,uint> _refine;

    public LocalTalismanRules(IEnumerable<LocalRuneEntry> entries,IEnumerable<LocalRuneCompoundRule> compound,
        IEnumerable<LocalRuneDrawRule> draws,IEnumerable<KeyValuePair<int,uint>> refineCosts)
    {
        _entries=entries.ToImmutableDictionary(x=>x.Template);
        _pools=_entries.Values.OrderBy(x=>x.Template).GroupBy(x=>(x.Family,x.Rarity)).ToDictionary(g=>g.Key,g=>g.ToArray());
        _compound=compound.ToDictionary(x=>(x.Family,x.Mode,x.Rarity));
        _draws=draws.ToDictionary(x=>(x.Family,x.Mode));
        _refine=refineCosts.ToDictionary(x=>x.Key,x=>x.Value);
    }
    public int Count=>_entries.Count;
    public LocalRuneEntry? Find(uint template)=>_entries.GetValueOrDefault(template);
    public LocalRuneEntry? SelectionEntry(LocalGiftBoxDefinition box,LocalGiftBoxCategory category,uint target)
        =>box is {Template.TemplateId:StigmaSelectionBox,SelectionCount:1,RandomUse:false,Usage:null,Materials.IsEmpty:true}
            &&category is {UnavailableReason:null,RequiredItems.IsEmpty:true}
            &&category.Rewards.Any(r=>r.TemplateId==target&&r.Count==1)
            &&Find(target) is {Family:2,Rarity:3} entry?entry:null;
    public LocalRuneCompoundRule? Compound(byte family,byte mode,int rarity)=>_compound.GetValueOrDefault((family,mode,(byte)rarity));
    public LocalRuneDrawRule? Draw(LocalRuneBox box)=>_draws.GetValueOrDefault((box.Family,box.Mode));

    // 黑暗武士和缔造者没有转职分支，runebook 里记为 0。
    public static byte Branch(LocalCharacter character)
        =>character.Job is 9 or 10?(byte)0:(byte)(character.Gameplay.Progression.GrowType&15);
    private static bool Assigned(LocalCharacter character)=>character.Job is 9 or 10||Branch(character)>0;

    private LocalRuneEntry Pick(byte family,byte rarity,LocalCharacter character,int ownRate,Func<int,int> random)
    {
        if(!_pools.TryGetValue((family,rarity),out var pool))throw new LocalTalismanException("没有可产出的符文或护石。");
        // 道具说明：未转职角色开启时从所有护石中随机。
        if(Assigned(character))
        {
            bool own=random(10000)<ownRate;
            pool=pool.Where(x=>x.Own(character)==own).ToArray();
            if(pool.Length==0)throw new LocalTalismanException("没有可产出的符文或护石。");
        }
        return pool[random(pool.Length)];
    }

    // 同技能、同组织的上一档：神器护石换圣痕，稀有符文升神器。
    public LocalRuneEntry? UpgradeOf(LocalRuneEntry source)
    {
        if(source is not ({Family:1,Rarity:3} or {Family:0,Rarity:2}))return null;
        var found=_pools.GetValueOrDefault((source.Rune?(byte)0:(byte)2,(byte)3))?.Where(x=>x.Job==source.Job&&x.Grow==source.Grow
            &&x.Skill==source.Skill&&x.Camp==source.Camp).Take(2).ToArray();
        return found is [{} only]?only:null;
    }

    public static ImmutableArray<byte> RandomSockets(Func<int,int> random)
    {
        byte[] camps=[1,2,3,4,5];
        for(int i=0;i<3;i++)
        {
            int other=i+random(camps.Length-i);
            (camps[i],camps[other])=(camps[other],camps[i]);
        }
        // 存档的八字节对应库存行 +112..119，孔位占其中第 2..4 字节。
        return [0,0,camps[0],camps[1],camps[2],0,0,0];
    }
    private static LocalTalismanRow Create(List<LocalTalismanRow> rows,LocalRuneEntry entry,Func<int,int> random)
    {
        var row=new LocalTalismanRow(46,Free(rows,entry.Rune),entry.Template,Guid.NewGuid().ToString("D"),
            entry.Rune?ImmutableArray.Create(new byte[8]):RandomSockets(random));
        rows.Add(row);
        return row;
    }
    private static ushort Free(List<LocalTalismanRow> rows,bool rune)
    {
        var used=rows.Where(x=>x.List==46).Select(x=>x.Slot).ToHashSet();
        for(ushort slot=rune?LocalTalismanRow.FirstRune:(ushort)0;slot<(rune?LocalTalismanRow.FirstSocket:LocalTalismanRow.FirstRune);slot++)
            if(!used.Contains(slot))return slot;
        throw new LocalTalismanException(rune?"符文栏已满。":"护石栏已满。");
    }

    public LocalTalismanPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,ImmutableArray<LocalTalismanRow> stored,
        LocalTalismanCommand request,Func<uint,LocalRuneBox?> boxes,Func<uint,int> equipmentRarity,DateTimeOffset now,Func<int,int>? random=null)
    {
        random??=RandomNumberGenerator.GetInt32;
        var character=account.Selected!;
        var rows=stored.ToList();
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var awards=ImmutableArray.CreateBuilder<LocalTalismanAward>();
        long gold=0;
        ushort destination=0;

        LocalTalismanRow Take(byte list,int slot,uint? template=null)
        {
            var row=rows.SingleOrDefault(x=>x.List==list&&x.Slot==slot)??throw new LocalTalismanException("找不到所选的护石或符文，请重新打开背包。");
            if(template is {} expected&&row.Template!=expected)throw new LocalTalismanException("所选的护石或符文已变化，请重新打开背包。");
            if(row.Locked)throw new LocalTalismanException("物品已锁定。");
            return row;
        }
        LocalRuneEntry Info(LocalTalismanRow row)=>Find(row.Template)??throw new LocalTalismanException("该物品不在本版符文护石表中。");
        LocalItemAsset Stack(int slot,uint template,uint count)
        {
            var item=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
            if(item is null||item.Template.TemplateId!=template||item.Template.Kind!=LocalItemKind.Stackable||item.Count<count
                ||item.Attributes.Locked||item.Attributes.ExpiresAt is {} until&&until<=now.ToUnixTimeSeconds())
                throw new LocalTalismanException("所需材料不足或不可用。");
            debits.Add(new(item.InstanceId,count,item));
            return item;
        }
        void Pay(uint template,uint count)
        {
            foreach(var item in before.Items.Where(x=>x.Location==0&&x.Template.TemplateId==template&&!x.Attributes.Locked
                &&!(x.Attributes.ExpiresAt is {} until&&until<=now.ToUnixTimeSeconds())).OrderBy(x=>x.Slot))
            {
                uint part=Math.Min(count,item.Count);
                debits.Add(new(item.InstanceId,part,item));
                if((count-=part)==0)return;
            }
            throw new LocalTalismanException("所需材料不足。");
        }
        void Replace(LocalTalismanRow old,LocalTalismanRow row){rows[rows.IndexOf(old)]=row;}
        void RequireBag(LocalTalismanRow row,LocalRuneEntry info)
        {
            if(row.List!=46||row.Socketed||info.Rune!=(row.Slot>=LocalTalismanRow.FirstRune))
                throw new LocalTalismanException("请先把护石或符文放回背包。");
        }
        void RequireStone(LocalTalismanRow stone)
        {
            var info=Info(stone);
            if(info.Rune||!info.Wearable(character))throw new LocalTalismanException("职业、转职或等级不符合该护石的穿戴条件。");
            if(before.Worn.Any(x=>x.Slot is >=11 and <=23&&equipmentRarity(x.Template.TemplateId)==5)) // 5 勇者，7 神话
                throw new LocalTalismanException("穿戴勇者装备时不能佩戴护石。");
            if(rows.Any(x=>x.Worn&&x.Slot!=stone.Slot&&Find(x.Template) is {} other&&other.Job==info.Job&&other.Grow==info.Grow&&other.Skill==info.Skill))
                throw new LocalTalismanException("不能同时佩戴同一技能的护石。");
        }
        void RequireRune(LocalTalismanRow rune)
        {
            var info=Info(rune);
            if(!info.Rune||!info.Wearable(character))throw new LocalTalismanException("职业、转职或等级不符合该符文的镶嵌条件。");
            if(!rows.Any(x=>x.Worn&&x.Slot==rune.ParentSlot))throw new LocalTalismanException("请先佩戴护石。");
            if(rows.Any(x=>x.Socketed&&x.Slot!=rune.Slot&&x.ParentSlot==rune.ParentSlot&&Find(x.Template) is {} other
                &&other.Job==info.Job&&other.Grow==info.Grow&&other.Skill==info.Skill&&other.Camp==info.Camp))
                throw new LocalTalismanException("同一护石不能镶嵌相同技能、相同组织的符文。");
        }
        // 移动或交换背包内的两格，也用于镶嵌和取下符文。
        void Swap(int from,int to,uint? template)
        {
            var source=Take(46,from,template);
            bool rune=source.Slot>=LocalTalismanRow.FirstRune;
            ushort target=to==ushort.MaxValue?Free(rows,rune):checked((ushort)to);
            if(target==source.Slot||target>LocalTalismanRow.LastSocket||target>=LocalTalismanRow.FirstRune!=rune)
                throw new LocalTalismanException("不能移动到该位置。");
            var other=rows.Any(x=>x.List==46&&x.Slot==target)?Take(46,target):null;
            var moved=source with {Slot=target};
            Replace(source,moved);
            if(other is not null)Replace(other,other with {Slot=source.Slot});
            foreach(var row in rows.Where(x=>x.Socketed&&(x.Slot==target||x.Slot==source.Slot)).ToArray())RequireRune(row);
            destination=target;
        }
        void Compose(LocalTalismanRow[] inputs,LocalRuneCompoundRule rule,bool free)
        {
            if(!free)gold+=(long)rule.Price*(inputs.Length/rule.Count);
            if(gold>before.Gold)throw new LocalTalismanException("金币不足。");
            foreach(var input in inputs)rows.Remove(input);
            for(int i=0;i<inputs.Length/rule.Count;i++)
            {
                bool upgraded=random(10000)<rule.UpgradeRate;
                var entry=Pick(rule.Family,(byte)(rule.Rarity+(upgraded?1:0)),character,rule.OwnRate,random);
                awards.Add(new(Create(rows,entry,random),upgraded));
            }
        }

        switch(request.Action)
        {
            case LocalTalismanAction.Select when request.Slots is [var slot]&&request.Selection is {} selection:
            {
                var box=selection.Box;
                var source=Stack(slot,StigmaSelectionBox,1);
                LocalGiftBoxRules.ValidateSource(character,before,source,box,now);
                // 目录坐标按礼盒的职业展示顺序排列，并非角色的内部职业编号。
                var category=box.Categories.FirstOrDefault(c=>c.Index==selection.Category&&c.SubIndex==selection.Subcategory);
                if(category is null||SelectionEntry(box,category,request.Target) is not {} entry)
                    throw new LocalTalismanException("所选护石不在该礼盒分类中。");
                awards.Add(new(Create(rows,entry,random),false));
                break;
            }
            case LocalTalismanAction.Open when request.Slots is [var slot]:
            {
                var source=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==slot)??throw new LocalTalismanException("礼盒不存在。");
                var box=boxes(source.Template.TemplateId)??throw new LocalTalismanException("该礼盒没有符文护石奖池。");
                var rule=Draw(box)??throw new LocalTalismanException("该礼盒的奖池在本版资源中不存在。");
                if(character.Level<source.Template.MinimumLevel||(source.Template.UsableJobs&(1<<character.Job))==0)
                    throw new LocalTalismanException("职业或等级不符合使用条件。");
                Stack(slot,source.Template.TemplateId,1);
                int pick=random(rule.Rarities.Sum(x=>x.Weight));
                byte rarity=rule.Rarities.First(x=>(pick-=x.Weight)<0).Rarity;
                awards.Add(new(Create(rows,Pick(box.Family,rarity,character,rule.OwnRate,random),random),false));
                break;
            }
            case LocalTalismanAction.Move when request.Slots is [var from,var to]:
                if(request.SourceList==46&&request.DestinationList==46){Swap(from,to,request.Template);break;}
                bool remove=request.SourceList is 3 or 17;
                if(remove==(request.DestinationList is 3 or 17))throw new LocalTalismanException("不能移动到该位置。");
                {
                    var source=Take(remove?(byte)3:(byte)46,from,request.Template);
                    if(to==ushort.MaxValue)
                        to=remove?Free(rows,false):Enumerable.Range(LocalTalismanRow.FirstWorn,3).Select(x=>(ushort)x)
                            .Where(x=>!rows.Any(r=>r.Worn&&r.Slot==x)).DefaultIfEmpty(ushort.MaxValue).First();
                    if(remove?to>=LocalTalismanRow.FirstRune:to is <LocalTalismanRow.FirstWorn or >LocalTalismanRow.LastWorn)
                        throw new LocalTalismanException("没有可用的护石位置。");
                    byte list=remove?(byte)46:(byte)3;
                    var other=rows.Any(x=>x.List==list&&x.Slot==to)?Take(list,to):null;
                    if(request.ReverseUnequip&&other is not null)
                        throw new LocalTalismanException("护石栏位置已被占用，请重新打开背包。");
                    Replace(source,source with {List=list,Slot=to});
                    if(other is not null)Replace(other,other with {List=source.List,Slot=source.Slot});
                    ushort body=remove?source.Slot:to;
                    if(rows.SingleOrDefault(x=>x.Worn&&x.Slot==body) is {} stone)
                    {
                        RequireStone(stone);
                        foreach(var rune in rows.Where(x=>x.Socketed&&x.ParentSlot==body).ToArray())RequireRune(rune);
                    }
                    else foreach(var rune in rows.Where(x=>x.Socketed&&x.ParentSlot==body).ToArray())
                    {
                        // 空护石位不能保留已镶嵌的符文，放不下时整次拒绝。
                        if(rune.Locked)throw new LocalTalismanException("物品已锁定。");
                        Replace(rune,rune with {Slot=Free(rows,true)});
                    }
                    destination=to;
                }
                break;
            case LocalTalismanAction.Sort:
                foreach(bool rune in new[]{false,true})
                {
                    var page=rows.Where(x=>x.List==46&&!x.Socketed&&x.Slot>=LocalTalismanRow.FirstRune==rune&&!x.Locked)
                        .OrderByDescending(x=>Find(x.Template)?.Rarity??0).ThenBy(x=>x.Template).ThenBy(x=>x.Slot).ToArray();
                    foreach(var row in page)rows.Remove(row);
                    foreach(var row in page)rows.Add(row with {Slot=Free(rows,rune)});
                }
                break;
            case LocalTalismanAction.Socket when request.Slots is [>=LocalTalismanRow.FirstSocket and <=LocalTalismanRow.LastSocket and var socket,
                    >=LocalTalismanRow.FirstRune and <LocalTalismanRow.FirstSocket and var bag]:
                Swap(bag,socket,request.Template);
                break;
            case LocalTalismanAction.Unsocket when request.Slots is [>=LocalTalismanRow.FirstSocket and <=LocalTalismanRow.LastSocket and var socket]:
                Swap(socket,ushort.MaxValue,null);
                destination=socket;
                break;
            case LocalTalismanAction.Compound when request.Slots.Length==3&&request.Slots.Distinct().Count()==3:
            {
                var rule=Compound(request.Family,request.Mode,request.Rarity);
                if(rule is not {Count:3})throw new LocalTalismanException("该品级不能合成。");
                var inputs=request.Slots.Select(slot=>Take(46,slot)).ToArray();
                foreach(var row in inputs)
                {
                    var info=Info(row);
                    RequireBag(row,info);
                    if(info.Family!=rule.Family||info.Rarity!=rule.Rarity||rule.Mode==1&&!info.Own(character))
                        throw new LocalTalismanException("请放入三个同类同品级的材料，本职业合成只接受本职业材料。");
                }
                if(rule.OwnRate==10000&&!Assigned(character))throw new LocalTalismanException("转职后才能进行本职业合成。");
                if(request.Tool!=0)
                {
                    if((rule.Family,request.Tool) is not ((0,RuneCompounder) or (2,StigmaCompounder)))
                        throw new LocalTalismanException("该合成器不能用于所选材料。");
                    Stack(request.ToolSlot??ushort.MaxValue,request.Tool,1);
                }
                Compose(inputs,rule,request.Tool!=0);
                break;
            }
            case LocalTalismanAction.AutoCompound:
            {
                var rule=Compound(request.Family,request.Mode,request.Rarity);
                if(rule is not {Count:3,Price:>0})throw new LocalTalismanException("该品级不能合成。");
                if(rule.OwnRate==10000&&!Assigned(character))throw new LocalTalismanException("转职后才能进行本职业合成。");
                var inputs=rows.Where(x=>x.List==46&&!x.Socketed&&!x.Locked&&Find(x.Template) is {} info&&info.Family==rule.Family
                    &&info.Rarity==rule.Rarity&&(rule.Mode==1?info.Own(character):request.IncludeOwn||!info.Own(character)))
                    .OrderBy(x=>x.Slot).ToArray();
                // 一次最多二十组，金币不够时按付得起的组数执行。
                int groups=(int)Math.Min(20,Math.Min(inputs.Length/3,(long)before.Gold/rule.Price));
                if(groups==0)throw new LocalTalismanException("没有足够的材料或金币进行自动合成。");
                Compose(inputs[..(groups*3)],rule,false);
                break;
            }
            case LocalTalismanAction.Refine or LocalTalismanAction.Retune when request.Slots is [var slot]&&request.ToolSlot is {} toolSlot:
            {
                bool refine=request.Action==LocalTalismanAction.Refine;
                var source=Take(46,slot,refine?null:request.Template);
                var info=Info(source);
                RequireBag(source,info);
                if(!info.Wearable(character)||info.Rune||refine&&info.Family!=1)throw new LocalTalismanException("请放入本职业的护石。");
                uint count=1;
                if(refine&&!_refine.TryGetValue(info.Rarity,out count))throw new LocalTalismanException("该品级的护石不能重锻。");
                Stack(toolSlot,refine?RefineShard:Retuner,count);
                var result=source with {Sockets=RandomSockets(random)};
                Replace(source,result);
                awards.Add(new(result,false));
                break;
            }
            case LocalTalismanAction.Exchange or LocalTalismanAction.Upgrade when request.Slots is [var slot]:
            {
                bool rune=request.Action==LocalTalismanAction.Upgrade;
                if(character.Level<100||(character.Town,character.Area) is not ((92,0) or (93,1)))
                    throw new LocalTalismanException("请在流放者山脉的商人处进行，角色需达到 100 级。");
                var source=Take(46,slot,request.Template);
                var info=Info(source);
                RequireBag(source,info);
                if(info.Rune!=rune||!info.Wearable(character)||UpgradeOf(info) is not {} result||rune&&result.Template!=request.Target)
                    throw new LocalTalismanException(rune?"请放入本职业的稀有符文。":"请放入本职业的魔界大战神器护石。");
                Pay(NightDust,rune?100u:200u);
                Pay(Cordierite,50);
                var changed=source with {Template=result.Template};
                Replace(source,changed);
                awards.Add(new(changed,false));
                break;
            }
            default:throw new LocalTalismanException("请求无效。");
        }

        var removed=stored.Where(x=>!rows.Any(x.Same)).ToImmutableArray();
        var put=rows.Where(x=>!stored.Any(x.Same)).ToImmutableArray();
        var next=debits.Count==0&&gold==0?before
            :LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new(-gold),preferQuickSlots:false);
        return new(new(removed,put),next,awards.ToImmutable(),destination);
    }
}

public sealed class LocalTalismanExecutor(ILocalTalismanStore store,ILocalTalismanCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalTalismanCommand request)return await inner.ExecuteAsync(command,context,token);
        static CommandEffect Fail(string status,string? reason=null)=>new("LocalTalisman",new LocalTalismanOutcome(status,reason));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} character}
            ||!LocalEntryRules.Owns(account,context.SessionId)||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return Fail("Scene","请回到城镇后再操作护石和符文。");
        LocalTalismanState State(LocalAccountSnapshot current,ImmutableArray<LocalTalismanRow> rows)
            =>new(current.OwnerGuid,current.Epoch,current.Selected!.Id,rows);
        try
        {
            bool inventory=request.Action==LocalTalismanAction.Inventory;
            var (stored,before)=await store.ReadTalismanRowsAsync(account,!inventory,token);
            if(inventory)return new("LocalTalisman",new LocalTalismanOutcome("Inventory",State:State(account,stored)));
            if(before is null)return Fail("Unavailable","当前存档不支持护石和符文。");
            var plan=catalog.Rules.Plan(account,before,stored,request,catalog.Box,catalog.EquipmentRarity,(clock??(()=>DateTimeOffset.UtcNow))(),random);
            // 重锻可能抽到原来的孔位：护石行没变，材料仍要扣。
            if(plan.Change.Put.IsEmpty&&plan.Change.Remove.IsEmpty&&ReferenceEquals(plan.Next,before))
                return new("LocalTalisman",new LocalTalismanOutcome("Applied",State:State(account,stored),Account:account,Assets:before));
            var write=await store.PrepareTalismanChangeAsync(account,before,plan.Next,plan.Change,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,plan.Next);
                var rows=stored.Where(x=>!plan.Change.Remove.Any(x.Same)).Concat(plan.Change.Put)
                    .OrderBy(x=>x.List).ThenBy(x=>x.Slot).ToImmutableArray();
                var outcome=new LocalTalismanOutcome("Applied",State:State(write.ProposedAccount,rows),Account:write.ProposedAccount,
                    Assets:write.ProposedAssets,Awards:plan.Awards,Destination:plan.Destination);
                return new("LocalTalisman",Prepared:new Prepared(write,outcome,Fail("Commit","保存失败，物品未变更。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalTalismanException e){return Fail("Rejected",e.Message);}
        catch(LocalEntryPersistenceException){return Fail("Persistence","保存失败，物品未变更。");}
        catch(LocalEntryLeaseException){return Fail("Lease");}
        catch(InvalidDataException e){return Fail("Invalid",e.Message);}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalTalismanOutcome outcome,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalTalisman",outcome);
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){return failure;}}
        public void Dispose()=>write.Dispose();
    }
}

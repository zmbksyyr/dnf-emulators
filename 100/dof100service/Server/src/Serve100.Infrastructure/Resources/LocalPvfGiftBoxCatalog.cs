using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Bounded dependency preparation of ordinary fixed and selection gifts.</summary>
public sealed class LocalPvfGiftBoxCatalog
{
    private const int MaximumTemplates=1<<20;
    private readonly object _prepareGate=new();
    private readonly CommerceResourceTexts _resources;
    private HashSet<uint>? _broadcastItems;
    private HashSet<uint> BroadcastItems=>_broadcastItems??=GiftResourceScript.Integers(
        new GiftResourceScript(_resources.OptionalText("etc/broadcastitem.etc")??"").Section("common items"),true).ToHashSet();
    private readonly HashSet<uint> _prepared=[];
    private int _dependencyCount;
    internal static bool IsUseSource(GiftResourceScript script,string text)
        =>script.Fields.Any(f=>f.Name=="stackable type"&&(IsSelectionType(f.Value)
            ||IsPackageType(f.Value)||LocalPvfRandomGiftPools.IsRandomType(f.Value)))
            ||script.Fields.Any(f=>f.Name=="action type"&&(f.Value is "`[class change]`" or "`[jumping lv]`"
                ||LocalQuestTicketResources.IsTicket(text)));
    private ImmutableDictionary<uint,LocalGiftBoxDefinition> _definitions=ImmutableDictionary<uint,LocalGiftBoxDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalQuestTicketDefinition> _tickets=ImmutableDictionary<uint,LocalQuestTicketDefinition>.Empty;
    private ImmutableDictionary<uint,LocalLevel100CapsuleDefinition> _levelCapsules=ImmutableDictionary<uint,LocalLevel100CapsuleDefinition>.Empty;
    private ImmutableDictionary<uint,LocalClassTicketDefinition> _classTickets=ImmutableDictionary<uint,LocalClassTicketDefinition>.Empty;
    public LocalClassTicketDefinition? GetClassTicket(uint template)=>_classTickets.GetValueOrDefault(template);
    private ImmutableDictionary<uint,byte> _attachTypes=ImmutableDictionary<uint,byte>.Empty;
    private readonly record struct SpecialKey(uint Id,uint Model,long Period);
    private ImmutableDictionary<SpecialKey,LocalGiftSpecialProduct> _specialProducts=ImmutableDictionary<SpecialKey,LocalGiftSpecialProduct>.Empty;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _abilityCases;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfGiftBoxCatalog(PvfResourceProvider resources):this(new CommerceResourceTexts(resources)) { }
    internal LocalPvfGiftBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public IEnumerable<LocalGiftBoxDefinition> Definitions=>_definitions.Values;
    public IEnumerable<uint> TemplateIds=>_templates.Keys;
    public IReadOnlyDictionary<uint,LocalItemTemplate> Templates=>_templates;
    public ImmutableDictionary<uint,LocalQuestTicketDefinition> Tickets=>_tickets;
    public LocalLevel100CapsuleDefinition? Level100Capsule=>GetLevelCapsule(LocalLevel100CapsuleRules.TemplateId);
    public IReadOnlyDictionary<uint,LocalLevel100CapsuleDefinition> LevelCapsules=>_levelCapsules;
    public LocalLevel100CapsuleDefinition? GetLevelCapsule(uint template)=>_levelCapsules.GetValueOrDefault(template);
    public IEnumerable<LocalGiftSpecialProduct> SpecialProducts=>_specialProducts.Values;
    public IReadOnlyDictionary<uint,string> UnavailableReasons=>_unavailable;
    public LocalGiftBoxDefinition? Get(uint id)=>_definitions.GetValueOrDefault(id);
    public LocalGiftSpecialProduct? GetSpecialProduct(uint id)=>_specialProducts.GetValueOrDefault(new(id,0,0));
    public LocalGiftSpecialProduct? PrepareSpecialProduct(uint id)
    {
        lock(_prepareGate)
        {
            PrepareCore([],id);
            return GetSpecialProduct(id);
        }
    }

    // The host supplies current stored/quest/shop/GM roots. No archive-wide scan.
    // The instance owns only these bounded immutable snapshots and borrows the provider lifetime.
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_prepareGate)return PrepareCore(roots);
    }
    internal bool PrepareSource(uint id){Prepare([id]);return _templates.ContainsKey(id);}
    internal HashSet<uint> PrepareAdditional(uint id)
    {
        lock(_prepareGate)
        {
            var added=new HashSet<uint>();
            if(!_prepared.Contains(id))PrepareCore([id],added:added);
            return added;
        }
    }
    private sealed record PreparedGiftTemplate(LocalItemTemplate? Template,string? Error);
    private sealed record GiftSource(bool Equipment,string Text,string Hash,PreparedGiftTemplate Parsed,GiftResourceScript? Script);
    /// <summary>只读取和解析，不改目录状态，可以在多个线程上提前执行。</summary>
    private GiftSource? Load(uint id)
    {
        string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;
        path??=_resources.TryResolve("stackable",id);
        if(path is null)return null;
        string text=_resources.Text(path),hash=_resources.Hash(path);
        // 8736 礼盒的三个选项已经在抽罐表中。只登记未开启的罐，实际抽取仍由抽罐表处理。
        bool trialJar=!equipment&&id is >=490018171 and <=490018173;
        string key=id.ToString(CultureInfo.InvariantCulture)+"|"+path;
        var parsed=_resources.Cached("gift-template",key,()=>
        {
            try
            {
                var (definition,qualificationPath)=equipment?LocalPvfGiftItemTemplates.ResolveImport(_resources,path,text):(text,path);
                var tokens=LocalPvfItemTemplates.HasQualificationField(definition)?_resources.WeaponRequirementTokens(qualificationPath):null;
                return new PreparedGiftTemplate(LocalPvfGiftItemTemplates.Parse(id,equipment,definition,hash,tokens,lotteryCatalogSource:trialJar),null);
            }
            catch(InvalidDataException error){return new PreparedGiftTemplate(null,error.Message);}
        });
        return new(equipment,text,hash,parsed,parsed.Template is null?null:new GiftResourceScript(text));
    }
    private int PrepareCore(IEnumerable<uint> roots,uint? specialRoot=null,HashSet<uint>? added=null)
    {
        var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
        var attachTypes=_attachTypes.ToBuilder();
        var specialProducts=_specialProducts.ToBuilder();
        var tickets=_tickets.ToBuilder();
        var capsules=_levelCapsules.ToBuilder();
        var classTickets=_classTickets.ToBuilder();
        var prepared=added??new HashSet<uint>();
        int dependencies=0;
        var active=new HashSet<uint>();
        void Visit(uint id,GiftSource? ready=null)
        {
            if(_prepared.Contains(id)||prepared.Contains(id))return;
            prepared.Add(id);active.Add(id);
            try
            {
                var source=ready??Load(id);
                if(source is null){unavailable[id]="Gift template is absent from the resource indices";return;}
                var (equipment,text,hash,parsedTemplate,loaded)=source;
                if(parsedTemplate.Template is not {} template||loaded is not {} script){unavailable[id]=parsedTemplate.Error??"";return;}
                templates[id]=template;
                string attach=script.Last("attach type");
                // Startup also visits unrelated shop/equipment roots to classify
                // acquisition. Only use sources and their dependencies take slots.
                if(active.Count>1||!equipment&&IsUseSource(script,text))
                {
                    if(_dependencyCount+dependencies>=MaximumTemplates)throw new InvalidDataException("Gift dependency preparation exceeds its template budget");
                    dependencies++;
                }
                // 契约道具（霸王/达人/晶/成长）：登记到运行时契约表，开礼包时按天数激活。
                if(!equipment)LocalPvfContractResources.Register(_resources,id,script);
                attachTypes[id]=LocalPvfGiftSpecialResources.Attachment(attach);
                if(equipment)return;
                if(LocalQuestTicketResources.IsTicket(text))
                {
                    try{tickets[id]=LocalQuestTicketResources.Parse(id,text,hash);}
                    catch(InvalidDataException){/* 读不懂的使用效果不影响取得道具本身。 */}
                }
                if(script.Last("action type")=="`[class change]`")
                {
                    try{classTickets[id]=LocalClassTicketResources.Parse(template,text);}
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                if(script.Last("action type")=="`[jumping lv]`")
                {
                    try
                    {
                        capsules[id]=LocalLevel100CapsuleResources.Parse(template,text);
                    }
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                string type=UseType(script);
                if(!IsSelectionType(type)&&!IsPackageType(type)&&!LocalPvfRandomGiftPools.IsRandomType(type))return;
                try
                {
                    LocalGiftBoxReward ResolveReward(uint target,uint count,string? forcedReason)
                    {
                        if(forcedReason is not null)return new(target,count,null,forcedReason);
                        if(target==0)return new(target,count,null){Wallet=new(Gold:count)};
                        if(target==1)return new(target,count,null){Wallet=new(Coin:count)};
                        if(target==2)return new(target,count,null,"Gift virtual reward has no wallet");
                        // 42 是复活币道具，按复活币余额发放；2681917 是欢乐代币，记账号余额。
                        if(target==42)return new(1,count,null){Wallet=new(Coin:count)};
                        if(target==LocalGiftBoxRules.EventCeraItem)return new(target,count,null){Wallet=new(EventCera:count)};
                        if(Dedicated(target) is {} owner)
                            return new(target,count,null){Dedicated=owner,AttachType=(byte)(LocalWeiyangTicket.Find(target) is {Tradable:false}?5:0)};
                        // A complete intact container reward does not require expanding its own contents.
                        if(templates.TryGetValue(target,out var preparedReward) && attachTypes.TryGetValue(target,out byte preparedAttach))
                            return new(target,count,preparedReward){AttachType=preparedAttach};
                        if(active.Contains(target))return new(target,count,null,"Gift dependency cycle cannot create an ordinary reward");
                        if(active.Count>=64)return new(target,count,null,"Gift dependency chain exceeds its preparation depth budget");
                        Visit(target);
                        if(templates.TryGetValue(target,out var reward) && attachTypes.TryGetValue(target,out byte attachType))
                            return new(target,count,reward){AttachType=attachType};
                        var special=ResolveSpecial(target,count,0,0);
                        if(!IsSelectionType(type) && special.SpecialProduct is {Template.Kind:LocalSpecialItemKind.Avatar} avatar)
                        {
                            special=special with {FixedAbility=avatar.Abilities.Where(a=>(a.Value&avatar.Template.UsableJobs)!=0)
                                .Select(a=>a.Key).DefaultIfEmpty((byte)0).Min()};
                        }
                        return special;
                    }
                    LocalGiftBoxReward ResolveBooster(uint target,uint count,string? forcedReason)
                    {
                        var reward=ResolveReward(target,count,forcedReason);
                        return BroadcastItems.Contains(target)?reward with {Broadcast=true}:reward;
                    }
                    var parsed=Parse(template,text,type=="`[usable cera package]` 0"?ResolveReward:ResolveBooster,ResolveSpecial);
                    definitions[id]=parsed;
                }
                catch(InvalidDataException ex){unavailable[id]=ex.Message;}
            }
            finally{active.Remove(id);}
        }
        LocalGiftDedicated? Dedicated(uint target)
        {
            if(LocalWeiyangTicket.Find(target) is not null)return LocalGiftDedicated.Compass;
            string? path=_resources.TryResolve("equipment",target);
            if(path is not null)return _resources.Text(path) is var gear&&gear.Contains("`[talisman",StringComparison.Ordinal)
                &&new GiftResourceScript(gear).Last("equipment type").StartsWith("`[talisman",StringComparison.Ordinal)?LocalGiftDedicated.Talisman:null;
            path=_resources.TryResolve("stackable",target);
            return path is not null&&_resources.Text(path) is var item&&item.Contains("`[rune]`",StringComparison.Ordinal)
                &&new GiftResourceScript(item).Last("stackable type").StartsWith("`[rune]`",StringComparison.Ordinal)?LocalGiftDedicated.Rune:null;
        }
        LocalGiftBoxReward ResolveSpecial(uint target,uint count,uint model,long period)
        {
            if(active.Contains(target))return new(target,count,null,"Gift dependency cycle cannot create a special reward");
            if(active.Count>=64)return new(target,count,null,"Gift special dependency chain exceeds its preparation depth budget");
            Visit(target);var key=new SpecialKey(target,model,period);
            if(specialProducts.TryGetValue(key,out var cached))
                return new(target,count,null){SpecialProduct=cached,AttachType=cached.AttachType};
            if(specialProducts.Count>=MaximumTemplates)throw new InvalidDataException("Gift special product preparation exceeds its variant budget");
            string? path=_resources.TryResolve("equipment",target)??_resources.TryResolve("stackable",target);
            if(path is null)return new(target,count,null,"Gift special reward is absent from the resource indices");
            string text=_resources.Text(path);
            try
            {
                var script=new GiftResourceScript(text);
                if(model==0 && script.Last("equipment type").Contains(" avatar]`",StringComparison.Ordinal))model=3;
                if(script.Last("ability case index").Length!=0)
                    _abilityCases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                var product=LocalPvfGiftSpecialResources.Parse(target,text,_resources.Hash(path),model,period,_abilityCases,
                    verifiedLifetimeSeconds:uint.TryParse(script.Last("usable period"),out uint days)&&days<=int.MaxValue/86400u?days*86400u:0);
                specialProducts[key]=product;
                return new(target,count,null){SpecialProduct=product,AttachType=product.AttachType};
            }
            catch(InvalidDataException ex)
            {
                string ordinary=unavailable.GetValueOrDefault(target,"");
                return new(target,count,null,ordinary.Length==0?ex.Message:ordinary+"; "+ex.Message);
            }
        }
        foreach(var (id,ready) in roots.Distinct().Where(id=>!_prepared.Contains(id)&&!prepared.Contains(id)).Ahead(Load))Visit(id,ready);
        if(specialRoot is {} direct)ResolveSpecial(direct,1,0,0);
        _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();
        _attachTypes=attachTypes.ToImmutable();
        _specialProducts=specialProducts.ToImmutable();
        _tickets=tickets.ToImmutable();
        _levelCapsules=capsules.ToImmutable();
        _classTickets=classTickets.ToImmutable();
        _dependencyCount+=dependencies;
        _prepared.UnionWith(prepared);return _definitions.Count;
    }

    /// <summary>
    /// 礼包只读取建立奖励需要的字段，其余字段忽略。奖励在 PVF 里不存在时保留原因，开启时跳过或拒绝并提示。
    /// </summary>
    public static LocalGiftBoxDefinition Parse(LocalItemTemplate template,string definition,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,
        Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial=null)
    {
        var script=new GiftResourceScript(definition);string type=UseType(script);
        var source=ParseSource(script.Fields,template.MinimumLevel);
        var usage=LocalPvfGiftUsagePolicies.Parse(script.Fields,resolve);
        // [booster material] 是开盒时另扣的材料，与商店购买价 [need material] 不同。
        var materials=Tuples(GiftResourceScript.Numbers(script.Last("booster material")),2)
            .Where(row=>row[0] is >0 and <uint.MaxValue&&row[1] is >0 and <=uint.MaxValue)
            .Select(row=>new LocalGiftBoxMaterial((uint)row[0],(uint)row[1])).ToImmutableArray();
        LocalGiftBoxDefinition Finish(LocalGiftBoxDefinition box)=>box with
        {
            Materials=materials,
            UsableFrom=source.UsableFrom,Usage=usage,MaximumLevel=source.MaximumLevel,
            SetDisjointInstanceType=script.Fields.Any(f=>f.Name=="set disjoint instance type"),
            SetEpicExchangeInstanceType=script.Fields.Any(f=>f.Name=="set epic exchange instance type"),
            SetBanTransportStone=script.Fields.Any(f=>f.Name=="set ban transport stone")
        };
        if(LocalPvfRandomGiftPools.IsRandomType(type))
            return Finish(new(template,-1,[]){RandomUse=true,BroadcastOnUse=script.Last("use broadcast")=="1",RandomPools=LocalPvfRandomGiftPools.Parse(BoosterRows(script.Fields),resolve,resolveSpecial)});
        if(IsPackageType(type))
        {
            var values=GiftResourceScript.Numbers(script.Last("package data"));
            var fixedRewards=Tuples(values,2).Where(row=>Identity(row[0])&&row[1] is >0 and <=uint.MaxValue)
                .Select(row=>resolve((uint)row[0],(uint)row[1],null)).ToImmutableArray();
            if(fixedRewards.IsEmpty)throw new InvalidDataException("Fixed gift has no package data");
            return Finish(new(template,-1,[new(fixedRewards,[])]));
        }
        if(!IsSelectionType(type))throw new InvalidDataException("Item is not a gift box");
        var categories=new List<LocalGiftBoxCategory>();
        for(int at=0;at<script.Fields.Count;at++)
        {
            if(script.Fields[at].Name!="booster select category")continue;
            int end=at+1;while(end<script.Fields.Count && script.Fields[end].Name is not ("/booster select category" or "booster select category"))end++;
            var coordinates=GiftResourceScript.Numbers(script.Fields[at].Value);
            var category=Category(script.Fields.Skip(at+1).Take(end-at-1).ToArray(),resolve,resolveSpecial) with
                {Index=(byte)coordinates.ElementAtOrDefault(0),SubIndex=(byte)coordinates.ElementAtOrDefault(1)};
            // 分类里没有任何奖励时客户端不会显示它。
            if(category.Rewards.IsEmpty)continue;
            int same=categories.FindIndex(c=>c.Index==category.Index&&c.SubIndex==category.SubIndex);
            if(same<0)categories.Add(category);
            else categories[same]=categories[same] with {Rewards=categories[same].Rewards.AddRange(category.Rewards)
                .DistinctBy(r=>r.TemplateId).ToImmutableArray(),RequiredItems=categories[same].RequiredItems.Union(category.RequiredItems).ToImmutableArray()};
        }
        if(categories.Count==0)throw new InvalidDataException("Gift selection has no reward category");
        long choices=GiftResourceScript.Numbers(script.Last("booster selection num")).DefaultIfEmpty(1).First();
        return Finish(new(template,(int)Math.Clamp(choices,0,255),categories.ToImmutableArray()));
    }

    private static LocalGiftBoxCategory Category(IReadOnlyList<GiftResourceScript.Field> fields,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial)
    {
        var rewards=new List<LocalGiftBoxReward>();
        foreach(var field in fields)
        {
            if(field.Name.StartsWith('/')||CategoryRule(field.Name))continue;
            var values=GiftResourceScript.Numbers(field.Value);
            bool avatars=field.Name=="avatar";
            foreach(var row in Tuples(values,avatars?4:2))
            {
                if(!Identity(row[0])||row[1] is <=0 or >uint.MaxValue)continue;
                rewards.Add(avatars&&resolveSpecial is not null
                    ?resolveSpecial((uint)row[0],(uint)row[1],row[2] is >0 and <=16?(uint)row[2]:0,row[3])
                    :resolve((uint)row[0],(uint)row[1],null));
            }
        }
        long? Last(string name)=>fields.LastOrDefault(f=>f.Name==name) is {} field&&GiftResourceScript.Numbers(field.Value) is [var value,..]?value:null;
        long? upgrade=Last("booster equipment upgrade"),grade=Last("booster equipment grade"),forge=Last("booster equipment separate"),broadcast=Last("broadcast upgrade");
        var upgrades=ImmutableArray<LocalGiftUpgrade>.Empty;
        if(upgrade is >0 and <=31)upgrades=[new((byte)upgrade.Value,1)];
        else if(upgrade==255 && fields.LastOrDefault(f=>f.Name=="random probability") is {} table)
            upgrades=Tuples(GiftResourceScript.Numbers(table.Value),2).Where(row=>row[0] is >=0 and <=31&&row[1] is >0 and <=uint.MaxValue)
                .DistinctBy(row=>row[0]).Select(row=>new LocalGiftUpgrade((byte)row[0],(uint)row[1])).ToImmutableArray();
        if(grade is not null||forge is not null||!upgrades.IsEmpty)
            for(int i=0;i<rewards.Count;i++)
                if(rewards[i].Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} item)
                    rewards[i]=rewards[i] with {EquipmentGrade=grade is >=0 and <=255?(byte)grade.Value:null,
                        Forge=forge is >0 and <=8&&item.Kind==LocalItemKind.Weapon?(byte)forge.Value:null,Upgrades=upgrades,
                        BroadcastUpgrade=broadcast is >=0 and <=31&&!upgrades.IsEmpty?(byte)broadcast.Value:null};
        var kept=rewards.DistinctBy(r=>r.TemplateId).ToImmutableArray();
        var required=fields.Where(f=>f.Name=="default select").SelectMany(f=>GiftResourceScript.Numbers(f.Value).Skip(1))
            .Where(id=>kept.Any(r=>r.TemplateId==id)).Select(id=>(uint)id).Distinct().ToImmutableArray();
        return new(kept,required);
    }
    private static bool CategoryRule(string name)=>name is "default select" or "booster equipment upgrade" or "booster equipment grade"
        or "booster equipment separate" or "random probability" or "broadcast upgrade"
        // 分类漏写结束标签时，后面跟的是礼盒自己的字段。
        or "need material" or "purchase limit" or "daily purchase limit" or "weekly purchase limit" or "item category" or "cool time" or "impossible contents"
        or "expiration date" or "usable period" or "stack limit" or "price" or "value" or "weight" or "total usable count" or "total weekly usable count"
        or "booster selection num" or "booster category num" or "booster category name" or "trade limit" or "trade limit max" or "explain" or "name";
    internal static IEnumerable<long[]> Tuples(long[] values,int width)
    {
        for(int i=0;i+width<=values.Length;i+=width)yield return values[i..(i+width)];
    }
    internal static bool Identity(long id)=>id is >=0 and <uint.MaxValue;

    // 签语饼这类礼盒写了多组 booster info，每组都要抽。
    private static GiftResourceScript.Field[] BoosterRows(IReadOnlyList<GiftResourceScript.Field> fields)
    {
        var rows=new List<GiftResourceScript.Field>();bool inside=false;
        foreach(var field in fields)
            if(field.Name=="booster info")inside=true;
            else if(field.Name=="/booster info")inside=false;
            else if(inside)rows.Add(field);
        return rows.ToArray();
    }

    private static (long? UsableFrom,byte MaximumLevel) ParseSource(IReadOnlyList<GiftResourceScript.Field> fields,byte minimumLevel)
    {
        string Last(string name)=>fields.LastOrDefault(f=>f.Name==name)?.Value??"";
        byte maximumLevel=byte.TryParse(Last("maximum level"),NumberStyles.None,CultureInfo.InvariantCulture,out byte maximum)&&maximum>=minimumLevel?maximum:(byte)255;
        long? usableFrom=DateTime.TryParseExact(Last("usable datetime").Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
            ?new DateTimeOffset(date,TimeSpan.FromHours(8)).ToUnixTimeSeconds():null;
        // [need material] 是商店购买价格，开已经拥有的礼盒不再收取。
        return (usableFrom,maximumLevel);
    }
    private static string UseType(GiftResourceScript script)=>script.Last("stackable type");
    private static bool IsPackageType(string type)=>type.StartsWith("`[usable cera package]`",StringComparison.Ordinal);
    private static bool IsSelectionType(string type)=>type.StartsWith("`[booster selection]`",StringComparison.Ordinal);
}

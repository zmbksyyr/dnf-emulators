using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Bounded dependency preparation of ordinary fixed and selection gifts.</summary>
public sealed class LocalPvfGiftBoxCatalog
{
    private const int MaximumTemplates=32768;
    private const int MaximumCategories=4096;
    private const int MaximumRewards=32768;
    private readonly object _prepareGate=new();
    private readonly CommerceResourceTexts _resources;
    private HashSet<uint>? _broadcastItems;
    private HashSet<uint> BroadcastItems=>_broadcastItems??=GiftResourceScript.Integers(
        new GiftResourceScript(_resources.OptionalText("etc/broadcastitem.etc")??"").Section("common items"),true).ToHashSet();
    private readonly HashSet<uint> _prepared=[];
    private int _dependencyCount;
    internal static bool IsUseSource(GiftResourceScript script,string text)
        =>script.Fields.Any(f=>f.Name=="stackable type"&&(IsSelectionType(f.Value)
            ||f.Value=="`[usable cera package]` 0"||LocalPvfRandomGiftPools.IsRandomType(f.Value)))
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

    private static ImmutableArray<LocalGiftUpgrade> ParseUpgrades(Dictionary<string,string> fields)
    {
        if(!fields.TryGetValue("booster equipment upgrade",out var text))throw new InvalidDataException("Missing upgrade selector");
        uint value=GiftResourceScript.Integers(text).Single();
        if(value!=255)
        {
            if(value>31 || fields.ContainsKey("random probability"))throw new InvalidDataException("Invalid fixed upgrade");
            return [new((byte)value,1)];
        }
        if(!fields.TryGetValue("random probability",out var table))throw new InvalidDataException("Missing random upgrade weights");
        var values=GiftResourceScript.Integers(table);
        if(values.Length==0 || values.Length%2!=0 || values.Length>64)throw new InvalidDataException("Invalid upgrade probability shape");
        var rows=ImmutableArray.CreateBuilder<LocalGiftUpgrade>();
        for(int i=0;i<values.Length;i+=2)
        {
            if(values[i]>31 || rows.Any(row=>row.Level==values[i]))throw new InvalidDataException("Invalid or repeated upgrade level");
            rows.Add(new((byte)values[i],values[i+1]));
        }
        if(rows.All(row=>row.Weight==0))throw new InvalidDataException("Upgrade probability has no positive weight");
        return rows.ToImmutable();
    }

    // The host supplies current stored/quest/shop/GM roots. No archive-wide scan.
    // The instance owns only these bounded immutable snapshots and borrows the provider lifetime.
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_prepareGate)return PrepareCore(roots);
    }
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
        void Visit(uint id)
        {
            if(_prepared.Contains(id)||prepared.Contains(id))return;
            prepared.Add(id);active.Add(id);
            try
            {
                string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;
                path??=_resources.TryResolve("stackable",id);
                if(path is null){unavailable[id]="Gift template is absent from the resource indices";return;}
                string text=_resources.Text(path),hash=_resources.Hash(path);
                LocalItemTemplate template;
                try
                {
                    // Earlier parses cached rejections for these tickets and weekly rune boxes.
                    // 8736 礼盒的三个选项已经在抽罐表中。只登记未开启的罐，实际抽取仍由抽罐表处理。
                    bool trialJar=!equipment&&id is >=490018171 and <=490018173;
                    string key=id.ToString(CultureInfo.InvariantCulture)+"|"+path
                        +(!equipment&&text.Contains("`[level up ticket]`",StringComparison.Ordinal)?"|level-ticket-v2":"")
                        +(id is 10311013 or 10311014?"|weekly-rune-v2":"")
                        +(id==10095687?"|anton-remedy-v1":"")
                        +(trialJar?"|trial-jar-v1":"")
                        +(text.Contains("[usable period]",StringComparison.Ordinal)||text.Contains("[import script]",StringComparison.Ordinal)
                          ||text.Contains("[stack limit]",StringComparison.Ordinal)?"|gift-fields-v3":"");
                    var parsed=_resources.Cached("gift-template",key,()=>
                    {
                        try
                        {
                            var (definition,qualificationPath)=equipment&&text.Contains("[import script]",StringComparison.Ordinal)
                                ? LocalPvfGiftItemTemplates.ResolveWeaponImport(_resources,path,text):(text,path);
                            var tokens=LocalPvfItemTemplates.HasQualificationField(definition)?_resources.WeaponRequirementTokens(qualificationPath):null;
                            return new PreparedGiftTemplate(LocalPvfGiftItemTemplates.Parse(id,equipment,definition,hash,tokens,lotteryCatalogSource:trialJar),null);
                        }
                        catch(InvalidDataException error){return new PreparedGiftTemplate(null,error.Message);}
                    });
                    template=parsed.Template??throw new InvalidDataException(parsed.Error);
                    templates[id]=template;
                }
                catch(InvalidDataException ex){unavailable[id]=ex.Message;return;}
                var script=new GiftResourceScript(text);string attach=script.Section("attach type");
                // Startup also visits unrelated shop/equipment roots to classify
                // acquisition. Only use sources and their dependencies take slots.
                if(active.Count>1||!equipment&&IsUseSource(script,text))
                {
                    if(_dependencyCount+dependencies>=MaximumTemplates)throw new InvalidDataException("Gift dependency preparation exceeds its template budget");
                    dependencies++;
                }
                // 契约道具（霸王/达人/晶/成长）：登记到运行时契约表，开礼包时按天数激活。
                if(!equipment)LocalPvfContractResources.Register(_resources,id,script);
                if(attach=="`[account]`")attachTypes[id]=5;
                else if(attach is "" or "`[free]`")attachTypes[id]=0;
                else if(attach=="`[trade]`")attachTypes[id]=1;
                else if(equipment && attach=="`[avatar trade]`")attachTypes[id]=1;
                else if(attach=="`[trade delete]`")attachTypes[id]=2;
                else if(attach=="`[sealing]`")attachTypes[id]=3;
                else if(equipment && attach=="`[sealing trade]`")attachTypes[id]=4;
                else if(!equipment && attach=="`[trade limit]`")attachTypes[id]=7;
                else if(!equipment && attach=="`[trade limit account]`")attachTypes[id]=8;
                else unavailable[id]="Gift reward requires an unsupported attachment or sealing state: "+attach;
                if(equipment)return;
                if(LocalQuestTicketResources.IsTicket(text))tickets[id]=LocalQuestTicketResources.Parse(id,text,hash);
                if(script.Section("action type")=="`[class change]`")
                {
                    try{classTickets[id]=LocalClassTicketResources.Parse(template,text);}
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                if(script.Section("action type")=="`[jumping lv]`")
                {
                    try
                    {
                        var capsule=LocalLevel100CapsuleResources.Parse(template,text);
                        if(capsule.UnsupportedReason is null)capsules[id]=capsule;
                        else unavailable[id]=capsule.UnsupportedReason;
                    }
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                string type=script.Section("stackable type");
                if(!IsSelectionType(type) && type!="`[usable cera package]` 0"
                    && !LocalPvfRandomGiftPools.IsRandomType(type))return;
                try
                {
                    LocalGiftBoxReward ResolveReward(uint target,uint count,string? forcedReason)
                    {
                        if(forcedReason is not null)return new(target,count,null,forcedReason);
                        if(target==0)return new(target,count,null){Wallet=new(Gold:count)};
                        if(target==1)return new(target,count,null){Wallet=new(Coin:count)};
                        if(target==2)return new(target,count,null,"Gift virtual reward requires its verified wallet policy");
                        // Gift reward rows name item templates: 42 is the native 复活币
                        // consumable (stackable 42), so every source that grants it hands
                        // out the same unusable stackable while generic C2S30 item use is
                        // not implemented. A full stackable scan found only 复活币 rewards
                        // referencing 42, so credit the native coin wallet by item identity
                        // (same policy as native template id1) instead of listing boxes.
                        if(target==42)return new(1,count,null){Wallet=new(Coin:count)};
                        // This prize owns a 153-byte entry in list 48. Never register an ordinary bag template for it.
                        if(LocalWeiyangTicket.Find(target) is {} compass)
                            return new(target,count,null){AttachType=(byte)(compass.Tradable?0:5)};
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
                            if(!avatar.Abilities.TryGetValue(0,out ushort abilityJobs) || (abilityJobs&avatar.Template.UsableJobs)==0)
                                return new(target,count,null,"Direct avatar reward has no legal native default ability zero");
                            special=special with {FixedAbility=0};
                        }
                        return special;
                    }
                    LocalGiftBoxReward ResolveBooster(uint target,uint count,string? forcedReason)
                    {
                        var reward=ResolveReward(target,count,forcedReason);
                        return BroadcastItems.Contains(target)?reward with {Broadcast=true}:reward;
                    }
                    var parsed=Parse(template,text,type=="`[usable cera package]` 0"?ResolveReward:ResolveBooster,ResolveSpecial);
                    if(parsed.Materials.Length!=0 && active.Count>=64)
                        throw new InvalidDataException("Gift material dependency chain exceeds its preparation depth budget");
                    foreach(var material in parsed.Materials)Visit(material.TemplateId);
                    definitions[id]=parsed;
                }
                catch(InvalidDataException ex){unavailable[id]=ex.Message;}
            }
            finally{active.Remove(id);}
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
                if(model==0 && Regex.IsMatch(script.Section("equipment type"),@"^`\[[^\]]+ avatar\]`(?:\s+\d+)?$"))
                {
                    if(!PermanentThirdAvatarModel(script.Section("avatar type select"))
                        &&!LocalPvfGiftSpecialResources.HasDefaultAuraModel(text))
                        return new(target,count,null,"Direct avatar reward lacks an explicitly permanent third creation model");
                    model=3;
                }
                if(script.Section("ability case index").Length!=0)
                    _abilityCases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                var product=LocalPvfGiftSpecialResources.Parse(target,text,_resources.Hash(path),model,period,_abilityCases,
                    verifiedLifetimeSeconds:LocalPvfGiftItemTemplates.RelativeLifetime(script.Section("usable period")));
                specialProducts[key]=product;
                return new(target,count,null){SpecialProduct=product,AttachType=product.AttachType};
            }
            catch(InvalidDataException ex)
            {
                string ordinary=unavailable.GetValueOrDefault(target,"");
                return new(target,count,null,ordinary.Length==0?ex.Message:ordinary+"; "+ex.Message);
            }
        }
        foreach(uint id in roots.Distinct())Visit(id);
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

    private static bool PermanentThirdAvatarModel(string value)
    {
        // The special factory independently validates every flag and socket after this policy selection.
        var rows=Regex.Matches(value,@"\G\s*(\d+)\s+\d+\s+\d+\s+\d+\s+\d+\s+\d+\s+\d+(?:\s+`\[[^\]]+\]`)*");
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        return rows.Count>=3 && rows[2].Groups[1].Value=="0" && string.IsNullOrWhiteSpace(value[consumed..]);
    }

    public static LocalGiftBoxDefinition Parse(LocalItemTemplate template,string definition,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,
        Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial=null)
    {
        var script=new GiftResourceScript(definition);string type=script.Section("stackable type");
        if(LocalPvfRandomGiftPools.IsRandomType(type))return ParseRandom(template,script,resolve,resolveSpecial);
        if(!IsSelectionType(type) && type!="`[usable cera package]` 0")
            throw new InvalidDataException("Gift use requires an unsupported fixed or selection type");
        var categories=ImmutableArray.CreateBuilder<LocalGiftBoxCategory>();int rewardCount=0;
        var coordinatesSeen=new HashSet<(uint Index,uint SubIndex)>();
        var top=new List<GiftResourceScript.Field>();
        for(int at=0;at<script.Fields.Count;at++)
        {
            var field=script.Fields[at];
            if(field.Name!="booster select category"){top.Add(field);continue;}
            int end=at+1;while(end<script.Fields.Count && script.Fields[end].Name!="/booster select category")end++;
            if(end==script.Fields.Count)throw new InvalidDataException("Gift selection category is not closed");
            if(categories.Count>=MaximumCategories)throw new InvalidDataException("Gift has too many selection categories");
            var coordinates=GiftResourceScript.Integers(field.Value);
            if(coordinates.Length!=2 || coordinates.Any(n=>n>byte.MaxValue)
                || !coordinatesSeen.Add((coordinates[0],coordinates[1])))
                throw new InvalidDataException("Gift selection category coordinates are unsupported or duplicated");
            var upgradeFields=new Dictionary<string,string>();
            bool equipmentOnly=true;
            var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();var required=ImmutableArray.CreateBuilder<uint>();string? reason=null;
            for(int inner=at+1;inner<end;inner++)
            {
                var child=script.Fields[inner];
                if(child.Name.StartsWith('/'))
                {
                    if(child.Value.Length!=0)reason??="Gift category has content after a closing field";
                    continue;
                }
                if(child.Name=="default select")
                {
                    try
                    {
                        uint[] defaultValues=GiftResourceScript.Integers(child.Value);
                        if(defaultValues[0]!=defaultValues.Length-1 || defaultValues.Skip(1).Any(v=>v==uint.MaxValue)
                            || defaultValues.Skip(1).Distinct().Count()!=defaultValues.Length-1)
                            throw new InvalidDataException("Gift default-selection identities are invalid");
                        required.AddRange(defaultValues.Skip(1));
                    }
                    catch(InvalidDataException ex){reason??=ex.Message;}
                    continue;
                }
                if(child.Name is "booster equipment upgrade" or "booster equipment grade" or "booster equipment separate"
                    or "random probability" or "broadcast upgrade")
                {
                    if(!upgradeFields.TryAdd(child.Name,child.Value))reason??="Repeated gift equipment upgrade field";
                    if(child.Name=="random probability" && (inner+1>=end || script.Fields[inner+1].Name!="/random probability"))
                        reason??="Gift upgrade probability table is not closed";
                    continue;
                }
                bool pairs=child.Name is "etc" or "equipment" or "stackable" or "creature";
                bool avatars=child.Name=="avatar";
                if(!pairs && !avatars){reason??="Gift category field is unsupported: "+child.Name;continue;}
                if(child.Name!="equipment")equipmentOnly=false;
                if(inner+1>=end || script.Fields[inner+1].Name!="/"+child.Name)
                {reason??="Gift category reward field is not closed: "+child.Name;continue;}
                uint[] values;
                try{values=GiftResourceScript.Integers(child.Value,true);}
                catch(InvalidDataException ex){reason??=ex.Message;continue;}
                int stride=avatars?4:2;
                if(values.Length%stride!=0){reason??="Gift category reward tuple width is unsupported";continue;}
                for(int i=0;i<values.Length;i+=stride)
                {
                    if(values[i]==uint.MaxValue || avatars && values[i]==0 || values[i+1]==0)
                    {reason??="Gift category reward identity or quantity is invalid";continue;}
                    if(++rewardCount>MaximumRewards)throw new InvalidDataException("Gift has too many rewards");
                    rewards.Add(avatars && resolveSpecial is not null
                        ?resolveSpecial(values[i],values[i+1],values[i+2],values[i+3])
                        :resolve(values[i],values[i+1],avatars?"Avatar reward requires its independent complete detail and option selection":null));
                }
            }
            if(upgradeFields.Count>0)
            {
                try
                {
                    if(!equipmentOnly)throw new InvalidDataException("Equipment modifiers require an equipment category");
                    byte? FieldByte(string name)=>upgradeFields.TryGetValue(name,out var text)
                        ?checked((byte)GiftResourceScript.Integers(text).Single()):null;
                    var upgrades=upgradeFields.ContainsKey("booster equipment upgrade") || upgradeFields.ContainsKey("random probability")
                        ?ParseUpgrades(upgradeFields):ImmutableArray<LocalGiftUpgrade>.Empty;
                    byte? grade=FieldByte("booster equipment grade"),forge=FieldByte("booster equipment separate"),
                        broadcast=FieldByte("broadcast upgrade");
                    for(int i=0;i<rewards.Count;i++)
                    {
                        rewards[i]=rewards[i] with {EquipmentGrade=grade,Forge=forge,Upgrades=upgrades,BroadcastUpgrade=broadcast};
                        rewards[i].ValidateEquipmentModifiers();
                    }
                    // C160 selects by template inside one category. Identical weapon choices
                    // (e.g. 10314743, 0/0) represent a single option, never an extra grant.
                    if(reason is null && required.Count==0 && script.Section("booster selection num")=="1"
                        && rewards.All(row=>row.Template?.Kind==LocalItemKind.Weapon && row.Count==1))
                    {
                        var seen=new HashSet<LocalGiftBoxReward>();
                        for(int i=0;i<rewards.Count;i++)
                            if(!seen.Add(rewards[i]))rewards.RemoveAt(i--);
                    }
                }
                catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or OverflowException)
                {reason??="Gift equipment upgrade is invalid: "+ex.Message;}
            }
            if(rewards.Count==0)reason??="Gift selection category has no supported reward syntax";
            if(rewards.Select(r=>r.TemplateId).Distinct().Count()!=rewards.Count)
                reason??="Gift category repeats a reward identity that the native selection cannot distinguish";
            if(required.Any(id=>!rewards.Any(r=>r.TemplateId==id)))reason??="Gift default selection is absent from its reward category";
            categories.Add(new(rewards.ToImmutable(),required.ToImmutable()){Index=(byte)coordinates[0],SubIndex=(byte)coordinates[1],UnavailableReason=reason});at=end;
        }
        // 刃影指引的自选礼盒保留旧活动日期。使用时仍检查实例，沿用全服对旧绝对日期的处理。
        if(template.TemplateId==490022958&&template.ResourceExpiration==int.MaxValue
            &&script.Section("expiration date")=="`2021-09-14 06:00:00`"
            &&top.Where(f=>f.Name=="usable expired item").ToArray() is [{Value:""}])
            top.RemoveAll(f=>f.Name=="usable expired item");
        var source=ParseSource(top,type,resolve,template.MinimumLevel);
        var epicExchangeFields=top.Where(f=>f.Name=="set epic exchange instance type").ToArray();
        if(epicExchangeFields.Length>1 || epicExchangeFields.Any(f=>f.Value.Length!=0))
            throw new InvalidDataException("Epic exchange instance source must be one empty flag");
        if(type=="`[usable cera package]` 0")
        {
            if(categories.Count!=0)throw new InvalidDataException("Fixed gift unexpectedly has selection categories");
            int packageAt=top.FindIndex(f=>f.Name=="package data");
            if(packageAt<0 || packageAt+1>=top.Count || top[packageAt+1].Name!="/package data")
                throw new InvalidDataException("Fixed gift package data is not closed");
            uint[] values=GiftResourceScript.Integers(script.Section("package data"));
            if(values.Length%2!=0 || values.Length/2>MaximumRewards)throw new InvalidDataException("Fixed gift reward tuple width or count is invalid");
            var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
            for(int i=0;i<values.Length;i+=2)
            {
                if(values[i]==uint.MaxValue || values[i+1]==0)throw new InvalidDataException("Fixed gift reward identity or quantity is invalid");
                rewards.Add(resolve(values[i],values[i+1],null));
            }
            return new(template,-1,[new(rewards.ToImmutable(),[])]){Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
                SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone};
        }
        if(categories.Count==0)throw new InvalidDataException("Gift selection categories are absent");
        uint[] count=GiftResourceScript.Integers(script.Section("booster selection num"));
        if(count.Length!=1 || count[0]>255)throw new InvalidDataException("Gift selection count is unsupported");
        string categoryShape=script.Section("booster category num");
        if(categoryShape.Length!=0)
        {
            uint[] shape=GiftResourceScript.Integers(categoryShape);
            if(shape[0]>2 || shape.Length!=shape[0]+1)throw new InvalidDataException("Gift category dimension grammar is unsupported");
            uint first=shape[0]==0?1:Math.Max(1,shape[1]),second=shape[0]<2?1:Math.Max(1,shape[2]);
            if(first>256 || second>256 || coordinatesSeen.Any(c=>c.Index>=first || c.SubIndex>=second))
                throw new InvalidDataException("Gift category coordinates exceed their declared dimensions");
        }
        return new(template,(int)count[0],categories.ToImmutable()){Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
            SetEpicExchangeInstanceType=epicExchangeFields.Length==1,SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone};
    }

    private static LocalGiftBoxDefinition ParseRandom(LocalItemTemplate template,GiftResourceScript script,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial)
    {
        int begin=-1,end=-1;
        for(int i=0;i<script.Fields.Count;i++)
            if(script.Fields[i].Name=="booster info")
            {
                if(begin>=0)throw new InvalidDataException("Random gift has ambiguous booster-info blocks");
                begin=i;
            }
            else if(script.Fields[i].Name=="/booster info")
            {
                if(end>=0)throw new InvalidDataException("Random gift has ambiguous booster-info endings");
                end=i;
            }
        if(begin<0 || end<=begin || script.Fields[begin].Value.Length!=0 || script.Fields[end].Value.Length!=0)
            throw new InvalidDataException("Random gift complete booster-info block is absent");
        var top=script.Fields.Take(begin).Concat(script.Fields.Skip(end+1)).ToArray();
        bool broadcast=top.Where(f=>f.Name=="use broadcast").Select(f=>f.Value).ToArray() switch
        {
            [] or ["0"]=>false,["1"]=>true,_=>throw new InvalidDataException("Invalid gift use broadcast")
        };
        bool bladeBox=template.TemplateId is >=490022959 and <=490022967&&template.ResourceExpiration==int.MaxValue
            &&script.Section("expiration date")=="`2021-09-14 06:00:00`"&&script.Section("stackable type")=="`[booster]` 0"
            &&script.Section("booster result period restrict item")=="1"
            &&top.Any(f=>f.Name=="set disjoint instance type");
        if(bladeBox)top=top.Where(f=>f.Name!="booster result period restrict item").ToArray();
        var source=ParseSource(top,script.Section("stackable type"),resolve,template.MinimumLevel);
        LocalGiftBoxReward ResolveEquipment(uint id,uint count,string? reason)
        {
            var reward=resolve(id,count,reason);
            if(reward.Template is not {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment} gear||count!=1)
                throw new InvalidDataException("Blade quest box requires its complete equipment table");
            // 只有从此子盒抽出的装备继承截止日，其他来源的同款装备不受影响。
            return reward with {Template=gear with {PvfGiftItem=true,ResourceExpiration=template.ResourceExpiration}};
        }
        var pools=LocalPvfRandomGiftPools.Parse(script.Fields.Skip(begin+1).Take(end-begin-1).ToArray(),bladeBox?ResolveEquipment:resolve,resolveSpecial);
        return new(template,-1,[]){RandomUse=true,BroadcastOnUse=broadcast,RandomPools=pools,Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
            SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone};
    }

    private static (ImmutableArray<LocalGiftBoxMaterial> Materials,long? UsableFrom,LocalGiftBoxUsagePolicy? Usage,byte MaximumLevel,
        bool DisjointRestricted,bool BanTransportStone) ParseSource(
        IReadOnlyList<GiftResourceScript.Field> fields,string type,Func<uint,uint,string?,LocalGiftBoxReward> resolve,byte minimumLevel)
    {
        foreach(var field in fields.Where(f=>!f.Name.StartsWith('/')))
            if(!AllowedSourceField(field.Name,type))throw new InvalidDataException("Gift use requires an unsupported source rule: "+field.Name);
        if(fields.Any(f=>f.Name.StartsWith('/') && f.Value.Length!=0))
            throw new InvalidDataException("Gift source has content after a closing field");
        string Unique(string name)
        {
            var found=fields.Where(f=>f.Name==name).ToArray();
            return found.Length switch {0=>"",1=>found[0].Value,_=>throw new InvalidDataException("Ambiguous gift source rule: "+name)};
        }
        bool EmptyFlag(string name)
        {
            bool present=fields.Any(f=>f.Name==name);
            if(present && Unique(name).Length!=0)throw new InvalidDataException("Gift instance restriction must be one empty flag: "+name);
            return present;
        }
        bool disjoint=EmptyFlag("set disjoint instance type"),banTransport=EmptyFlag("set ban transport stone");
        ValidatePlace(Unique("action usable place"));
        // This is the source item's sale value, not a charge for opening it.
        // Keep the existing unsigned scalar contract used by ItemValue/PreheatItem.
        if(fields.Any(f=>f.Name=="value")
            && !uint.TryParse(Unique("value"),NumberStyles.None,CultureInfo.InvariantCulture,out _))
            throw new InvalidDataException("Gift source sale value must be one unsigned integer");
        byte maximumLevel=255;
        if(fields.Any(f=>f.Name=="maximum level"))
        {
            if(!uint.TryParse(Unique("maximum level"),NumberStyles.None,CultureInfo.InvariantCulture,out uint maximum)
                || maximum>255 || maximum<minimumLevel)
                throw new InvalidDataException("Gift maximum level is invalid or below its minimum level");
            maximumLevel=(byte)maximum;
        }
        var materials=ImmutableArray.CreateBuilder<LocalGiftBoxMaterial>();
        if(fields.Any(f=>f.Name=="need material"))
        {
            string rawMaterials=Unique("need material");
            int begin=Enumerable.Range(0,fields.Count).Single(i=>fields[i].Name=="need material");
            if(begin+1>=fields.Count || fields[begin+1].Name!="/need material")
                throw new InvalidDataException("Gift material debit list is not closed");
            uint[] values=GiftResourceScript.Integers(rawMaterials);
            if(values.Length%2!=0 || values.Length/2>255)throw new InvalidDataException("Gift material debit tuple width or count is invalid");
            for(int i=0;i<values.Length;i+=2)
            {
                if(values[i] is 0 or uint.MaxValue || values[i+1]==0)throw new InvalidDataException("Gift material debit identity or quantity is invalid");
                materials.Add(new(values[i],values[i+1]));
            }
            if(materials.Select(m=>m.TemplateId).Distinct().Count()!=materials.Count)
                throw new InvalidDataException("Gift material debit list repeats an identity");
        }
        long? usableFrom=null;string raw=Unique("usable datetime");
        if(raw.Length!=0)
        {
            if(!Regex.IsMatch(raw,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
                || !DateTime.TryParseExact(raw.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                throw new InvalidDataException("Gift usable-from absolute time is malformed");
            long seconds=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            if(seconds is <=0 or >int.MaxValue)throw new InvalidDataException("Gift usable-from time exceeds the native range");
            usableFrom=seconds;
        }
        // AF044: token4130 ->052F1149 fills resource+78;03B07EB0 copies it
        // to instance+358; NPC purchase04A9B2A0 consumes these price pairs.
        // Validate purchase metadata, but do not charge an owned box a second time.
        return([],usableFrom,LocalPvfGiftUsagePolicies.Parse(fields,resolve),maximumLevel,disjoint,banTransport);
    }

    private static bool AllowedSourceField(string name,string type)=>name switch
    {
        "name" or "name2" or "explain" or "flavor text" or "grade" or "rarity" or "usable job" or "attach type"
            or "minimum level" or "maximum level" or "icon" or "icon mark" or "field image" or "stackable type" or "item group name"
            or "move wav" or "weight" or "price" or "value" or "stack limit" or "expiration date" or "booster category name"
            or "default select auto job and growType" or "default select auto growType"
            or "hide booster info" or "item category" or "impossible contents" or "npc gift disallowance"
            or "color tag explain" or "confirm to use" or "open confirm window on use" or "additional effect ani"
            or "item drop effect" or "item info to show together" or "recommend" or "recommand mark booster"
            or "suitable job" or "action usable place" or "need material" or "usable datetime" or "usable period"
            or "purchase limit" or "daily purchase limit" or "reset daily purchase item" or "reset monthly purchase item"
            or "restrict buy level cashshop" or "npc buy on special weekdays" or "sell restriction servers" or "bidding start price"
            or "avatar package preview info" or "avatar booster preview" or "trade limit" or "trade limit max"
            // 开箱动画、大奖提示和攻坚归类只影响客户端展示，奖励仍由 booster info 决定。
            or "lottery ani type" or "lottery ani info" or "lottery jackpot" or "booster message show item" or "confirm to use item"
            or "raid booster item"=>true,
        // These source deadlines are parsed by LocalPvfGiftItemTemplates and enforced on the saved instance.
        "daily delete item" or "weekly delete item" or "fatiguetime monthly delete"=>true,
        "booster category num" or "booster selection num"=>IsSelectionType(type),
        "use broadcast"=>LocalPvfRandomGiftPools.IsRandomType(type),
        "set epic exchange instance type"=>IsSelectionType(type),
        "set disjoint instance type" or "set ban transport stone"=>true,
        "package data"=>type=="`[usable cera package]` 0",
        _=>LocalPvfGiftUsagePolicies.IsField(name)
    };
    private static bool IsSelectionType(string type)=>type is "`[booster selection]` 0" or "`[booster selection]` 6";
    private static void ValidatePlace(string place)
    {
        if(place.Length==0)return;
        var matches=System.Text.RegularExpressions.Regex.Matches(place,@"`\[[^\]]+\]`");
        string residue=System.Text.RegularExpressions.Regex.Replace(place,@"`\[[^\]]+\]`","");
        if(!string.IsNullOrWhiteSpace(residue) || matches.Count==0
            || matches.Any(m=>m.Value is not ("`[seria room]`" or "`[village]`" or "`[dont use assult]`"))
            || !matches.Any(m=>m.Value=="`[village]`"))
            throw new InvalidDataException("Gift usable-place restriction is unsupported");
    }
}

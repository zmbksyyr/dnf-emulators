using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public readonly record struct LocalItemRequirementToken(byte Type,int Value,string? Text=null);

/// <summary>Only ordinary typed instances with confirmed container/core semantics. Get never loads PVF.</summary>
public sealed partial class LocalPvfItemTemplates : ILocalItemTemplates, ILocalMagicSealCatalog, ILocalPotionCatalog, ILocalInventoryDiscardCatalog, ILocalExperienceItemCatalog, ILocalFatigueItemCatalog, ILocalLevelTicketCatalog
{
    // Preparation visits many item definitions. Keep these new grammar checks out of
    // Regex's small shared cache so they do not evict the ordinary item parser's patterns.
    private static readonly Regex QualificationField=new(@"(?im)^\[/?required(?: job)? skill\]");
    private static readonly Regex QualificationStart=new(@"(?im)^\[required job skill\][ \t]*$");
    private static readonly Regex QualificationEnd=new(@"(?im)^\[/required job skill\][ \t]*$");
    private static readonly Regex LegacyQualificationField=new(@"(?im)^\[/?required skill\]");
    private static readonly Regex LegacyQualificationStart=new(@"(?im)^\[required skill\][ \t]*$");
    internal static bool HasQualificationField(string definition)=>QualificationField.IsMatch(definition);
    private readonly CommerceResourceTexts _resources;
    private readonly LocalPvfMagicSealCatalog _magicSeal;
    private readonly LocalPvfPotionCatalog _potions;
    private readonly LocalExperienceItemResources _experienceItems=new();
    private readonly LocalLevelTicketResources _levelTickets=new();
    private readonly LocalFatigueItemResources _fatigueItems=new();
    private Dictionary<uint,LocalItemTemplate> _templates=[];
    private ImmutableDictionary<uint,LocalInventoryDiscardDefinition> _discard=ImmutableDictionary<uint,LocalInventoryDiscardDefinition>.Empty;
    public LocalTeleportCatalog Teleports {get;}
    public LocalTalismanCatalog Talismans {get;}
    public LocalExpertJobCatalog ExpertJobs {get;}
    public LocalPvfItemTemplates(PvfResourceProvider resources)
    {
        _resources=new(resources);_magicSeal=new(_resources);Teleports=new(resources);Talismans=new(resources);ExpertJobs=new(resources);
        _potions=new(_resources,resources);
    }
    private sealed record PreparedOrdinaryTemplate(LocalItemTemplate? Template);
    private readonly object _templateGate=new();
    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_templateGate)return PrepareOrdinary(ids);
    }
    private int PrepareOrdinary(IEnumerable<uint> ids)
    {
        // Publish only after the whole batch is prepared. Batches containing
        // already registered or unsupported items need no replacement dictionary.
        Dictionary<uint,LocalItemTemplate>? next=null;
        foreach(var (id,(equipment,definition,hash,row,discard)) in ids.Distinct().Where(id=>!_templates.ContainsKey(id)).Ahead(ReadOrdinary))
        {
            if(row is not {} prepared)continue;
            (next??=new Dictionary<uint,LocalItemTemplate>(_templates))[id]=prepared;
            if(equipment)_magicSeal.Prepare(id,definition,hash);
            _potions.Prepare(prepared,definition);
            _experienceItems.Prepare(prepared,definition);
            _levelTickets.Prepare(prepared,definition);
            Teleports.Prepare(prepared,definition);
            _fatigueItems.Prepare(prepared,definition);
            PrepareEventAction(prepared,definition);
            if(discard is not null)_discard=_discard.SetItem(id,discard);
        }
        if(next is not null)_templates=next;
        return _templates.Count;
    }
    // Reads and parses only. Runs on several threads; registration above stays on the caller.
    private (bool Equipment,string Definition,string Hash,LocalItemTemplate? Template,LocalInventoryDiscardDefinition? Discard) ReadOrdinary(uint id)
    {
        string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;path??=_resources.Resolve("stackable",id);
        string definition=_resources.Text(path),hash=_resources.Hash(path);
        // Existing saves can contain a standalone event item with no parent
        // gift box left. Do not reuse a negative ordinary-template cache entry.
        // 命运硬币也是 [waste] 1，但没有普通恢复行。与 GM、礼盒使用同一种消耗品模板。
        bool eventConsumable=!equipment&&(id==1047||LocalRaidPotions.Dungeons(id) is not null||LocalWisdomPotionCatalog.IsCandidate(definition)
            ||definition.Contains("[exp bonus rate]",StringComparison.Ordinal)
            ||definition.Contains("[add watcher gauge]",StringComparison.Ordinal)
            ||definition.Contains("`[quest_growth_drug]`",StringComparison.Ordinal)
            ||definition.Contains("`[item upgrad buff ",StringComparison.Ordinal)
            ||definition.Contains("`[event action]`",StringComparison.Ordinal));
        // Retry tickets expire at the weekly reset. Do not reuse the ordinary
        // template cache entry that omitted their deletion calendar.
        bool retry=!equipment&&(LocalBlackCrowCounts.Handles(id)||id is LocalEvildomWarAdmission.Ticket or LocalSemiRaidRetryCommand.ExileTicket);
        // 任务预热、重登与礼盒注册共用同一份取得模板，保留试制品礼盒的有效期。
        bool questReward=!equipment&&id is 490018170 or 10302653 or 10302667 or >=10095687 and <=10095690
            or >=490022958 and <=490022967;
        var key=id.ToString(CultureInfo.InvariantCulture)+"|"+path
            +(questReward?"|quest-reward-v1":retry?"|semi-raid-retry-v1":eventConsumable?"|event-use-v1":!equipment&&id is 6500 or 6501?"|finish-potion-v1":
                !equipment&&id is 3243 or 3244?"|upgrade-return-v1":"");
        var parsed=_resources.Cached("ordinary-template",key,()=>
        {
            try
            {
            var tokens=HasQualificationField(definition)?_resources.WeaponRequirementTokens(path):null;
            var template=!equipment&&definition.Contains("[teleport potion]",StringComparison.Ordinal)
                &&new GiftResourceScript(definition).Section("stackable type")=="`[teleport potion]` 0"
                ?ParseGm(id,false,definition,hash,tokens)!
                :!equipment&&(questReward||retry||eventConsumable||LocalPvfPotionCatalog.IsOculusPotion(id)||LocalExperienceBookResources.IsBook(id)||id==490014289)
                ?LocalPvfGiftItemTemplates.Parse(id,false,definition,hash,tokens):Parse(id,equipment,definition,hash,tokens);
            return new PreparedOrdinaryTemplate(template);
            }
            catch(InvalidDataException){return new PreparedOrdinaryTemplate(null);}
        });
        return (equipment,definition,hash,parsed.Template,
            parsed.Template is {} prepared?LocalPvfInventoryDiscard.Parse(prepared,definition):null);
    }
    public bool IsCatalystWeapon(LocalItemTemplate template)
    {
        if(template is not {Kind:LocalItemKind.Weapon,MinimumLevel:>=70 and <=85}
            ||_resources.TryResolve("equipment",template.TemplateId) is not {} path
            ||_resources.Hash(path)!=template.ResourceHash)return false;
        var text=_resources.Text(path);
        return LocalGameplayResourceText.Scalar(text,"rarity",-1)==3
            &&LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"attach type")) is "sealing" or "sealing trade";
    }
    public LocalItemTemplate? Get(uint template)=>_templates.GetValueOrDefault(template);
    public LocalInventoryDiscardDefinition? GetDiscard(uint template)=>_discard.GetValueOrDefault(template);
    public LocalPotionDefinition? GetPotion(uint template)
    {
        if(_potions.GetPotion(template) is {} ready)return ready;
        // GM 或邮件发放的药品只在发放时登记；重启后背包里剩下的要在使用时补登记。
        PrepareGm(template);return _potions.GetPotion(template);
    }
    public uint DungeonLimit(uint template,uint dungeon)=>_potions.DungeonLimit(template,dungeon);
    public LocalExperienceItemDefinition? GetExperienceItem(uint template)
    {
        if(_experienceItems.GetExperienceItem(template) is {} ready)return ready;
        // GM 或邮件发放的药剂只在发放时登记；重启后背包里剩下的要在使用时补登记。
        if(_resources.TryResolve("stackable",template) is not {} path)return null;
        lock(_templateGate)
        {
            PrepareOrdinary([template]);
            if(Get(template) is {Kind:LocalItemKind.Stackable} item)_experienceItems.Prepare(item,_resources.Text(path));
        }
        return _experienceItems.GetExperienceItem(template);
    }
    public LocalLevelTicketDefinition? GetLevelTicket(uint template)=>_levelTickets.GetLevelTicket(template);
    public LocalFatigueItemDefinition? GetFatigueItem(uint template)=>_fatigueItems.GetFatigueItem(template);
    public void RegisterGiftTemplates(IEnumerable<LocalItemTemplate> templates)
    {
        lock(_templateGate)RegisterGiftTemplatesCore(templates);
    }
    private void RegisterGiftTemplatesCore(IEnumerable<LocalItemTemplate> templates)
    {
        var next=new Dictionary<uint,LocalItemTemplate>(_templates);
        foreach(var (template,(definition,discard)) in templates.Ahead(ReadRegistered))
        {
            if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Prepared gift template is invalid");
            if(next.TryGetValue(template.TemplateId,out var existing) && existing!=template)
            {
                // Gift definitions own their complete creation policy. Keep existing shop/quest acquisition
                // contracts and saved templates intact instead of changing every unrelated grant path.
                PrepareDiscard(existing);
                continue;
            }
            if(existing is null && template.Kind!=LocalItemKind.Stackable)
            {
                // Registering a gift dependency must not bypass ordinary equipment preparation.
                string path=_resources.Resolve("equipment",template.TemplateId);
                _magicSeal.Prepare(template.TemplateId,definition,_resources.Hash(path));
            }
            next[template.TemplateId]=template;
            if(discard is not null)_discard=_discard.SetItem(template.TemplateId,discard);
            if(template.Kind==LocalItemKind.Stackable && template.FirstBagSlot==65)
            {
                _potions.Prepare(template,definition);
                _experienceItems.Prepare(template,definition);
                _levelTickets.Prepare(template,definition);
                Teleports.Prepare(template,definition);
                _fatigueItems.Prepare(template,definition);
                PrepareEventAction(template,definition);
            }
        }
        _templates=next;
    }
    private void PrepareDiscard(LocalItemTemplate template)
    {
        if(ReadRegistered(template).Discard is {} discard)_discard=_discard.SetItem(template.TemplateId,discard);
    }
    private (string Definition,LocalInventoryDiscardDefinition? Discard) ReadRegistered(LocalItemTemplate template)
    {
        string text=_resources.Text(_resources.Resolve(template.Kind==LocalItemKind.Stackable?"stackable":"equipment",template.TemplateId));
        return (text,LocalPvfInventoryDiscard.Parse(template,text));
    }
    public LocalMagicSealDefinition? GetMagicSeal(uint template)=>_magicSeal.GetMagicSeal(template);
    public IEnumerable<uint> PreparedTemplateIds=>_templates.Keys;
    public static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        try{return ParseExact(id,equipment,definition,hash,tokens);}
        catch(InvalidDataException){return LocalPvfGiftItemTemplates.Parse(id,equipment,definition,hash,tokens);}
    }
    // 已知形状的物品沿用原有模板，存档里的同一物品才能继续堆叠。
    internal static LocalItemTemplate ParseExact(uint id,bool equipment,string definition,string hash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        definition=definition.Replace("\r","");
        if(LocalQuestRewardItems.IsCollection(id))
            return LocalQuestRewardItems.Collection(id,equipment,definition,hash);
        if(id==10162711)return LocalQuestRewardItems.AlicesSpice(equipment,definition,hash);
        if(!equipment&&(CommerceResourceTexts.Section(definition,"hp recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"mp recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"active status recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"stat change").Length!=0)
            &&Regex.IsMatch(definition,@"(?im)^\[(daily delete item|weekly delete item|fatiguetime monthly delete|usable period|expiration date)\][ \t]*$"))
            throw new InvalidDataException("Recovery item requires complete lifetime acquisition metadata");
        if(!equipment && LocalPvfCashDisguiseTemplates.IsSupported(id))
            return LocalPvfCashDisguiseTemplates.Parse(id,definition,hash);
        if(!equipment && LocalPvfCashPackageUse.IsSupportedReward(id))
            return LocalPvfCashPackageUse.ParseReward(id,definition,hash);
        if(!equipment && CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[usable cera package]` 0")
            return LocalPvfCashPackageTemplates.Parse(id,definition,hash);
        string? emblemTarget=id switch {>=2500000 and <=2500004=>"`[A socket]`",>=2510000 and <=2510004=>"`[B socket]`",
            >=2520000 and <=2520004=>"`[C socket]`",>=2530000 and <=2530004=>"`[D socket]`",_=>null};
        bool emblem=emblemTarget is not null;
        bool questWeapon=LocalPvfQuestRewardWeapons.Validate(id,equipment,definition);
        bool monsterCard=!equipment&&MonsterCard(definition);
        var avatarConditions=equipment&&definition.Contains("[avatar count in my pocket]",StringComparison.Ordinal)
            ?FieldsInScope(definition,"avatar count in my pocket",["/if"])
                .Where(field=>Regex.IsMatch(field.Value,@"^`(?:<|>|<=|>=)`\s+[0-9]+$")
                    &&int.TryParse(field.Value[(field.Value.LastIndexOf('`')+1)..].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                .Select(field=>field.Start).ToHashSet():[];
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$"))
            if(!(emblem && tag.Groups[1].Value.Equals("avatar emblem target type",StringComparison.OrdinalIgnoreCase))
                && !avatarConditions.Contains(tag.Index)
                && !tag.Groups[1].Value.Equals("required skill",StringComparison.OrdinalIgnoreCase)
                && !tag.Groups[1].Value.Equals("required job skill",StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(tag.Groups[1].Value,@"(?i)expiration|expiry|usable period|avatar|creature|artifact|package|contract|required skill|required job skill"))
                throw new InvalidDataException("Item requires unsupported expiry, special detail or permission rules");
        uint minimum=Integer(CommerceResourceTexts.Section(definition,"minimum level"),1,255,fallback:1);
        ushort jobs=Jobs(CommerceResourceTexts.Section(definition,"usable job"));
        // This admits purchase/storage of the pinned Daphne shop's ordinary
        // emblem core. Its enchant/socket resource effects remain unapplied.
        if(emblem && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[avatar emblem]` 0"
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[trade delete]`"
            || CommerceResourceTexts.Section(definition,"avatar emblem target type").Trim()!=emblemTarget))
            throw new InvalidDataException("Shop emblem requires its exact pinned ordinary core and permission shape");
        int sharedSubtype=id switch {3033 or 3034 or 3035 or 3036=>4,3037=>2,3262=>8,3051 or 3052=>10,
            10100115 or 10100116 or 10099773 or 10099774 or 10099775 or 10158124=>0,_=>-1};
        bool sharedMaterial=sharedSubtype>=0;
        bool elementCrystal=id is 3166 or 3167;
        // The amplification cost and both upgrade destruction returns share the same PVF material shape.
        bool upgradeMaterial=id is 3242 or 3243 or 3244;
        bool craftMaterial=upgradeMaterial || id is 10313056 or 10313057 or 10313058 or 10313060;
        bool oculusCard=!equipment&&OculusMonsterCard(id,definition,minimum,jobs);
        string? awakeningMaterialGroup=id switch {3150=>"`mineral stuff`",3155=>"`stuff etc`",_=>null};
        if(awakeningMaterialGroup is not null && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`"
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!=awakeningMaterialGroup
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Awakening hand-in material requires its verified ordinary material shape");
        if(craftMaterial && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!=(upgradeMaterial?"`[free]`":"`[trade]`")
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!=(upgradeMaterial?"`stuff etc`":"`mineral stuff`")
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Craft material requires its verified ordinary material and attachment shape");
        // The pinned rare/unique disassembly products use ordinary material
        // cores and personal bag slots; subtype 1 is not a special detail owner.
        if(elementCrystal && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`"
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!="`element stuff`"
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Element crystal requires its exact pinned ordinary material shape");
        if(sharedMaterial && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!=(sharedSubtype==0?"`[account]`":"`[free]`")
            || sharedSubtype!=0 && CommerceResourceTexts.Section(definition,"item group name").Trim()!=(sharedSubtype==10?"`cloth stuff`":"`cube stuff`")))
            throw new InvalidDataException("Shared material requires its exact pinned permission and classification shape");
        ushort first,last,worn=ushort.MaxValue,durability=0;uint limit;LocalItemKind kind;
        if(equipment)
        {
            string type=CommerceResourceTexts.Section(definition,"equipment type").Trim();
            var match=Regex.Match(type,@"^`\[([^\]]+)\]`(?:\s+\d+)?$");if(!match.Success)throw new InvalidDataException("Equipment type grammar unsupported");
            string label=match.Groups[1].Value.ToLowerInvariant();
            // Pinned100 CharacterPackets.ActorSlot converts source internal slots into the native worn space.
            worn=EquipmentSlot(label)??throw new InvalidDataException("Special equipment requires an independent detail owner");
            kind=label=="weapon"?LocalItemKind.Weapon:LocalItemKind.Equipment;first=9;last=64;limit=1;
            // 资源没写耐久就是 0：外网存档里的称号和首饰都按 0 保存。
            durability=checked((ushort)Integer(CommerceResourceTexts.Section(definition,"durability"),label is "flag" or "weapon"?0u:1u,ushort.MaxValue,fallback:0));
        }
        else
        {
            string type=CommerceResourceTexts.Section(definition,"stackable type").Trim();
            var match=Regex.Match(type,@"^`\[([^\]]+)\]`\s+(0|1|2|4|8|10)$");if(!match.Success)throw new InvalidDataException("Stackable type grammar unsupported");
            // These two finish-point potions have native recovery, with no HP/MP
            // script rows. Their purchase price is not an extra charge on C44.
            bool finishPotion=id is 6500 or 6501&&type=="`[waste]` 1"&&minimum==1&&jobs==ushort.MaxValue
                &&CommerceResourceTexts.Section(definition,"attach type").Trim()=="`[trade]`"
                &&CommerceResourceTexts.Section(definition,"finish point price").Trim()==(id==6500?"30":"20");
            if(match.Groups[2].Value=="1" && !elementCrystal && !craftMaterial && !oculusCard && !monsterCard && awakeningMaterialGroup is null &&
                !finishPotion&&!(match.Groups[1].Value.Equals("waste",StringComparison.OrdinalIgnoreCase)&&BasicRecoveryPotion(definition)))
                throw new InvalidDataException("Stackable subtype requires a verified ordinary material template");
            if(sharedMaterial && (!match.Groups[1].Value.Equals("material",StringComparison.OrdinalIgnoreCase)
                || match.Groups[2].Value!=sharedSubtype.ToString(CultureInfo.InvariantCulture)))
                throw new InvalidDataException("Shared material type differs from its exact pinned template");
            if(!sharedMaterial && (match.Groups[2].Value is "2" or "8" or "10"))
                throw new InvalidDataException("Stackable subtype requires an unsupported material/detail owner");
            if(!sharedMaterial && match.Groups[2].Value=="4" &&
                (!match.Groups[1].Value.Equals("waste",StringComparison.OrdinalIgnoreCase) || !BasicRecoveryPotion(definition)))
                throw new InvalidDataException("Stackable subtype requires an unsupported use/detail owner");
            (int start,int end)=match.Groups[1].Value.ToLowerInvariant() switch
            {"waste"=>(65,120),"material"=>(121,176),"material expert job"=>(233,288),"quest"=>(177,232),
                // Acquisition retains the ordinary stack core. Actual use is
                // independently authorized by the prepared bead/card catalog.
                "enchant waste" when match.Groups[2].Value=="0"=>(65,120),
                "flag gem" when match.Groups[2].Value=="0"&&LocalMedalInventory.GemId(id)
                    =>(LocalMedalInventory.FirstGemSlot,LocalMedalInventory.LastGemSlot),
                "avatar emblem" when emblem=>(289,360),
                "unlimited waste" when LocalCommunicatorResources.SupportsItem(id,definition,hash)=>(65,120),
                _=>throw new InvalidDataException("Stackable requires an unsupported use/detail owner")};
            first=(ushort)start;last=(ushort)end;
            kind=LocalItemKind.Stackable;limit=Integer(CommerceResourceTexts.Section(definition,"stack limit"),1,uint.MaxValue,fallback:uint.MaxValue);
        }
        var qualification=ParseQualification(definition,kind,jobs,tokens,questWeapon);
        var template=new LocalItemTemplate(id,kind,first,last,worn,limit,durability,(byte)minimum,jobs,hash)
            {WornSlotIsNative=kind==LocalItemKind.Equipment,WeaponQualification=qualification,MonsterCard=monsterCard};
        if(LocalMedalInventory.IsGem(template))template=template with {PvfGiftItem=true};
        if(monsterCard||oculusCard||!equipment && CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[enchant waste]` 0")
        {
            string trade=CommerceResourceTexts.Section(definition,"trade limit").Trim();
            if(trade.Length!=0)
            {
                if(!Regex.IsMatch(trade,@"^1\s+`\[account\]`$")
                    || CommerceResourceTexts.Section(definition,"attach type").Trim() is not ("" or "`[free]`"))
                    throw new InvalidDataException(monsterCard?"Monster card trade policy requires its native account-bound shape":"Enchant bead trade policy requires its existing verified fresh-instance shape");
                template=template with {PvfGiftItem=true,AccountAfterFirstTrade=true};
            }
        }
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Ordinary item template is invalid");return template;
    }
    // These nine acquired Oculus cards use the established personal profession
    // bag and fresh-instance first-trade policy. Card use/upgrading is a separate
    // owner; this does not turn cards into directly usable enchant beads.
    internal static bool IsOculusMonsterCard(uint id)=>OculusMonsterCardIndex(id)!=0;
    internal static bool IsRubyMonsterCard(uint id)=>id is 10320036 or 10320038 or 10320040;
    internal static bool IsMonsterCard(string definition)=>MonsterCard(definition);
    private static bool MonsterCard(string definition)
        =>CommerceResourceTexts.Section(definition,"item category").Trim()=="`monster card`"
            &&CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[material expert job]` 1"
            &&CommerceResourceTexts.Section(definition,"sub type").Trim()=="1"
            &&CommerceResourceTexts.Section(definition,"attach type").Trim().Length==0;
    private static uint OculusMonsterCardIndex(uint id)=>id switch {10312955=>526,10312957=>527,10312959=>528,
        10312985=>530,10312987=>529,10312989=>532,10312991=>531,10312993=>533,10312995=>534,_=>0};
    private static bool OculusMonsterCard(uint id,string definition,uint minimum,ushort jobs)
    {
        if(OculusMonsterCardIndex(id)==0)return false;
        return PinnedMonsterCard(id,definition,minimum,jobs);
    }
    private static bool PinnedMonsterCard(uint id,string definition,uint minimum,ushort jobs)
    {
        uint cardIndex=OculusMonsterCardIndex(id);
        if(cardIndex==0)cardIndex=id switch {10320036=>668,10320038=>669,10320040=>670,_=>0};
        if(cardIndex==0)return false;
        if(minimum!=1||jobs!=ushort.MaxValue
            ||new GiftResourceScript(definition).Fields.Any(field=>Regex.IsMatch(field.Name,
                @"(?i)usable period|trade limit max|spend trade|expiry|expiration|daily delete|weekly delete|monthly delete|create date|seal count|packagable"))
            ||CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material expert job]` 1"
            ||CommerceResourceTexts.Section(definition,"sub type").Trim()!="1"
            ||CommerceResourceTexts.Section(definition,"int data").Trim()!=cardIndex.ToString(CultureInfo.InvariantCulture)
            ||CommerceResourceTexts.Section(definition,"item category").Trim()!="`monster card`"
            ||CommerceResourceTexts.Section(definition,"attach type").Trim().Length!=0
            ||!Regex.IsMatch(CommerceResourceTexts.Section(definition,"trade limit").Trim(),@"^1\s+`\[account\]`$"))
            throw new InvalidDataException("Monster card differs from its verified personal-bag and first-trade acquisition shape");
        return true;
    }
    private static LocalWeaponQualification ParseQualification(string definition,LocalItemKind kind,ushort jobs,
        IReadOnlyList<LocalItemRequirementToken>? tokens,bool pinnedQuest)
    {
        const string open="[required job skill]",close="[/required job skill]";
        int starts=QualificationStart.Matches(definition).Count;
        int ends=QualificationEnd.Matches(definition).Count;
        if(LegacyQualificationField.IsMatch(definition)
            ||tokens?.Any(t=>t.Type==3&&t.Text is "[required skill]" or "[/required skill]")==true)
        {
            if(starts!=0||ends!=0||tokens?.Any(t=>t.Type==3&&t.Text is open or close)==true)
                throw new InvalidDataException("Weapon cannot combine scalar and per-job skill qualifications");
            return ParseLegacyQualification(definition,kind,jobs,tokens,pinnedQuest);
        }
        if(starts==0 && ends==0)
        {
            if(HasQualificationField(definition) || tokens?.Any(t=>t.Type==3 && t.Text is open or close)==true)
                throw new InvalidDataException("Malformed or mismatched weapon qualification field");
            return LocalWeaponQualification.None;
        }
        if(kind!=LocalItemKind.Weapon || starts!=1 || ends!=1 || tokens is null)
            throw new InvalidDataException("Weapon required-job-skill field must be unique and native");
        int start=-1,end=-1;
        for(int i=0;i<tokens.Count;i++)if(tokens[i].Type==3)
        {
            if(tokens[i].Text==open){if(start!=-1)throw new InvalidDataException("Duplicate weapon requirement");start=i;}
            if(tokens[i].Text==close){if(end!=-1)throw new InvalidDataException("Duplicate weapon requirement close");end=i;}
        }
        if(start<0 || end<=start+1 || (end-start-1)%2!=0 || end+1<tokens.Count && tokens[end+1].Type!=3)
            throw new InvalidDataException("Weapon requirement must be a nonempty closed job/skill vector");
        var rows=new List<LocalWeaponJobSkill>();var seen=new HashSet<byte>();
        for(int i=start+1;i<end;i+=2)
        {
            var job=tokens[i];var skill=tokens[i+1];int ordinal=Array.FindIndex(JobLabels,x=>job.Text=="["+x+"]");
            if(job.Type!=6 || ordinal<0 || skill.Type!=0 || skill.Value is <=0 or >=512 || !seen.Add((byte)ordinal))
                throw new InvalidDataException("Weapon requirement has an unknown, duplicate or invalid literal/I32 pair");
            rows.Add(new((byte)ordinal,(ushort)skill.Value));
        }
        string expected=string.Join(" ",rows.Select(row=>$"`[{JobLabels[row.Job]}]` {row.Skill}"));
        string actual=CommerceResourceTexts.Section(definition,"required job skill");
        if(Regex.Replace(actual.Trim(),@"\s+"," ")!=expected)
            throw new InvalidDataException("Decoded weapon requirement differs from its complete native vector");
        return new(true,rows.OrderBy(x=>x.Job).ToImmutableArray());
    }
    private static LocalWeaponQualification ParseLegacyQualification(string definition,LocalItemKind kind,ushort jobs,
        IReadOnlyList<LocalItemRequirementToken>? tokens,bool pinnedQuest)
    {
        // Native token0FF8 reads one I32 into equipment resource+748; the
        // instance copies that static skill requirement from its template.
        // Reuse the typed equip checks for the PVF's allowed jobs. A weapon
        // may restrict one of these native families to a single job (for
        // example a deep-abyss buff weapon); do not require the entire family.
        string value=CommerceResourceTexts.Section(definition,"required skill").Trim();
        if(kind!=LocalItemKind.Weapon||LegacyQualificationStart.Matches(definition).Count!=1
            ||LegacyQualificationField.Matches(definition).Count!=1
            ||FieldsInScope(definition,"required skill",[]).Count!=1
            ||!ushort.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort skill)
            ||!LegacySkillJobs(skill,jobs))
            throw new InvalidDataException("Legacy weapon skill differs from its verified native job family");
        if(tokens is null)
        {
            // Preserve the existing exact-resource quest reward contract. Its
            // template/job/skill tuple was already validated before this call;
            // generic drop and gift candidates always require native tokens.
            if(!pinnedQuest)throw new InvalidDataException("Legacy weapon skill requires its native I32 token");
        }
        else
        {
            var starts=Enumerable.Range(0,tokens.Count).Where(i=>tokens[i].Type==3&&tokens[i].Text=="[required skill]").ToArray();
            int at=starts.Length==1?starts[0]:-1;
            if(at<0||at+1>=tokens.Count||tokens[at+1].Type!=0||tokens[at+1].Value!=skill
                ||at+2<tokens.Count&&tokens[at+2].Type!=3
                ||tokens.Any(t=>t.Type==3&&t.Text=="[/required skill]"))
                throw new InvalidDataException("Legacy weapon skill text and native scalar do not agree");
        }
        return new(true,Enumerable.Range(0,16).Where(job=>(jobs&(1<<job))!=0)
            .Select(job=>new LocalWeaponJobSkill((byte)job,skill)).ToImmutableArray());
    }
    private static bool LegacySkillJobs(ushort skill,ushort jobs)
    {
        int family=skill switch
        {
            33=>(1<<0)|(1<<9),95=>1<<11,
            34=>(1<<1)|(1<<7),91=>(1<<3)|(1<<8)|(1<<10),83=>1<<6,_=>0
        };
        return jobs!=0 && (jobs&family)==jobs;
    }
    private static IReadOnlyList<GiftResourceScript.Field> FieldsInScope(string definition,string name,string[] enclosing)
    {
        // Only an actual condition inside a closed [if] belongs to equipment
        // effects; an avatar acquisition/detail field stays unsupported.
        var fields=new GiftResourceScript(definition).Fields;
        var closes=fields.Where(field=>field.Name.StartsWith('/')).Select(field=>field.Name).ToHashSet(StringComparer.Ordinal);
        var scopes=new Stack<string>();var found=new List<GiftResourceScript.Field>();
        foreach(var field in fields)
        {
            if(field.Name.StartsWith('/'))
            {
                if(scopes.Count==0||scopes.Pop()!=field.Name)throw new InvalidDataException("Item field has an unmatched scope");
                continue;
            }
            if(field.Name==name&&scopes.SequenceEqual(enclosing))found.Add(field);
            if(closes.Contains("/"+field.Name))scopes.Push("/"+field.Name);
            else if(field.Name is "if" or "then" or "multiple then")throw new InvalidDataException("Item effect scope is incomplete");
        }
        if(scopes.Count!=0)throw new InvalidDataException("Item field has an incomplete scope");
        return found;
    }
    private static readonly string[] JobLabels=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    // Pinned PVF 1107/1113 use waste subtype 4 with the ordinary inventory core.
    // This qualifies acquisition and storage; item-use effects are a separate command.
    internal static bool BasicRecoveryPotion(string definition)
    {
        if(CommerceResourceTexts.Section(definition,"item group name").Trim() is not ("" or "`potion`") ||
            CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`")return false;
        string hp=CommerceResourceTexts.Section(definition,"hp recovery").Trim();
        string mp=CommerceResourceTexts.Section(definition,"mp recovery").Trim();
        if((hp.Length==0 && Regex.IsMatch(definition,@"(?im)^\[hp recovery\][ \t]*$")) ||
            (mp.Length==0 && Regex.IsMatch(definition,@"(?im)^\[mp recovery\][ \t]*$")))return false;
        bool Recovery(string value)
        {
            if(value.Length==0)return true;
            var match=Regex.Match(value,@"^`[+%]`\s+(\d+(?:\.\d+)?)\s+\d+\s+`myself`$");
            return match.Success&&decimal.TryParse(match.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)&&amount>0;
        }
        return (hp.Length!=0 || mp.Length!=0) && Recovery(hp) && Recovery(mp);
    }
    internal static ushort? EquipmentSlot(string label)=>label switch {"weapon"=>12,"title name"=>13,"coat"=>14,"shoulder"=>15,"pants"=>16,
        "waist"=>18,"shoes"=>17,"amulet"=>19,"wrist"=>20,"ring"=>21,"support"=>22,"magic stone"=>23,"earring"=>25,"flag"=>32,
        "support weapon"=>24,"name tag"=>30,"charm"=>31,"odd"=>37,_=>null};
    private static uint Integer(string value,uint minimum,uint maximum,uint? fallback=null)
    {
        if(value.Trim().Length==0 && fallback is {} defaultValue)return defaultValue;
        return uint.TryParse(value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint result) && result>=minimum && result<=maximum
            ?result:throw new InvalidDataException("Ordinary item integer is invalid");
    }
    private static ushort Jobs(string value)
    {
        if(value.Trim().Length==0)throw new InvalidDataException("Item usable-job policy absent");
        int consumed=0;ushort jobs=0;
        while(consumed<value.Length)
        {
            while(consumed<value.Length&&char.IsWhiteSpace(value[consumed]))consumed++;
            if(consumed>=value.Length)break;
            if(value[consumed++]!='`'||consumed>=value.Length||value[consumed++]!='[')
                throw new InvalidDataException("Item usable-job grammar unsupported");
            int close=value.IndexOf(']',consumed);if(close<0||close==consumed)
                throw new InvalidDataException("Item usable-job grammar unsupported");
            string label=value[consumed..close];consumed=close+1;
            if(consumed>=value.Length||value[consumed++]!='`')
                throw new InvalidDataException("Item usable-job grammar unsupported");
            if(label.Equals("all",StringComparison.OrdinalIgnoreCase))jobs=ushort.MaxValue;
            else {int index=Array.FindIndex(JobLabels,x=>x.Equals(label,StringComparison.OrdinalIgnoreCase));if(index<0)throw new InvalidDataException("Item usable-job label unknown");jobs|=(ushort)(1<<index);}
        }
        if(jobs==0 || !string.IsNullOrWhiteSpace(value[consumed..]))throw new InvalidDataException("Item usable-job grammar unsupported");return jobs;
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Acquisition of intact ordinary gift items; resource use effects are not executed here.</summary>
public static class LocalPvfGiftItemTemplates
{
    // 限时复制品只写了 [import script]，装备类型、等级、职业和耐久取自它引用的原装备。
    internal static (string Definition,string QualificationPath) ResolveImport(CommerceResourceTexts resources,string path,string text)
    {
        for(int depth=0;depth<4;depth++)
        {
            var child=new GiftResourceScript(text);
            var import=Regex.Match(child.Last("import script"),@"`(?:[^`]*/)?([0-9]+)\.equ`",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
            if(child.Fields.Any(f=>f.Name=="equipment type")||!import.Success
                ||!uint.TryParse(import.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint parentId)
                ||resources.TryResolve("equipment",parentId) is not string indexed||indexed.Equals(path,StringComparison.OrdinalIgnoreCase))break;
            string source=resources.Text(indexed).Replace("\r","");
            bool ownRequirements=LocalPvfItemTemplates.HasQualificationField(text);
            var inherited=new GiftResourceScript(source).Fields.Where(f=>f.Name switch
            {
                "equipment type" or "minimum level" or "durability" or "usable job" or "/usable job" or "import script" =>
                    f.Name=="import script"||!child.Fields.Any(c=>c.Name==f.Name.TrimStart('/')),
                "required job skill" or "/required job skill" or "required skill" or "/required skill" => !ownRequirements,
                _=>false
            });
            text+="\n"+string.Join("\n",inherited.Select(f=>source[f.Start..f.End]));
            if(!ownRequirements)path=indexed;
        }
        return (text,path);
    }

    public static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens=null,
        bool battlePassSource=false,bool monsterTemplateSource=false,bool shopProductSource=false,bool lotteryCatalogSource=false,
        bool shopPaymentSource=false)
    {
        LocalItemTemplate item;
        try{item=ParseExact(id,equipment,definition,hash,tokens,battlePassSource,monsterTemplateSource,shopProductSource,lotteryCatalogSource,shopPaymentSource);}
        catch(InvalidDataException){item=LocalPvfItemTemplates.Tolerant(id,equipment,definition,hash,tokens);}
        // 不渝之咏按账号持有。存储使用现有账号共享槽，客户端按本版材料栏 44 投影。
        return id==LocalNormalFiend.Song&&LocalGameplayResourceText.Scalar(definition,"stack in account inventory",0)==1
            ?item with {AccountCommonInventory=true}:item;
    }

    private static LocalItemTemplate ParseExact(uint id,bool equipment,string definition,string hash,IReadOnlyList<LocalItemRequirementToken>? tokens,
        bool battlePassSource,bool monsterTemplateSource,bool shopProductSource,bool lotteryCatalogSource,bool shopPaymentSource)
    {
        if(!equipment && id is 0 or 1 or 2)
            throw new InvalidDataException("Gift virtual balance requires its wallet owner, not an ordinary inventory instance");
        // A known card's exact classification/first-trade contract must not be
        // weakened by the generic intact-gift fallback after a parse refusal.
        if(!equipment&&(LocalPvfItemTemplates.IsOculusMonsterCard(id)||LocalPvfItemTemplates.IsRubyMonsterCard(id)))
            return LocalPvfItemTemplates.ParseExact(id,false,definition,hash,tokens);
        var script=new GiftResourceScript(definition);
        bool experienceBook=!equipment&&LocalExperienceBookResources.RequireMetadata(id,script);
        bool questRuneSource=!equipment&&LocalQuestRewardItems.RuneBoxSource(id,script);
        bool monsterSource=!equipment&&monsterTemplateSource&&LocalPvfMonsterSourceAcquisition.Matches(script);
        bool avatarSource=!equipment&&LocalPvfAvatarSourceAcquisition.RequireMetadata(script);
        bool actionSource=!equipment&&LocalPvfActionSourceAcquisition.RequireMetadata(script);
        bool plainUnlimited=!equipment&&LocalPvfAvatarSourceAcquisition.PlainUnlimited(script);
        bool questTicket=!equipment&&LocalQuestTicketResources.IsTicket(definition);
        bool levelTicket=!equipment&&LocalLevelTicketResources.CanAcquire(script);
        bool passReward=!equipment&&battlePassSource&&LocalPvfBattlePassRewardAcquisition.Matches(script);
        bool reinforcementTicket=!equipment&&script.Section("stackable type")=="`[etc]` 1"
            &&(script.Fields.Any(f=>f.Name=="equipment reinforcement ticket")||script.Fields.Any(f=>f.Name=="equipment amplify reinforcement ticket"));
        if(reinforcementTicket&&!monsterSource)
        {
            var tickets=script.Fields.Where(f=>f.Name is "equipment reinforcement ticket" or "equipment amplify reinforcement ticket").ToArray();
            // The roll belongs to equipment crafting. Opening the box grants the intact ticket.
            // Same level/chance range the crafting use path accepts (LocalEquipmentCraftCatalog.Ticket: 1..31, 1..100).
            if(tickets.Length!=1||!(Regex.IsMatch(tickets[0].Value,@"^(?:[1-9]|[12][0-9]|3[01])\s+(?:[1-9][0-9]?|100)\s+`fixed`\s+-1$",RegexOptions.CultureInvariant)
                    ||shopProductSource&&tickets[0].Name=="equipment amplify reinforcement ticket"
                        &&tickets[0].Value=="8 100 `fixed` -1"
                    ||IsGoldenAmplifyTicket(id,script,tickets[0]))
                ||script.Section("stack limit") is {Length:>0} stackLimit
                    &&(!uint.TryParse(stackLimit,NumberStyles.None,CultureInfo.InvariantCulture,out uint maximum)||maximum==0)
                ||script.Fields.Any(f=>f.Name=="action type"))
                throw new InvalidDataException("Reinforcement ticket acquisition metadata is outside the verified intact source family");
        }
        if(questTicket)LocalQuestTicketResources.Parse(id,definition,hash);
        bool calendar=script.Fields.Any(f=>Regex.IsMatch(f.Name,@"(?i)daily delete|weekly delete|monthly delete"));
        string attach=script.Section("attach type");bool sealedItem=attach=="`[sealing]`" || equipment && attach=="`[sealing trade]`";
        // Reuse every existing acquisition contract verbatim, including shared materials.
        // New gift metadata must not reinterpret already persisted ordinary templates.
        try
        {
            var existing=LocalPvfItemTemplates.ParseExact(id,equipment,definition,hash,tokens);
            if(!calendar&&!script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
            {
                if(!equipment&&LocalPvfPotionCatalog.IsOculusStat(id))
                    throw new InvalidDataException("Native Oculus stat potion requires its complete calendar contract");
                if(sealedItem)existing=existing with {PvfGiftItem=true,InitialSealed=true};
                if(!LocalItemRules.ValidTemplate(existing))throw new InvalidDataException("Gift sealed item requires a complete equipment template");
                return existing;
            }
        }
        catch(InvalidDataException) when(equipment || tokens is null && !LocalPvfItemTemplates.HasQualificationField(definition)){/* Only previously unsupported intact gift items enter the fallback. */}
        bool emblem=script.Section("stackable type")=="`[avatar emblem]` 0";
        // Matched N9 resource parsing consumes each token and ORs its socket mask
        // at052EBF20..052EBF50; multi-color emblems declare several targets.
        // These are resource permissions, not per-instance acquisition detail.
        var emblemTargets=script.Fields.Where(field=>field.Name=="avatar emblem target type").ToArray();
        if(emblem && (emblemTargets.Length==0||emblemTargets.Any(field=>!Regex.IsMatch(field.Value,
            @"^`\[[ABCDSM] socket\]`(?:\s+`\[[ABCDSM] socket\]`)*$",RegexOptions.CultureInvariant))))
            throw new InvalidDataException("Gift emblem socket target is unsupported");
        string tradeLimit=script.Section("trade limit");
        string stackableType=script.Section("stackable type");bool feed=stackableType=="`[feed]` 1";
        bool upgradeBuff=!equipment&&LocalUpgradePotionCatalog.IsCandidate(stackableType);
        if(upgradeBuff)LocalUpgradePotionCatalog.ReadEffect(script);
        bool monsterCard=!equipment&&stackableType=="`[material expert job]` 1"
            &&script.Section("item category")=="`monster card`";
        if(monsterCard)RequireFreshMonsterCard(script);
        // These intact ordinary reward sources occur in the Battle Pass reward table.
        // Ordinary NPC shop products acquire the intact source into the main inventory;
        // random loot stays a later use effect owned by its own consumer.
        bool wisdomJar=!equipment&&stackableType=="`[upgradable legacy]` 1"
            &&(id is >=490709086 and <=490709096 or >=490709478 and <=490709488)
            &&attach=="`[account]`"&&script.Section("fix upgrade")=="0"&&script.Section("int data").Length!=0;
        bool lotterySource=!equipment&&(lotteryCatalogSource||battlePassSource||monsterSource||shopProductSource||shopPaymentSource||wisdomJar)
            &&stackableType=="`[upgradable legacy]` 1";
        // Their use effects remain outside this acquisition path.
        // Matched action29/275 sources use039E9EC0 -> ordinary03B038E0 independently of Battle Pass; use has its own owner.
        bool keyedRandomBox=!equipment&&stackableType=="`[random upgradable legacy]` 1"
            &&(script.Section("action type")=="`[randombox]` 1"
                ||shopPaymentSource&&script.Fields.Any(f=>f.Name=="stackable can not be used"&&f.Value.Length==0));
        bool ancientLuckyBox=!equipment&&stackableType=="`[lucky box]` 1"&&script.Section("action type")=="`[ancient hero lucky box]`";
        var couponMatch=Regex.Match(stackableType,@"^`\[coupon\]`\s+([1-9]\d*)\s+0$");
        bool couponSource=couponMatch.Success&&int.TryParse(couponMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _);
        // Native kind9 uses the ordinary stackable constructor (039E8050 ->03B038E0).
        // Its creature level is a use qualification, not a Pet/detail acquisition field.
        bool creatureConsumable=!equipment&&stackableType=="`[creature]` 1";
        if(creatureConsumable && script.Fields.Any(f=>f.Name=="creature minimum level")
            && !int.TryParse(script.Section("creature minimum level"),NumberStyles.None,CultureInfo.InvariantCulture,out _))
            throw new InvalidDataException("Gift creature use qualification is malformed");
        bool accountAfterFirstTrade=tradeLimit.Length!=0;
        if(accountAfterFirstTrade && (!Regex.IsMatch(tradeLimit,@"^1\s+`\[account\]`$")
            || attach is not ("" or "`[free]`")))
            throw new InvalidDataException("Gift acquisition trade limit requires an unsupported instance policy");
        string tradeMaximum=script.Section("trade limit max");
        if(script.Fields.Any(f=>f.Name=="trade limit max") && (!uint.TryParse(tradeMaximum,NumberStyles.None,CultureInfo.InvariantCulture,out uint maximumTrades)
            || maximumTrades>15))
            throw new InvalidDataException("Gift trade-count maximum is outside its verified fresh-instance range");
        foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
            if(Regex.IsMatch(field.Name,@"(?i)trade limit|spend trade|expiry|expiration|daily delete|weekly delete|monthly delete|create date|packagable|avatar|creature|artifact|socket|seal count")
                && field.Name!="expiration date" && field.Name is not ("avatar" or "creature" or "special avatar"
                    or "avatar package preview info" or "avatar booster preview" or "trade limit max" or "daily delete item" or "weekly delete item" or "fatiguetime monthly delete")
                && !(emblem && field.Name=="avatar emblem target type")
                && !(monsterSource&&field.Name=="maintain socket stat")
                && !(!equipment&&(shopProductSource||shopPaymentSource)&&field.Name=="maintain socket stat"
                    &&field.Value.Length==0&&stackableType is "`[recipe]` 1" or "`[etc]` 0" or "`[etc]` 1")
                && !(!equipment&&field.Name=="packagable"&&field.Value=="0"&&stackableType=="`[flag gem]` 0"&&LocalMedalInventory.GemId(id))
                && !(shopProductSource&&!equipment&&field.Name=="action expiration info"
                    &&script.Section("action type").Length>0&&(field.Value=="`[unlimit]`"
                        ||field.Value.StartsWith("`[date]` ",StringComparison.Ordinal)&&Expiration(field.Value[9..])!=null))
                && !(avatarSource && field.Name is "avatar gift type" or "avatar select ability change" or "use only with period avatar")
                && !((feed||creatureConsumable) && field.Name=="creature minimum level")
                && !(field.Name=="trade limit" && accountAfterFirstTrade))
                throw new InvalidDataException("Gift acquisition requires unsupported instance metadata: "+field.Name);
        if(attach is not ("" or "`[free]`" or "`[account]`" or "`[trade]`" or "`[trade delete]`" or "`[sealing]`")
            && !(equipment && attach=="`[sealing trade]`")
            && !(equipment && attach=="`[avatar trade]`")
            && !(!equipment && attach is "`[trade limit]`" or "`[trade limit account]`"))
            throw new InvalidDataException("Gift acquisition requires unsupported attachment or sealing state: "+attach);
        long? expiration=Expiration(script.Section("expiration date"));
        // A repeated scalar with the same value declares one limit. Conflicting
        // declarations remain invalid, including on imported equipment.
        bool booster=!equipment&&stackableType=="`[booster]` 0";
        bool weapon=equipment&&script.Section("equipment type").StartsWith("`[weapon]`",StringComparison.Ordinal);
        uint lifetime=RelativeLifetime(script.Section("usable period"));
        if(lifetime==0 && script.Fields.Any(f=>f.Name=="usable period" && f.Value.Length==0))
            throw new InvalidDataException("Gift relative lifetime is empty");
        bool daily=false;byte? weekly=null;
        bool monthly=script.Fields.Any(f=>f.Name=="fatiguetime monthly delete");
        if(monthly&&(equipment||script.Fields.Count(f=>f.Name=="fatiguetime monthly delete")!=1||script.Section("fatiguetime monthly delete").Length!=0))
            throw new InvalidDataException("Monthly deletion requires the exact empty stackable marker");
        if(script.Fields.Any(f=>f.Name=="daily delete item"))
        {
            if(script.Section("daily delete item")!="1")throw new InvalidDataException("Gift daily deletion mode is unsupported");
            daily=true;
        }
        if(script.Fields.Any(f=>f.Name=="weekly delete item"))
            weekly=LocalPvfDeletionCalendar.Weekly(script.Section("weekly delete item"));
        if(daily && weekly is not null)throw new InvalidDataException("Gift combines daily and weekly deletion calendars");
        if(monthly&&(daily||weekly is not null))throw new InvalidDataException("Gift combines incompatible monthly deletion calendars");
        LocalItemTemplate result;
        if(equipment)
        {
            string plain=definition.Replace("\r","");
            foreach(var field in script.Fields.Where(f=>f.Name is "usable period" or "expiration date").OrderByDescending(f=>f.Start))
                plain=plain.Remove(field.Start,field.End-field.Start);
            result=LocalPvfItemTemplates.ParseExact(id,true,plain,hash,tokens);
        }
        else
        {
            // Native kind45 carries its coupon group in the resource, but acquires
            // through ordinary03B038E0. The selection is a C64 row, not item detail.
            string type=couponSource?"`[coupon]` 0":upgradeBuff?"`[waste]` 0":stackableType;
            // AF044 kind1/subtype2 takes 039E85AF..85C8 ->03B038E0; it is an intact ordinary material.
            bool ordinaryMaterial=stackableType=="`[material]` 2"
                ||stackableType=="`[material]` 4"&&!LocalSharedMaterialRules.TrySlot(id,out _);
            // AF044 resource kinds24/54/32 ->039E8575 ->03B038E0; kind1,
            // subtype4 ->039E85AF ->03B038E0. These acquire intact ordinary
            // items, retaining their later use data in the unchanged resource.
            // Kind68(compass) is deliberately excluded: its container getter returns48.
            bool intactOrdinary=stackableType is "`[disguise]` 0" or "`[gold kaleido]` 0" or "`[upgrade limit cube]` 0"
                ||stackableType=="`[material]` 4"&&ordinaryMaterial;
            if(intactOrdinary&&!monsterTemplateSource&&(script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`"))
                throw new InvalidDataException("Intact gift source is outside its verified ordinary acquisition qualifications");
            // Shop capsules are intact consumable sources. Their move and
            // random-result scripts are not executed when the item is bought.
            bool shopCapsule=shopProductSource&&stackableType is "`[legacy]` 5" or "`[waste]` 5";
            bool shopOrdinary=shopCapsule
                ||shopProductSource&&stackableType is "`[etc]` 1" or "`[waste]` 4"
                ||shopPaymentSource&&stackableType is "`[etc]` 1" or "`[material expert job]` 1" or "`[material]` 3" or "`[waste]` 1";
            // Subtypes noted in this method as reaching the ordinary stack constructor
            // 03B038E0 (material 2/3/4/8/10, expert 1, waste 1/3/4/5, recipe 0/1, etc 1,
            // booster 1) plus same-bag quest items. The subtype only selects a later use
            // owner, authorized at use time. Monster cards keep their own contract.
            // 安徒恩讨伐战任务的梦幻世界仪只在这里取得完整物品，使用范围与解除状态另行校验。
            bool antonRemedy=id==10095687;
            bool ordinaryBag=(antonRemedy||Regex.IsMatch(type,@"^`\[(?:waste\]`\s+[0-5]|etc\]`\s+[01]|material\]`\s+(?:[0-48]|10)|material expert job\]`\s+[01]|quest\]`\s+[0-2]|recipe\]`\s+[0-2]|booster\]`\s+[01])$"))
                &&!script.Section("item category").Contains("monster card",StringComparison.Ordinal);
            var match=Regex.Match(type,monsterTemplateSource||shopCapsule||ordinaryBag?@"^`\[([^\]]+)\]`\s+(0|1|2|3|4|5|6|8|10)$"
                :experienceBook?@"^`\[([^\]]+)\]`\s+(0|1|2|3|4|6|8)$":@"^`\[([^\]]+)\]`\s+(0|1|2|3|4|6)$");
            if(!match.Success)throw new InvalidDataException("Gift acquisition stackable subtype is unsupported");
            bool throwable=match.Groups[1].Value=="throw"&&match.Groups[2].Value is "1" or "2" or "3";
            bool recovery=match.Groups[1].Value=="waste"&&match.Groups[2].Value is "1" or "4"
                &&LocalPvfItemTemplates.BasicRecoveryPotion(definition);
            // Old .mob item declarations still reference ordinary material,
            // profession-material and consumable source classes. Acquire their
            // intact standard core only; do not claim their use effects work.
            // Material8 includes ordinary seal/cube resources. N9 stores the
            // material class separately from that parameter and constructs it
            // through035B53A0 -> ordinary03B038E0. Epic-piece identity belongs
            // to epicpieceinfo.etc, not the material subtype number.
            bool monsterOrdinary=monsterTemplateSource&&(match.Groups[1].Value switch
            {
                "material"=>match.Groups[2].Value is "2" or "3" or "4" or "8" or "10",
                "material expert job"=>match.Groups[2].Value=="1",
                "waste"=>match.Groups[2].Value is "1" or "3" or "4" or "5",
                _=>false
            });
            if(match.Groups[2].Value!="0" && !(match.Groups[2].Value=="1" && match.Groups[1].Value is "booster" or "material" or "feed" or "recipe")
                && !experienceBook&&!ordinaryMaterial&&!creatureConsumable&&!lotterySource&&!keyedRandomBox&&!ancientLuckyBox&&!reinforcementTicket&&!monsterCard&&!monsterSource
                && !(match.Groups[2].Value=="1"&&match.Groups[1].Value=="waste"&&LocalPvfPotionCatalog.IsOculusStat(id))
                && !(match.Groups[2].Value=="4"&&match.Groups[1].Value=="waste"&&LocalRaidPotions.Attack(id) is not null)
                && !((questTicket||levelTicket)&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(actionSource&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(passReward&&match.Groups[2].Value=="1"&&match.Groups[1].Value=="etc")
                && !(match.Groups[2].Value=="6" && match.Groups[1].Value=="booster selection")&&!recovery&&!throwable&&!monsterOrdinary&&!shopOrdinary&&!ordinaryBag)
                throw new InvalidDataException("Gift acquisition stackable subtype requires an unsupported item owner");
            string storageType=match.Groups[1].Value switch
            {
                "material"=>"material","quest"=>"quest","material expert job"=>"material expert job","avatar emblem" when emblem=>"waste","feed" when feed=>"waste",
                // AF044 recipe/throw sources share039E85EF ->04097CD0;
                // the parser stores the recipe class independently of its0/1 parameter,
                // which only calls ordinary03B038E0 and replaces the vtable.
                // Acquire the intact source in65..120; do not run its use effect.
                "recipe" when match.Groups[2].Value=="1"||monsterTemplateSource&&match.Groups[2].Value=="0"||ordinaryBag=>"waste",
                "throw" when throwable||shopProductSource&&match.Groups[2].Value=="0"=>"waste",
                "flag gem" when match.Groups[2].Value=="0"&&LocalMedalInventory.GemId(id)=>"flag gem",
                // 魔界大战奖励先发周四删除的子盒；使用子盒时才由护石系统抽取实物。
                "legacy" when id is 10311013 or 10311014 && weekly==4 && stackableType=="`[legacy]` 0"
                    &&script.Section("action type")==(id==10311013?"`[rune random box]` 1 0":"`[rune random box]` 0 0")=>"waste",
                "legacy" when shopProductSource&&match.Groups[2].Value=="0"
                    &&script.Section("action type").StartsWith("`[rune random box]` ",StringComparison.Ordinal)=>"waste",
                "unlimited waste" when shopProductSource&&match.Groups[2].Value=="0"=>"waste",
                "creature" when creatureConsumable=>"waste",
                "upgradable legacy" when lotterySource=>"waste",
                // Ozma auctions mail these two sealed pots intact. Opening a pot is a separate operation.
                "remodel lottery" when lotteryCatalogSource&&id is 490021204 or 490021645&&stackableType=="`[remodel lottery]` 0"=>"waste",
                "random upgradable legacy" when keyedRandomBox=>"waste",
                "lucky box" when ancientLuckyBox=>"waste",
                "random disguise" when LocalDisguiseRules.Expedition(id)=>"waste",
                "coupon" when couponSource=>"waste",
                "disguise" or "gold kaleido" or "upgrade limit cube" when intactOrdinary=>"waste",
                // Native kind12 shares the ordinary source core; rendering is a later use operation.
                "only effect" when monsterSource=>"waste",
                // AF044 legacy kind7 and etc kind11 use ordinary03B038E0 storage.
                "legacy" when passReward||questRuneSource||shopCapsule=>"waste",
                // Native kinds33/18 use the same ordinary constructor with no selected use target.
                "avatar gift" when avatarSource=>"waste","unlimited waste" when plainUnlimited=>"waste",
                "waste" or "etc" or "expert town potion" or "booster selection" or "booster"
                    // 契约道具(成长/晶)的 stackable type 是 [contract] 0，原生按普通主背包堆叠物取得；
                    // 开包后由 ActivateContracts 折算成账号特权并移出背包，不做任何使用效果。
                    or "contract"
                    or "usable cera package" or "cera package" or "cera booster" or "booster random"
                    // Native kinds37/46 use039E8050's ordinary03B038E0 constructor.
                    // Their use effects do not allocate special detail when acquiring the source.
                    or "enchant waste" or "auto enchant" or "dye" or "town and dungeon" or "equipment effect"=>"waste",
                _=>throw new InvalidDataException("Gift acquisition requires an unsupported special item owner")
            };
            // A minimal storage definition reuses the established number/job/container validation.
            // The original resource hash remains the identity; no resource bytes are altered.
            string minimum=Default(script.Section("minimum level"),"1");
            bool growthPotion=stackableType=="`[waste]` 0"&&attach is "`[account]`" or "`[trade]`"
                &&script.Section("action type")=="`[quest_growth_drug]`"&&script.Section("maximum level") is "94" or "99";
            if((questTicket||growthPotion)&&minimum=="0")minimum="1";
            string usableJobs=script.Section("usable job");
            // The five Ruby containers and their16 guide-stone box children put the attachment label in
            // the job block. Admit their intact, account-bound booster core
            // for all jobs under this local compatibility rule only. Keep the
            // original hash and every reward tuple; never generalize this label.
            if(((LocalRubyTreasure.BoxIds.Contains(id)||id is 10319993 or 10319994 or 10319995 or 10319997)||id is >=10312935 and <=10312950)&&usableJobs=="`[account]`"&&attach=="`[account]`"
                &&stackableType=="`[booster]` 0"&&minimum=="1")usableJobs="`[all]`";
            // Two three-day group-99 potions declare 1000 then override it with 1.
            string limit=stackableType=="`[waste]` 0"&&script.Section("exp bonus rate").Length!=0&&script.Fields.Where(f=>f.Name=="stack limit")
                .Select(f=>f.Value).SequenceEqual(["1000","1"])?"1":script.Section("stack limit");
            string plain="[minimum level]\n"+minimum
                +"\n[usable job]\n"+usableJobs+"\n[/usable job]\n[stackable type]\n`["
                +storageType+"]` 0\n[stack limit]\n"+Default(limit,uint.MaxValue.ToString(CultureInfo.InvariantCulture))+"\n";
            result=LocalPvfItemTemplates.ParseExact(id,false,plain,hash);
        }
        if(emblem)result=result with {FirstBagSlot=289,LastBagSlot=360};
        if(feed||creatureConsumable)result=result with {PetConsumable=true,FirstBagSlot=216,LastBagSlot=271};
        if(script.Fields.Any(f=>f.Name=="stack in account common item inventory"))
        {
            if(equipment||script.Section("stackable type")!="`[material]` 0"||script.Section("attach type")!="`[account]`"
                ||script.Fields.Count(f=>f.Name=="stack in account common item inventory")!=1||script.Section("stack in account common item inventory") is not ("" or "1"))
                throw new InvalidDataException("Account common reward requires its complete native material marker");
            result=result with {AccountCommonInventory=true};
        }
        result=result with {PvfGiftItem=true,ResourceExpiration=expiration,RelativeLifetimeSeconds=lifetime,
            DailyDeletion=daily,WeeklyDeletionDay=weekly,FatigueTimeMonthlyDeletion=monthly,AccountAfterFirstTrade=accountAfterFirstTrade,InitialSealed=sealedItem};
        if(!LocalItemRules.ValidTemplate(result))throw new InvalidDataException("Gift acquisition template is invalid");
        if(!equipment&&LocalPvfPotionCatalog.IsOculusStat(id))_ = LocalPvfPotionCatalog.Parse(result,definition);
        return result;
    }

    private static string Default(string value,string fallback)=>value.Length==0?fallback:value;
    private static bool IsGoldenAmplifyTicket(uint id,GiftResourceScript script,GiftResourceScript.Field ticket)
    {
        int level=id switch {490708575=>7,490708576=>10,490708577=>11,490708578=>12,_=>0};
        return level!=0&&ticket.Name=="equipment amplify reinforcement ticket"&&ticket.Value==$"{level} 30 `fixed` -1"
            &&script.Section("usable period")=="30"&&script.Section("trade limit")=="1 `[account]`"
            &&script.Section("stack limit")=="1"&&script.Section("check usable itemlevel")=="55 100";
    }
    private static void RequireFreshMonsterCard(GiftResourceScript script)
    {
        // AF044 material-expert kind2/subtype1 ->04095550 ->03B038E0 and the common
        // 039E92B0 initializer: a fresh card has ordinary core/detail, upgrade0.
        // int data identifies resource tables; it is not an instance upgrade.
        if(script.Section("sub type")!="1"||script.Section("minimum level")!="1"
            ||script.Section("usable job")!="`[all]`"||script.Section("item category")!="`monster card`"
            ||script.Section("attach type") is not ("" or "`[free]`" or "`[trade]`" or "`[account]`"))
            throw new InvalidDataException("Gift monster card requires its complete ordinary acquisition classification");
        uint[] data=GiftResourceScript.Integers(script.Section("int data"));
        if(data.Length is <1 or >2||data.Any(value=>value>int.MaxValue)
            ||script.Fields.Any(field=>field.Name is "action type" or "monster card id" or "use action packet"
                ||Regex.IsMatch(field.Name,@"(?i)detail|packagable|card upgrade|seal count")))
            throw new InvalidDataException("Gift monster card requires an unsupported acquisition state");
    }
    internal static uint RelativeLifetime(string value)
    {
        if(value.Length==0)return 0;
        if(!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint days) || days>int.MaxValue/86400u)
            throw new InvalidDataException("Gift relative lifetime days exceed the native expiration range");
        return checked(days*86400u);
    }
    private static long? Expiration(string value)
    {
        if(value.Length==0)return null;
        if(!Regex.IsMatch(value,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
            || !DateTime.TryParseExact(value.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new InvalidDataException("Gift absolute expiration grammar is unsupported");
        long seconds=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(seconds is <=0 or >int.MaxValue)throw new InvalidDataException("Gift absolute expiration is outside the native core range");
        return seconds;
    }
}

// Tags inside localized multiline backtick strings are text, not executable fields.
internal sealed class GiftResourceScript
{
    internal sealed record Field(string Name,string Value,int Start,int End);
    private readonly string _text;
    internal IReadOnlyList<Field> Fields { get; }
    internal GiftResourceScript(string text)
    {
        _text=text.Replace("\r","");
        var markers=new List<(string Name,int Start,int End)>();
        for(int at=0;at<_text.Length;at++)
        {
            if(_text[at]=='`')
            {
                int end=_text.IndexOf('`',at+1);if(end<0)throw new InvalidDataException("Gift resource has an unterminated string");at=end;continue;
            }
            if(_text[at]!='[' || at>0 && _text[at-1]!='\n')continue;
            int close=_text.IndexOf(']',at+1),line=_text.IndexOf('\n',at);
            if(line<0)line=_text.Length;
            if(close<0 || close>=line || !_text.AsSpan(close+1,line-close-1).Trim().IsEmpty)continue;
            markers.Add((_text[(at+1)..close],at,line<_text.Length?line+1:line));at=line-1;
        }
        var fields=new List<Field>(markers.Count);
        for(int i=0;i<markers.Count;i++)
        {
            var marker=markers[i];int end=i+1<markers.Count?markers[i+1].Start:_text.Length;
            fields.Add(new(marker.Name,_text[marker.End..end].Trim(),marker.Start,end));
        }
        Fields=fields;
    }
    /// <summary>同名字段以最后一个为准，与客户端一致。</summary>
    internal string Section(string name)=>Fields.LastOrDefault(f=>f.Name==name)?.Value??"";
    internal string Last(string name)=>Section(name);
    internal bool Has(string name)=>Fields.Any(f=>f.Name==name);
    /// <summary>读取数值字段；没写或读不懂时用默认值，超过上限按上限算。</summary>
    internal uint Scalar(string name,uint fallback,uint maximum=uint.MaxValue)
        =>Numbers(Section(name)) is [>=0 and var value,..]?(uint)Math.Min(value,maximum):fallback;
    /// <summary>读取反引号里的标签，去掉方括号。</summary>
    internal string[] Tags(string name)=>Regex.Matches(Section(name),"`([^`]*)`").Select(m=>m.Groups[1].Value.Trim('[',']')).Distinct().ToArray();
    /// <summary>可使用场所，只保留服务端能区分的城镇、赛丽亚房间和副本。</summary>
    internal ImmutableArray<string> Places()=>[..Tags("action usable place").Where(p=>p is "village" or "seria room" or "dungeon")];
    private static readonly string[] JobNames=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    internal ushort JobMask(string name)
    {
        ushort mask=0;
        foreach(string tag in Tags(name))
        {
            if(tag=="all")return ushort.MaxValue;
            int job=Array.IndexOf(JobNames,tag);if(job>=0)mask|=(ushort)(1<<job);
        }
        return mask;
    }
    /// <summary>取出字段里的全部整数，跳过反引号里的文字。</summary>
    internal static long[] Numbers(string value)
        =>Regex.Matches(value,@"`[^`]*`|(-?\d+)").Where(m=>m.Groups[1].Success&&long.TryParse(m.Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
            .Select(m=>long.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
    internal static uint[] Integers(string value,bool allowEmpty=false)
    {
        if(value.Length==0)return allowEmpty?[]:throw new InvalidDataException("Gift integer list is empty");
        if(!Regex.IsMatch(value,@"^\d+(?:\s+\d+)*$"))throw new InvalidDataException("Gift integer list grammar is unsupported");
        return value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>uint.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)?n:
                throw new InvalidDataException("Gift integer is outside the supported range")).ToArray();
    }
}

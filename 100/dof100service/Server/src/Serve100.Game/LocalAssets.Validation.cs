using System.Collections.Immutable;

namespace Serve100.Game;

// The append set belongs to two exact immutable dictionaries. A reloaded
// snapshot or a different plan must derive its own additions.
public sealed class LocalReceiptAdditions
{
    private readonly ImmutableDictionary<string,LocalRewardReceipt> _before;
    private readonly ImmutableDictionary<string,LocalRewardReceipt> _next;
    private readonly bool _pending;
    public ImmutableArray<string> Keys {get;}

    internal LocalReceiptAdditions(LocalAssetsSnapshot before,LocalAssetsSnapshot next,ImmutableArray<string> keys)
        :this(before.Receipts,next.Receipts,keys,false){}

    private LocalReceiptAdditions(ImmutableDictionary<string,LocalRewardReceipt> before,
        ImmutableDictionary<string,LocalRewardReceipt> next,ImmutableArray<string> keys,bool pending)
        =>(_before,_next,Keys,_pending)=(before,next,keys,pending);

    // A death, its first-hunt index and pet growth can share one grant. Keep
    // just the original and final dictionary for the current pending mutation.
    internal static LocalAssetsSnapshot Append(LocalAssetsSnapshot source,LocalRewardReceipt receipt)
    {
        if(string.IsNullOrWhiteSpace(receipt.Key)||receipt.Key.Length>256||receipt.Input.Length>65536||receipt.Result.Length>65536)
            throw new InvalidDataException("Reward receipt identity or payload exceeds capacity");
        var values=source.Receipts.Add(receipt.Key,receipt);
        if(ReferenceEquals(values,source.Receipts))return source;
        var prior=source.ReceiptAppend;
        LocalReceiptAdditions proof=prior is {_pending:true}&&ReferenceEquals(source.Receipts,prior._next)
            ?new(prior._before,values,prior.Keys.Add(receipt.Key),true)
            :new(source.Receipts,values,[receipt.Key],true);
        return source with {Receipts=values,ReceiptAppend=proof};
    }

    internal bool Matches(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
        =>ReferenceEquals(before.Receipts,_before)&&ReferenceEquals(next.Receipts,_next);

    public LocalAssetsSnapshot Materialize(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,long revision,
        ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(!Matches(before,planned))throw new InvalidDataException("Materialization changed the validated receipt history");
        if(Keys.IsEmpty)return planned;
        var next=planned with {Receipts=_next.SetItems(Keys.Select(key=>
            new KeyValuePair<string,LocalRewardReceipt>(key,_next[key] with
            {Revision=revision,Grants=_next[key].MetadataOnly?[]:grants})))};
        return next with {ReceiptAppend=new(before,next,Keys)};
    }

    internal static IEnumerable<KeyValuePair<string,LocalRewardReceipt>> Enumerate(LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalReceiptAdditions? additions=null,string? prefix=null)
    {
        if(ReferenceEquals(before.Receipts,next.Receipts))yield break;
        additions??=next.ReceiptAppend;
        if(additions is not null&&additions.Matches(before,next))
        {
            foreach(string key in additions.Keys)
                if(prefix is null||key.StartsWith(prefix,StringComparison.Ordinal))yield return new(key,next.Receipts[key]);
            yield break;
        }
        foreach(var pair in next.Receipts)
            if((prefix is null||pair.Key.StartsWith(prefix,StringComparison.Ordinal))&&!before.Receipts.ContainsKey(pair.Key))yield return pair;
    }
}

public static partial class LocalAssetsRules
{
    public static ImmutableArray<string> ValidateGameplayPlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcPurchaseProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,
        ImmutableHashSet<Guid>? socketedAvatars=null,ImmutableHashSet<Guid>? socketedItems=null,LocalContractGrantProof? contractGrant=null,
        Guid expertEnchanted=default,IReadOnlyList<LocalMail>? inbox=null)
        =>ValidateGameplayPlanReceipts(account,before,character,next,repairCatalog,craftCatalog,craftTemplates,freePurchase,freeCatalog,freeTemplates,
            seriaPurchase,seriaCatalog,npcPurchase,npcCatalog,socketedAvatars,socketedItems,contractGrant,expertEnchanted,inbox).Keys;

    public static LocalReceiptAdditions ValidateGameplayPlanReceipts(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcPurchaseProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,
        ImmutableHashSet<Guid>? socketedAvatars=null,ImmutableHashSet<Guid>? socketedItems=null,LocalContractGrantProof? contractGrant=null,
        Guid expertEnchanted=default,IReadOnlyList<LocalMail>? inbox=null,LocalInventoryActionPlan? inventoryAction=null)
    {
        LocalNpcPurchaseRules.RequireUnchanged(account,before,character,next,npcPurchase,seriaPurchase);
        if(npcPurchase is not null)LocalNpcPurchaseRules.Validate(account,before,character,next,npcPurchase,
            npcCatalog??throw new InvalidDataException("NPC catalog is absent"));
        if(seriaPurchase is not null)LocalSeriaExchangeRules.Validate(account,before,character,next,seriaPurchase,
            seriaCatalog??throw new InvalidDataException("Seria catalog is absent"));
        if(before.CashPurchases.GetValueOrDefault(LocalSeriaExchangeRules.Counter)!=next.CashPurchases.GetValueOrDefault(LocalSeriaExchangeRules.Counter)&&seriaPurchase is null&&npcPurchase is null)
            throw new InvalidDataException("Seria quota changes require their exact purchase proof");
        if(freePurchase is not null)LocalCashFreePurchaseRules.Validate(account,before,character,next,freePurchase,
            freeCatalog??throw new InvalidDataException("Free checkout catalog is absent"),
            freeTemplates??throw new InvalidDataException("Free checkout templates are absent"));
        if(next.AccountCargoGold!=before.AccountCargoGold)throw new InvalidDataException("Account cargo gold requires its dedicated transfer proof");
        if(next.UniqueAvatarGauge!=before.UniqueAvatarGauge)throw new InvalidDataException("Unique avatar gauge requires its dedicated proof");
        var previous=account.Selected!;
        if(!previous.Gameplay.StoryVolumes.SetEquals(character.Gameplay.StoryVolumes))
            throw new InvalidDataException("Story volumes need a verified unlock");
        if(previous.Gameplay.IssuedTitleQuests!=character.Gameplay.IssuedTitleQuests
            &&!(previous.Gameplay.IssuedTitleQuests??[]).SetEquals(character.Gameplay.IssuedTitleQuests??[])
            &&(inventoryAction?.Request.Action is not (LocalInventoryAction.DepositTitle or LocalInventoryAction.WithdrawTitle)
                ||inventoryAction.Character.Gameplay.IssuedTitleQuests!=character.Gameplay.IssuedTitleQuests))
            throw new InvalidDataException("Issued titles require a verified book move");
        if(previous.Gameplay.StoredTitles!=character.Gameplay.StoredTitles
            &&(previous.Gameplay.StoredTitles.Count!=character.Gameplay.StoredTitles.Count
                ||previous.Gameplay.StoredTitles.Any(p=>!character.Gameplay.StoredTitles.TryGetValue(p.Key,out var row)||!LocalItemRules.Same(p.Value,row)))
            &&(inventoryAction?.Request.Action is not (LocalInventoryAction.DepositTitle or LocalInventoryAction.WithdrawTitle)
                ||inventoryAction.Character.Gameplay.StoredTitles!=character.Gameplay.StoredTitles))
            throw new InvalidDataException("Stored titles require a verified move");
        LocalCrystalContractRules.RequireUnchanged(previous.Gameplay,character.Gameplay);
        LocalCharacterServiceRules.Validate(account.Premium.Services,character.Gameplay.CharacterServices);
        if(character.Gameplay.CharacterServices!=previous.Gameplay.CharacterServices)
            throw new InvalidDataException("Character service uses require their dedicated atomic proof");
        if(before.Premium!=next.Premium&&(contractGrant is null||next.Premium!=contractGrant.Premium))
            throw new InvalidDataException("Account premium changes require their dedicated purchase proof");
        LocalCharacterRenameRules.RequireUnchanged(previous,character);
        if(!LocalWeaponSkinRules.Same(previous.Gameplay.WeaponSkins,character.Gameplay.WeaponSkins))
            throw new InvalidDataException("Weapon skin state requires its dedicated proof");
        if(!LocalAvatarPresetRules.Same(previous.Gameplay.AvatarPresets,character.Gameplay.AvatarPresets))
            throw new InvalidDataException("Avatar presets require their dedicated transaction");
        if(previous.Gameplay.AuraSkinUnlocked!=character.Gameplay.AuraSkinUnlocked||previous.Gameplay.PetSkinUnlocked!=character.Gameplay.PetSkinUnlocked)
            throw new InvalidDataException("Aura skin unlock requires its dedicated ticket proof");
        if(before.TreasureGauge!=next.TreasureGauge)throw new InvalidDataException("Treasure gauge changes require their dedicated lucky-box proof");
        LocalMileageRules.ValidateTransition(before,next);
        if(next.EventCera<before.EventCera)throw new InvalidDataException("Event tokens cannot be spent by a gameplay change");
        LocalPremiumRules.ValidateNewWear(account,before,character,next);
        LocalSkillBuilds.Validate(character.Gameplay);
        LocalSkillStyles.ValidateTransition(previous.Gameplay,character.Gameplay,previous.Level!=character.Level);
        LocalGoldExpansionRules.ValidateTransition(account,before,character,next);
        var repaired=LocalEquipmentRepairRules.ValidateTransition(account,before,character,next,repairCatalog);
        var crafted=LocalEquipmentCraftRules.ValidateTransition(account,before,character,next,craftCatalog,craftTemplates);
        Guid unsealed=LocalMagicSealRules.ValidateTransition(account,before,character,next,crafted);
        LocalSharedMaterialRules.ValidateImports(previous,character,before,next);
        LocalFateExchangeRules.ValidateTransition(account,before,character,next);
        LocalFateRules.ValidateCollectionTransition(account,before,character,next);
        LocalSpecialAssetsRules.ValidateSpecialTransition(previous.Gameplay,character.Gameplay,socketedAvatars);
        LocalCashCargoRules.ValidateTransition(account,before,character,next);
        LocalCashAccountCargoRules.ValidateTransition(account,before,character,next);
        LocalCashAvatarCapacityRules.ValidateTransition(account,before,character,next);
        LocalCashNameTagRules.ValidateTransition(account,before,character,next);
        if((character with {Level=previous.Level,Stats=previous.Stats,Gameplay=previous.Gameplay,Revision=previous.Revision,Weapon=previous.Weapon,Worn=previous.Worn,State=previous.State})!=previous
            || character.State!=previous.State && character.State!=0
            || character.Level==0 || next.Revision!=before.Revision && next.Revision!=checked(before.Revision+1)
            || next.AccountRevision!=before.AccountRevision)
            throw new InvalidDataException("Gameplay mutation changes unrelated character facts or revision");
        if(next.BagExpansion!=before.BagExpansion
            && (next.BagExpansion!=before.BagExpansion+8 || next.BagExpansion>24 || next.Cera>=before.Cera
                || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,BagExpansion=before.BagExpansion})
                || character.Level!=previous.Level || character.State!=previous.State
                || !character.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(previous.Stats.Values.OrderBy(p=>p.Key))
                || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay)))
            throw new InvalidDataException("Inventory expansion must buy one next stage without changing any other character or asset fact");
        var additions=ValidateReceiptAdditions(before,next);
        var epicWeapon=LocalEpicProduction.ValidateOption(account,before,character,next,additions);
        // 返还商品会退回已购次数，NPC 计数由购买凭证整体核对。
        if(before.CashPurchases.Any(p=>!(npcPurchase is not null&&LocalNpcPurchaseRules.IsCounter(p.Key))&&(!next.CashPurchases.TryGetValue(p.Key,out var current) || current.PeriodStart<p.Value.PeriodStart
                || current.PeriodStart==p.Value.PeriodStart && current.Count<p.Value.Count))
            || next.CashPurchases.Any(p=>p.Key==0 || p.Value.Count==0 || p.Value.PeriodStart<0)
            || !LocalItemRules.SameCashPurchases(before,next) && next.Cera>=before.Cera && freePurchase is null && seriaPurchase is null && npcPurchase is null
                && !LocalMileageRules.Purchased(before,next))
            throw new InvalidDataException("Account cash purchase history must advance with the same committed payment");
        var oldItems=LocalItemRules.All(before);var oldReserved=previous.Gameplay.ReservedAssets();
        // 已在发件人的事务里扣除并托管的附件是现有实例，收件时保留其身份。
        // 只有存储层从收件队列读出的原件能参与核对，提交时还要逐封匹配并移出队列。
        if(inbox is not null)
            oldReserved=oldReserved.AddRange(inbox.SelectMany(m=>m.Attachments).Select(a=>a.Asset));
        var oldMailbox=previous.Gameplay.Mailbox;var mailbox=character.Gameplay.Mailbox;
        // Combat shares the immutable mailbox. Validate its contents once and
        // compare histories only when there can be a claim or a deletion.
        LocalMailboxRules.Validate(oldMailbox);
        bool mailChanged=!ReferenceEquals(oldMailbox,mailbox);
        IReadOnlySet<Guid> transferred=ImmutableHashSet<Guid>.Empty;
        if(mailChanged)
        {
            ValidateMailHistory(oldMailbox,mailbox);
            transferred=ValidateMailTransfers(oldMailbox,mailbox,before,next);
        }
        var reserved=character.Gameplay.ReservedAssets();
        // The same immutable inventory, with no mail attachments on either side,
        // cannot have a new UID, a moved slot, a split or a changed frozen core.
        // Still validate every position against the new capacities and reject duplicate IDs.
        if(before.Items==next.Items&&before.Weapons==next.Weapons&&oldReserved.IsEmpty&&reserved.IsEmpty)
        {
            var ids=new HashSet<Guid>(oldItems.Length);
            foreach(var row in oldItems)
            {
                LocalItemRules.Validate(row,next);
                if(!ids.Add(row.InstanceId))throw new InvalidDataException("Gameplay mutation duplicates an inventory identity");
            }
            return new(before,next,additions);
        }
        var original=oldItems.Concat(oldReserved).ToDictionary(x=>x.InstanceId);
        var inventory=LocalItemRules.All(next);
        if(inventory.Any(row=>row.Location==12&&row.Template.TemplateId==LocalWeaponSkinRules.CharacterSkin
            &&!oldItems.Any(old=>old.Location==12&&old.InstanceId==row.InstanceId)))
            throw new InvalidDataException("Character-bound weapon skins cannot enter account cargo");
        foreach(var row in inventory.Where(row=>row.Location==0&&LocalMedalInventory.Dedicated(row.Template)))
            if(!oldItems.Any(old=>LocalItemRules.Same(old,row)))
                throw new InvalidDataException("A medal or gem grant or move must use its native inventory38");
        var previouslyWornWeapons=oldItems.Where(row=>row.Location==3&&row.Template.Kind==LocalItemKind.Weapon)
            .Select(row=>row.InstanceId).ToHashSet();
        foreach(var row in inventory.Where(row=>row.Location==3&&row.Template.Kind==LocalItemKind.Weapon
            &&!previouslyWornWeapons.Contains(row.InstanceId)))
            if(!row.Template.WeaponQualification.Allows(character.Job,character.Gameplay.Skills))
                throw new InvalidDataException("A newly worn weapon requires its current positive job skill");
        foreach(var row in inventory.Where(a=>a.Location==0 && a.Slot>LocalItemRules.BagLastSlot(a,next)))
        {
            var old=oldItems.SingleOrDefault(a=>a.InstanceId==row.InstanceId && a.Location==0 && a.Slot==row.Slot);
            if(old is null || row.Count>old.Count)
                throw new InvalidDataException("A new or increased bag destination must be within the character's opened capacity");
        }
        var future=inventory.Concat(reserved).ToArray();
        if(future.Where(x=>x.InstanceId!=Guid.Empty).Select(x=>x.InstanceId).Distinct().Count()!=future.Count(x=>x.InstanceId!=Guid.Empty))
            throw new InvalidDataException("Gameplay mutation duplicates a reserved or inventory identity");
        foreach(var row in future)
        {
            LocalItemRules.Validate(row,next,pending:true);
            if(row.InstanceId==Guid.Empty)
            {
                bool split=oldItems.Any(old=>old.Template.Kind==LocalItemKind.Stackable && Frozen(old,row) && row.Count<=old.Count);
                // 分离可能返还已强化的材料装备。仅接受上面按融合回执完整重算通过的原件。
                if(!LocalItemRules.SupportedNew(row)&&!split&&!oldItems.Any(host=>crafted.Contains(host.InstanceId)
                    &&LocalEquipmentCraftRules.ReturnedFusionSource(host,row)))
                    throw new InvalidDataException("New asset has unsupported special attributes, opaque core or detail");
            }
            else if(!original.TryGetValue(row.InstanceId,out var old)
                || (!Frozen(old,row) && !(socketedItems is {} socketed && socketed.Contains(row.InstanceId)
                        && LocalEmblemRules.SameExceptEquipmentSockets(old,row))
                    && !(row.InstanceId==expertEnchanted && row.Attributes.Enchantment!=0
                        && Frozen(old,LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
                            {Enchantment=old.Attributes.Enchantment,EnchantUpgradeCount=old.Attributes.EnchantUpgradeCount,
                                RandomTitleEnchant=old.Attributes.RandomTitleEnchant})))
                    && row.InstanceId!=unsealed && row.InstanceId!=epicWeapon && !repaired.Contains(row.InstanceId) && !crafted.Contains(row.InstanceId))
                || oldReserved.Any(x=>x.InstanceId==row.InstanceId) && row.Count!=old.Count && !transferred.Contains(row.InstanceId))
                throw new InvalidDataException("Gameplay mutation forges an identity or changes a frozen asset");
        }
        IReadOnlySet<Guid> discarded=mailChanged?LocalMailboxRules.Discarded(oldMailbox,mailbox):ImmutableHashSet<Guid>.Empty;
        foreach(var old in oldReserved)
            if(!reserved.Any(x=>LocalItemRules.Same(old,x)) && !discarded.Contains(old.InstanceId)
                && !inventory.Any(x=>x.InstanceId==old.InstanceId && Frozen(old,x) && x.Count==old.Count)
                && !transferred.Contains(old.InstanceId))
                throw new InvalidDataException("An unclaimed reserved asset must remain saved or transfer in full to inventory");
        foreach(var old in original.Values.Where(row=>!LocalItemRules.SupportedNew(row)))
            if(future.Where(row=>QuantityCompatible(old,row)).Sum(row=>(long)row.Count)>original.Values.Where(row=>QuantityCompatible(old,row)).Sum(row=>(long)row.Count))
                throw new InvalidDataException("A preserved special asset cannot be duplicated by a new grant or stack split");
        return new(before,next,additions);
    }

    // Derive the append set while proving that every permanent key and value survived.
    // The two dictionaries are immutable throughout preparation.
    private static ImmutableArray<string> ValidateReceiptAdditions(LocalAssetsSnapshot source,LocalAssetsSnapshot plan)
    {
        var before=source.Receipts;var next=plan.Receipts;
        if(ReferenceEquals(before,next))return [];
        if(plan.ReceiptAppend is {} append&&append.Matches(source,plan))
        {
            foreach(string key in append.Keys)ValidatePending(key,next[key]);
            return append.Keys;
        }
        const string conflict="A permanent reward receipt cannot be removed or overwritten";
        if(next.Count<before.Count)throw new InvalidDataException(conflict);
        var keys=ImmutableArray.CreateBuilder<string>(next.Count-before.Count);
        foreach(var (key,receipt) in next)
        {
            if(before.TryGetValue(key,out var old))
            {
                if(!LocalItemRules.SameReceipt(old,receipt))throw new InvalidDataException(conflict);
                continue;
            }
            ValidatePending(key,receipt);
            keys.Add(key);
        }
        if(next.Count-keys.Count!=before.Count)throw new InvalidDataException(conflict);
        return keys.MoveToImmutable();

        static void ValidatePending(string key,LocalRewardReceipt receipt)
        {
            if(key!=receipt.Key || string.IsNullOrWhiteSpace(key) || key.Length>256 || receipt.Input.Length>65536
                || receipt.Result.Length>65536 || receipt.Revision!=0 || !receipt.Grants.IsEmpty)
                throw new InvalidDataException("New receipt must contain a bounded frozen input/result and no uncommitted identities");
            LocalSpecialReceiptRules.ValidatePending(receipt.SpecialGrants);
        }
    }

    private static void ValidateMailHistory(LocalMailboxState previous,LocalMailboxState next)
    {
        LocalMailboxRules.Validate(next);
        foreach(var pair in previous.DeliveryReceipts)
            if(!next.DeliveryReceipts.TryGetValue(pair.Key,out var retained) || retained!=pair.Value)
                throw new InvalidDataException("A committed mail delivery receipt cannot be removed or overwritten");
        var currentMails=next.Mails.ToDictionary(m=>m.MailId);
        foreach(var old in previous.Mails)
        {
            if(!currentMails.TryGetValue(old.MailId,out var current) || current.Attachments.Length!=old.Attachments.Length
                || (current with {Attachments=old.Attachments,Read=old.Read,Saved=old.Saved,Deleted=old.Deleted,GoldClaimed=old.GoldClaimed})!=old
                || old.Read && !current.Read || old.Deleted && !current.Deleted || old.GoldClaimed && !current.GoldClaimed)
                throw new InvalidDataException("A committed mail payload or terminal claim state cannot be removed, changed or reversed");
            for(int index=0;index<old.Attachments.Length;index++)
            {
                var source=old.Attachments[index];var retained=current.Attachments[index];
                if(source.ClaimId!=retained.ClaimId || !LocalItemRules.Same(source.Asset,retained.Asset) || source.Claimed && !retained.Claimed)
                    throw new InvalidDataException("A committed mail attachment core or claim state cannot be changed or reversed");
            }
        }
    }

    private static HashSet<Guid> ValidateMailTransfers(LocalMailboxState previous,LocalMailboxState next,
        LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        foreach(var pair in previous.ClaimTransfers)
            if(!next.ClaimTransfers.TryGetValue(pair.Key,out var retained) || !SameTransfer(pair.Value,retained))
                throw new InvalidDataException("A committed mail transfer receipt cannot be removed or overwritten");
        var sources=new HashSet<Guid>();var deltas=new Dictionary<Guid,long>();
        var inventory=LocalItemRules.All(after);var oldInventory=LocalItemRules.All(before);
        var newTransfers=next.ClaimTransfers.Where(p=>!previous.ClaimTransfers.ContainsKey(p.Key)).ToArray();
        var retainedSources=newTransfers.Select(p=>p.Value).Where(r=>!r.Targets.IsDefaultOrEmpty && r.Targets.Any(t=>t.InstanceId==r.Source.InstanceId))
            .GroupBy(r=>r.Source.InstanceId).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var pair in newTransfers)
        {
            var receipt=pair.Value;
            var candidates=previous.Mails.SelectMany(m=>m.Attachments).Where(a=>!a.Claimed && a.ClaimId==pair.Key).ToArray();
            var committed=next.Mails.SelectMany(m=>m.Attachments).SingleOrDefault(a=>a.ClaimId==pair.Key);
            if(receipt.ClaimId!=pair.Key || candidates.Length!=1 || committed is null || !committed.Claimed
                || !LocalItemRules.Same(candidates[0].Asset,receipt.Source) || !LocalItemRules.Same(committed.Asset,receipt.Source)
                || !sources.Add(receipt.Source.InstanceId) || receipt.Targets.IsDefaultOrEmpty
                || receipt.Targets.Select(t=>t.InstanceId).Distinct().Count()!=receipt.Targets.Length
                || receipt.Targets.Sum(t=>(long)t.Count)!=receipt.Source.Count)
                throw new InvalidDataException("Mail transfer receipt does not consume one exact committed claim");
            foreach(var target in receipt.Targets)
            {
                var row=inventory.SingleOrDefault(a=>a.InstanceId==target.InstanceId);
                var old=oldInventory.SingleOrDefault(a=>a.InstanceId==target.InstanceId);
                var retained=retainedSources.GetValueOrDefault(target.InstanceId);
                bool batchTarget=old is null && retained is {Length:1} && LocalItemRules.Stack(retained[0].Source,receipt.Source);
                if(target.Count==0 || row is null || row.Location!=LocalItemRules.GrantLocation(receipt.Source.Template) || row.Slot!=target.Slot
                    ||!(target.InstanceId==receipt.Source.InstanceId?Frozen(receipt.Source,row):LocalItemRules.Stack(receipt.Source,row))
                    || target.InstanceId!=receipt.Source.InstanceId && !(old is not null && LocalItemRules.Stack(old,receipt.Source) || batchTarget)
                    || target.InstanceId==receipt.Source.InstanceId && old is not null)
                    throw new InvalidDataException("Mail transfer target is not an exact existing stack or the retained source identity");
                deltas[target.InstanceId]=checked(deltas.GetValueOrDefault(target.InstanceId)+target.Count);
            }
        }
        foreach(var pair in deltas)
        {
            var row=inventory.Single(a=>a.InstanceId==pair.Key);
            var old=oldInventory.SingleOrDefault(a=>a.InstanceId==pair.Key);
            if((long)row.Count-(old?.Count??0)!=pair.Value)
                throw new InvalidDataException("Mail transfer target quantity differs from its complete receipt");
        }
        return sources;
        static bool SameTransfer(LocalMailTransferReceipt a,LocalMailTransferReceipt b)=>a.ClaimId==b.ClaimId
            && LocalItemRules.Same(a.Source,b.Source) && a.Targets.SequenceEqual(b.Targets);
    }

    // Plans keep pending identities internal; only a prepared transaction may materialize them.
    public static bool MatchesMaterialization(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
        =>MatchesMaterialization(before,planned,actual,out _);

    internal static bool MatchesMaterialization(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual,
        out List<(LocalRewardReceipt Planned,LocalRewardReceipt Actual)>? specialReceipts)
    {
        specialReceipts=null;
        if(planned.Items==actual.Items&&planned.Weapons==actual.Weapons)
        {
            // A receipt-only kill keeps both immutable arrays. Preserve the check in FromWeapon.
            foreach(var weapon in planned.Weapons)LocalItemRules.ValidateFrozenWeaponTemplate(weapon);
        }
        else
        {
            var expectedRows=LocalItemRules.All(planned);
            var savedRows=LocalItemRules.All(actual);
            if(expectedRows.Length!=savedRows.Length)return false;
            // The normal materializer replaces new IDs in order. Match that
            // prefix directly and only search the remainder if rows moved.
            int first=0;
            while(first<expectedRows.Length&&Matches(expectedRows[first],savedRows[first]))first++;
            if(first<expectedRows.Length)
            {
                var candidates=savedRows.Skip(first).ToList();
                for(int i=first;i<expectedRows.Length;i++)
                {
                    var row=expectedRows[i];int index=candidates.FindIndex(other=>Matches(row,other));
                    if(index<0)return false;
                    candidates.RemoveAt(index);
                }
            }
            static bool Matches(LocalItemAsset row,LocalItemAsset other)
                =>LocalItemRules.Same(row.InstanceId==Guid.Empty?row with {InstanceId=other.InstanceId}:row,other);
        }
        if(actual.Revision!=checked(before.Revision+1) || actual.Owner!=planned.Owner || actual.Epoch!=planned.Epoch
            || actual.CharacterId!=planned.CharacterId || actual.Gold!=planned.Gold || actual.AccountCargoGold!=planned.AccountCargoGold || actual.Coin!=planned.Coin || actual.Cera!=planned.Cera
            || actual.PersonalCargoCapacity!=planned.PersonalCargoCapacity || actual.AccountCargoCapacity!=planned.AccountCargoCapacity
            || actual.UniqueAvatarGauge!=planned.UniqueAvatarGauge || actual.BagExpansion!=planned.BagExpansion || !LocalItemRules.SameCashPurchases(actual,planned)
            || !LocalOculusGuideBindingRules.Same(actual,planned)
            || actual.Receipts.Count!=planned.Receipts.Count || actual.LastMove!=planned.LastMove || actual.Premium!=planned.Premium || actual.TreasureGauge!=planned.TreasureGauge || actual.Mileage!=planned.Mileage || actual.EventCera!=planned.EventCera)return false;
        bool shared=before.AccountCargoGold!=planned.AccountCargoGold || before.UniqueAvatarGauge!=planned.UniqueAvatarGauge || before.Cera!=planned.Cera || before.Mileage!=planned.Mileage || before.EventCera!=planned.EventCera || before.Premium!=planned.Premium || before.TreasureGauge!=planned.TreasureGauge || before.AccountCargoCapacity!=planned.AccountCargoCapacity
            || !LocalItemRules.SameCashPurchases(before,planned) || !LocalOculusGuideBindingRules.Same(before,planned)
            || (before.Items!=planned.Items||before.Weapons!=planned.Weapons)&&!Cargo(before).SequenceEqual(Cargo(planned));
        if(actual.AccountRevision!=before.AccountRevision+(shared?1:0))return false;
        var grants=LocalAssetMutations.Granted(before,actual);
        if(ReferenceEquals(before.Receipts,planned.Receipts)&&ReferenceEquals(planned.Receipts,actual.Receipts))return true;
        // Only a pair of append proofs from the identical old dictionary can
        // establish that every historical entry survived in both snapshots.
        IEnumerable<KeyValuePair<string,LocalRewardReceipt>> check=planned.Receipts;
        if(planned.ReceiptAppend is {} plan&&plan.Matches(before,planned)
            &&actual.ReceiptAppend is {} saved&&saved.Matches(before,actual))
            check=LocalReceiptAdditions.Enumerate(before,planned,plan);
        foreach(var (key,pending) in check)
        {
            if(!actual.Receipts.TryGetValue(key,out var receipt))return false;
            if(before.Receipts.ContainsKey(key))
            {
                if(!LocalItemRules.SameReceipt(pending,receipt))return false;
                continue;
            }
            if(pending.Key!=receipt.Key||pending.Input!=receipt.Input||pending.Result!=receipt.Result
                ||receipt.Revision!=actual.Revision||!receipt.Grants.SequenceEqual(pending.MetadataOnly?[]:grants)
                ||!LocalSpecialReceiptRules.Matches(pending.SpecialGrants,receipt.SpecialGrants))return false;
            // Only new special acquisitions need a second proof against the character's actual inventory.
            if(!pending.SpecialGrants.IsDefault)(specialReceipts??=[]).Add((pending,receipt));
        }
        return true;
        static IEnumerable<string> Cargo(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(x=>LocalItemRules.SharedLocation(x.Location)||LocalSharedMaterialRules.IsShared(x))
            .OrderBy(x=>x.Slot).Select(x=>System.Text.Json.JsonSerializer.Serialize(x));
    }
    private static bool Frozen(LocalItemAsset a,LocalItemAsset b)
    {
        a=LocalBindingOnWearRules.FrozenIdentity(a);b=LocalBindingOnWearRules.FrozenIdentity(b);
        return a.Template==b.Template && a.Attributes==b.Attributes
            && LocalItemRules.Bytes(a.Raw119,b.Raw119) && LocalItemRules.Bytes(a.Detail,b.Detail);
    }
    private static bool QuantityCompatible(LocalItemAsset a,LocalItemAsset b)
        =>a.Template.Kind==LocalItemKind.Stackable?LocalItemRules.Stack(a,b):Frozen(a,b);
}

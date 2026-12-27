using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public LocalGameplayProfile MaterializePendingAssets(Func<Guid> allocate)
    {var next=this;MaterializeReservedAssets(allocate,ref next);return next;}
    public ImmutableArray<LocalItemAsset> ReservedAssets()
    {var rows=new List<LocalItemAsset>();AppendReservedAssets(rows);rows.AddRange(StoredTitles.Values);return rows.ToImmutableArray();}
    public LocalGameplayProfile MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map)
    {var next=this;MapReservedAssets(map,ref next);return next;}
    partial void MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map,ref LocalGameplayProfile next);
    partial void MaterializeReservedAssets(Func<Guid> allocate,ref LocalGameplayProfile next);
    partial void AppendReservedAssets(List<LocalItemAsset> assets);
}

public static partial class LocalAssetsRules
{
    public static LocalAccountSnapshot ProposedGameplayAccount(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next)
    {
        Validate(before,account);
        if(character.Id!=account.Selected!.Id || character.Revision!=before.Revision && character.Revision!=checked(before.Revision+1)
            || next.Owner!=before.Owner || next.Epoch!=before.Epoch || next.CharacterId!=before.CharacterId
            || next.Revision!=before.Revision && next.Revision!=checked(before.Revision+1))
            throw new InvalidDataException("Gameplay change does not retain the selected owner and revision");
        var selected=character with {Revision=checked(before.Revision+1),Weapon=next.Equipped,Worn=next.Worn};
        return account with {Selected=selected,Cera=next.Cera,EventCera=next.EventCera,AccountCargoGold=next.AccountCargoGold,Exchange=next.Exchange,Premium=next.Premium,
            AssetRevision=next.AccountRevision,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
    }
    public static LocalAssetsSnapshot PlanGrant(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetGrant[] grants)
        =>LocalAssetMutations.PlanGrant(account,before,grants);
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetDebit[] debits)
        =>LocalAssetMutations.Consume(account,before,debits);
    public static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt=null,LocalCharacter? nextCharacter=null,bool preferQuickSlots=true)
        =>LocalAssetMutations.PlanChange(account,before,debits,grants,wallet,receipt,nextCharacter,preferQuickSlots);

    // The BUFF register is a second way to select gear, not a way to bypass
    // a locked equipment part, a job skill or a minimum level.
    internal static bool WearerAllows(LocalAccountSnapshot account,LocalItemAsset row,ushort slot,long now,bool allowPremium)
        =>account.Selected is {} c&&LocalEquipmentSlotRules.CanWear(c,slot)
            &&!row.Attributes.HasUnidentifiedAmplification
            &&LocalPremiumRules.AllowsLevel(account,row.Template.MinimumLevel,LocalPremiumRules.Eligible(row.Template),
                DateTimeOffset.FromUnixTimeSeconds(now),allowPremium)
            &&(row.Template.UsableJobs&(1<<c.Job))!=0
            &&(row.Template.Kind!=LocalItemKind.Weapon||row.Template.WeaponQualification.Allows(c.Job,c.Gameplay.Skills))
            &&(slot!=LocalOffhandWeaponRules.Slot||LocalOffhandWeaponRules.Allows(c,row.Template))
            &&LocalQuestRewardWeapons.CanEquip(row.Template.TemplateId,c);

    public static (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) PlanContainerMove(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetMove request,bool allowPremium=true)
    {
        Validate(before,account);
        if(request.ActorIndex!=uint.MaxValue || request.State0!=0 || request.State1!=0
            || request.SourceList is not (0 or 2 or 3 or 7 or 12 or 38) || request.DestinationList is not (0 or 2 or 3 or 7 or 12 or 38)
            || request.SourceList==request.DestinationList && request.SourceSlot==request.DestinationSlot)
            throw new InvalidDataException("Unsupported inventory/container move fields");
        var rows=LocalItemRules.All(before).ToList();
        var source=rows.SingleOrDefault(x=>x.Location==request.SourceList && x.Slot==request.SourceSlot);
        ushort destination=request.DestinationSlot;
        bool automatic=destination==ushort.MaxValue;
        bool cargoTransfer=request.SourceList!=request.DestinationList && request.SourceList is 0 or 2 or 12
            && request.DestinationList is 0 or 2 or 12;
        if(destination==ushort.MaxValue)
        {
            if(source is null || request.DestinationList==3 || request.DestinationTemplate!=0)
                throw new InvalidDataException("Automatic container destination is invalid");
            int first=request.DestinationList is 0 or 7 or 38?LocalItemRules.BagFirstSlot(source.Template):0;
            int last=request.DestinationList is 0 or 7 or 38?LocalItemRules.BagLastSlot(source.Template,before):(request.DestinationList==2?before.PersonalCargoCapacity:before.AccountCargoCapacity)-1;
            if(last<first)throw new InvalidDataException("Destination container has no capacity");
            var merge=request.Count>0?rows.Where(x=>x.Location==request.DestinationList
                && (x.Slot>=first && x.Slot<=last || request.SourceList is 2 or 12 && request.DestinationList==0
                    && CargoMergeSlot(source.Template,request.DestinationList,x.Slot,first,last))
                && x.InstanceId!=source.InstanceId && (cargoTransfer?CargoStack(source,x):LocalItemRules.Stack(source,x))
                && (cargoTransfer?x.Count<x.Template.StackLimit:request.Count<=x.Template.StackLimit-x.Count))
                .OrderBy(x=>x.Slot).FirstOrDefault():null;
            int free=merge?.Slot??Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(x=>x.Location!=request.DestinationList||x.Slot!=n),-1);
            if(free<0)throw new InvalidDataException("Destination container is full");destination=checked((ushort)free);
        }
        var target=rows.SingleOrDefault(x=>x.Location==request.DestinationList&&x.Slot==destination);
        // Native 03B2B900 writes destinationTemplate by looking up destinationSlot
        // in the SOURCE container (03B2C1DA..03B2C276), then always writes stack0.
        // Validate that hint against the same snapshot, but use the real target
        // for compatibility/capacity. It cannot authorize an unrelated swap.
        uint sourceSlotHint=request.SourceList==0 && destination is 1 or 2?destination:
            rows.SingleOrDefault(x=>x.Location==request.SourceList&&x.Slot==destination)?.Template.TemplateId??0;
        bool cargoHint=request.Count>0 && cargoTransfer
            && request.DestinationStack==0 && request.DestinationTemplate==sourceSlotHint
            && source is not null;
        // Native count1 unequip sends sourceTemplate=0 for the bag slot the
        // client considers empty. If the server still has an item in that slot
        // the client's bag view is stale; keep that item and unequip the worn
        // instance into a free bag slot instead of rejecting the action.
        bool nativeUnequipReportedEmpty=request.Count==1 && request.SourceList==0 && request.DestinationList==3
            && request.SourceTemplate==0 && target is not null && LocalItemRules.WearSlot(target)
            && target.Template.TemplateId==request.DestinationTemplate;
        if(nativeUnequipReportedEmpty && source is not null)source=null;
        if((source?.Template.TemplateId??0)!=request.SourceTemplate
            || !automatic && !cargoHint && (target?.Template.TemplateId??0)!=request.DestinationTemplate
            || source is null && target is null || request.DestinationStack!=0 && request.DestinationStack!=target?.Count)
            throw new InvalidDataException("Move templates or destination count do not match the complete current snapshot");
        if(cargoHint && target is not null && !CargoStack(source!,target))
        {
            // The native count>0 cargo ACK can move into an empty slot or add
            // to a compatible stack; it cannot swap unrelated occupied rows.
            // Validate the sender's original hint above, then select the real
            // destination without modifying the item under the mouse.
            destination=SelectCargoDestination(rows,before,source!,request.DestinationList);
            target=rows.SingleOrDefault(x=>x.Location==request.DestinationList&&x.Slot==destination);
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Expiry forbids wearing an item, not removing it: expired worn gear must
        // still be swapable/unequippable. Native equipment/sort locks prohibit
        // trade, sale, crafting and disposal, but do not freeze inventory moves;
        // the protection row follows the item UID through every position change.
        bool Expired(LocalItemAsset item)=>item.Attributes.ExpiresAt is {} end&&end<=now;
        if(source is not null && Expired(source) && request.DestinationList==3)
            throw new InvalidDataException("Move source is expired");
        if(target is not null && Expired(target) && request.SourceList==3)
            throw new InvalidDataException("Move target is expired");
        void Position(LocalItemAsset row,byte list,ushort slot)
        {
            if(list==12&&row.Location!=12&&row.Template.TemplateId==LocalWeaponSkinRules.CharacterSkin)
                throw new InvalidDataException("Character-bound weapon skins cannot enter account cargo");
            var moved=row with {Location=list,Slot=slot};
            if(!LocalItemRules.Position(moved,before) || list==0&&LocalMedalInventory.Dedicated(row.Template)
                || list==0 && !LocalSharedMaterialRules.IsShared(moved) && slot>LocalItemRules.BagLastSlot(moved,before)
                || list==3 && !WearerAllows(account,row,slot,now,allowPremium))
                throw new InvalidDataException("Asset does not fit destination category, capacity or wearer");
        }
        LocalItemAsset Placed(LocalItemAsset row,byte list,ushort slot)
        {
            Position(row,list,slot);
            return LocalBindingOnWearRules.Position(row,row.Location,list) with {Location=list,Slot=slot};
        }
        uint count=request.Count;
        uint acknowledgedCount=count;
        ushort acknowledgedSourceSlot=request.SourceSlot;
        if(count==0)
        {
            if(source is not null)rows[rows.IndexOf(source)]=Placed(source,request.DestinationList,destination);
            if(target is not null)rows[rows.IndexOf(target)]=Placed(target,request.SourceList,request.SourceSlot);
        }
        else if(source is null && target is not null && request.SourceList==LocalItemRules.BagLocation(target.Template) && request.DestinationList==3
            && count==1 && LocalItemRules.WearSlot(target))
        {
            // Native ordinary unequip puts the empty bag slot first and the worn
            // instance second, with count1. It is a whole-instance exchange,
            // not a request to debit a nonexistent source stack.
            ushort bagSlot=request.SourceSlot;
            if(rows.Any(x=>x.Location==request.SourceList && x.Slot==bagSlot))
            {
                int first=LocalItemRules.BagFirstSlot(target.Template);
                int last=LocalItemRules.BagLastSlot(target.Template,before);
                int free=Enumerable.Range(first,last-first+1)
                    .FirstOrDefault(n=>rows.All(x=>x.Location!=request.SourceList || x.Slot!=n),-1);
                if(free<0)throw new InvalidDataException("Destination container is full");
                bagSlot=checked((ushort)free);
            }
            rows[rows.IndexOf(target)]=Placed(target,request.SourceList,bagSlot);
            acknowledgedSourceSlot=bagSlot;
        }
        else
        {
            if(source is null || count>source.Count)throw new InvalidDataException("Move quantity exceeds its current source");
            Position(source,request.DestinationList,destination);
            if(source.Template.Kind==LocalItemKind.Stackable && cargoTransfer
                && (target is null || CargoStack(source,target)))
            {
                (destination,acknowledgedCount)=MergeCargoStacks(rows,before,source,target,request,destination,Position);
            }
            else if(source.Template.Kind==LocalItemKind.Stackable && (target is null || LocalItemRules.Stack(source,target)))
            {
                uint total=checked((target?.Count??0)+count);if(total>source.Template.StackLimit)throw new InvalidDataException("Merged stack exceeds template capacity");
                rows.Remove(source);if(target is not null)rows.Remove(target);
                if(count<source.Count)rows.Add(source with {Count=source.Count-count});
                rows.Add((target??source) with {InstanceId=target?.InstanceId??(count==source.Count?source.InstanceId:Guid.Empty),
                    Location=request.DestinationList,Slot=destination,Count=total});
            }
            else
            {
                if(count!=source.Count)throw new InvalidDataException("Partial equipment or incompatible stack swap is unsupported");
                rows[rows.IndexOf(source)]=Placed(source,request.DestinationList,destination);
                if(target is not null)rows[rows.IndexOf(target)]=Placed(target,request.SourceList,request.SourceSlot);
            }
        }
        long revision=checked(before.Revision+1);var result=new LocalAssetMoveResult(request.SourceList,acknowledgedSourceSlot,acknowledgedCount,request.DestinationList,destination);
        var next=LocalItemRules.WithItems(before,rows) with {Revision=revision,LastMove=new(request,result,revision)};
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        return(next,result);
    }
}

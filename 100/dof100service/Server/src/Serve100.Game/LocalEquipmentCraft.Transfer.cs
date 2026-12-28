using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public readonly record struct LocalGearCost(uint Id,uint Count);
public sealed record LocalCarvingFees(ImmutableArray<LocalGearCost> Base,uint Stone,uint BaseStones,
    int StartLevel,int StartAmplify,int StartForge,int[] Upgrade,int[] Amplify,int[] Forge);
public sealed record LocalGearTransfer(LocalCarvingFees Fees,LocalItemTemplate? Output,string Hash);
public sealed record LocalGearConversion(int Kind,int Level,string TicketHash,string EquipmentHash,
    LocalItemTemplate Output,ImmutableArray<LocalGearCost> Materials,int SuccessRate);
public sealed record LocalBreathChoice(string Hash,int Color,int SecondChance,ImmutableDictionary<(byte Job,byte Grow),uint> Options);

public interface ILocalEquipmentTransferCatalog
{
    void PrepareTransfer(LocalEquipmentCraftCommand command);
    LocalGearTransfer? Transfer(LocalEquipmentCraftCommand command);
    LocalGearConversion? Conversion(uint ticket,uint input);
    LocalBreathChoice? Breath(uint material,uint input);
}

public static partial class LocalEquipmentCraftRules
{
    private static LocalEquipmentCraftPlan PlanEquipmentTransfer(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> inventory)
    {
        bool inherit=command.Method==LocalEquipmentCraftMethod.Inherit;
        bool upgrade=command.Mode==1;
        var hero=account.Selected!;
        var cleared=hero.Gameplay.Quests.Cleared;
        bool Near(int x,int y)=>Math.Abs(hero.X-x)<=180&&Math.Abs(hero.Y-y)<=100;
        bool destroyed=cleared.ContainsKey(12384)||cleared.ContainsKey(12394);
        bool atNpc=upgrade
            ?hero is {Level:>=100,Town:80,Area:0}&&cleared.ContainsKey(12124)&&(destroyed?Near(1919,172):Near(1063,155))
            :hero is {Level:>=17,Town:40}&&cleared.ContainsKey(3156)
                &&(hero.Area==3&&Near(599,124)||hero.Area==1&&Near(1330,163));
        if(!atNpc||command.List!=0||command.SourceList!=0||command.MaterialSlot!=-1||command.Slot==command.SourceSlot
            ||(inherit?command.Mode!=0||command.InheritDeviceId!=uint.MaxValue||command.Selection!=-1
                :command.Mode>1||command.InheritDeviceId!=0||command.Selection is <0 or >3||command.TemplateId==command.InheritTargetId)
            ||upgrade!=(command.SourceSlot==ushort.MaxValue)||catalog is not ILocalEquipmentTransferCatalog resources
            ||resources.Transfer(command) is not {} rule)
            throw new InvalidDataException("Equipment transfer requires the matching NPC, recipe and slots");

        var source=Gear(command.Slot,command.TemplateId);
        var from=Definition(source);
        var target=upgrade?null:Gear(command.SourceSlot,command.InheritTargetId);
        var to=target is null?catalog.FindEquipment(command.InheritTargetId):Definition(target);
        var a=source.Attributes;
        if(to==null||to.TemplateId!=command.InheritTargetId||to.TargetEquipmentSlot!=from.TargetEquipmentSlot
            ||to.EquipmentType!=from.EquipmentType||from.TargetEquipmentSlot==12&&(from.WeaponFamily==null||from.WeaponFamily!=to.WeaponFamily)
            ||to.RemodelGroup!=0||to.InheritanceRestricted||to.Rarity is 4 or 6&&to.Tradable
            ||a.AmplificationType!=0&&(!from.CanAmplify||!to.CanAmplify)
            ||a.AmplificationType==0&&a.Reinforcement!=0&&(!from.CanReinforce||!to.CanReinforce)
            ||a.Forge!=0&&(!from.CanForge||!to.CanForge)
            ||!upgrade&&a.Reinforcement==0&&a.AmplificationType==0&&a.Forge==0&&a.Enchantment==0&&source.Raw119[60]==0
                &&(!inherit||a.Reinforce11==0&&a.Reinforce12==0))
            throw new InvalidDataException("Equipment cannot transfer these upgrades to this destination");

        var fees=rule.Fees;
        byte level=a.Reinforcement,forge=a.Forge;
        var costs=fees.Base;
        if(fees.Stone!=0)
        {
            int start=a.AmplificationType==0?fees.StartLevel:fees.StartAmplify;
            if((command.Selection&1)==0)level=checked((byte)Math.Min((int)level,start));
            if((command.Selection&2)==0)forge=checked((byte)Math.Min((int)forge,fees.StartForge));
            static uint Surcharge(int stage,int start,int[] table)=>checked((uint)table[Math.Clamp(stage-start,0,table.Length-1)]);
            uint stones=checked(fees.BaseStones+Surcharge(level,start,a.AmplificationType==0?fees.Upgrade:fees.Amplify)
                +Surcharge(forge,fees.StartForge,fees.Forge));
            costs=costs.Add(new(fees.Stone,stones));
        }
        var debits=GearPayments(before,inventory,costs);
        LocalItemAsset changed;
        LocalItemAsset? receiver=null;
        if(upgrade)
        {
            if(rule.Output is not {} output||output.TemplateId!=to.TemplateId||output.ResourceHash!=to.ResourceHash
                ||output.WornSlot!=source.Template.WornSlot||output.Kind!=source.Template.Kind)
                throw new InvalidDataException("Equipment upgrade output changed");
            changed=WithAttributes(source with {Template=output},a with {Reinforcement=level,Forge=forge,
                Durability=Math.Min(a.Durability,output.MaximumDurability)});
        }
        else (changed,receiver)=TransferCraft(source,target!,level,forge,!inherit);
        return CommitGear(account,before,command,source,changed,receiver,debits,rule.Hash,0,true);

        LocalItemAsset Gear(ushort slot,uint id)
        {
            var row=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
            if(row==null||row.Template.TemplateId!=id||row.InstanceId==Guid.Empty||row.Count!=1
                ||!LocalItemQuickSlots.OpenInventory(row,before)||!Craftable(row,true)||row.Attributes.Binding!=0
                ||row.Attributes.Amalgamation!=0||row.Attributes.FusionSource!=null||row.Attributes.PendingChangeAbility!=0
                ||row.Attributes.DisjointRestricted||row.Attributes.EpicExchangeInstance||LocalAmalgamation.Group(id)!=0
                ||row.Template.Kind==LocalItemKind.Equipment&&!row.Template.WornSlotIsNative
                ||row.Attributes.Forge!=0&&row.Template.Kind!=LocalItemKind.Weapon||!ValidSockets(row))
                throw new InvalidDataException("Missing, locked, sealed or ineligible transfer equipment");
            return row;
        }
        LocalEquipmentCraftEquipmentDefinition Definition(LocalItemAsset row)
        {
            if(catalog.FindEquipment(row.Template.TemplateId) is not {} d||d.ResourceHash!=row.Template.ResourceHash
                ||d.MinimumLevel!=row.Template.MinimumLevel||d.TargetEquipmentSlot!=row.Template.WornSlot
                ||d.InheritanceRestricted||d.RemodelGroup!=0||d.TargetEquipmentSlot is 13 or >25
                ||row.InstanceId==source.InstanceId&&row.Attributes.ChangeAbility!=0)
                throw new InvalidDataException("Ineligible transfer resource");
            return d;
        }
    }

    private static ImmutableArray<LocalAssetDebit> GearPayments(LocalAssetsSnapshot before,ImmutableArray<LocalItemAsset> inventory,
        ImmutableArray<LocalGearCost> costs,LocalItemAsset? ticket=null)
    {
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if(ticket!=null)debits.Add(new(ticket.InstanceId,1,ticket));
        foreach(var cost in costs)
        {
            uint left=cost.Count;
            foreach(var row in inventory.Where(x=>x.Location==0&&x.Template.TemplateId==cost.Id&&x.InstanceId!=ticket?.InstanceId
                &&(LocalSharedMaterialRules.IsShared(x)||LocalItemQuickSlots.OpenInventory(x,before))
                &&x.Attributes.ExpiresAt==null&&LocalSharedMaterialRules.Plain(x)).OrderBy(x=>x.Slot))
            {
                uint take=Math.Min(left,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                left-=take;
                if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException($"Insufficient equipment material {cost.Id}");
        }
        return debits.ToImmutable();
    }

    private static LocalEquipmentCraftPlan CommitGear(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,LocalItemAsset source,LocalItemAsset changed,LocalItemAsset? receiver,
        ImmutableArray<LocalAssetDebit> debits,string hash,int draw,bool success,byte kind=0,long gold=0)
    {
        LocalItemRules.Validate(changed,before);
        if(receiver!=null)LocalItemRules.Validate(receiver,before);
        var next=LocalAssetMutations.PlanChange(account,before,debits,[],new(Gold:-gold));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==source.InstanceId?changed:
            receiver!=null&&x.InstanceId==receiver.InstanceId?receiver:x));
        var first=debits[0].Expected!;
        var output=receiver??changed;
        var result=new LocalEquipmentCraftResult(success,source.Attributes.Reinforcement,output.Attributes.Reinforcement,
            kind,checked((short)first.Slot),first.Count-debits[0].Count,first.Template.TemplateId)
            {ProducedTemplate=output.Template.TemplateId};
        var quote=new LocalEquipmentCraftQuote(gold,first.Template.TemplateId,debits[0].Count,0,1,0,ImmutableDictionary<uint,uint>.Empty)
            {ResourceHash=hash};
        var input=new LocalEquipmentCraftInput(command,source.InstanceId,draw,quote,source.Template.ResourceHash,output.Template.ResourceHash)
        {
            Inheritance=receiver==null?null:new(receiver.InstanceId,Guid.Empty,receiver.Template.ResourceHash),
            Payments=debits.Select(x=>new LocalTexturePayment(x.InstanceId,x.Expected!.Template.TemplateId,x.Count)).ToImmutableArray()
        };
        string key=Key(before);
        return new(next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))},result);
    }
}

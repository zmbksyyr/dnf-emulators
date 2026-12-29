using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static (LocalItemAsset Gear,LocalItemAsset Ticket) GearAndTicket(LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ImmutableArray<LocalItemAsset> rows)
    {
        var item=rows.SingleOrDefault(x=>x.Location==command.List&&x.Slot==command.Slot);
        var ticket=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==command.MaterialSlot);
        if(item is not {Count:1}||item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||item.Template.TemplateId!=command.TemplateId||item.Attributes is not {Amalgamation:0,FusionSource:null,
                PendingChangeAbility:0,ChangeAbility:0,Mythology:null,ExpiresAt:null,Locked:false}
            ||item.Template.Kind!=LocalItemKind.Weapon&&item.Attributes.Forge!=0
            ||command.List==0&&!LocalItemQuickSlots.OpenInventory(item,before)||!ValidSockets(item)
            ||ticket==null||ticket.Template.TemplateId!=command.BookItemId||ticket.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemQuickSlots.OpenInventory(ticket,before)||!Available(ticket)||!LocalItemRules.OrdinaryNew(ticket))
            throw new InvalidDataException("Equipment or conversion consumable is unavailable");
        return (item,ticket);
    }

    private static LocalEquipmentCraftPlan PlanConversion(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> rows,int draw)
    {
        var (source,ticket)=GearAndTicket(before,command,rows);
        if(command.List!=0||draw is <0 or >=100000||catalog is not ILocalEquipmentTransferCatalog tables
            ||tables.Conversion(ticket.Template.TemplateId,source.Template.TemplateId) is not {} rule
            ||rule.TicketHash!=ticket.Template.ResourceHash||rule.EquipmentHash!=source.Template.ResourceHash
            ||account.Selected!.Level<rule.Level||rule.Output.Kind!=source.Template.Kind||rule.Output.WornSlot!=source.Template.WornSlot)
            throw new InvalidDataException("Conversion recipe does not match this item");
        var old=source.Attributes;
        bool sacred=rule.Kind is >=8 and <=17 or 20 or 22;
        bool chronicle=rule.Kind is 0 or 1;
        bool rebirth=rule.Kind==24;
        var plain=sacred?LocalBindingOnWearRules.Unseal(source with {Attributes=old with {MagicSeal=null}}):source;
        if(!Craftable(plain,false)||plain.Attributes.Binding!=0||old.DisjointRestricted||old.EpicExchangeInstance
            ||rule.Kind==18&&(old.Reinforcement>10||old.Forge>4)
            ||chronicle&&(old.Forge!=0||old.Reinforce11!=0||old.Reinforce12!=0)
            ||sacred&&source.Raw119[60]!=0)
            throw new InvalidDataException("Original equipment has incompatible attributes");
        var debits=GearPayments(before,rows,rule.Materials,ticket);
        bool success=draw<rule.SuccessRate*10;
        var changed=source;
        if(success)
        {
            var attributes=plain.Attributes with {Durability=Math.Min(old.Durability,rule.Output.MaximumDurability)};
            if(sacred||chronicle||rebirth)
            {
                bool reset=sacred||rule.Kind==0||rebirth;
                attributes=attributes with
                {
                    Reinforcement=reset?(byte)0:old.Reinforcement,Reinforce11=0,Reinforce12=0,Forge=0,
                    AmplificationType=reset?(byte)0:old.AmplificationType,AmplificationValue=reset?(ushort)0:old.AmplificationValue,
                    InitialAmplification=!reset&&old.InitialAmplification,
                    Enchantment=sacred||rule.Kind==0?0:old.Enchantment,
                    EnchantUpgradeCount=sacred||rule.Kind==0?(byte)0:old.EnchantUpgradeCount
                };
            }
            changed=WithAttributes(plain with {Template=rule.Output},attributes);
            if(chronicle)
            {
                var raw=changed.Raw119.ToArray();raw.AsSpan(60,9).Clear();
                changed=changed with {Raw119=[..raw]};
            }
        }
        return CommitGear(account,before,command,source,changed,null,debits,rule.TicketHash,rebirth?draw:0,success,checked((byte)rule.Kind));
    }

    private static LocalEquipmentCraftPlan PlanBreath(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> rows)
    {
        var (item,material)=GearAndTicket(before,command,rows);
        var actor=account.Selected!;
        byte job=actor.Job,grow=(byte)(actor.Gameplay.Progression.GrowType&15);
        uint id=material.Template.TemplateId;
        if(command.List is not (0 or 3)||item.Attributes.Binding!=0||item.Raw119[39]>=2||material.Count>1000
            ||item.Slot==LocalOffhandWeaponRules.Slot&&item.Location==3&&!LocalOffhandWeaponRules.Allows(actor,item.Template)
            ||command.Selection is <0 or >=32||catalog is not ILocalEquipmentTransferCatalog resources
            ||resources.Breath(id,item.Template.TemplateId) is not {} rule||rule.Hash!=material.Template.ResourceHash
            ||catalog.FindEquipment(item.Template.TemplateId) is not {} gear||gear.ResourceHash!=item.Template.ResourceHash
            ||gear.TargetEquipmentSlot!=item.Template.WornSlot
            ||(rule.Options.GetValueOrDefault((job,grow))&(1u<<command.Selection))==0)
            throw new InvalidDataException("Invalid dimensional option for this class, equipment or material");
        var raw=item.Raw119.ToArray();
        int index=raw[39];
        byte part=checked((byte)item.Template.WornSlot);
        if(index==1)
        {
            uint first=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(40));
            if(rule.SecondChance!=100||resources.Breath(first,item.Template.TemplateId) is not {} existing
                ||raw[52]!=part||raw[54]>=32||(existing.Options.GetValueOrDefault((raw[48],raw[50]))&(1u<<raw[54]))==0
                ||existing.Color==rule.Color&&raw[54]==command.Selection)
                throw new InvalidDataException("Second refinement needs a guaranteed material and a distinct valid option");
        }
        else if(raw.AsSpan(40,16).IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Unexpected equipment option payload");
        raw[39]++;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(40+4*index),id);
        raw[48+index]=job;raw[50+index]=grow;raw[52+index]=part;raw[54+index]=(byte)command.Selection;
        return CommitGear(account,before,command,item,item with {Raw119=[..raw]},null,
            [new(material.InstanceId,1,material)],rule.Hash,0,true);
    }
}

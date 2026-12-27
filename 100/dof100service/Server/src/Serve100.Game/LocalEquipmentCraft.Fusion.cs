using System.Collections.Immutable;
using System.Text.Json;
using static Serve100.Game.LocalAmalgamation;

namespace Serve100.Game;

public static partial class LocalEquipmentCraftRules
{
    private static LocalItemAsset FusionSource(LocalItemAsset host)
    {
        if(host.Attributes.FusionSource is not {} saved)
            throw new InvalidDataException("The original fusion material is not recorded");
        try{return JsonSerializer.Deserialize<LocalItemAsset>(saved)??throw new JsonException();}
        catch(JsonException ex){throw new InvalidDataException("Invalid fusion material record",ex);}
    }

    internal static bool ReturnedFusionSource(LocalItemAsset host,LocalItemAsset row)
        =>host.Attributes.FusionSource!=null&&host.Attributes.Amalgamation==row.Template.TemplateId
            &&LocalItemRules.Same(FusionSource(host) with {InstanceId=Guid.Empty,Slot=row.Slot},row);

    private static LocalEquipmentCraftPlan PlanFusion(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEquipmentCraftCommand command,ILocalEquipmentCraftCatalog catalog,int seed)
    {
        var actor=account.Selected!;
        var inventory=LocalItemRules.All(before);
        LocalItemAsset Bag(ushort slot)=>inventory.SingleOrDefault(i=>i.Slot==slot&&LocalItemQuickSlots.OpenInventory(i,before))
            ??throw new InvalidDataException("Fusion slot is empty or unavailable");
        var host=Bag(command.Slot);
        var a=host.Attributes;
        bool merge=command.Method==LocalEquipmentCraftMethod.Fuse;
        bool split=command.Method==LocalEquipmentCraftMethod.Separate;
        uint material=merge?command.FusionMaterial:a.Amalgamation;
        int group=Group(material);
        bool gear=group is 2 or 4;
        var quests=actor.Gameplay.Quests.Cleared;
        bool altar=group==4
            ?command.FusionChannel==LocalChannelKind.Ozma||command.FusionChannel==LocalChannelKind.Town
                &&actor is {Town:80,Area:0}&&(quests.ContainsKey(12384)||quests.ContainsKey(12394))
            :command.FusionChannel==LocalChannelKind.Siroco||command.FusionChannel==LocalChannelKind.Town
                &&actor is {Town:40,Area:3}&&quests.ContainsKey(12312);
        if(!altar||actor.Level<100||group==0||command.List!=0||command.Slot is <9 or >64
            ||host.Count!=1||!Ordinary(host)||a.Binding!=0||a.PendingChangeAbility!=0
            ||(merge||split)&&command.TemplateId!=host.Template.TemplateId
            ||merge&&(a.Amalgamation!=0||a.FusionSource!=null||a.FusionGrades!=0))
            throw new InvalidDataException("Invalid fusion altar, target or material");
        var definition=catalog.FindEquipment(host.Template.TemplateId);
        if(definition==null||definition.ResourceHash!=host.Template.ResourceHash)
            throw new InvalidDataException("Fusion target metadata changed");

        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var source=merge?Bag(command.SourceSlot):FusionSource(host);
        if(source.Template.TemplateId!=material||!Match(host.Template,source.Template,definition.Rarity)
            ||source.Attributes is not {Locked:false,Binding:0,ExpiresAt:null,Amalgamation:0,FusionSource:null,
                ChangeAbility:0,PendingChangeAbility:0}||source.Location!=0||source.InstanceId==host.InstanceId)
            throw new InvalidDataException("Incompatible fusion equipment");
        byte[] grades=BitConverter.GetBytes(a.FusionGrades)[..5];
        if(!merge&&!Valid(material,grades))throw new InvalidDataException("Invalid fused options");
        ushort other=source.Slot;
        LocalAssetsSnapshot next;
        if(merge)
        {
            if(gear)
            {
                if(source.Slot is <9 or >64||source.Count!=1||actor.Gameplay.BuffRegistration?.Items.Values.Contains(source.InstanceId)==true)
                    throw new InvalidDataException("The fusion equipment is in use");
                var plain=source;
                if(group==4)
                {
                    if(source.Raw119[114]==0)source=source with {Raw119=source.Raw119.SetItem(114,(byte)new Random(seed).Next(1,4))};
                    grades=source.Raw119.AsSpan(114,5).ToArray();
                    plain=source with {Raw119=source.Raw119.SetItem(114,0)};
                }
                if(!Ordinary(plain))throw new InvalidDataException("Unsupported fusion equipment properties");
            }
            else
            {
                if(!LocalSharedMaterialRules.Plain(source))throw new InvalidDataException("Invalid residue");
                grades=Roll(group,seed);
            }
            debits.Add(new(source.InstanceId,1,Bag(command.SourceSlot)));
            Charge(Iolite,IoliteCost);
            Charge(Soul,SoulCost);
            a=a with {Amalgamation=material,FusionSource=JsonSerializer.Serialize(source with {Count=1})};
            next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
        }
        else if(split)
        {
            if(gear)
            {
                int free=LocalItemQuickSlots.AcquisitionSlots(source.Template,before)
                    .FirstOrDefault(n=>n is >=9 and <=64&&!inventory.Any(i=>i.Location==0&&i.Slot==n),-1);
                if(free<0)throw new InvalidDataException("No equipment slot available");
                other=(ushort)free;
                var restored=source with {InstanceId=Guid.Empty,Slot=other};
                LocalItemRules.Validate(restored,before,pending:true);
                next=LocalItemRules.WithItems(before,inventory.Add(restored));
            }
            else
            {
                var grant=new LocalAssetGrant(source.Template,1,source.Attributes,source.Raw119,source.Detail);
                next=LocalAssetMutations.PlanChange(account,before,[],[grant],new());
                other=next.Items.Single(i=>i.Location==0&&i.Template.TemplateId==material&&i.Count>
                    (before.Items.FirstOrDefault(old=>old.InstanceId==i.InstanceId)?.Count??0)).Slot;
            }
            a=a with {Amalgamation=0,FusionSource=null,FusionGrades=0};
        }
        else
        {
            var payment=Bag(command.SourceSlot);
            if(gear||command.Mode>1||!LocalSharedMaterialRules.Plain(payment)
                ||(command.Mode==0?payment.Template.TemplateId!=Petal:payment.Template.TemplateId is not (15 or 897)))
                throw new InvalidDataException("Invalid residue reroll payment");
            debits.Add(new(payment.InstanceId,command.Mode==0?PetalCost:1u,payment));
            grades=Roll(group,seed);
            next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
        }
        if(!split)
        {
            if(!Valid(material,grades))throw new InvalidDataException("Invalid fusion grade");
            a=a with {FusionGrades=BitConverter.ToUInt64([..grades,0,0,0])};
        }
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(i=>i.InstanceId==host.InstanceId?i with {Attributes=a}:i));
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        var result=new LocalEquipmentCraftResult(true,a.Reinforcement,a.Reinforcement,0,checked((short)other),0,material);
        var quote=new LocalEquipmentCraftQuote(0,material,merge?1u:0u,0,0,0,ImmutableDictionary<uint,uint>.Empty);
        var input=new LocalEquipmentCraftInput(command,host.InstanceId,0,quote,definition.ResourceHash,source.Template.ResourceHash){RewardSeed=seed};
        string key=Key(before);
        return new(next with {Receipts=next.Receipts.Add(key,new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result)))},result);

        void Charge(uint id,uint count)
        {
            foreach(var row in inventory.Where(i=>i.Template.TemplateId==id&&i.Location==0
                &&(LocalSharedMaterialRules.IsShared(i)||LocalItemQuickSlots.OpenInventory(i,before))
                &&i.Attributes.ExpiresAt==null&&LocalSharedMaterialRules.Plain(i)).OrderBy(i=>i.Slot))
            {
                uint take=Math.Min(count,row.Count);
                debits.Add(new(row.InstanceId,take,row));
                count-=take;
                if(count==0)return;
            }
            throw new InvalidDataException("Insufficient fusion material "+id);
        }
    }
}

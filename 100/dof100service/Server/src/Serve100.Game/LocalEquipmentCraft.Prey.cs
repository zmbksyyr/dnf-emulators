using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPreySelection(bool Amplified,byte Level,byte Forge,bool Enchant,bool Emblems);
public sealed record LocalPreyFees(int Gold,ImmutableArray<LocalGearCost> Materials,int MinLevel=0,int MinForge=0,
    ImmutableArray<float> Upgrade=default,ImmutableArray<float> Forge=default,
    ImmutableDictionary<int,int>? Cards=null,ImmutableDictionary<int,int>? Emblems=null);
public sealed record LocalPreyRecipe(int Group,LocalPreyFees Fees,LocalItemTemplate Output,string Hash);
public sealed record LocalDarkRevelation(ImmutableDictionary<byte,int> Effects,
    ImmutableDictionary<int,ImmutableArray<ImmutableHashSet<uint>>> Sets,
    ImmutableArray<LocalGearCost> First,ImmutableArray<LocalGearCost> Replace,ImmutableArray<LocalGearCost> Remove,string Hash);
public interface ILocalPreyCraftCatalog
{
    void PreparePrey(LocalEquipmentCraftCommand command,LocalItemAsset source);
    LocalPreyRecipe? PreyRecipe(LocalEquipmentCraftCommand command);
    LocalDarkRevelation? DarkWeapon(uint id);
    int PreyGrade(uint id);
}

public static partial class LocalEquipmentCraftRules
{
    internal static bool IsPreyCraft(LocalEquipmentCraftMethod method)=>method is LocalEquipmentCraftMethod.PreyUpgrade
        or LocalEquipmentCraftMethod.PreyFusion or LocalEquipmentCraftMethod.PreyImprint or LocalEquipmentCraftMethod.DarkRevelation;

    private static bool AtPreyForge(LocalCharacter actor,LocalTownPoint? lobby,int group)
    {
        bool Done(ushort quest)=>actor.Gameplay.Quests.Cleared.GetValueOrDefault(quest)>0;
        bool Near(int x,int y)=>Math.Abs((lobby?.X??actor.X)-x)<=180&&Math.Abs((lobby?.Y??actor.Y)-y)<=100;
        if(group==1)
            return lobby==null?actor is {Town:38,Area:0}&&Near(2062,160):
                lobby is {Town:57,Area:1}&&LocalRaid.Eligible(LocalChannelKind.Fiendwar,actor)&&Near(862,315);
        return lobby==null?actor is {Town:60,Area:1,Level:>=93}&&(Done(6201)||Done(6212))&&Near(1030,190):
            lobby is {Town:59,Area:1}&&LocalRaid.Eligible(LocalChannelKind.Prey,actor)&&Near(1030,199);
    }

    private static LocalEquipmentCraftPlan PlanPrey(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentCraftCommand command,
        ILocalEquipmentCraftCatalog catalog,ImmutableArray<LocalItemAsset> rows)
    {
        var actor=account.Selected!;
        bool dark=command.Method==LocalEquipmentCraftMethod.DarkRevelation;
        bool upgrade=command.Method==LocalEquipmentCraftMethod.PreyUpgrade;
        if(catalog is not ILocalPreyCraftCatalog tables||command.List!=0||command.SourceList!=0
            ||(dark||upgrade)!=(command.SourceSlot==ushort.MaxValue)||command.Slot==command.SourceSlot
            ||upgrade!=(command.PreySelection!=null)||!dark&&(command.Mode!=0||command.Selection!=-1))
            throw new InvalidDataException("Invalid equipment forge request");
        var source=Gear(command.Slot,command.TemplateId);
        if(dark)
        {
            if(!AtPreyForge(actor,command.ForgeLobby,0)||tables.DarkWeapon(command.TemplateId) is not {} options
                ||!options.Sets.TryGetValue(command.Selection,out var sets)
                ||!sets.All(set=>rows.Any(x=>x.Location==3&&set.Contains(x.Template.TemplateId))))
                throw new InvalidDataException("Dark revelation requires the matching equipped set");
            byte old=source.Raw119[114+command.Selection],other=source.Raw119[115-command.Selection],effect=command.Mode;
            if(old==effect||effect!=0&&(!options.Effects.TryGetValue(effect,out int group)||other!=0&&options.Effects[other]==group))
                throw new InvalidDataException("Unchanged or conflicting dark revelation option");
            var materials=effect==0?options.Remove:old==0?options.First:options.Replace;
            var result=source with {Raw119=source.Raw119.SetItem(114+command.Selection,effect)};
            return CommitGear(account,before,command,source,result,null,GearPayments(before,rows,materials),options.Hash,0,true);
        }

        if(tables.PreyRecipe(command) is not {} recipe||!AtPreyForge(actor,command.ForgeLobby,recipe.Group)
            ||recipe.Output.Kind!=source.Template.Kind||recipe.Output.WornSlot!=source.Template.WornSlot
            ||catalog.FindEquipment(recipe.Output.TemplateId) is not {Rarity:4,MinimumLevel:95} output
            ||output.ResourceHash!=recipe.Output.ResourceHash||output.TemplateId==source.Template.TemplateId)
            throw new InvalidDataException("Equipment upgrade recipe, target or NPC does not match");
        var fees=recipe.Fees;
        var debits=GearPayments(before,rows,fees.Materials);
        var a=source.Attributes;
        var changed=source with {Template=recipe.Output};
        if(command.PreySelection is {} selection)
        {
            if(selection.Amplified!=(a.AmplificationType!=0))throw new InvalidDataException("Amplification selector changed");
            if(recipe.Group!=4)
            {
                if(selection.Level!=a.Reinforcement&&selection.Level!=Math.Min(fees.MinLevel,(int)a.Reinforcement)
                    ||selection.Forge!=a.Forge&&selection.Forge!=Math.Min(fees.MinForge,(int)a.Forge))
                    throw new InvalidDataException("Invalid reinforcement or forge level");
                a=a with {Reinforcement=selection.Level,Forge=selection.Forge,
                    Enchantment=selection.Enchant?a.Enchantment:0,EnchantUpgradeCount=selection.Enchant?a.EnchantUpgradeCount:(byte)0};
                if(!selection.Emblems)
                {
                    var raw=changed.Raw119.ToArray();raw.AsSpan(60,9).Clear();changed=changed with {Raw119=[..raw]};
                }
            }
        }
        else
        {
            var second=Gear(command.SourceSlot,command.InheritTargetId);
            if(second.Template.WornSlot!=source.Template.WornSlot||second.Template.Kind!=source.Template.Kind
                ||actor.Gameplay.BuffRegistration?.Items.Values.Contains(second.InstanceId)==true)
                throw new InvalidDataException("Invalid or registered fusion material");
            debits=debits.Add(new(second.InstanceId,1,second));
        }
        changed=WithAttributes(changed,a with {Durability=Math.Min(a.Durability,recipe.Output.MaximumDurability)});
        long gold=PreyGold(fees,changed,tables);
        return CommitGear(account,before,command,source,changed,null,debits,recipe.Hash,0,true,gold:gold);

        LocalItemAsset Gear(ushort slot,uint id)
        {
            var row=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
            if(row is not {Count:1}||row.Template.TemplateId!=id||slot is <9 or >64||!LocalItemQuickSlots.OpenInventory(row,before)
                ||catalog.FindEquipment(id) is not {MinimumLevel:95,Rarity:4} def||def.ResourceHash!=row.Template.ResourceHash
                ||def.TargetEquipmentSlot!=row.Template.WornSlot||row.Attributes is not {Binding:0,Amalgamation:0,FusionSource:null,
                    ChangeAbility:0,PendingChangeAbility:0,DisjointRestricted:false,EpicExchangeInstance:false}
                ||row.Template.Kind!=LocalItemKind.Weapon&&row.Attributes.Forge!=0||!ValidSockets(row))
                throw new InvalidDataException("Invalid equipment or attributes at forge");
            var plain=row;
            if(tables.DarkWeapon(id) is {} custom)
            {
                // 五字节自定义能力与神话共用库存位置，只对表内的 95 级权能武器开放前两项。
                var raw=row.Raw119.ToArray();
                if(raw.AsSpan(116,3).IndexOfAnyExcept((byte)0)>=0||raw[114]!=0&&!custom.Effects.ContainsKey(raw[114])
                    ||raw[115]!=0&&!custom.Effects.ContainsKey(raw[115]))throw new InvalidDataException("Unknown weapon options");
                raw[114]=raw[115]=0;plain=row with {Raw119=[..raw]};
            }
            if(!Craftable(plain,false))throw new InvalidDataException("Locked, timed or incompatible equipment");
            return row;
        }
    }

    // 按 10000 比较强化和锻造两条累计倍率，再对基础金币逐级向下取整，最后抹去不足一万部分。
    private static long PreyGold(LocalPreyFees fees,LocalItemAsset item,ILocalPreyCraftCatalog tables)
    {
        if(fees.Upgrade.IsDefault)return fees.Gold;
        static int Scale(int gold,ImmutableArray<float> rates,int stages)
        {
            for(int n=0;n<stages&&n<rates.Length;n++)gold=checked((int)(gold*rates[n]));
            return gold;
        }
        int a=item.Attributes.Reinforcement-fees.MinLevel,b=item.Attributes.Forge-fees.MinForge;
        int baseCost=Scale(10000,fees.Upgrade,a)>=Scale(10000,fees.Forge,b)?
            Scale(fees.Gold,fees.Upgrade,a):Scale(fees.Gold,fees.Forge,b);
        long cost=baseCost/10000*10000;
        if(item.Attributes.Enchantment!=0)cost+=fees.Cards!.GetValueOrDefault(tables.PreyGrade(item.Attributes.Enchantment));
        for(int n=0;n<item.Raw119[60];n++)
        {
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(item.Raw119.AsSpan(61+4*n,4));
            if(id!=uint.MaxValue)cost+=fees.Emblems!.GetValueOrDefault(tables.PreyGrade(id));
        }
        return cost;
    }
}

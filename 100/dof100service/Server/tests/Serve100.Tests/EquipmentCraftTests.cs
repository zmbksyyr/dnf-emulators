using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class EquipmentCraftTests
{
    private static readonly string Hash=new('A',64),OtherHash=new('B',64);
    internal const uint Weapon=7101,Armor=7102,Material=7103,Reward=7104,Bead=7105,Card=7106;
    internal sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            Weapon=>new(id,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash){WeaponQualification=LocalWeaponQualification.None},
            Armor=>new(id,LocalItemKind.Equipment,9,64,17,1,50,1,ushort.MaxValue,Hash){WornSlotIsNative=true},
            Material or Reward=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
            Bead=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash),
            _=>null
        };
    }
    internal sealed class Catalog(ushort town=39) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftQuote Cost {get;set;}=new(100,Material,2,50000,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=Hash};
        public int QuoteCalls {get;private set;}
        public string EquipmentHash {get;init;}=Hash;
        public LocalEquipmentEnchantDefinition Enchant {get;init;}=new(Bead,Card,[0,1,2],["[weapon]","[shoes]"],[],[],Hash,OtherHash);
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id is Weapon or Armor
            ?new(id,EquipmentHash,id==Weapon?"[weapon]":"[shoes]",id==Weapon?(short)12:(short)17,1,1,0):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>id==Bead?Enchant:null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
        {QuoteCalls++;return Cost;}
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)
        {QuoteCalls++;return Cost;}
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(character.Town!=town || character.Area!=0 || command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify && command.Npc!=1
            || command.Method==LocalEquipmentCraftMethod.Forge && command.Npc is not (-1 or 1))throw new InvalidDataException("Synthetic craft NPC absent");}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment crafting four methods preserve complete target identities and deterministic failure penalties",Methods);
        yield return ("Equipment crafting refuses locked opaque targets wrong materials and ineligible enchant sources",Rejections);
        yield return ("Equipment crafting exact SQLite transaction rejects forged receipts and generic writers then survives rollback cancellation and reconnect",Storage);
        foreach(var test in CommerceIntegrationTests.EquipmentCraftCases())yield return test;
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==id);
    private static LocalEquipmentCraftCommand Command(LocalAssetsSnapshot assets,LocalEquipmentCraftMethod method,uint target=Weapon)
    {
        var item=Item(assets,target);return new(1,method,item.Location,item.Slot,target,
            MaterialSlot:method==LocalEquipmentCraftMethod.Enchant?(short)-1:checked((short)Item(assets,Material).Slot),Npc:1,
            SourceSlot:method==LocalEquipmentCraftMethod.Enchant?Item(assets,Bead).Slot:ushort.MaxValue);
    }
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,uint id,Func<LocalItemAsset,LocalItemAsset> change)
        =>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x.Template.TemplateId==id?change(x):x));
    internal static async Task<QuestCinematicTests.Fixture> Seed(string name,Guid? owner=null)
    {
        var f=await QuestCinematicTests.Fixture.Create("equipment-craft-"+name,owner);var templates=new Templates();
        var grants=new[]{new LocalAssetGrant(templates.Get(Weapon)!,1,new(123456,45)),
            new LocalAssetGrant(templates.Get(Armor)!,1,new(987654,50)),
            new LocalAssetGrant(templates.Get(Material)!,20,new(0,0)),new LocalAssetGrant(templates.Get(Bead)!,3,new(0,0))};
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:10000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return f;
    }
    private static Task AssertTarget(LocalItemAsset original,LocalItemAsset next)
    {
        Check.Equal(original.InstanceId,next.InstanceId);Check.Equal(original.Template,next.Template);
        Check.Equal(original.Location,next.Location);Check.Equal(original.Slot,next.Slot);
        Check.Equal(original.Attributes.QualitySeed,next.Attributes.QualitySeed);Check.Equal(original.Attributes.Durability,next.Attributes.Durability);
        Check.True(original.Detail.SequenceEqual(next.Detail));return Task.CompletedTask;
    }
    private static async Task Methods()
    {
        var f=await Seed("methods");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var original=Item(before,Weapon);var armor=Item(before,Armor);
        foreach(var method in new[]{LocalEquipmentCraftMethod.Reinforce,LocalEquipmentCraftMethod.Forge,LocalEquipmentCraftMethod.Amplify})
        {
            var input=method==LocalEquipmentCraftMethod.Amplify?Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
                {AmplificationType=1,AmplificationValue=12})):before;
            var plan=LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,method),catalog,templates,99999);
            Check.True(plan.Result.Succeeded);Check.Equal(9900L,plan.Assets.Gold);Check.Equal(18U,Item(plan.Assets,Material).Count);
            var target=Item(plan.Assets,Weapon);await AssertTarget(original,target);Check.True(LocalItemRules.Same(armor,Item(plan.Assets,Armor)));
            Check.Equal((byte)1,method==LocalEquipmentCraftMethod.Forge?target.Attributes.Forge:target.Attributes.Reinforcement);
            Check.Equal((byte)(method==LocalEquipmentCraftMethod.Amplify?1:0),target.Attributes.AmplificationType);
            Check.Equal(1,plan.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        }
        var previous=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Enchantment=9999,EnchantUpgradeCount=2}));
        var enchanted=LocalEquipmentCraftRules.Plan(f.Account,previous,Command(previous,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        var targetEnchant=Item(enchanted.Assets,Weapon);await AssertTarget(original,targetEnchant);
        Check.Equal(Card,targetEnchant.Attributes.Enchantment);Check.Equal((byte)0,targetEnchant.Attributes.EnchantUpgradeCount);
        Check.Equal(before.Gold,enchanted.Assets.Gold);Check.Equal(2U,Item(enchanted.Assets,Bead).Count);
        Check.True(LocalItemRules.Same(Item(before,Material),Item(enchanted.Assets,Material)));
        var socketed=Replace(before,Weapon,row=>row with {Raw119=row.Raw119.SetItem(60,(byte)2).SetItem(61,(byte)7).SetItem(62,(byte)9)});
        var socketPlan=LocalEquipmentCraftRules.Plan(f.Account,socketed,Command(socketed,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        Check.True(socketPlan.Result.Succeeded);var socketTarget=Item(socketPlan.Assets,Weapon);
        Check.Equal((byte)2,socketTarget.Raw119[60]);Check.Equal((byte)7,socketTarget.Raw119[61]);Check.Equal((byte)9,socketTarget.Raw119[62]);
        var level3=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=3}));
        var downgradeCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=2,PenaltyLoss=2}};
        var failed=LocalEquipmentCraftRules.Plan(f.Account,level3,Command(level3,LocalEquipmentCraftMethod.Reinforce),downgradeCatalog,templates,0);
        Check.True(!failed.Result.Succeeded);Check.Equal((byte)2,failed.Result.ResultCode);Check.Equal((byte)1,Item(failed.Assets,Weapon).Attributes.Reinforcement);
        Check.Equal(9900L,failed.Assets.Gold);Check.Equal(18U,Item(failed.Assets,Material).Count);await AssertTarget(original,Item(failed.Assets,Weapon));
        var destroyCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)}};
        var destroyed=LocalEquipmentCraftRules.Plan(f.Account,level3,Command(level3,LocalEquipmentCraftMethod.Reinforce),destroyCatalog,templates,0);
        Check.Equal((byte)3,destroyed.Result.ResultCode);Check.True(LocalItemRules.All(destroyed.Assets).All(x=>x.InstanceId!=original.InstanceId));
        Check.Equal(7U,Item(destroyed.Assets,Reward).Count);Check.Equal(9900L,destroyed.Assets.Gold);Check.Equal(18U,Item(destroyed.Assets,Material).Count);
        Check.True(LocalItemRules.Same(armor,Item(destroyed.Assets,Armor)));
    }
    private static async Task Rejections()
    {
        var f=await Seed("reject");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var command=Command(before,LocalEquipmentCraftMethod.Reinforce);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Raw119=row.Raw119.SetItem(100,1)},
            row=>row with {Detail=[1]},row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Durability=0})
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,Weapon,mutate),command,catalog,templates,99999));
        foreach(var bad in new[]{command with {MaterialSlot=checked((short)Item(before,Bead).Slot)},command with {ProtectionSlot=1},
            command with {Npc=2},command with {TemplateId=999},command with {List=12},Command(before,LocalEquipmentCraftMethod.Forge,Armor),
            Command(before,LocalEquipmentCraftMethod.Amplify)})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,bad,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before with {Gold=99},command,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,new Catalog{EquipmentHash=OtherHash},templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,new Catalog{Cost=catalog.Cost with {MaterialCount=21}},templates,99999));
        var full=before with {BagExpansion=0};
        full=LocalItemRules.WithItems(full,LocalItemRules.All(full).Concat(Enumerable.Range(122,31).Select(slot=>
            Item(before,Material) with {InstanceId=Guid.NewGuid(),Slot=checked((ushort)slot),Count=1})));
        var risky=new Catalog{Cost=catalog.Cost with {FailureWeight=50000,PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)}};
        foreach(int draw in new[]{0,99999})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,full,command,risky,templates,draw));
        var enchantCommand=Command(before,LocalEquipmentCraftMethod.Enchant);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Raw119=row.Raw119.SetItem(100,1)},row=>row with {Raw119=row.Raw119.SetItem(18,255)},
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Detail=[1]},
            row=>row with {Attributes=row.Attributes with {EnchantUpgradeCount=2}}
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,Bead,mutate),enchantCommand,catalog,templates,0));
        foreach(var restricted in new[]{catalog.Enchant with {EquipmentTypes=["[coat]"]},catalog.Enchant with {TargetTemplateIds=[Armor]},
            catalog.Enchant with {LimitedTemplateIds=[Armor]},catalog.Enchant with {ResourceHash=OtherHash}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,enchantCommand,new Catalog{Enchant=restricted},templates,0));
    }
    private static async Task Storage()
    {
        var f=await Seed("storage");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var command=Command(before,LocalEquipmentCraftMethod.Reinforce);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,99999).Assets;
        async Task Reject(LocalAssetsSnapshot next,bool generic=false)
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var write=generic?await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,next,default)
                :await f.Store.PrepareEquipmentCraftAsync(f.Account,before,next,catalog,templates,default);});
        }
        await Reject(plan,generic:true);await Reject(plan with {Receipts=before.Receipts},generic:true);
        await Reject(plan with {Gold=plan.Gold+1});
        var receipt=plan.Receipts.Single(x=>!before.Receipts.ContainsKey(x.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Value.Input)!;
        await Reject(plan with {Receipts=plan.Receipts.SetItem(receipt.Key,receipt.Value with
            {Input=JsonSerializer.Serialize(input with {Draw=0})})});
        await Reject(plan with {Receipts=plan.Receipts.SetItem(receipt.Key,receipt.Value with
            {Input=JsonSerializer.Serialize(input with {Quote=input.Quote with {Gold=0}})})});
        using(await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<OperationCanceledException>(async()=>
        {using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,new CancellationToken(true));});
        f.Sql("CREATE TRIGGER reject_equipment_craft BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'craft rollback'); END");
        try
        {await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default);write.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_equipment_craft");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        async Task Commit(LocalAssetsSnapshot next)
        {using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,next,catalog,templates,default);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await Commit(plan);
        var afterReinforce=f.Assets;Check.Equal((byte)1,Item(afterReinforce,Weapon).Attributes.Reinforcement);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default);});
        var forge=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Forge),catalog,templates,99999);
        await Commit(forge.Assets);
        var enchant=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        await Commit(enchant.Assets);
        var retired=f.Account;var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.Equal(9800L,f.Assets.Gold);Check.Equal(16U,Item(f.Assets,Material).Count);Check.Equal(2U,Item(f.Assets,Bead).Count);
        var target=Item(f.Assets,Weapon);Check.Equal((byte)1,target.Attributes.Reinforcement);Check.Equal((byte)1,target.Attributes.Forge);
        Check.Equal(Card,target.Attributes.Enchantment);Check.Equal((byte)0,target.Attributes.EnchantUpgradeCount);
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(3,f.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(retired,saved,saved,catalog,templates,default);});
    }
}

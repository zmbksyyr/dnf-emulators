using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    private static readonly string Hash=new('A',64),OtherHash=new('B',64);
    internal const uint Weapon=7101,Armor=7102,Material=7103,Reward=7104,Bead=7105,Card=7106,AmplifyTicket=7107,BookTicket=7108,Mythic=7109,
        InvestBook=7110,TwistBook=7111,RandomBook=7112,Wise=7113;
    internal sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            Weapon or Wise=>new(id,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash){WeaponQualification=LocalWeaponQualification.None},
            Armor=>new(id,LocalItemKind.Equipment,9,64,17,1,50,1,ushort.MaxValue,Hash){WornSlotIsNative=true},
            Mythic=>new(id,LocalItemKind.Equipment,9,64,17,1,50,100,ushort.MaxValue,Hash)
                {WornSlotIsNative=true,MythologyHash=Hash,MythologyOptions=3},
            Material or Reward=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
            Bead or AmplifyTicket or BookTicket or InvestBook or TwistBook or RandomBook
                =>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash),
            _=>null
        };
    }
    internal sealed class Catalog(ushort town=39) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftQuote Cost {get;set;}=new(100,Material,2,50000,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=Hash};
        public int QuoteCalls {get;private set;}
        public string EquipmentHash {get;init;}=Hash;
        public LocalEquipmentEnchantDefinition Enchant {get;init;}=new(Bead,Card,[0,1,2],["[weapon]","[shoes]"],[],[],Hash,OtherHash);
        public ImmutableDictionary<uint,LocalEquipmentTicketDefinition> Tickets {get;init;}=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty;
        public bool WiseRemodel {get;init;}=true;
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id switch
        {
            Weapon=>new(id,EquipmentHash,"[weapon]",12,60,1,4),
            Armor or Mythic=>new(id,EquipmentHash,"[shoes]",17,id==Mythic?100:60,1,id==Mythic?7:4),
            Wise=>new(id,EquipmentHash,"[weapon]",12,100,106,4){CanRemodel=WiseRemodel,RemodelGroup=1},
            _=>null
        };
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>Tickets.GetValueOrDefault(id);
        public void PrepareUse(uint target,uint material){ }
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
        yield return ("Prey craft C1556 C1596 C1636 C1597 wire",PreyPackets);
        yield return ("Equipment crafting four methods preserve complete target identities and deterministic failure penalties",Methods);
        yield return ("Equipment protection tickets cover only destructive attempts and reset on failure",Protection);
        yield return ("Equipment crafting refuses locked opaque targets wrong materials and ineligible enchant sources",Rejections);
        yield return ("Equipment crafting keeps durability and expiry on timed unsealed equipment and uses only live materials",TimedCraft);
        yield return ("Equipment crafting exact SQLite transaction rejects forged receipts and generic writers then survives rollback cancellation and reconnect",Storage);
        yield return ("Equipment tickets consume their own slot and the book applies the selected attribute",Tickets);
        yield return ("Portable equipment attempts validate both level ranges, exact source, penalty and book amplification",Portable);
        yield return ("Amplification book keeps mythology variant tail on a mythic target",MythicBook);
        yield return ("Amplification books invest twist and random upgrade according to their registration",BookActions);
        yield return ("Wisdom product remodeling keeps custom detail advances stages and applies weighted downgrade or destruction",Remodel);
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
            var guild=new LocalGuild{Members=[new(){Id=1,Benefits=[new(){BenefitId=3006,ExpireAt=101},new(){BenefitId=4004,ExpireAt=110}]}],
                CommonBenefits=[new(){BenefitId=3001,ExpireAt=109},new(){BenefitId=8007,ExpireAt=109},new(){BenefitId=6003,ExpireAt=102}]};
            var buffs=LocalGuildCraftBuffs.Resolve(guild,1,100);
            Check.Equal(new LocalGuildCraftBuffs(3,5,2,2),buffs);
            Check.Equal(new LocalGuildCraftBuffs(1,5,2,0),LocalGuildCraftBuffs.Resolve(guild,1,102));
            Check.Equal(default(LocalGuildCraftBuffs),LocalGuildCraftBuffs.Resolve(guild,1,110));
            Check.Equal(default(LocalGuildCraftBuffs),LocalGuildCraftBuffs.Resolve(guild,2,100));
            int threshold=method==LocalEquipmentCraftMethod.Reinforce?47000:method==LocalEquipmentCraftMethod.Amplify?45000:48000;
            byte limit=method==LocalEquipmentCraftMethod.Reinforce?(byte)10:method==LocalEquipmentCraftMethod.Amplify?(byte)7:(byte)5;
            Check.Equal(threshold,buffs.Apply(catalog.Cost,method,limit).FailureWeight);
            Check.Equal(catalog.Cost,buffs.Apply(catalog.Cost,method,(byte)(limit+1)));
            Check.True(!LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,method),catalog,templates,threshold).Result.Succeeded);
            Check.True(!LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,method),catalog,templates,threshold-1,guildBuffs:buffs).Result.Succeeded);
            var guildPlan=LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,method),catalog,templates,threshold,guildBuffs:buffs);
            Check.True(guildPlan.Result.Succeeded);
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
            row=>row with {Attributes=row.Attributes with {NativeSortLocked=true}}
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
            row=>row with {Attributes=row.Attributes with {Locked=true}},
            row=>row with {Attributes=row.Attributes with {ExpiresAt=1}}
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,Bead,mutate),enchantCommand,catalog,templates,0));
        foreach(var restricted in new[]{catalog.Enchant with {EquipmentTypes=["[coat]"]},catalog.Enchant with {TargetTemplateIds=[Armor]},
            catalog.Enchant with {LimitedTemplateIds=[Armor]},catalog.Enchant with {ResourceHash=OtherHash}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,enchantCommand,new Catalog{Enchant=restricted},templates,0));
        // 附带材料：够则与宝珠一起扣，不够则拒绝；等级限制按角色和目标装备判断。
        var costly=catalog.Enchant with {Materials=ImmutableDictionary<uint,uint>.Empty.Add(Material,3)};
        var paid=LocalEquipmentCraftRules.Plan(f.Account,before,enchantCommand,new Catalog{Enchant=costly},templates,0);
        Check.Equal(Item(before,Material).Count-3,Item(paid.Assets,Material).Count);Check.Equal(Item(before,Bead).Count-1,Item(paid.Assets,Bead).Count);
        foreach(var restricted in new[]{costly with {Materials=costly.Materials.SetItem(Material,9999)},catalog.Enchant with {MinimumLevel=f.Account.Selected!.Level+1},
            catalog.Enchant with {MaximumLevel=f.Account.Selected.Level-1},catalog.Enchant with {MinimumItemLevel=100},catalog.Enchant with {MaximumItemLevel=1}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,enchantCommand,new Catalog{Enchant=restricted},templates,0));
    }
    private static async Task Portable()
    {
        var f=await Seed("portable");var templates=new Templates();var before=f.Assets;
        var weapon=Item(before,Weapon);var device=Item(before,Bead);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Reinforce,0,weapon.Slot,Weapon,(short)device.Slot);
        var rule=new LocalEquipmentTicketDefinition(Bead,LocalEquipmentTicketKind.PortableReinforce,0,[],Hash)
            {MinimumEquipmentLevel=60,MaximumEquipmentLevel=60,MaximumStage=0,TargetIds=[Weapon]};
        Catalog Make(LocalEquipmentTicketDefinition item)=>new(99)
            {Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(Bead,item)};
        var catalog=Make(rule);var boosted=Make(rule with {SuccessBonus=30000});
        LocalEquipmentCraftPlan Plan(LocalAssetsSnapshot assets,Catalog rules,int draw=99999,LocalEquipmentCraftCommand? use=null)
            =>LocalEquipmentCraftRules.Plan(f.Account,assets,use??command,rules,templates,draw);
        var success=Plan(before,catalog);var failed=Plan(before,catalog,49999);
        Check.True(success.Result.Succeeded && !failed.Result.Succeeded);
        Check.True(!Plan(before,boosted,34999).Result.Succeeded && Plan(before,boosted,35000).Result.Succeeded);
        foreach(var plan in new[]{success,failed})
        {
            Check.Equal(before.Gold,plan.Assets.Gold);Check.True(LocalItemRules.Same(Item(before,Material),Item(plan.Assets,Material)));
            Check.Equal(device.InstanceId,Item(plan.Assets,Bead).InstanceId);Check.Equal(2u,Item(plan.Assets,Bead).Count);
            Check.Equal((byte)(plan.Result.Succeeded?1:0),Item(plan.Assets,Weapon).Raw119[10]);
            Check.Equal(weapon.InstanceId,Item(plan.Assets,Weapon).InstanceId);
        }
        Check.Throws<InvalidDataException>(()=>Plan(success.Assets,catalog));
        foreach(var invalid in new[]{rule with {MinimumEquipmentLevel=61},rule with {MaximumEquipmentLevel=59},
            rule with {MinimumStage=1},rule with {ResourceHash=OtherHash},rule with {TargetIds=[Armor]},
            rule with {MinimumCharacterLevel=99},rule with {MaximumCharacterLevel=1},rule with {Kind=LocalEquipmentTicketKind.Amplify}})
            Check.Throws<InvalidDataException>(()=>Plan(before,Make(invalid)));
        foreach(var bad in new[]{command with {Mode=1},command with {Method=LocalEquipmentCraftMethod.Forge,Mode=1},
            command with {Method=LocalEquipmentCraftMethod.Remodel},command with {ProtectionSlot=1},command with {NpcMaterialSlot=3},
            command with {Method=LocalEquipmentCraftMethod.Ticket,BookAction=0},command with {TemplateId=Armor}})
            Check.Throws<InvalidDataException>(()=>Plan(before,catalog,use:bad));
        foreach(var bad in new[]{device.Attributes with {Locked=true},device.Attributes with {ExpiresAt=1}})
            Check.Throws<InvalidDataException>(()=>Plan(Replace(before,Bead,row=>row with {Attributes=bad}),catalog));
        var upgraded=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=3}));
        var penalty=Make(rule with {MaximumStage=3});
        penalty.Cost=penalty.Cost with {PenaltyType=2,PenaltyLoss=2};
        Check.Equal((byte)1,Plan(upgraded,penalty,0).Result.NewLevel);
        penalty.Cost=penalty.Cost with {PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)};
        var destroyed=Plan(upgraded,penalty,0);
        Check.Equal((byte)3,destroyed.Result.ResultCode);Check.Equal(7u,Item(destroyed.Assets,Reward).Count);
        Check.True(LocalItemRules.All(destroyed.Assets).All(row=>row.InstanceId!=weapon.InstanceId));
        var amplify=command with {Method=LocalEquipmentCraftMethod.Amplify};
        var amplifier=Make(rule with {Kind=LocalEquipmentTicketKind.PortableAmplify});
        Check.Throws<InvalidDataException>(()=>Plan(before,amplifier,use:amplify));
        var invested=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=3}));
        var result=Item(Plan(invested,amplifier,use:amplify).Assets,Weapon);
        Check.Equal((byte)1,result.Raw119[10]);Check.Equal((byte)3,result.Raw119[19]);Check.Equal((ushort)0,result.Attributes.AmplificationValue);
        Check.Throws<InvalidDataException>(()=>Plan(invested,catalog));
    }
    private static async Task Tickets()
    {
        var f=await Seed("tickets");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(AmplifyTicket,new(AmplifyTicket,LocalEquipmentTicketKind.Amplify,10,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {ChancePercent=90})
            .Add(BookTicket,new(BookTicket,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash));
        var catalog=new Catalog{Tickets=tickets};
        var grants=new[]{
            new LocalAssetGrant(templates.Get(AmplifyTicket)!,1,new(0,0)),
            new LocalAssetGrant(templates.Get(BookTicket)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var amplified=Replace(f.Assets,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=1,AmplificationValue=12}));
        var target=Item(amplified,Weapon);var ticket=Item(amplified,AmplifyTicket);
        // A ticket in the material slot is the cost; no crafting NPC is involved.
        var use=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Amplify,target.Location,target.Slot,Weapon,
            MaterialSlot:checked((short)ticket.Slot));
        var plan=LocalEquipmentCraftRules.Plan(f.Account,amplified,use,catalog,templates,0);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)10,Item(plan.Assets,Weapon).Attributes.Reinforcement);
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
        Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        string basic="[stackable type]\n`[etc]` 1\n[usable job]\n`[all]`\n[/usable job]\n";
        LocalEquipmentTicketDefinition ParseTicket(string fields)=>
            Serve100.Infrastructure.Resources.LocalEquipmentCraftCatalog.ParseTicket(AmplifyTicket,basic+fields,Hash)!;
        foreach(string field in new[]{"equipment reinforcement ticket","equipment amplify reinforcement ticket"})
        {
            var parsed=ParseTicket($"[{field}]\n14 100 `fixed` -1\n")!;
            Check.Equal((byte)14,parsed.Level);
            var source=parsed.Kind==LocalEquipmentTicketKind.Amplify?amplified:f.Assets;
            var method=parsed.Kind==LocalEquipmentTicketKind.Amplify?LocalEquipmentCraftMethod.Amplify:LocalEquipmentCraftMethod.Reinforce;
            var extended=new Catalog{Tickets=tickets.SetItem(AmplifyTicket,parsed with {ResourceHash=Hash})};
            var upgraded=LocalEquipmentCraftRules.Plan(f.Account,source,use with {Method=method},extended,templates,99999);
            Check.Equal((byte)14,Item(upgraded.Assets,Weapon).Raw119[10]);
            foreach(byte prior in new byte[]{14,15})
            {
                var equalOrHigher=Replace(source,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=prior}));
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,equalOrHigher,use with {Method=method},extended,templates,0));
                Check.Equal(1u,Item(equalOrHigher,AmplifyTicket).Count);
            }
            Check.Throws<InvalidDataException>(()=>ParseTicket($"[{field}]\n32 100 `fixed` -1\n"));
        }
        string weighted="[enchant random]\n[er_grade]\n4 6\n[er_slot]\n1\n[er_seal]\n0\n[er_enchant]\n2 14 25000 15 75000\n[/er_enchant]\n[/enchant random]\n";
        var random=ParseTicket(weighted)!;
        var rolled=new Catalog{Tickets=tickets.SetItem(AmplifyTicket,random with {ResourceHash=Hash})};
        foreach(int draw in new[]{24999,25000})
            Check.Equal(draw==24999?(byte)14:(byte)15,Item(LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
                use with {Method=LocalEquipmentCraftMethod.Reinforce},rolled,templates,draw).Assets,Weapon).Attributes.Reinforcement);
        Check.Throws<InvalidDataException>(()=>ParseTicket(weighted.Replace("15 75000","32 75000")));
        Check.Throws<InvalidDataException>(()=>ParseTicket(weighted.Replace("75000","75001")));
        CheckRandomEquipmentTickets(f,use,ParseTicket);
        // A failed 90% roll keeps the equipment as it was, still consumes the ticket
        // and reports result code 1 so the client does not replay a success effect.
        var failed=LocalEquipmentCraftRules.Plan(f.Account,amplified,use,catalog,templates,99000);
        Check.True(!failed.Result.Succeeded);Check.Equal((byte)1,failed.Result.ResultCode);
        Check.Equal((byte)0,Item(failed.Assets,Weapon).Attributes.Reinforcement);
        Check.Equal((byte)1,Item(failed.Assets,Weapon).Attributes.AmplificationType);
        Check.True(LocalItemRules.All(failed.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
        var clean=Item(f.Assets,Weapon);var book=Item(f.Assets,BookTicket);
        var bookUse=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Ticket,clean.Location,clean.Slot,Weapon,
            MaterialSlot:checked((short)book.Slot),Selection:4);
        var bookPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,bookUse,catalog,templates,0);
        var applied=Item(bookPlan.Assets,Weapon);
        Check.Equal((byte)4,applied.Attributes.AmplificationType);Check.Equal((byte)0,applied.Attributes.AmplificationValue);
        Check.Equal((byte)3,applied.Attributes.Reinforcement);
        Check.True(LocalItemRules.All(bookPlan.Assets).All(row=>row.Template.TemplateId!=BookTicket));
        var existing=Item(amplified,Weapon);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            bookUse with {List=existing.Location,Slot=existing.Slot,Selection=1},catalog,templates,0));
    }
    private static async Task MythicBook()
    {
        var f=await Seed("mythic-book");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(BookTicket,new(BookTicket,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash));
        var catalog=new Catalog{Tickets=tickets};
        var state=new LocalMythologyState(Hash,3,1,2,3);
        var raw=new byte[119];state.Bytes().CopyTo(raw,114);
        var grants=new[]{
            new LocalAssetGrant(templates.Get(Mythic)!,1,new LocalItemAttributes(700001,50){Mythology=state},raw.ToImmutableArray()),
            new LocalAssetGrant(templates.Get(BookTicket)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var target=Item(f.Assets,Mythic);var book=Item(f.Assets,BookTicket);
        var use=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Ticket,target.Location,target.Slot,Mythic,
            MaterialSlot:checked((short)book.Slot),Selection:4);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,use,catalog,templates,0);
        var applied=Item(plan.Assets,Mythic);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)4,applied.Attributes.AmplificationType);
        Check.Equal(state,applied.Attributes.Mythology);Check.True(applied.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()));
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=BookTicket));
        var broken=Replace(f.Assets,Mythic,row=>row with {Raw119=row.Raw119.SetItem(114,(byte)9)});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,broken,use,catalog,templates,0));
    }
    // The archive registration decides what each book may do to a target: invest
    // requires clean equipment, twist keeps the level and random upgrade supplies it.
    private static async Task BookActions()
    {
        var f=await Seed("book-actions");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(InvestBook,new(InvestBook,LocalEquipmentTicketKind.Book,0,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {BookAction=0,BookOption=5,BookMaterialCount=2})
            .Add(TwistBook,new(TwistBook,LocalEquipmentTicketKind.Book,0,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {BookAction=1,BookOption=5,BookMaximumUpgradeLevel=5})
            .Add(RandomBook,new(RandomBook,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash)
                {BookAction=2,BookOption=6,BookTypeWeights=ImmutableArray.Create((1,1),(2,1),(3,1),(4,1))});
        var catalog=new Catalog{Tickets=tickets};
        var grants=new[]{
            new LocalAssetGrant(templates.Get(InvestBook)!,2,new(0,0)),
            new LocalAssetGrant(templates.Get(TwistBook)!,1,new(0,0)),
            new LocalAssetGrant(templates.Get(RandomBook)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalEquipmentCraftCommand Use(LocalAssetsSnapshot assets,uint book,byte action,int selection)
        {
            var target=Item(assets,Weapon);var source=Item(assets,book);
            return new(1,LocalEquipmentCraftMethod.Ticket,target.Location,target.Slot,Weapon,
                MaterialSlot:checked((short)source.Slot),Selection:selection){BookAction=action};
        }
        // Invest cleans nothing beyond assigning an attribute and consumes its two books.
        var investUse=Use(f.Assets,InvestBook,0,3);
        foreach(int choice in new[]{-1,0,5,6})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
                investUse with {Selection=choice},catalog,templates,0));
        var invested=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,investUse,catalog,templates,0);
        var clean=Item(invested.Assets,Weapon);
        Check.True(invested.Result.Succeeded);Check.Equal((byte)3,clean.Attributes.AmplificationType);
        Check.Equal((byte)0,clean.Attributes.Reinforcement);
        Check.True(LocalItemRules.All(invested.Assets).All(row=>row.Template.TemplateId!=InvestBook));
        var amplified=Replace(f.Assets,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
            {AmplificationType=1,AmplificationValue=12,Reinforcement=5}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            Use(amplified,InvestBook,0,3),catalog,templates,0));
        var twistUse=Use(amplified,TwistBook,1,2);
        // Twist redirects an existing amplification and keeps its level untouched.
        var twisted=LocalEquipmentCraftRules.Plan(f.Account,amplified,twistUse,catalog,templates,0);
        var result=Item(twisted.Assets,Weapon);
        Check.Equal((byte)2,result.Attributes.AmplificationType);Check.Equal((byte)5,result.Attributes.Reinforcement);
        Check.Equal((ushort)12,result.Attributes.AmplificationValue);Check.Equal((byte)12,result.Raw119[20]);
        Check.True(LocalItemRules.All(twisted.Assets).All(row=>row.Template.TemplateId!=TwistBook));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            twistUse with {Selection=1},catalog,templates,0));
        var tooHigh=Replace(amplified,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=6}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,tooHigh,
            Use(tooHigh,TwistBook,1,2),catalog,templates,0));
        // The registered random book owns the attribute draw regardless of the selection byte.
        var randomUse=Use(f.Assets,RandomBook,2,6);
        var upgraded=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,randomUse,catalog,templates,0,rewardSeed:1);
        var randomTarget=Item(upgraded.Assets,Weapon);
        Check.Equal((byte)2,randomTarget.Attributes.AmplificationType);
        Check.True(randomTarget.Attributes.Reinforcement is >=3 and <=6);
        foreach(int choice in new[]{0,1,5,6})
        {
            var rolled=LocalEquipmentCraftRules.Plan(f.Account,amplified,
                randomUse with {Selection=choice},catalog,templates,0,rewardSeed:0);
            var changed=Item(rolled.Assets,Weapon);
            Check.Equal((byte)2,changed.Attributes.AmplificationType);
            Check.Equal((ushort)12,changed.Attributes.AmplificationValue);
            Check.Equal((byte)3,changed.Attributes.Reinforcement);
        }
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
            Use(f.Assets,TwistBook,2,2),catalog,templates,0));
    }
    private static async Task Remodel()
    {
        var f=await Seed("remodel");var templates=new Templates();var catalog=new Catalog();
        var grants=new[]{new LocalAssetGrant(templates.Get(Wise)!,1,new(123457,45))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Wisdom products carry an opaque five-byte custom ability that remodeling must preserve.
        var detail=ImmutableArray.Create((byte)1,(byte)2,(byte)3,(byte)4,(byte)5);
        var wise=Replace(f.Assets,Wise,row=>row with {Detail=detail});
        var command=Command(wise,LocalEquipmentCraftMethod.Remodel,Wise);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,wise,command,catalog,templates,99999);
        var target=Item(plan.Assets,Wise);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)0,plan.Result.ResultCode);
        Check.Equal((byte)1,target.Attributes.Reinforcement);Check.True(target.Detail.SequenceEqual(detail));
        Check.Equal(9900L,plan.Assets.Gold);Check.Equal(18U,Item(plan.Assets,Material).Count);
        Check.Equal(1,plan.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        var level3=Replace(wise,Wise,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=3}));
        var keepCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,
            RemodelPenalties=ImmutableArray.Create((0,80000),(1,20000))}};
        var kept=LocalEquipmentCraftRules.Plan(f.Account,level3,command,keepCatalog,templates,0);
        Check.True(!kept.Result.Succeeded);Check.Equal((byte)1,kept.Result.ResultCode);
        Check.Equal((byte)3,Item(kept.Assets,Wise).Attributes.Reinforcement);
        Check.Equal(9900L,kept.Assets.Gold);Check.Equal(18U,Item(kept.Assets,Material).Count);
        var lost=LocalEquipmentCraftRules.Plan(f.Account,level3,command,keepCatalog,templates,0,rewardSeed:80000);
        Check.True(!lost.Result.Succeeded);Check.Equal((byte)2,lost.Result.ResultCode);
        Check.Equal((byte)2,Item(lost.Assets,Wise).Attributes.Reinforcement);
        Check.True(Item(lost.Assets,Wise).Detail.SequenceEqual(detail));
        var destroyCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,
            RemodelPenalties=ImmutableArray.Create((-1,50000),(0,50000)),
            DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,3)}};
        var destroyed=LocalEquipmentCraftRules.Plan(f.Account,level3,command,destroyCatalog,templates,0);
        Check.Equal((byte)3,destroyed.Result.ResultCode);
        Check.True(LocalItemRules.All(destroyed.Assets).All(row=>row.Template.TemplateId!=Wise));
        Check.Equal(3U,Item(destroyed.Assets,Reward).Count);
        Check.Equal(9900L,destroyed.Assets.Gold);Check.Equal(18U,Item(destroyed.Assets,Material).Count);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=31}),
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=1,AmplificationValue=5}),
            row=>row with {Detail=ImmutableArray.Create((byte)1)}
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(wise,Wise,mutate),command,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,wise,command,
            new Catalog{WiseRemodel=false},templates,99999));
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
        // 旧档的原生附魔仅在属性中，核心 14..18 为零。重附魔应写回新卡和升级数。
        f.Sql("UPDATE local_weapon_assets SET attributes_json=json_set(attributes_json,'$.Enchantment',930003,'$.EnchantUpgradeCount',2)");
        await f.Reconnect(Guid.NewGuid());
        var legacy=Item(f.Assets,Weapon);
        Check.True(legacy.Attributes is {Enchantment:930003,EnchantUpgradeCount:2}&&legacy.Raw119.AsSpan(14,5).IndexOfAnyExcept((byte)0)<0);
        var conflict=Replace(f.Assets,Weapon,row=>row with {Raw119=row.Raw119.SetItem(14,1)});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,conflict,Command(conflict,LocalEquipmentCraftMethod.Enchant),catalog,templates,0));
        var enchant=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        await Commit(enchant.Assets);
        var retired=f.Account;var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.Equal(9800L,f.Assets.Gold);Check.Equal(16U,Item(f.Assets,Material).Count);Check.Equal(2U,Item(f.Assets,Bead).Count);
        var target=Item(f.Assets,Weapon);Check.Equal((byte)1,target.Attributes.Reinforcement);Check.Equal((byte)1,target.Attributes.Forge);
        Check.Equal(Card,target.Attributes.Enchantment);Check.Equal((byte)0,target.Attributes.EnchantUpgradeCount);
        Check.Equal(Card,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(target.Raw119.AsSpan(14,4)));
        Check.Equal((byte)0,target.Raw119[18]);
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(3,f.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(retired,saved,saved,catalog,templates,default);});
    }
}

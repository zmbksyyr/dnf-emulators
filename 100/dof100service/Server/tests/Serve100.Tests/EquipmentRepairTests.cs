using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentRepairTests
{
    internal static readonly string Hash=new('A',64);
    internal static LocalItemTemplate Template(uint id)=>new(id,id==20?LocalItemKind.Weapon:LocalItemKind.Equipment,
        9,64,id==20?(ushort)12:(ushort)14,1,id==20?(ushort)45:(ushort)50,1,ushort.MaxValue,Hash)
        {WornSlotIsNative=id!=20,WeaponQualification=LocalWeaponQualification.None};
    internal sealed class Catalog(ushort town=39,Func<LocalEquipmentRepairDefinition,LocalEquipmentRepairDefinition?>? change=null) : ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter character,uint npc)
        {if(character.Town!=town || character.Area!=0 || npc!=1)throw new InvalidDataException("Synthetic NPC absent");}
        public void RequireRepair(LocalCharacter character,uint sourceContext)
        {if(sourceContext!=ushort.MaxValue)throw new InvalidDataException("Synthetic repair-item source unsupported");RequireNpc(character,1);}
        public int QuickRepairPercent {get;init;}=150;
        public bool IsRepairTool(LocalItemTemplate template)=>template.TemplateId is (10162253 or 10093456)&&template.ResourceHash==Hash;
        public LocalEquipmentRepairDefinition? FindRepair(uint id)
        {
            if(id is not (20 or 30))return null;
            var result=new LocalEquipmentRepairDefinition(id,Hash,id==20?3:5,id==20?1680:1000,Template(id).MaximumDurability,0.08415f);
            return change is null?result:change(result);
        }
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment repair independent native23 fields and scalar-float cost rounding",WireAndCost);
        yield return("Equipment repair accepts regional dynamic shops without granting trade or accepting other areas",RegionalShop);
        yield return("Equipment repair exact batch payment UID guards rollback poison plan and reconnect",Storage);
        yield return("Equipment repair real TCP23 and 217 single all replay rejection and SQL rollback",CommerceIntegrationTests.EquipmentRepairTcp);
        yield return("Equipment repair tool TCP23 pays one coupon per damaged item and replays absolute rows",CommerceIntegrationTests.EquipmentRepairToolTcp);
        yield return("Equipment repair emergency mode repairs worn and quick slots in a dungeon at the quick rate",Emergency);
        yield return("Equipment repair Lost Land tool checks the loaded scene and commits worn durability with the voucher",LostLandTool);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Equipment repair actual PVF rusty katana price grade durability rate and Linus menu",Actual);
        yield return("Equipment repair tools actual PVF action place and hash",RepairToolResourceTests.Actual);
    }
    private static Task RegionalShop()
    {
        var catalog=TownCommerceTests.Fixture((texts,_)=>
        {
            texts["map/first.map"]=texts["map/second.map"]="";
            texts["npc/local.npc"]+="[visible trigger quest]\n12394\n";
        });
        var c=TownRouteCatalogTests.Character(100,10,11,12) with {Town=40,Area=4};
        catalog.RequireRepair(c,ushort.MaxValue);
        Check.Throws<InvalidDataException>(()=>catalog.RequireSale(c,1,2));
        Check.Throws<InvalidDataException>(()=>catalog.RequireRepair(c,1));
        Check.Throws<InvalidDataException>(()=>catalog.RequireRepair(c with {Area=3},ushort.MaxValue));
        return Task.CompletedTask;
    }
    private static Task WireAndCost()
    {
        var one=LocalEquipmentRepairPackets.Read(Convert.FromHexString("030C000100000000"));
        Check.Equal(new LocalEquipmentRepairRequest(3,12,1,0,0),one);
        Check.Equal(new LocalEquipmentRepairRequest(3,12,65535,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("030C00FFFF000000")));
        Check.Equal(new LocalEquipmentRepairRequest(0,11,65535,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("000B00FFFF000000")));
        Check.Equal(new LocalEquipmentRepairRequest(0,65535,1,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("00FFFF0100000000")));
        Check.Equal(new LocalEquipmentRepairRequest(0,65535,65535,0,0),
            LocalEquipmentRepairPackets.Read(Convert.FromHexString("00FFFFFFFF0000000000000000000000")));
        Check.Bytes(Convert.FromHexString("0129DA127F00FFFF0000"),LocalEquipmentRepairPackets.Repaired(2131941929,0,65535));
        Check.Throws<ProtocolException>(()=>LocalEquipmentRepairPackets.Read(Convert.FromHexString("00FFFFFFFF0000000000000000000001")));
        Check.Bytes(Convert.FromHexString("01E8030000030C000000"),LocalEquipmentRepairPackets.Repaired(1000,3,12));
        foreach(string hex in new[]{"","00000000000000","030C00010000000000","010C000100000000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentRepairPackets.Read(Convert.FromHexString(hex)));
        foreach(string hex in new[]{"012700","002600","01B101"})LocalEquipmentRepairPackets.ReadAll(Convert.FromHexString(hex));
        foreach(string hex in new[]{"","0127","01270000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentRepairPackets.ReadAll(Convert.FromHexString(hex)));
        var definition=new Catalog().FindRepair(20)!;
        Check.Equal(113u,LocalEquipmentRepairRules.Cost(definition,0));
        Check.Equal(88u,LocalEquipmentRepairRules.Cost(definition,10));
        Check.Equal(3u,LocalEquipmentRepairRules.Cost(definition,44));
        Check.Equal(0u,LocalEquipmentRepairRules.Cost(definition,45));
        Check.Equal(67u,LocalEquipmentRepairRules.Cost(new Catalog().FindRepair(30)!,10));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(definition,46));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(definition with {CostRate=float.NaN},0));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("equipment-repair");
        var grants=new[]{20u,30u}.Select(id=>new LocalAssetGrant(Template(id),1,new(123,10))).ToImmutableArray();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(Gold:1000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==30
            ?row with {Location=3,Slot=14}:row));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var seal=new LocalMagicSealState(new(74,23,24),null,null,244,1300,Hash);
        string sealJson=JsonSerializer.Serialize(seal).Replace("'","''");
        f.Sql($"UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.MagicSeal',json('{sealJson}')) WHERE location=3");
        await f.Reconnect(Guid.NewGuid());
        var before=f.Assets;var command=new LocalEquipmentRepairCommand(1,0,65535,65535,0,0);var catalog=new Catalog();
        var myth=new LocalMythologyState(Hash,3,1,2,3);
        var upgraded=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.Template.TemplateId==30
            ?row with {Template=row.Template with {MinimumLevel=100,MythologyHash=Hash,MythologyOptions=3},
                Raw119=row.Raw119.Take(114).Concat(myth.Bytes()).ToImmutableArray(),Attributes=row.Attributes with {Mythology=myth,MagicSeal=null}}:row));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,upgraded,command,catalog));
        var repaired=LocalEquipmentRepairRules.Plan(f.Account,upgraded,command,new Catalog(change:r=>r with {SupportsCrafted=true}));
        var preserved=LocalItemRules.All(repaired).Single(row=>row.Template.TemplateId==30);
        Check.Equal(myth,preserved.Attributes.Mythology);
        Check.True(preserved.Raw119.AsSpan(114,5).SequenceEqual(myth.Bytes()));
        Check.Equal((ushort)50,preserved.Attributes.Durability);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,command,new Catalog(38)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account with {Selected=f.Account.Selected! with {Area=1}},before,command,catalog));
        var single=LocalEquipmentRepairRules.Plan(f.Account,before,new(2,3,14,65535,0,0),catalog);
        Check.Equal(933L,single.Gold);Check.Equal((ushort)50,LocalItemRules.All(single).Single(row=>row.Location==3).Attributes.Durability);
        Check.Equal((ushort)10,LocalItemRules.All(single).Single(row=>row.Location==0).Attributes.Durability);
        var plan=LocalEquipmentRepairRules.Plan(f.Account,before,command,catalog);
        Check.Equal(845L,plan.Gold);Check.Equal(2,LocalItemRules.All(plan).Length);
        Check.True(LocalItemRules.All(plan).All(row=>row.Attributes.Durability==row.Template.MaximumDurability));
        Check.True(LocalItemRules.All(before).Select(row=>row.InstanceId).Order().SequenceEqual(LocalItemRules.All(plan).Select(row=>row.InstanceId).Order()));
        using(var aborted=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var invalid in new[]{command with {Mode=1},command with {Quick=2},command with {Quick=1,Npc=65},command with {Npc=0},command with {Npc=1},command with {Npc=2},command with {List=3},command with {Slot=64}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,invalid,catalog));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before with {Gold=154},command,catalog));
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},
            row=>row with {Attributes=row.Attributes with {Reinforcement=1}},
            row=>row with {Detail=[1]},row=>row with {Raw119=row.Raw119.SetItem(100,1)},
            // 外网 A21 迁移装备：附魔只在属性里，原始字节是 0。
            row=>row with {Attributes=row.Attributes with {Enchantment=930003}}
        })
        {
            var odd=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(mutate));
            var fixedRows=LocalEquipmentRepairRules.Plan(f.Account,odd,command,new Catalog(change:d=>d with {SupportsCrafted=true}));
            Check.True(LocalItemRules.All(fixedRows).All(row=>row.Attributes.Durability==row.Template.MaximumDurability));
            Check.True(LocalItemRules.All(odd).All(old=>LocalItemRules.All(fixedRows).Any(row=>LocalItemRules.Same(old,
                row with {Attributes=row.Attributes with {Durability=old.Attributes.Durability}}))));
        }
        // 全部修理跳过没有修理价的装备；单独修它仍然拒绝。
        var partial=new Catalog(change:d=>d.TemplateId==30?null:d);
        var some=LocalEquipmentRepairRules.Plan(f.Account,before,command,partial);
        Check.Equal((ushort)10,LocalItemRules.All(some).Single(row=>row.Template.TemplateId==30).Attributes.Durability);
        Check.Equal((ushort)45,LocalItemRules.All(some).Single(row=>row.Template.TemplateId==20).Attributes.Durability);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,new(2,3,14,65535,0,0),partial));
        foreach(var changedCatalog in new[]{new Catalog(change:d=>d with {ResourceHash=new string('B',64)}),
            new Catalog(change:d=>d with {MaximumDurability=44}),new Catalog(change:d=>d with {CostRate=float.NaN})})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,command,changedCatalog));
        var forged=plan with {Gold=plan.Gold+1};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,forged,catalog,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan with {Receipts=before.Receipts},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan,default);});
        var entry=plan.Receipts.Single(pair=>!before.Receipts.ContainsKey(pair.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(entry.Value.Input)!;
        var cheap=input with {Items=input.Items.Select(line=>line with {Definition=line.Definition with {RepairPrice=0}}).ToImmutableArray()};
        var tampered=plan with {Gold=before.Gold,Receipts=plan.Receipts.SetItem(entry.Key,entry.Value with
            {Input=JsonSerializer.Serialize(cheap),Result=JsonSerializer.Serialize(new LocalEquipmentRepairResult(0))})};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,tampered,catalog,default);});
        await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,new CancellationToken(true));});
        using(var db=new SqliteConnection("Data Source="+f.File)){db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_repair BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'repair rollback'); END";sql.ExecuteNonQuery();}
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var db=new SqliteConnection("Data Source="+f.File)){db.Open();using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_repair";sql.ExecuteNonQuery();}
        var executor=new LocalCommerceExecutor(f.Store,catalog,new CommerceIntegrationTests.Items(),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,"Mixed bag/worn repair must enter the shared prepared commerce effect");
            Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.EquipmentRepaired,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        long revision=f.Account.Selected!.Revision;
        Check.True(ReferenceEquals(f.Assets,LocalEquipmentRepairRules.Plan(f.Account,f.Assets,command,catalog)));
        Check.Equal(revision,f.Account.Selected!.Revision);
        var saved=f.Assets;var retired=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(845L,f.Assets.Gold);
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(1,f.Assets.Receipts.Count(pair=>pair.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(retired,saved,saved,catalog,default);});
        // A21 迁移形状的装备要能真正落库，附魔保持原样。
        f.Sql("UPDATE local_item_assets SET attributes_json=json_set(json_remove(attributes_json,'$.MagicSeal'),'$.Durability',10,'$.Enchantment',930003) WHERE location=3");
        await f.Reconnect(Guid.NewGuid());
        var crafted=new Catalog(change:d=>d with {SupportsCrafted=true});
        var migrated=LocalEquipmentRepairRules.Plan(f.Account,f.Assets,command,crafted);
        using(var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,f.Assets,migrated,crafted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.All(f.Assets).Single(row=>row.Location==3).Attributes is {Durability:50,Enchantment:930003});
    }
    private static async Task Emergency()
    {
        Check.Equal(new LocalEquipmentRepairRequest(0,65535,65535,0,1),LocalEquipmentRepairPackets.Read(Convert.FromHexString("00FFFFFFFF000001")));
        var catalog=new Catalog(town:1);
        Check.Equal(4u,LocalEquipmentRepairRules.Cost(catalog.FindRepair(20)!,44,150)); // 2.51×1.5；先取整再乘会得 5
        var f=await QuestCinematicTests.Fixture.Create("emergency-repair");
        var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new(Template(30),1,new(123,10)),new(Template(20),1,new(124,10)),new(Template(20),1,new(125,20))],new(Gold:1000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // 一件穿在身上、一把放快捷栏 3 格，另一把留在背包。
        var placed=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Attributes.QualitySeed switch
            {123=>row with {Location=3,Slot=14},124=>row with {Slot=3},_=>row}));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,placed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;
        uint cost=LocalEquipmentRepairRules.Cost(catalog.FindRepair(30)!,10,150)+LocalEquipmentRepairRules.Cost(catalog.FindRepair(20)!,10,150);
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[],
            new(4001,1,0,0,0,room){ResourceHash=Hash})
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var request=new LocalEquipmentRepairCommand(1,0,65535,65535,0,1);
        async Task<LocalCommerceOutcome> Use(LocalDungeonState state,LocalEquipmentRepairCommand command,ILocalCommerceCatalog resources)
        {
            var executor=new LocalCommerceExecutor(f.Store,resources,new CommerceIntegrationTests.Items(),new FoundationExecutor());
            var ctx=f.Context();
            var snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),state)};
            var effect=await executor.ExecuteAsync(command,ctx with {Snapshot=snapshot},default);
            using var prepared=effect.Prepared;
            return (LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        }
        // 普通修理在副本里仍然拒绝；紧急修理要求房间已加载、资源里有费率。
        Check.Equal(LocalCommerceStatus.Rejected,(await Use(run,request with {Quick=0},catalog)).Result);
        foreach(var state in new[]{run with {Phase=LocalDungeonPhase.Loading},run with {InitializedRooms=[]},run with {RunId=Guid.Empty}})
            Check.Equal(LocalCommerceStatus.Rejected,(await Use(state,request,catalog)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Use(run,request,new Catalog(town:1){QuickRepairPercent=0})).Result);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before with {Gold=cost-1},request,catalog));
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var town=LocalEquipmentRepairRules.Plan(f.Account,before,request,catalog);
        Check.Equal(before.Gold-cost,town.Gold);
        var cheap=LocalEquipmentRepairRules.Plan(f.Account,before,request,new Catalog(town:1){QuickRepairPercent=100});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareEquipmentRepairAsync(f.Account,before,cheap,catalog,default);});
        var repaired=await Use(run,request,catalog);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,repaired.Result);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(before.Gold-cost,f.Assets.Gold);
        ushort Left(uint seed)=>LocalItemRules.All(f.Assets).Single(row=>row.Attributes.QualitySeed==seed).Attributes.Durability;
        Check.Equal((ushort)50,Left(123));Check.Equal((ushort)45,Left(124));Check.Equal((ushort)20,Left(125));
    }
    private static async Task LostLandTool()
    {
        var f=await QuestCinematicTests.Fixture.Create("repair-tool");
        var ticket=new LocalItemTemplate(10093456,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true};
        var seed=LocalAssetMutations.PlanGrant(f.Account,f.Assets,new(Template(30),1,new(123,10)),new(ticket,1,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,f.Assets.Items.Select(row=>row.Template.TemplateId==30?row with {Location=3,Slot=14}:row));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;
        var coupon=before.Items.Single(row=>row.Template.TemplateId==10093456);
        var request=new LocalEquipmentRepairCommand(1,3,14,coupon.Slot,0,0);
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[],
            new(4000,1,0,0,0,room){ResourceHash=Hash})
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var executor=new LocalCommerceExecutor(f.Store,new Catalog(),new CommerceIntegrationTests.Items(),new FoundationExecutor());
        async Task<LocalCommerceOutcome> Use(LocalDungeonState state,LocalEquipmentRepairCommand command)
        {
            var ctx=f.Context();
            var snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),state)};
            var effect=await executor.ExecuteAsync(command,ctx with {Snapshot=snapshot},default);
            using var prepared=effect.Prepared;
            return (LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        }
        foreach(var state in new[]{LocalDungeonState.Empty,run with {Phase=LocalDungeonPhase.Loading},run with {InitializedRooms=[]},
            run with {Definition=run.Definition! with {Id=4001}},run with {RunId=Guid.Empty}})
            Check.Equal(LocalCommerceStatus.Rejected,(await Use(state,request)).Result);
        foreach(var bad in new[]{request with {List=0,Slot=ushort.MaxValue},request with {Quick=1},request with {Npc=96}})
            Check.Equal(LocalCommerceStatus.Rejected,(await Use(run,bad)).Result);
        f.Sql("CREATE TRIGGER stop_repair BEFORE DELETE ON local_item_assets BEGIN SELECT RAISE(ABORT,'repair voucher rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Use(run,request)).Result);
        f.Sql("DROP TRIGGER stop_repair");
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var repaired=await Use(run,request);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,repaired.Result);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(before.Gold,f.Assets.Gold);
        var gear=f.Assets.Items.Single();
        Check.Equal(before.Items.Single(row=>row.Location==3).InstanceId,gear.InstanceId);
        Check.Equal((ushort)50,gear.Attributes.Durability);
        var receipt=f.Assets.Receipts.Values.Single(row=>row.Key.StartsWith("equipment-repair:",StringComparison.Ordinal));
        Check.Equal(new LocalRepairToolSource(coupon.InstanceId,10093456,run.RunId,4000),
            JsonSerializer.Deserialize<LocalEquipmentRepairInput>(receipt.Input)!.Tool);
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);var strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(effective.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            catalog.Prepare();
        }
        finally{ResourcePins.Strict=strict;}
        Check.Equal(950000u,catalog.SalePrice(3340));
        Check.Equal(150,catalog.QuickRepairPercent);
        catalog.PreheatItem(27601);
        var definition=catalog.FindRepair(27601)!;Check.True(definition is not null);
        var character=new LocalCharacter(1,0,"catalog",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,2,0,0,0,0,"");
        catalog.RequireRepair(character,ushort.MaxValue);
        catalog.RequireRepair(character with {Town=80,Area=0},ushort.MaxValue); // 切斯特小镇，净化之圣杯
        Check.Throws<InvalidDataException>(()=>catalog.RequireRepair(character with {Area=ushort.MaxValue},ushort.MaxValue));
        Check.Equal(1680,definition!.RepairPrice);Check.Equal(3,definition.Grade);Check.Equal((ushort)45,definition.MaximumDurability);
        Check.Equal(0.08415f,definition.CostRate);Check.Equal(113u,LocalEquipmentRepairRules.Cost(definition,0));
        // 传承成长装备的修理价随等级变化。
        catalog.PreheatItem(100230437);
        var heirloom=catalog.FindRepair(100230437)!;
        Check.Equal(new LocalEquipmentRepairGrowth(1,80,3,3920),heirloom.Growth!);
        Check.Equal((3,3920),(heirloom.At(1).Grade,heirloom.At(1).RepairPrice));Check.Equal((82,48216),(heirloom.At(100).Grade,heirloom.At(100).RepairPrice));
        Check.True(definition.SupportsCrafted,"Actual native100 upgrade and amplify repair multipliers must all be1 before permitting crafted repairs");
        return Task.CompletedTask;
    }
}

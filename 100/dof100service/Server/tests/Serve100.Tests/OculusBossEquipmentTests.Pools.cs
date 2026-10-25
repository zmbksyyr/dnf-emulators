using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class OculusBossEquipmentTests
{
    private const string LegacyEquipmentPolicy="OculusBossEquipment/user-authorized-wisdom-reference;PVF-area78-pools2-3;one-exclusive-draw/v1";
    private static string PoolText(string epic,string mythic="",string extra="")
        =>"[drop area]\n78\n[drop epic item list]\n2 "+epic+"\n[/drop epic item list]\n"
            +extra+"[drop epic item list]\n3 "+mythic+"\n[/drop epic item list]\n[/drop area]";

    private static Task NativePoolRows()
    {
        var pools=LocalOculusBossEquipmentCatalog.ReadPools(PoolText("120 1 999 2 120 1 121 0",extra:
            "[drop epic item list]\n2 121 999\n[/drop epic item list]\n"),78);
        Check.True(pools[2].SequenceEqual(new (uint,uint)[]{(120,1),(999,2),(120,1),(121,0)}));
        Check.True(pools[3].IsEmpty);
        Check.Equal(0U,LocalOculusBossEquipmentCatalog.ReadPools(PoolText("0 0"),78)[2][0].Weight);
        foreach(string body in new[]{"120","120 -1","-1 1","120 x","120 2147483647 121 2147483647 122 2"})
            Check.Throws<InvalidDataException>(()=>LocalOculusBossEquipmentCatalog.ReadPools(PoolText(body),78));
        Check.Throws<InvalidDataException>(()=>LocalOculusBossEquipmentCatalog.ReadPools(PoolText("120 1"),77));
        return Task.CompletedTask;
    }

    private static Task WeightedPoolPlans()
    {
        const string equipment="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n100\n[rarity]\n4\n[durability]\n45\n";
        string Archive(string label,string table)
        {
            byte[] Text(string value)=>Encoding.ASCII.GetBytes(value);
            return ResourceCacheTests.Write(label,
                ("etc/supportdropsystem.etc",Text("[info]\n[dungeon index]\n100000151\n[/dungeon index]\n[area]\n78 1\n[/area]\n[/info]"),0),
                ("etc/helldropepicitemtable.etc",Text(table),0),
                ("list/equipment.lst",Text("120 `equipment/one.equ`\n121 `equipment/zero.equ`"),0),
                ("equipment/one.equ",Text(equipment),0),
                // Unselected zero-weight file is deliberately unsupported.
                ("equipment/zero.equ",Text("[unsupported]"),0),
                ("etc/customability/mythoptions.etc",Text("[custom ability type]\n`mythology enchant`\n"),0),
                ("etc/customability/mythoptions.lst",Text(" \n"),0));
        }
        string path=Archive("oculus-pool-weights",PoolText("120 1 999 2 120 1 121 0",extra:
            "[drop epic item list]\n2 121 999\n[/drop epic item list]\n"));
        using(var provider=new PvfResourceProvider(path))
        {
            var items=new LocalPvfItemTemplates(provider);var catalog=new LocalOculusBossEquipmentCatalog(provider,items);
            Check.Equal(4,catalog.Prepare());Check.True(items.Get(121) is null);
            for(uint point=0;point<4;point++)
            {
                int calls=0;
                var plan=catalog.Plan(Guid.Empty,402,bound=>
                {
                    int index=calls++;Check.Equal(index==0?1_000_000U:index==1?4U:999999998U,bound);
                    return index==0?600U:index==1?point:0;
                });
                LocalOculusBossEquipmentRules.Validate(plan);
                Check.Equal(4U,plan.TotalWeight);Check.Equal(point,plan.Draw);
                if(point is 0 or 3)
                {
                    Check.Equal(120U,plan.Reward!.Template!.TemplateId);Check.True(plan.UnavailableItem is null);
                    Check.Equal(point,plan.Start);Check.Equal(1U,plan.Weight);Check.Equal(3,calls);
                }
                else
                {Check.True(plan.Reward is null);Check.Equal((uint?)999,plan.UnavailableItem);Check.Equal(1U,plan.Start);Check.Equal(2U,plan.Weight);Check.Equal(2,calls);}
            }
        }
        path=Archive("oculus-disabled-pool",PoolText("120 0"));
        using(var provider=new PvfResourceProvider(path))
        {
            var items=new LocalPvfItemTemplates(provider);var catalog=new LocalOculusBossEquipmentCatalog(provider,items);
            Check.Equal(1,catalog.Prepare());Check.True(items.Get(120) is null);
            foreach(uint outcome in new[]{0U,600U})
            {
                int calls=0;var plan=catalog.Plan(Guid.Empty,402,bound=>{Check.Equal(1_000_000U,bound);calls++;return outcome;});
                Check.Equal(1,calls);Check.True(plan.EmptyPool&&plan.Reward is null);Check.Equal(outcome==0?(byte)3:(byte)2,plan.Pool);
                LocalOculusBossEquipmentRules.Validate(plan);
            }
        }
        return Task.CompletedTask;
    }

    private static LocalOculusBossEquipmentPlan EmptyEquipment(bool emptyPool)
        =>emptyPool?new(LocalOculusBossEquipmentRules.Policy,new('C',64),100000,600,600,2,0,0,0,0,null){EmptyPool=true}
            :new(LocalOculusBossEquipmentRules.Policy,new('C',64),100000,600,600,2,5,2,1,3,null){UnavailableItem=999};

    private static Task EmptyEquipmentProofs()
    {
        var legacy=Mythic() with {Policy=LegacyEquipmentPolicy};LocalOculusBossEquipmentRules.Validate(legacy);
        string json=JsonSerializer.Serialize(legacy);Check.True(!json.Contains("EmptyPool",StringComparison.Ordinal)&&!json.Contains("UnavailableItem",StringComparison.Ordinal));
        Check.Equal(json,JsonSerializer.Serialize(JsonSerializer.Deserialize<LocalOculusBossEquipmentPlan>(json)));
        foreach(bool empty in new[]{true,false})
        {
            var plan=EmptyEquipment(empty);LocalOculusBossEquipmentRules.Validate(plan);
            foreach(var forged in new[]{plan with {Policy=LegacyEquipmentPolicy},plan with {Reward=Mythic().Reward},plan with {Pool=0},
                plan with {EmptyPool=false,UnavailableItem=null},plan with {EmptyPool=true,UnavailableItem=999}})
                Check.Throws<InvalidDataException>(()=>LocalOculusBossEquipmentRules.Validate(forged));
        }
        return Task.CompletedTask;
    }

    private static async Task EmptyEquipmentPersistence()
    {
        foreach(bool empty in new[]{true,false})
        {
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true);
            OculusBossDropTests.Configure(f);var equipment=new Catalog(EmptyEquipment(empty));f.BossEquipment=equipment;
            await f.EnterOwner();await OculusBossDropTests.FinalRoom(f,2);
            var death=await OculusBossDropTests.Kill(f);Check.Equal(LocalDungeonCombatStatus.Accepted,death.Result);
            Check.True(death.Drops.All(drop=>drop.Reward.Template?.TemplateId==10312874));
            int calls=equipment.Calls;Check.Equal(LocalDungeonCombatStatus.Replay,(await OculusBossDropTests.Kill(f)).Result);Check.Equal(calls,equipment.Calls);
            var store=new SqliteStateStore(f.Database);var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
            var assets=await store.ReadAssetsAsync(account,f.Token);var run=f.Owner.Snapshot.Get<LocalDungeonState>()!;
            var restored=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,run.Room!,death.Actor);
            Check.Equal(EmptyEquipment(empty),restored.OculusBossPolicy!.Equipment);
        }
    }
}

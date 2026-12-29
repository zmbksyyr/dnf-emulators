using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static Task PreyPackets()
    {
        byte[] upgrade=[23,0,1,0,0,0,1,10,5,0,2,0,0,0,1];
        Check.Equal(new LocalPreyRequest(23,1,Target:2,Amplified:1,Level:10,Forge:5,Emblems:1),LocalPreyCraftPackets.Read(1556,upgrade));
        Check.Throws<ProtocolException>(()=>LocalPreyCraftPackets.Read(1556,[..upgrade[..14],2]));
        Check.Bytes([1,23,0,2,0,0,0,0],LocalPreyCraftPackets.Success(1556,23,2));
        foreach(ushort opcode in new ushort[]{1596,1636})
        {
            Check.Equal(new LocalPreyRequest(23,1,24,2),LocalPreyCraftPackets.Read(opcode,[23,0,1,0,0,0,24,0,2,0,0,0]));
            Check.Throws<ProtocolException>(()=>LocalPreyCraftPackets.Read(opcode,upgrade));
            Check.Bytes([1,23,0,2,0,0,0],LocalPreyCraftPackets.Success(opcode,23,2));
        }
        Check.Equal(new LocalPreyRequest(23,1,Index:1,Effect:44),LocalPreyCraftPackets.Read(1597,[23,0,1,0,0,0,1,44,0]));
        Check.Throws<ProtocolException>(()=>LocalPreyCraftPackets.Read(1597,[23,0,1,0,0,0,0,44,1]));
        Check.Bytes([1],LocalPreyCraftPackets.Success(1597,23,1));
        foreach(ushort op in new ushort[]{1556,1596,1636,1597})Check.Equal(1,LocalEquipmentCraftModule.Routes().Count(r=>r.Key.Opcode==op));
        return Task.CompletedTask;
    }

    internal static async Task PreyTransfers()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var catalog=new LocalEquipmentCraftCatalog(pvf,items:items);
        const uint coat=100050792,epic=100050817,neck=100300946,product=100301034,other=100301035,
            oldWeapon=101000783,first=101000805,second=101000806,ore=10306750,refined=10158964,energy=10309021,
            obsidian=10308559,goldCube=10099775;
        uint[] all=[coat,neck,product,100312744,100322623,oldWeapon,second,ore,refined,energy,obsidian,goldCube];
        items.Prepare(all);
        LocalItemTemplate Template(uint id)
        {
            if(items.Get(id) is {} t)return t;
            items.PrepareGm(id);return items.GetGm(id)??throw new InvalidDataException($"No Prey test item {id}");
        }
        var f=await QuestCinematicTests.Fixture.Create("prey-forge");
        var actor=f.Account.Selected!;
        await f.Save(actor with {Level=100,Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
            {Cleared=actor.Gameplay.Quests.Cleared.Add(6201,1)}}});
        var armor=new LocalItemAsset(Guid.NewGuid(),Template(coat),1,0,25,new(1234,1),[..new byte[119]],[]);
        InsertCraftRows(f,LocalEquipmentCraftRules.WithAttributes(armor,armor.Attributes with {Reinforcement=11}));
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var grants=all.Skip(1).Select(id=>
        {
            var t=Template(id);
            return t.Kind==LocalItemKind.Stackable?new LocalAssetGrant(t,id==obsidian?300u:100u,new(0,0)):
                new LocalAssetGrant(t,1,new(1000,t.MaximumDurability));
        });
        var grant=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[..grants],new(Gold:8000000));
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,items,new FoundationExecutor());
        LocalItemAsset Gear(uint id)=>Item(f.Assets,id);
        LocalEquipmentCraftCommand Upgrade(uint from,uint to,byte level=0)=>new(1,LocalEquipmentCraftMethod.PreyUpgrade,0,Gear(from).Slot,from)
            {InheritTargetId=to,PreySelection=new(false,level,0,true,true)};
        LocalEquipmentCraftPlan Plan(LocalEquipmentCraftCommand command)=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command,catalog,items,0);
        async Task Apply(LocalEquipmentCraftCommand command)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            Check.True(prepared!=null,$"{command.Method} {command.TemplateId} "+(effect.Outcome as LocalEquipmentCraftOutcome)?.Reason);
            var outcome=(LocalEquipmentCraftOutcome)prepared!.Success.Outcome!;
            Check.True(prepared.Commit() is null);
            f.Account=outcome.Account;
            await f.Reconnect(Guid.NewGuid());
        }
        var up=Upgrade(coat,epic,11);
        catalog.PreparePrey(up,Gear(coat));
        Check.Throws<InvalidDataException>(()=>Plan(up));
        await f.Position(38,0,2062,160);
        long initial=f.Assets.Gold;
        Check.Equal(initial-800000,Plan(Upgrade(coat,epic,10)).Assets.Gold);
        Check.Throws<InvalidDataException>(()=>Plan(Upgrade(coat,epic,9)));
        await Apply(up);
        Check.Equal(initial-1200000,f.Assets.Gold);Check.Equal(armor.InstanceId,Gear(epic).InstanceId);
        Check.Equal(20u,Gear(ore).Count);Check.Throws<InvalidDataException>(()=>Plan(up));

        await f.Position(60,1,1030,190);
        var fusion=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.PreyFusion,0,Gear(neck).Slot,neck,SourceSlot:Gear(product).Slot)
            {InheritTargetId=product};
        var necklace=Gear(neck).InstanceId;
        catalog.PreparePrey(fusion,Gear(neck));
        Check.Throws<InvalidDataException>(()=>Plan(fusion with {SourceSlot=Gear(100312744).Slot}));
        await Apply(fusion);Check.Equal(necklace,Gear(product).InstanceId);Check.Equal(80u,Gear(refined).Count);
        await Apply(Upgrade(product,other));Check.Equal(necklace,Gear(other).InstanceId);
        await Apply(Upgrade(oldWeapon,first));Check.Equal(120u,Gear(obsidian).Count);Check.Equal(75u,Gear(refined).Count);
        var imprint=new LocalEquipmentCraftCommand(3,LocalEquipmentCraftMethod.PreyImprint,0,Gear(first).Slot,first,SourceSlot:Gear(second).Slot)
            {InheritTargetId=second};
        var sword=Gear(first).InstanceId;
        await Apply(imprint);Check.Equal(sword,Gear(second).InstanceId);Check.Equal(85u,Gear(goldCube).Count);
        Check.Equal(initial-4300000,f.Assets.Gold);
        var dark=new LocalEquipmentCraftCommand(4,LocalEquipmentCraftMethod.DarkRevelation,0,Gear(second).Slot,second,Selection:0,Mode:11);
        catalog.PreparePrey(dark,Gear(second));
        Check.Throws<InvalidDataException>(()=>Plan(dark));
        foreach(uint id in new uint[]{other,100312744,100322623})
        {
            var gear=Gear(id);
            f.Sql($"UPDATE local_item_assets SET location=3,slot={gear.Template.WornSlot} WHERE instance_id='{gear.InstanceId:N}'");
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Throws<InvalidDataException>(()=>Plan(dark with {Selection=1}));
        await Apply(dark);Check.Equal((byte)11,Gear(second).Raw119[114]);Check.Equal(74u,Gear(refined).Count);
        Check.Throws<InvalidDataException>(()=>Plan(dark));
        var weapon=Gear(second);
        Check.Bytes([11,0,0,0,0],LocalEquipmentPackets.NativeActorRow(new(12,second,1000,weapon.Attributes.Durability,weapon.Raw119.ToArray()))[62..67]);
        await Apply(dark with {Mode=44});Check.Equal((byte)44,Gear(second).Raw119[114]);
        await Apply(dark with {Mode=0});Check.Equal((byte)0,Gear(second).Raw119[114]);Check.Equal(118u,Gear(obsidian).Count);
        Check.Equal(83u,Gear(goldCube).Count);Check.Equal(73u,Gear(refined).Count);
    }
}

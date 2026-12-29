using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static Task TransferPackets()
    {
        static byte[] Hex(string s)=>Convert.FromHexString(s);
        byte[] carve=Hex("001900785634121B0067452301010001");
        Check.Equal(new LocalCarveRequest(0,25,0x12345678,27,0x1234567,1,0),LocalEquipmentTransferPackets.ReadCarve(carve));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadCarve(carve[..15]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadCarve([1,..carve[1..]]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadCarve([..carve[..15],0]));
        Check.Bytes(Hex("0101190078563412"),LocalEquipmentTransferPackets.Carved(1,25,0x12345678));
        byte[] drawing=Hex("42007856341219006745230101FFFFFFFF0000");
        Check.Equal(new LocalConversionRequest(66,0x12345678,25,0x1234567,1),LocalEquipmentTransferPackets.ReadConversion(drawing));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadConversion(drawing[..17]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadConversion([..drawing[..18],255]));
        Check.Bytes(Hex("0100020042000100000000700164000000"),LocalEquipmentTransferPackets.Converted(false,[new(66,1),new(368,100)]));
        byte[] force=Hex("4200E6040000030E002899010000");
        Check.Equal(new LocalBreathRequest(66,1254,3,14,104744,0),LocalEquipmentTransferPackets.ReadBreath(force));
        Check.Throws<ProtocolException>(()=>LocalEquipmentTransferPackets.ReadBreath(force[..13]));
        Check.Bytes(Hex("014200030001030E0000"),LocalEquipmentTransferPackets.Refined(66,3,3,14));
        var raw=new byte[119];raw[39]=2;raw[60]=1;raw.AsSpan(61,8).Fill(255);raw[56]=10;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(40),1254);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(44),1301);
        raw[50]=raw[51]=2;raw[52]=raw[53]=14;raw[55]=4;
        var actor=LocalEquipmentPackets.NativeActorRow(new(14,105000,1,28,raw));
        Check.Equal(LocalEquipmentPackets.NativeActorRowWidth+20,actor.Length);
        Check.Bytes(Hex("02E604000000020E001505000000020E040A00000001FFFFFFFF"),actor[30..56]);
        foreach(ushort opcode in new ushort[]{1721,1722,271,370})Check.True(LocalEquipmentCraftModule.Routes().Count(p=>p.Key.Opcode==opcode)==1);
        return Task.CompletedTask;
    }

    internal static async Task Transfers()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(pvf);
        var catalog=new LocalEquipmentCraftCatalog(pvf,items:items);
        const uint coat=100050817,epic=100050927,legend=100050887,ore=10312876,stone=10313617,crystal=10313058;
        const uint set=100050801,plan=10305605,finished=100050802,breath=1254,green=1301,rift=105000;
        const uint low=1229,high=1230,ancient=100000,advanced=100180,enchanted=100050243,sacred=10149520;
        uint[] ids=[coat,epic,legend,ore,stone,crystal,set,plan,finished,breath,green,rift,low,high,ancient,advanced,
            3290,3262,3137,3155,100050950,10315591,3167,enchanted,sacred,10149509,10099773,10100116,10100115];
        items.Prepare(ids);
        LocalItemAsset Row(uint id,ushort slot,uint count=1,byte stage=0)
        {
            var t=items.Get(id)??throw new InvalidDataException($"No test item {id}");
            var row=new LocalItemAsset(Guid.NewGuid(),t,count,0,slot,new(t.Kind==LocalItemKind.Stackable?0u:1000u,t.MaximumDurability),[..new byte[119]],[]);
            return stage==0?row:LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=stage,Enchantment=111,EnchantUpgradeCount=2});
        }
        var f=await QuestCinematicTests.Fixture.Create("gear-transfers");
        var hero=f.Account.Selected!;
        await f.Save(hero with {Level=100,Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {GrowType=2},
            Quests=hero.Gameplay.Quests with {Cleared=hero.Gameplay.Quests.Cleared.Add(12124,1)}}});
        await f.Position(40,3,599,124);
        var donor=Row(coat,22,stage:12);
        donor=donor with {Raw119=donor.Raw119.SetItem(60,2)};
        var raw=donor.Raw119.ToArray();raw.AsSpan(61,8).Fill(255);donor=donor with {Raw119=[..raw]};
        var gemstone=Row(enchanted,29,stage:5);
        gemstone=gemstone with {Attributes=gemstone.Attributes with {MagicSeal=new(new(4,2,3),null,null,0,1,gemstone.Template.ResourceHash)}};
        InsertCraftRows(f,donor,Row(epic,23),Row(legend,24),Row(set,25,stage:7),Row(rift,26),Row(ancient,27,stage:3),
            Row(100050950,28,stage:13),gemstone,Row(plan,90),Row(breath,91,2),Row(green,92,2),Row(high,93),Row(low,94),Row(10315591,95,2),Row(sacred,96),
            Row(ore,121,500),Row(stone,122,50),Row(crystal,123,4000),Row(3290,124,100),Row(3137,126,40),
            Row(3155,127,20),Row(3167,128,300),Row(10149509,129,10));
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        // 共用材料必须经真实入包事务进入账号表，不能直接写普通背包表的同名格。
        var grants=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(items.Get(3262)!,300,new(0,0)),
            new(items.Get(10099773)!,12,new(0,0)),new(items.Get(10100116)!,24,new(0,0)),new(items.Get(10100115)!,36,new(0,0))],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grants,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)368,Item(f.Assets,3262).Slot);
        int draw=0;
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,items,new FoundationExecutor(),()=>draw);
        LocalEquipmentCraftPlan Plan(LocalAssetsSnapshot assets,LocalEquipmentCraftCommand command)
            =>LocalEquipmentCraftRules.Plan(f.Account,assets,command,catalog,items,draw);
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
        var carve=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Carve,0,22,coat,SourceSlot:23,Selection:1){InheritTargetId=epic};
        catalog.PrepareTransfer(carve);
        var first=f.Assets;
        var capped=Plan(first,carve with {Selection=0}).Assets;
        Check.Equal(49u,Item(capped,stone).Count);
        Check.Equal((byte)10,Item(capped,epic).Attributes.Reinforcement);
        Check.Throws<InvalidDataException>(()=>Plan(Replace(first,stone,x=>x with {Count=13}),carve));
        foreach(uint id in new[]{coat,epic,ore,stone})
            Check.Throws<InvalidDataException>(()=>Plan(Replace(first,id,x=>x with {Attributes=x.Attributes with {Locked=true}}),carve));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,first,f.Account.Selected!,
            Replace(capped,ore,x=>x with {Count=x.Count+1}),catalog,items));
        await Apply(carve);
        Check.True(Item(f.Assets,coat).InstanceId==donor.InstanceId&&Item(f.Assets,coat).Raw119[60]==0);
        Check.True(Item(f.Assets,epic).Attributes is {Reinforcement:12,Enchantment:111,EnchantUpgradeCount:2,BanTransportStone:true});
        Check.Equal((byte)2,Item(f.Assets,epic).Raw119[60]);Check.Equal(36u,Item(f.Assets,stone).Count);
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,carve));
        var inherit=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Inherit,0,23,epic,SourceSlot:24)
            {InheritTargetId=legend,InheritDeviceId=uint.MaxValue};
        await Apply(inherit);
        Check.Equal(400u,Item(f.Assets,ore).Count);Check.Equal((byte)12,Item(f.Assets,legend).Attributes.Reinforcement);
        var upgrade=carve with {Sequence=3,Slot=24,TemplateId=legend,SourceSlot=ushort.MaxValue,Selection=0,Mode=1};
        catalog.PrepareTransfer(upgrade);
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,upgrade));
        await f.Position(80,0,1063,155);
        var special=upgrade with {TemplateId=100050950,Slot=28};
        catalog.PrepareTransfer(special);
        var specialResult=Plan(f.Assets,special).Assets;
        Check.Equal(2150u,Item(specialResult,crystal).Count);Check.Equal(36u,Item(specialResult,stone).Count);
        var normal=upgrade with {TemplateId=coat,Slot=22};
        catalog.PrepareTransfer(normal);
        Check.Equal(35u,Item(Plan(f.Assets,normal).Assets,stone).Count);
        await Apply(upgrade);
        Check.Equal(300u,Item(f.Assets,ore).Count);Check.Equal(2000u,Item(f.Assets,crystal).Count);
        Check.True(f.Assets.Items.Single(x=>x.Slot==24) is {Template.TemplateId:epic,Attributes.Reinforcement:12});

        LocalEquipmentCraftCommand Book(ushort slot,uint id,short material,uint ticket)
            =>new(4,LocalEquipmentCraftMethod.Convert,0,slot,id,material){BookItemId=ticket};
        var weaving=Book(25,set,90,plan);
        await Apply(weaving);
        Check.True(Item(f.Assets,finished).Attributes is {Reinforcement:7,EnchantUpgradeCount:2});
        Check.Equal(200u,Item(f.Assets,3262).Count);Check.Equal(20u,Item(f.Assets,3137).Count);Check.Equal(10u,Item(f.Assets,3155).Count);
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,weaving));
        var simple=Book(27,ancient,94,low);
        catalog.PrepareTransfer(simple);
        Check.True(Item(Plan(f.Assets,simple).Assets,advanced).Attributes is {Enchantment:0,Reinforcement:0});
        await Apply(Book(27,ancient,93,high));
        Check.True(Item(f.Assets,advanced).Attributes is {Reinforcement:3,Enchantment:111});
        Check.Equal(75u,Item(f.Assets,3290).Count);
        var rebirth=Book(28,100050950,95,10315591);
        var saved=Item(f.Assets,100050950);draw=10000;await Apply(rebirth);
        Check.True(LocalItemRules.Same(saved,Item(f.Assets,100050950)));
        Check.Equal(1u,Item(f.Assets,10315591).Count);draw=9999;await Apply(rebirth with {Sequence=6});
        Check.True(Item(f.Assets,100050952).Attributes is {Reinforcement:0,Enchantment:111,EnchantUpgradeCount:2});
        var convert=Book(29,enchanted,96,sacred);
        var previous=f.Assets;
        await Apply(convert);
        Check.True(Item(f.Assets,100050640).Attributes is {Reinforcement:0,MagicSeal:null,Enchantment:0});
        var forged=Replace(previous,enchanted,x=>x with {Attributes=x.Attributes with {MagicSeal=null}});
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.ValidateTransition(f.Account,previous,f.Account.Selected!,forged,
            ImmutableHashSet.Create(donor.InstanceId)));

        var red=new LocalEquipmentCraftCommand(7,LocalEquipmentCraftMethod.ChronicleBreath,0,26,rift,91,Selection:0){BookItemId=breath};
        var second=red with {Sequence=8,MaterialSlot=92,BookItemId=green,Selection=4};
        await Apply(red);catalog.PrepareTransfer(second);
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,red with {Selection=1}));
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,second with {Selection=3}));
        await Apply(second);
        var core=Item(f.Assets,rift).Raw119;
        Check.True(core[39]==2&&core[48]==0&&core[50]==2&&core[52]==14&&core[54]==0&&core[55]==4);
        Check.Equal(1u,Item(f.Assets,green).Count);Check.Equal(1u,Item(f.Assets,breath).Count);
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets,second));
    }
}

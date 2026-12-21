using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task GiftBatchRules()
    {
        Check.Equal(2u,LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("410002000000")).OpenCount);
        Check.Equal(2u,LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("4100020000000000")).OpenCount);
        var (account,before)=GiftState();
        var box=before.Items.Single() with {Count=3};
        var material=GiftRow(GiftTemplate(GiftMaterialId),121,4);
        before=before with {Items=[box,material]};
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,RandomReward(1)),new(1,RandomReward(3))]))
            with {Materials=[new(GiftMaterialId,2)],Usage=new(DailyLimit:2,WeeklyLimit:3)};
        int draws=0;
        LocalGiftBoxPlan Plan(uint count,LocalGiftBoxDefinition rule)=>
            LocalGiftBoxRules.Plan(account,before,65,[],rule,GiftNow,random:_=>(ulong)draws++,openCount:count);
        Check.Throws<InvalidDataException>(()=>Plan(0,definition));
        Check.Throws<InvalidDataException>(()=>Plan(4,definition with {Materials=[],Usage=null}));
        Check.Throws<InvalidDataException>(()=>Plan(3,definition with {Materials=[]}));
        Check.Throws<InvalidDataException>(()=>Plan(3,definition with {Usage=null}));
        Check.Throws<InvalidDataException>(()=>Plan(2,definition with {Usage=new(ConsumeSource:false)}));
        Check.Throws<InvalidDataException>(()=>Plan(2,GiftDefinition(-1)));
        Check.Equal(0,draws);
        var opened=Plan(2,definition);
        Check.Equal(2,draws);Check.Equal(4u,opened.Rewards.Single().Count);
        Check.Equal(2u,opened.Character.Gameplay.GiftBoxUses[GiftBoxId].DailyCount);
        Check.Equal(2u,opened.Character.Gameplay.GiftBoxUses[GiftBoxId].WeeklyCount);
        Check.Equal(1u,opened.Assets.Items.Single(row=>row.Template.TemplateId==GiftBoxId).Count);
        Check.Equal(4u,opened.Assets.Items.Single(row=>row.Template.TemplateId==GiftStackId).Count);
        Check.True(opened.Assets.Items.All(row=>row.Template.TemplateId!=GiftMaterialId));
        Check.Equal(3u,before.Items.Single(row=>row.Template.TemplateId==GiftBoxId).Count);
        return Task.CompletedTask;
    }

    private static Task GiftBatchCoinRules()
    {
        var (account,before)=GiftState();
        var box=before.Items.Single() with {Count=3};
        before=before with {Items=[box],Coin=uint.MaxValue-2L};
        var coin=GiftCoins(1);
        var pool=new LocalGiftBoxRandomPool(1,[new(1000,coin)]);
        int draws=0;
        LocalGiftBoxPlan Plan(uint count,params LocalGiftBoxRandomPool[] pools)=>
            LocalGiftBoxRules.Plan(account,before,65,[],RandomGift(pools),GiftNow,random:_=>{draws++;return 0;},openCount:count);
        Check.Throws<InvalidDataException>(()=>Plan(3,pool));
        Check.Throws<InvalidDataException>(()=>Plan(2,pool,new(1,[new(1,RandomReward(1))])));
        Check.Throws<InvalidDataException>(()=>Plan(2,pool with {Entries=[new(1,coin),new(1,RandomReward(1))]}));
        foreach(var bad in new[]{coin with {Wallet=new(Gold:1,Coin:1)},coin with {Wallet=new(Coin:2)},
            coin with {TemplateId=0,Wallet=new(Gold:1)},coin with {Template=GiftTemplate(GiftStackId)}})
            Check.Throws<InvalidDataException>(()=>Plan(2,pool with {Entries=[new(1,bad)]}));
        Check.Equal(0,draws);
        var opened=Plan(2,pool);
        Check.Equal(2,draws);Check.Equal((long)uint.MaxValue,opened.Assets.Coin);
        Check.Equal(2u,opened.Rewards.Single().Count);Check.Equal(2L,opened.Rewards.Single().Wallet!.Coin);
        Check.Equal(1u,opened.Assets.Items.Single().Count);Check.Equal(box.InstanceId,opened.Assets.Items.Single().InstanceId);
        Check.Equal(uint.MaxValue-2L,before.Coin);Check.Equal(3u,before.Items.Single().Count);
        return Task.CompletedTask;
    }

    private static async Task GiftBatchCoinTcp()
    {
        string folder=Path.Combine(Program.Work,"batch-coin-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1000,GiftCoins(1))]));
        await using var fixture=await Fixture.Create(folder,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        using var socket=await fixture.Open();await Enter(socket);
        await Send(socket,64,CommerceTests.CashCartBody(900001,900001,900001),995);
        for(int i=0;i<3;i++)await Expected(socket,1,64,995);
        await Expected(socket,0,53,995);await Expected(socket,0,13,995);
        string facts=CashCartFacts(path);
        await Send(socket,160,Convert.FromHexString("0300040000000000"),996);
        Check.Equal((byte)0,(await Expected(socket,1,160,996)).Body[0]);Check.Equal(facts,CashCartFacts(path));
        for(int attempt=0;attempt<2;attempt++)
        {
            await Send(socket,160,Convert.FromHexString("0300020000000000"),997);
            Check.Bytes(Convert.FromHexString("010061AE0A0003000200000000000000010001000000020000000000"),(await Expected(socket,1,160,997)).Body);
            var bag=(await Expected(socket,0,13,997)).Body;
            AssertBag(bag,500,0);Check.Equal(5+3*119,bag.Length);
            Check.Bytes(Convert.FromHexString("01000100000002000000"),bag.AsSpan(5+119,10).ToArray());
            Check.Bytes(Convert.FromHexString("030061AE0A0001000000"),bag.AsSpan(5+2*119,10).ToArray());
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2L,saved.Coin);Check.Equal(1u,saved.Items.Single().Count);
            if(attempt==0)facts=CashCartFacts(path);else Check.Equal(facts,CashCartFacts(path));
        }
    }

    private static Task GiftBatchNativeMaterial()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var wire=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("5B00010000000000"));
            var open=new LocalCashPackageOpenCommand(1,wire.Slot){RequestOpcode=160,RandomRequest=wire.Random,OpenCount=wire.OpenCount};
            var (account,before)=GiftState();
            var material=GiftTemplate(GiftMaterialId) with {TemplateId=10312874,StackLimit=uint.MaxValue};
            var added=GiftRow(material,133,100);
            var assets=before with {Items=[added]};
            var outcome=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,assets,[new(added.InstanceId,10312874,0,133,100)])
            {
                OpenedBoxTemplate=490017630,SingleGiftSourceSlot=91,GiftRewards=[new(10312874,100,material){AttachType=1}]
            };
            var result=LocalCommerceModule.MaterialGiftResult(open,outcome)??throw new InvalidDataException("Missing ordinary material projection");
            Check.Bytes(Convert.FromHexString("01005E13351D5B0001000000000000000100AA5C9D00640000000000"),result.Ack);
            Check.Equal(3+2*153,result.Delta.Length);
            Check.Bytes(Convert.FromHexString("0002005B00FFFFFFFF"),result.Delta[..9]);
            Check.Bytes(Convert.FromHexString("8500AA5C9D0064000000"),result.Delta[156..166]);
            Check.Equal((byte)45,result.Common[0]);Check.Equal((byte)44,result.Collection[0]);
            // A merged stack shows the awarded quantity in ACK160 and its absolute value in N14.
            var merged=assets with {Items=[added with {Count=240},GiftRow(GiftTemplate(GiftBoxId),91,3)]};
            var repeat=LocalCommerceModule.MaterialGiftResult(open,outcome with {Assets=merged,OpenedBoxTemplate=GiftBoxId})??throw new InvalidDataException();
            Check.Bytes(result.Ack[6..],repeat.Ack[6..]);
            Check.Bytes(Convert.FromHexString("8500AA5C9D00F0000000"),repeat.Delta[156..166]);
            Check.True(LocalCommerceModule.MaterialGiftResult(open,outcome with {SingleGiftSourceSlot=null}) is null);
            Check.True(LocalCommerceModule.MaterialGiftResult(open,outcome with {GiftGold=1}) is null);
            Check.True(LocalCommerceModule.MaterialGiftResult(open,outcome with {GiftRewards=[outcome.GiftRewards[0] with {AttachType=5}]}) is null);
            Check.True(LocalCommerceModule.MaterialGiftResult(open,outcome with {GiftRewards=outcome.GiftRewards.Add(outcome.GiftRewards[0])}) is null);
            Check.True(LocalCommerceModule.MaterialGiftResult(open with {RandomRequest=false},outcome) is null);
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }

    private static async Task GiftBatchTcp()
    {
        string folder=Path.Combine(Program.Work,"batch-gift-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        var definition=RandomGift(new LocalGiftBoxRandomPool(1,[new(1,new(GiftMaterialId,3,GiftTemplate(GiftMaterialId)){AttachType=5})]));
        await using var fixture=await Fixture.Create(folder,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        using var socket=await fixture.Open();await Enter(socket);
        foreach(ushort seq in new ushort[]{991,992})
        {
            await Send(socket,64,CommerceTests.CashCartBody(900001),seq);
            await Expected(socket,1,64,seq);await Expected(socket,0,53,seq);await Expected(socket,0,13,seq);
        }
        string before=CashCartFacts(path);
        await Send(socket,160,Convert.FromHexString("0300030000000000"),993);
        Check.Equal((byte)0,(await Expected(socket,1,160,993)).Body[0]);Check.Equal(before,CashCartFacts(path));
        foreach(int attempt in new[]{0,1})
        {
            await Send(socket,160,Convert.FromHexString("0300020000000000"),994);
            Check.Bytes(Convert.FromHexString("010061AE0A0003000200000000000000010063AE0A00060000000005"),(await Expected(socket,1,160,994)).Body);
            AssertBag((await Expected(socket,0,13,994)).Body,500,0);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(6u,saved.Items.Single().Count);Check.Equal(GiftMaterialId,saved.Items.Single().Template.TemplateId);
            if(attempt==0)before=CashCartFacts(path);else Check.Equal(before,CashCartFacts(path));
        }
    }
}

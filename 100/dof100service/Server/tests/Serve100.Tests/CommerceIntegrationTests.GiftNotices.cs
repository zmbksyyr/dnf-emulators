using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task GiftNoticeRules()
    {
        Check.Bytes(Convert.FromHexString("02013412040302014433221105"),
            LocalGiftNoticePackets.Opened(0x1234,0x01020304,0x11223344,5));
        Check.Bytes(Convert.FromHexString("03013412443322110002000000"),
            LocalGiftNoticePackets.VendingMachine(0x1234,0x11223344,2));
        Check.Bytes(Convert.FromHexString("04013412443322110403020105"),
            LocalGiftNoticePackets.MultiBox(0x1234,0x01020304,0x11223344,5));
        Check.Bytes(Convert.FromHexString("073412040302014433221105"),
            LocalGiftNoticePackets.UpgradedGift(0x1234,0x01020304,0x11223344,5));
        Check.Bytes(Convert.FromHexString("1204000000D6D0CEC40403020144332211"),
            LocalGiftNoticePackets.NamedGift("中文",0x01020304,0x11223344));
        Check.Throws<ProtocolException>(()=>LocalGiftNoticePackets.VendingMachine(1,2,0));
        Check.Throws<ProtocolException>(()=>LocalGiftNoticePackets.Opened(1,2,3,32));
        var commerce=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/broadcastitem.etc"]="[common items]\n970004\n[/common items]\n";
            texts["stackable/outer.stk"]=GiftUseBox("etc","970004 1\n42 1");
            texts["stackable/inner.stk"]=GiftUseBox("etc","42 1");
            var rows=(Dictionary<long,string>)indices["stackable"];
            rows[GiftUseOuter]="stackable/outer.stk";rows[GiftUseInner]="stackable/inner.stk";
        });
        commerce.PrepareGiftBoxes([GiftUseOuter]);
        var rewards=commerce.FindGiftBox(GiftUseOuter)!.Categories.Single().Rewards;
        Check.True(rewards.Single(r=>r.TemplateId==GiftUseInner).Broadcast);
        Check.True(!rewards.Single(r=>r.Wallet is not null).Broadcast);

        var (account,before)=GiftState();
        var box=LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),
            "[stackable type]\n`[booster]` 0\n[booster info]\n[broadcast]\n1 700002 1 1 0 700002 1 2 1\n[/broadcast]\n[/booster info]\n",
            (id,count,why)=>new(id,count,GiftTemplate(id),why));
        var batch=before with {Items=[before.Items.Single() with {Count=3}]};
        int draw=0;
        var result=LocalGiftBoxRules.Plan(account,batch,65,[],box,GiftNow,random:_=>draw++==0?0UL:1UL,openCount:3);
        Check.Equal(5u,result.Rewards.Single().Count);
        var opened=new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened,account,result.Assets,Apply:true)
            {OpenedBoxTemplate=GiftBoxId,GiftRewards=result.Rewards};
        Check.Equal((GiftStackId,(byte)0,false),LocalGiftBoxRules.Notices(opened).Single());
        var quiet=LocalGiftBoxRules.Plan(account,batch,65,[],box,GiftNow,random:_=>0);
        Check.True(!LocalGiftBoxRules.Notices(opened with {GiftRewards=quiet.Rewards}).Any());
        foreach(byte rank in new byte[]{4,5,6})
        {
            var definition=UpgradeDefinition(UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15",rank+" 100"));
            var plan=LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow);
            var item=LocalItemRules.All(plan.Assets).Single();
            var awarded=opened with {Assets=plan.Assets,GiftRewards=plan.Rewards,
                Grants=[new(item.InstanceId,20,item.Location,item.Slot,1)]};
            var messages=LocalGiftBoxRules.Notices(awarded).ToArray();
            Check.Equal(rank>=5?1:0,messages.Length);
            if(rank>=5)Check.Equal((20u,rank,true),messages.Single());
            Check.True(!LocalGiftBoxRules.Notices(awarded with {Grants=[]}).Any());
        }
        return Task.CompletedTask;
    }

    private static async Task GiftNoticeTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-notice-tcp");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        var definition=UpgradeDefinition(UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15","5 100").Replace("20 1\n","20 2\n"));
        TcpServer? server=null;
        using var announcements=new LocalGmOperatorService(folder,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            route:s=>server?.GameRoute(s));
        await using var fixture=await Fixture.Create(folder,commerce:new GiftCatalog(definition),items:new UpgradeTemplates(),announcements:announcements);
        server=fixture.Server;
        using var socket=await fixture.Open();
        await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001),940);
        await Expected(socket,1,64,940);await Expected(socket,0,53,940);await Expected(socket,0,13,940);
        byte[] request=Convert.FromHexString("0300010000000000140000000000");
        Sql(path,"CREATE TRIGGER fail_gift BEFORE INSERT ON local_weapon_assets WHEN NEW.template_id=20 BEGIN SELECT RAISE(ABORT,'notice rollback'); END");
        await Send(socket,160,request,941);Check.Equal((byte)0,(await Expected(socket,1,160,941)).Body[0]);
        await CashCartBarrier(socket,942);Sql(path,"DROP TRIGGER fail_gift");
        for(int pass=0;pass<2;pass++)
        {
            await Send(socket,160,request,943);Check.Equal((byte)1,(await Expected(socket,1,160,943)).Body[0]);
            await Expected(socket,0,13,943);
            if(pass==0)Check.Bytes(new PacketWriter().U8(7).U16(fixture.Account.Selected!.Id).U32(GiftBoxId).U32(20).U8(5).Bytes(),
                (await Expected(socket,0,86,0)).Body);
        }
        await CashCartBarrier(socket,944);
        var assets=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(2,LocalItemRules.All(assets).Count(item=>item.Template.TemplateId==20 && item.Attributes.Reinforcement==5));
    }
}

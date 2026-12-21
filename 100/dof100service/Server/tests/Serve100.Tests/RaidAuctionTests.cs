using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Tests;

internal static class RaidAuctionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Ozma C1901 request and N2067 through N2069 match the CN100 layouts",Wire);
        yield return ("Ozma bids enforce eligibility, increment, timer and dividend rules",Auction);
        yield return ("Ozma bidding draws the configured chaos pool and PVF prices",Resources);
        yield return ("Ozma settlement commits the winning bid, prize and two shares exactly once",Settlement);
    }

    private static Task Wire()
    {
        Check.Equal((true,1_125_520),ReadBid(Convert.FromHexString("01902C1100000000")));
        Check.Equal((false,100),ReadBid([0,100,0,0,0]));
        foreach(byte[] bytes in new byte[][]{[0,1,0,0],[1,1,0,0,0,1],[2,1,0,0,0],[0,0,0,0,128],[0,0,0,0,0]})
        {
            try{ReadBid(bytes);throw new InvalidDataException("Invalid C1901 accepted");}
            catch(ProtocolException){}
        }
        Check.Equal("170400000000000040420F00",Convert.ToHexString(AuctionStart(1047,1_000_000)));
        Check.Equal("02000000170400000200000000260400000300000000",Convert.ToHexString(AuctionItems([(1047,2),(1062,3)])));
        Check.Equal("02000000030001050000",Convert.ToHexString(AuctionJoin([(3,true),(5,false)])));
        Check.Equal("01050006000000D0A1C4A7C5AE01902C110000000000902C110001",
            Convert.ToHexString(AuctionUpdate(5,"小魔女",1,1_125_520,AuctionStatus.Sold)));
        Check.Equal("010000000000000200000000000000000000000002",
            Convert.ToHexString(AuctionUpdate(0,"",2,0,AuctionStatus.Unsold)));
        Check.Equal("0801",Convert.ToHexString(AuctionState(AuctionScene.Preview)));
        return Task.CompletedTask;
    }

    private static Task Auction()
    {
        var team=new LocalRaidState((76u<<16)|1,new(7,"攻坚",0,0,0,7))
            {Guide=new(){Normal=true,Cleared=[100000595,100000600,100000606,100000610]}};
        Check.Equal(3,LocalRaidAuction.Chaos(team));
        Check.Equal(0,LocalRaidAuction.Chaos(team with {Guide=team.Guide with {Cleared=[100000595]}}));
        Check.Equal(0,LocalRaidAuction.Chaos(team with {Guide=team.Guide with {Cleared=[100000610]}}));
        Check.True(LocalRaidAuction.Minimum(100,1_000_001)==1_050_002&&LocalRaidAuction.Minimum(100,int.MaxValue)==null);
        var now=DateTimeOffset.UnixEpoch;
        var preview=new LocalRaidAuction([new(null!,1,100),new(null!,1,200)],now.AddSeconds(30));
        Check.True(preview.Bid(1,"甲",true,100,100,now)==null&&preview.Advance(now)==preview);
        var first=preview.Advance(now.AddSeconds(30));
        Check.True(first.Open&&first.Deadline==now.AddSeconds(45));
        Check.True(first.Bid(1,"甲",true,100,99,now.AddSeconds(35))==null);
        var offer=first.Bid(1,"甲",false,100,100,now.AddSeconds(35))!;
        Check.Equal(now.AddSeconds(53),offer.Deadline);
        Check.True(offer.Bid(1,"甲",true,10100,10100,now.AddSeconds(36))==null);
        Check.True(offer.Bid(2,"乙",false,10101,10101,now.AddSeconds(36))==null);
        Check.True(offer.Bid(2,"乙",true,10099,10101,now.AddSeconds(36))==null);
        Check.True(offer.Bid(2,"乙",true,10101,10101,offer.Deadline)==null);
        var second=offer.Bid(2,"乙",true,10101,10101,now.AddSeconds(36))!;
        Check.Equal((1010,4545,1),LocalRaidAuction.Split(second.Leader!.Gold,2));
        var pause=second.Advance(second.Deadline);
        Check.True(!pause.Open&&pause.Leader==null&&pause.Index==1&&pause.Deadline==now.AddSeconds(69));
        var last=pause.Advance(pause.Deadline);
        Check.True(last.Open&&last.Advance(last.Deadline).Finished);
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources);
        Check.True(catalog.DrawAuction(0,_=>throw new InvalidDataException()).IsEmpty);
        uint[] first=[490021626,490021745,490021746],last=[490021387,490021751,490021751];
        for(int chaos=1;chaos<=3;chaos++)
        {
            var low=catalog.DrawAuction(chaos,_=>0);
            var high=catalog.DrawAuction(chaos,total=>total-1);
            Check.True(low.Length==chaos&&low.All(item=>item.Template.TemplateId==first[chaos-1]&&item.Count==1&&item.Opening>=100));
            Check.True(high.Length==chaos+2&&high.All(item=>item.Template.TemplateId==last[chaos-1]&&item.Count==1&&item.Opening>=100));
        }
        // The sealed random and remodel pots in the middle of the first pool
        // use different acquisition metadata from either boundary item.
        foreach(var (roll,id) in new (int,uint)[]{(877173,490021194),(959416,490021204),(966195,490021645),(966993,490022008)})
        {
            var pot=catalog.DrawAuction(1,total=>total==100_000?0:roll).Single();
            Check.Equal(id,pot.Template.TemplateId);
            Check.Equal(LocalItemKind.Stackable,pot.Template.Kind);
        }
        return Task.CompletedTask;
    }

    private static async Task Settlement()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var prize=new LocalDungeonCatalog(resources).DrawAuction(1,_=>0)[0];
        var store=new SqliteStateStore(Path.Combine(Program.Work,"raid-auction-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        var run=Guid.NewGuid();
        var key=LocalOzmaRun.Key(run);
        async Task<LocalRaidAdmission> Seed(string name)
        {
            using var scope=LocalAccountContext.Use(name);
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
            {write.Commit();account=write.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",100000)),
                Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,name,template,1,default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
            {write.Commit();account=write.Proposed;}
            var before=await store.ReadAssetsAsync(account,default);
            var character=account.Selected! with {Level=100};
            var grant=LocalAssetsRules.PlanChange(account,before,[],[],new(Gold:prize.Opening),new(key,"clear","eligible"),character);
            using var initialized=await store.PrepareGameplayChangeAsync(account,before,character,grant,default);
            initialized.Commit();
            return new(initialized.ProposedAccount,initialized.ProposedAssets);
        }
        LocalRaidAdmission[] inputs=[await Seed("ozmabid"),await Seed("ozmashare")];
        var bidder=inputs[0].Account.Selected!;
        var sale=new LocalRaidSale(run,0,prize,new(bidder.Id,bidder.Name,prize.Opening));
        var saved=await store.SettleRaidAuctionAsync(sale,inputs,default);
        int share=LocalRaidAuction.Split(prize.Opening,2).Share;
        for(int i=0;i<2;i++)
        {
            var mail=saved[i].Account.Selected!.Gameplay.Mailbox.Mails;
            Check.Equal(inputs[i].Assets.Gold-(i==0?prize.Opening:0),saved[i].Assets.Gold);
            Check.Equal((uint)share,mail.Single(m=>m.DeliveryKey==sale.Key+":share").Gold);
            Check.True(saved[i].Assets.Receipts.ContainsKey(sale.Key));
            Check.Equal(i==0?1:0,mail.Count(m=>m.DeliveryKey==sale.Key+":prize"));
            if(i==0)Check.Equal(prize.Template.TemplateId,mail.Single(m=>m.DeliveryKey==sale.Key+":prize").Attachments.Single().Asset.Template.TemplateId);
        }
        try{await store.SettleRaidAuctionAsync(sale,saved,default);throw new Exception("Duplicate lot was paid");}
        catch(InvalidDataException){}
    }
}

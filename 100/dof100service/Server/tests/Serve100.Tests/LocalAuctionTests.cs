using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalAuctionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Auction CN100 request sizes, search, own listings and active bid layouts",Packets);
        yield return ("Auction SQLite escrow, equipment, bids, history and gold settlement across accounts",()=>Settlement(false));
        yield return ("Auction OpenPlayers GM scope, equipment, bids, history and gold settlement after restart",()=>Settlement(true));
        yield return ("GM market OpenPlayers listing, purchase, withdrawal, ownership, quotes and replay",()=>Settlement(true,true));
    }
    private static Task Packets()
    {
        byte[] query=new byte[191];query[7]=1;
        Check.True(LocalAuctionModule.ValidLength(186,query));
        Check.True(!LocalAuctionModule.ValidLength(186,query.AsSpan(1)));
        Check.True(LocalAuctionModule.ValidLength(187,new byte[185]));
        Check.True(LocalAuctionModule.ValidLength(183,new byte[37]));
        Check.True(!LocalAuctionModule.ValidLength(183,new byte[28]));
        byte[] gold=new byte[28];gold[0]=1;
        Check.True(LocalAuctionModule.ValidLength(183,gold));
        Check.True(LocalAuctionModule.ValidLength(182,gold.AsSpan(0,6)));
        Check.True(LocalAuctionModule.ValidLength(182,new byte[13]));
        Check.True(LocalAuctionModule.ValidLength(182,new byte[12]));
        Check.True(LocalAuctionModule.ValidLength(187,gold.AsSpan(0,12)));
        Check.Equal(100_000_000L,LocalGoldAction.Amount(LocalGoldAction.Tier(40115)));
        var page=new LocalAuctionPage(1,[new(123,110,5,101,500)],300);
        byte[] result=LocalAuctionModule.Page(page,false),mine=LocalAuctionModule.Page(page,true);
        Check.Equal(216,result.Length);Check.Equal(212,mine.Length);
        Check.Bytes([1,0,1,0,0,0,1,0],result[..8]);
        Check.Bytes([1,0,0,1],mine[..4]);
        Check.Equal(123L,BitConverter.ToInt64(result,8));
        Check.Equal(101u,BitConverter.ToUInt32(result,8+16));
        Check.Equal(20u,BitConverter.ToUInt32(result,8+20));
        Check.Equal((byte)1,result[8+24]);
        Check.Equal(110u,BitConverter.ToUInt32(result,8+27));
        Check.Equal(5u,BitConverter.ToUInt32(result,8+32));
        Check.Equal(uint.MaxValue,BitConverter.ToUInt32(mine,4+8));
        Check.Equal(101u,BitConverter.ToUInt32(mine,4+12));
        Check.Equal(20u,BitConverter.ToUInt32(mine,4+200));
        Check.Equal((byte)1,mine[4+29]);
        Check.Equal(110u,BitConverter.ToUInt32(mine,4+32));
        Check.Equal(5u,BitConverter.ToUInt32(mine,4+37));
        byte[] bids=LocalAuctionModule.Bids(new(1,[page.Rows[0] with {Bid=75}],300));
        Check.Equal(196,bids.Length);
        Check.Bytes([1,0,1,0],bids[..4]);
        Check.Equal(75u,BitConverter.ToUInt32(bids,4+8));
        Check.Equal(101u,BitConverter.ToUInt32(bids,4+12));
        Check.Equal((byte)1,bids[4+16]);
        Check.Equal(20u,BitConverter.ToUInt32(bids,4+188));
        Check.Equal(110u,BitConverter.ToUInt32(bids,4+19));
        Check.Equal(5u,BitConverter.ToUInt32(bids,4+24));
        var gearTemplate=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64));
        var core=new byte[119];core[13]=1;
        var gear=new LocalItemAsset(Guid.Empty,gearTemplate,1,0,9,
            new LocalItemAttributes(1,45,Forge:3,Binding:1){EnchantUpgradeCount=2},
            System.Collections.Immutable.ImmutableArray.Create(core),System.Collections.Immutable.ImmutableArray<byte>.Empty);
        byte[] gearRow=LocalAuctionModule.Page(new LocalAuctionPage(1,[new(124,120,1,85,300){Equipment=gear}],300),false);
        Check.Equal((byte)1,gearRow[8+25]);
        Check.Equal((byte)3,gearRow[8+25+59]);
        Check.Equal((byte)2,gearRow[8+25+65]);
        return Task.CompletedTask;
    }
    private sealed class Policy:ILocalPlayerMailPolicy
    {
        public bool Bound;
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==490708575
            ?new(id,new string('A',64),Bound?LocalMailAttachmentRule.Account:LocalMailAttachmentRule.TradeLimit,true):id is 110 or 120
            ?new(id,new string('A',64),Bound?LocalMailAttachmentRule.Account:LocalMailAttachmentRule.Free,false):null;
    }
    private static async Task Settlement(bool native,bool web=false)
    {
        string folder=Path.Combine(Program.Work,"auction-"+Guid.NewGuid().ToString("N"));
        var path=Path.Combine(folder,"players.sqlite3");
        Directory.CreateDirectory(folder);
        if(native)
        {
            var source=await LocalGmGameTests.New("auction");
            await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        }
        var policy=new Policy();
        SqliteStateStore Open()=>native?SqliteStateStore.OpenPlayers(path,folder,policy,reuseConnections:true):new SqliteStateStore(path,policy);
        var store=Open();await store.InitializeLocalEntryAsync(default);
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
        async Task<LocalRaidAdmission> Seed(string name,bool seller)
        {
            using var scope=LocalAccountContext.Use(name);
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
            {write.Commit();account=write.Proposed;}
            var hero=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            hero=hero with {Stats=new(hero.Stats.Values.SetItem("inventory_limit",10000)),
                Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,name,hero,1,default))
            {write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
            {write.Commit();account=write.Proposed;}
            var before=await store.ReadAssetsAsync(account,default);
            var next=LocalAssetsRules.PlanChange(account,before,[],seller?[new(template,10,new(0,0))]:[],new(Gold:1000,Cera:1000));
            using var init=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
            init.Commit();return new(init.ProposedAccount,init.ProposedAssets);
        }
        async Task<LocalRaidAdmission> Apply(LocalRaidAdmission side,LocalAuctionAction action,bool commit=true)
        {
            using var scope=LocalAccountContext.Use(side.Account.Account);
            using var write=await store.PrepareAuctionAsync(side.Account,side.Assets,action,default);
            if(write is null||!commit)return side;
            write.Commit();return new(write.ProposedAccount,write.ProposedAssets);
        }
        async Task Reject(LocalRaidAdmission side,LocalAuctionAction action)
        {
            try{await Apply(side,action);throw new Exception("Unexpected auction commit");}
            catch(InvalidDataException){}
        }
        async Task<LocalRaidAdmission> ClaimMail(LocalRaidAdmission side)
        {
            var pending=side.Account.Selected!.Gameplay.Mailbox.Mails
                .Where(m=>!m.Deleted).SelectMany(m=>m.Attachments).Where(a=>!a.Claimed).ToArray();
            if(pending.Length==0)return side;
            using var scope=LocalAccountContext.Use(side.Account.Account);
            var claim=LocalMailboxRules.ClaimIntoInventory(side.Account,side.Assets,
                System.Collections.Immutable.ImmutableArray.CreateRange(pending.Select(a=>a.ClaimId)));
            var actor=side.Account.Selected! with {Gameplay=side.Account.Selected!.Gameplay with {Mailbox=claim.Claim.Mailbox}};
            using var write=await store.PrepareGameplayChangeAsync(side.Account,side.Assets,actor,claim.Assets,default);
            write.Commit();
            return new(write.ProposedAccount,write.ProposedAssets);
        }
        var seller=await Seed("auctionsell",true);var buyer=await Seed("auctionbuy",false);
        if(web)
        {
            using var gm=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),NullLogger<LocalGmOperatorService>.Instance,
                webExecutor:()=>new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog(),_=>null,new LocalGmPolicy([]),new FoundationExecutor()));
            async Task<LocalGmOutcome> Submit(LocalGmAuctionCommand op,LocalGmStatus status)
            {
                var result=await gm.EditMarketAsync(op,default);
                Check.Equal(status,result.Result.Result);
                return result.Result;
            }
            var sale=GmWebService.ParseMarket("auctionsell",seller.Assets.CharacterId,JsonSerializer.SerializeToElement(new
            {
                venue="auction",action="offer",requestId=Guid.NewGuid(),revision=seller.Assets.Revision.ToString(),
                list=0,slot=121,item=110,count=5,unitPrice=20,instance=seller.Assets.Items.Single().InstanceId
            }));
            foreach(var side in new[]{seller,buyer})
            {
                using var scope=LocalAccountContext.Use(side.Account.Account);
                await store.ReleaseOwnerAsync(side.Account.OwnerGuid,default);
            }
            await Submit(sale with {Instance=Guid.NewGuid()},LocalGmStatus.Rejected);
            await Submit(sale with {UnitPrice=int.MaxValue},LocalGmStatus.Rejected);
            policy.Bound=true;await Submit(sale,LocalGmStatus.Rejected);policy.Bound=false;
            var listed=await Submit(sale,LocalGmStatus.Granted);
            Check.Equal(5u,listed.Assets!.Items.Single().Count);
            await Submit(sale,LocalGmStatus.Replay);
            await Submit(sale with {Count=3},LocalGmStatus.Rejected);
            await Submit(sale with {Request=Guid.NewGuid()},LocalGmStatus.LeaseLost);
            var webLot=(await store.AuctionPageAsync(null,[110],0,default)).Rows.Single();
            var purchase=GmWebService.ParseMarket("auctionbuy",buyer.Assets.CharacterId,JsonSerializer.SerializeToElement(new
            {
                venue="auction",action="buy",requestId=Guid.NewGuid(),revision=buyer.Assets.Revision.ToString(),
                listingId="auction-"+webLot.Id,item=110,count=2,unitPrice=20,quantity=5,totalPrice=100
            }));
            await Submit(purchase with {Action="withdraw",Count=0},LocalGmStatus.Rejected);
            await Submit(purchase with {Account=sale.Account,Character=sale.Character,Revision=listed.Assets.Revision},LocalGmStatus.Rejected);
            await Submit(purchase with {TotalPrice=101},LocalGmStatus.Rejected);
            var paid=await Submit(purchase,LocalGmStatus.Granted);
            Check.Equal(960L,paid.Assets!.Gold);
            Check.Equal(2u,paid.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);
            await Submit(purchase,LocalGmStatus.Replay);
            var cancel=purchase with {Request=Guid.NewGuid(),Action="withdraw",Account=sale.Account,Character=sale.Character,
                Revision=listed.Assets.Revision,Count=0};
            await Submit(cancel,LocalGmStatus.Rejected);
            cancel=cancel with {Quantity=3,TotalPrice=60};
            var cancelled=await Submit(cancel,LocalGmStatus.Granted);
            Check.Equal(8u,cancelled.Assets!.Items.Single().Count);
            await Submit(cancel,LocalGmStatus.Replay);
            Check.Equal(0u,(await store.AuctionPageAsync(null,[110],0,default)).Count);
            return;
        }
        var list=new LocalAuctionList(121,110,5,103);
        policy.Bound=true;await Reject(seller,list);policy.Bound=false;
        seller=await Apply(seller,list);
        Check.Equal(5u,seller.Assets.Items.Single().Count);
        if(native)await store.CheckpointPlayersAsync(default);
        store=Open();await store.InitializeLocalEntryAsync(default);
        var lot=(await store.AuctionPageAsync(null,[110],0,default)).Rows.Single();
        if(native)
        {
            using var db=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");db.Open();
            using var tx=db.BeginTransaction(deferred:true);
            using var command=db.CreateCommand();command.Transaction=tx;
            command.CommandText="SELECT id,account_id FROM character WHERE name='auctionsell'";
            using var row=command.ExecuteReader();Check.True(row.Read());
            long cid=row.GetInt64(0),uid=row.GetInt64(1);row.Close();
            var page=JsonSerializer.SerializeToElement(GmWebService.ReadMarket(db,tx,cid,uid,new(){{"mine","true"},{"item","110"}}));
            var gmOffer=page.GetProperty("offers").EnumerateArray().Single();
            Check.True(gmOffer.GetProperty("mine").GetBoolean());
            Check.Equal(20,gmOffer.GetProperty("unitPrice").GetInt32());
            Check.Equal(103,gmOffer.GetProperty("totalPrice").GetInt32());
            Check.Equal("auction-"+lot.Id,gmOffer.GetProperty("id").GetString());
            var other=JsonSerializer.SerializeToElement(GmWebService.ReadMarket(db,tx,cid,uid,new(){{"venue","stall"}}));
            Check.Equal(0,other.GetProperty("offers").GetArrayLength());
        }
        Check.Equal(0u,(await store.AuctionPageAsync(null,[111],0,default)).Count);
        Check.Equal(0u,(await store.AuctionPageAsync(buyer.Account.Selected!.Id,[],0,default)).Count);
        var buy=new LocalAuctionBuy(lot.Id,110,2,40);
        await Reject(seller,buy);await Reject(buyer,new LocalAuctionCancel(lot.Id));
        await Reject(buyer,buy with {Quote=39});await Reject(buyer,buy with {Template=111});
        await Apply(buyer,buy,commit:false);
        Check.Equal(lot,(await store.AuctionPageAsync(null,[],0,default)).Rows.Single());
        buyer=await Apply(buyer,buy);
        Check.Equal(960L,buyer.Assets.Gold);
        Check.Equal(0,buyer.Assets.Items.Length);
        var auctionMail=buyer.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Title=="拍卖行购买");
        Check.Equal(2u,auctionMail.Attachments.Single().Asset.Count);
        buyer=await ClaimMail(buyer);
        Check.Equal(2u,buyer.Assets.Items.Single().Count);
        Check.True(buyer.Assets.Items.Single().InstanceId!=seller.Assets.Items.Single().InstanceId);
        Check.Equal(lot with {Quantity=3,Total=63},(await store.AuctionPageAsync(null,[],0,default)).Rows.Single());
        await Reject(buyer,buy);
        seller=await Apply(seller,new LocalAuctionCollect());
        Check.Equal(1040L,seller.Assets.Gold);
        Check.Equal(seller,await Apply(seller,new LocalAuctionCollect()));
        buyer=await Apply(buyer,buy with {Quantity=3,Quote=63});
        await Reject(buyer,buy with {Quantity=3,Quote=63});
        seller=await Apply(seller,new LocalAuctionCollect());
        Check.Equal(1103L,seller.Assets.Gold);Check.Equal(897L,buyer.Assets.Gold);
        buyer=await ClaimMail(buyer);
        Check.Equal(5u,buyer.Assets.Items.Single().Count);
        seller=await Apply(seller,list);
        var relist=(await store.AuctionPageAsync(null,[],0,default)).Rows.Single();
        Check.True(relist.Id!=lot.Id);
        seller=await Apply(seller,new LocalAuctionCancel(relist.Id));
        Check.Equal(5u,seller.Assets.Items.Single().Count);
        Check.Equal(0u,(await store.AuctionPageAsync(null,[],0,default)).Count);
        seller=await Apply(seller,list);
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var command=db.CreateCommand();
            command.CommandText="UPDATE s9a1_auction_listing SET expires=1";
            Check.Equal(1,command.ExecuteNonQuery());
        }
        Check.Equal(0u,(await store.AuctionPageAsync(null,[],0,default)).Count);
        var expired=(await store.AuctionPageAsync(seller.Account.Selected!.Id,[],0,default)).Rows.Single();
        await Reject(buyer,new LocalAuctionBuy(expired.Id,110,5,103));
        seller=await Apply(seller,new LocalAuctionCollect());
        Check.Equal(5u,seller.Assets.Items.Single().Count);
        Check.Equal(seller,await Apply(seller,new LocalAuctionCollect()));
        if(native)
        {
            await store.CheckpointPlayersAsync(default);
            using var db=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");db.Open();
            using var command=db.CreateCommand();
            command.CommandText="""
                SELECT c.name,i.gold,t.data FROM character c JOIN native_inventory i ON i.character_id=c.id
                JOIN native_item t ON t.character_id=c.id AND t.list=0 AND t.template=110
                WHERE c.name IN ('auctionbuy','auctionsell') ORDER BY c.name
                """;
            using var rows=command.ExecuteReader();
            Check.True(rows.Read());Check.Equal(897L,rows.GetInt64(1));Check.Equal(5L,rows.GetInt64(2));
            Check.True(rows.Read());Check.Equal(1103L,rows.GetInt64(1));Check.Equal(5L,rows.GetInt64(2));
            Check.True(!rows.Read());
        }

        var history=await store.AuctionQuoteAsync(110,default);
        Check.Equal(20u,history.Price);Check.Equal(5u,history.Volumes[5]);
        var third=await Seed("auctionbid",false);
        seller=await Apply(seller,list with {Opening=50,Total=uint.MaxValue,Hours=48});
        var live=(await store.AuctionPageAsync(null,[],0,default,filter:new(13002))).Rows.Single();
        Check.Equal(50u,live.Opening);
        Check.Equal(0u,(await store.AuctionPageAsync(null,[],0,default,filter:new(10000))).Count);
        var offer=new LocalAuctionBid(live.Id,110,60);
        await Reject(buyer,offer with {Amount=49});
        await Reject(seller,offer);
        buyer=await Apply(buyer,offer);
        Check.Equal(837L,buyer.Assets.Gold);
        buyer=await Apply(buyer,offer with {Amount=61});
        Check.Equal(836L,buyer.Assets.Gold);
        await Reject(seller,new LocalAuctionCancel(live.Id));
        await Reject(third,offer);
        third=await Apply(third,offer with {Amount=72});
        Check.Equal(928L,third.Assets.Gold);
        Check.Equal(0u,(await store.AuctionPageAsync(null,[],0,default,bidder:buyer.Account.Selected!.Id)).Count);
        Check.Equal(72u,(await store.AuctionPageAsync(null,[],0,default,bidder:third.Account.Selected!.Id)).Rows.Single().Bid);
        buyer=await Apply(buyer,new LocalAuctionCollect());
        Check.Equal(897L,buyer.Assets.Gold);
        Check.Equal(buyer,await Apply(buyer,new LocalAuctionCollect()));
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var command=db.CreateCommand();
            command.CommandText="UPDATE s9a1_auction_listing SET expires=unixepoch()-1";
            Check.Equal(1,command.ExecuteNonQuery());
        }
        seller=await Apply(seller,new LocalAuctionCollect());
        Check.Equal(1175L,seller.Assets.Gold);
        Check.Equal(0,seller.Assets.Items.Length);
        third=await Apply(third,new LocalAuctionCollect());
        Check.Equal(5u,third.Assets.Items.Single().Count);
        Check.Equal(third,await Apply(third,new LocalAuctionCollect()));
        Check.Equal(10u,(await store.AuctionQuoteAsync(110,default)).Volumes[5]);
        // 成交记录：挂单、成交、撤单、到期、出价各记一条，卖家和买家分开。
        async Task<string> Log(LocalRaidAdmission side)=>string.Join(' ',(await store.AuctionLogAsync(side.Account.Selected!.Id,default))
            .Reverse().Select(r=>$"{r.Kind}{r.Quantity}:{r.Gold}"));
        Check.Equal("Sell5:0 Sell2:40 Sell3:63 Sell5:0 Refund5:0 Sell5:0 Expired5:0 Sell5:0 Sell5:72",await Log(seller));
        Check.Equal("Buy2:40 Buy3:63 Bid5:60 Bid5:61",await Log(buyer));
        Check.Equal("Bid5:72 Buy5:72",await Log(third));
        Check.Bytes([1,1,0,2,110,0,0,0,5,0,0,0,72,0,0,0,7,0,0,0,9,0,0,0],
            LocalAuctionModule.History([new(LocalAuctionLogKind.Bid,110,5,72,7,9)]));

        var sword=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64));
        using(var scope=LocalAccountContext.Use(seller.Account.Account))
        {
            var next=LocalAssetsRules.PlanChange(seller.Account,seller.Assets,[],[new(sword,1,new(77,45))],new(Gold:2_000_000));
            using var grant=await store.PrepareGameplayChangeAsync(seller.Account,seller.Assets,seller.Account.Selected!,next,default);
            grant.Commit();seller=new(grant.ProposedAccount,grant.ProposedAssets);
        }
        var swordItem=LocalItemRules.All(seller.Assets).Single(x=>x.Template.TemplateId==120);
        seller=await Apply(seller,new LocalAuctionList(swordItem.Slot,120,1,85,70));
        var gearPage=await store.AuctionPageAsync(null,[],0,default,filter:new(10000));
        var gear=gearPage.Rows.Single();
        Check.Equal(77u,BitConverter.ToUInt32(LocalAuctionModule.Page(gearPage,false),8+32));
        Check.Equal(0u,(await store.AuctionPageAsync(null,[],0,default,filter:new(MinLevel:10))).Count);
        Check.Equal(0,(await store.AuctionPageAsync(null,[],1,default)).Rows.Count);
        third=await Apply(third,new LocalAuctionBid(gear.Id,120,75));
        buyer=await Apply(buyer,new LocalAuctionBid(gear.Id,120,85));
        third=await Apply(third,new LocalAuctionCollect());
        Check.Equal(928L,third.Assets.Gold);
        buyer=await ClaimMail(buyer);
        var bought=LocalItemRules.All(buyer.Assets).Single(x=>x.Template.TemplateId==120);
        Check.True(bought.InstanceId!=swordItem.InstanceId);
        Check.Equal(swordItem.Attributes,bought.Attributes);
        seller=await Apply(seller,new LocalAuctionCollect());
        Check.Equal(2_001_260L,seller.Assets.Gold);

        var consignment=new LocalGoldList(2681725,800,24);
        await Reject(seller,consignment with {Template=110});
        seller=await Apply(seller,consignment);
        Check.Equal(1_001_260L,seller.Assets.Gold);
        var first=(await store.GoldPageAsync(null,[],0,default)).Rows.Single();
        await Reject(buyer,new LocalGoldCancel(first.Id));
        seller=await Apply(seller,new LocalGoldCancel(first.Id));
        Check.Equal(2_001_260L,seller.Assets.Gold);
        seller=await Apply(seller,consignment);
        var gold=(await store.GoldPageAsync(null,[2681725],0,default)).Rows.Single();
        var payment=new LocalGoldBuy(gold.Id,gold.Template,gold.Total);
        await Reject(seller,payment);
        await Reject(buyer,payment with {Price=799});
        var previous=buyer.Assets;
        buyer=await Apply(buyer,payment);
        Check.Equal(previous.Gold+1_000_000,buyer.Assets.Gold);
        Check.Equal(previous.Cera-800,buyer.Assets.Cera);
        await Reject(buyer,payment);
        await Reject(seller,new LocalGoldCancel(gold.Id));
        Check.Equal(0u,(await store.GoldPageAsync(null,[],0,default)).Count);
        long oldCera=seller.Assets.Cera;
        seller=await Apply(seller,new LocalGoldCollect());
        Check.Equal(oldCera+800,seller.Assets.Cera);
        Check.Equal(seller,await Apply(seller,new LocalGoldCollect()));
        Check.Equal(800u,(await store.AuctionQuoteAsync(gold.Template,default,true)).Price);
        Check.Equal(0u,(await store.AuctionQuoteAsync(gold.Template,default)).Price);
        await OneTrade();
        if(native)await Bot();

        async Task OneTrade()
        {
            const uint id=490708575;
            var coupon=template with {TemplateId=id,FirstBagSlot=65,LastBagSlot=120,StackLimit=1,
                PvfGiftItem=true,AccountAfterFirstTrade=true,RelativeLifetimeSeconds=30*86400};
            var now=DateTimeOffset.UtcNow;
            var fresh=LocalGiftBoxRules.Grant(coupon,1,now);
            var shortLife=LocalGiftBoxRules.Grant(coupon,1,now.AddDays(-29).AddHours(-1));
            using(var scope=LocalAccountContext.Use(seller.Account.Account))
            {
                var next=LocalAssetsRules.PlanChange(seller.Account,seller.Assets,[],[fresh,shortLife,fresh],new());
                using var grant=await store.PrepareGameplayChangeAsync(seller.Account,seller.Assets,seller.Account.Selected!,next,default);
                grant.Commit();seller=new(grant.ProposedAccount,grant.ProposedAssets);
            }
            LocalItemAsset Active(LocalRaidAdmission side)=>side.Assets.Items.First(i=>i.Template.TemplateId==id
                &&i.Attributes.ExpiresAt==fresh.Attributes.ExpiresAt);
            async Task<LocalAuctionLot> Offer()
            {
                var row=Active(seller);
                Check.Equal(fresh.Attributes,row.Attributes);
                seller=await Apply(seller,new LocalAuctionList(row.Slot,id,1,100,50));
                return (await store.AuctionPageAsync(null,[id],0,default)).Rows.Single();
            }
            void Expire(long key)
            {
                using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
                using var command=db.CreateCommand();
                command.CommandText="UPDATE s9a1_auction_listing SET expires=unixepoch()-1 WHERE id=$id";
                command.Parameters.AddWithValue("$id",key);
                Check.Equal(1,command.ExecuteNonQuery());
            }
            var shortRow=seller.Assets.Items.Single(x=>x.Attributes.ExpiresAt==shortLife.Attributes.ExpiresAt);
            await Reject(seller,new LocalAuctionList(shortRow.Slot,id,1,100));
            policy.Bound=true;await Reject(seller,new LocalAuctionList(Active(seller).Slot,id,1,100));policy.Bound=false;
            var cancel=await Offer();
            seller=await Apply(seller,new LocalAuctionCancel(cancel.Id));
            Expire((await Offer()).Id);
            seller=await Apply(seller,new LocalAuctionCollect());
            var sale=await Offer();
            buyer=await Apply(buyer,new LocalAuctionBuy(sale.Id,id,1,100));
            buyer=await ClaimMail(buyer);
            var expected=fresh.Attributes with {AccountBoundByTrade=true};
            Check.Equal(expected,Active(buyer).Attributes);
            bool wire=NativeGameCodec.Enabled;
            try
            {
                var view=LocalAssetsModule.ItemView(Active(buyer));
                NativeGameCodec.Enabled=true;
                Check.Equal((byte)1,LocalAssetsPackets.OrdinaryBagUpdate(null,[view])[3+120]);
                Check.Equal((byte)1,LocalAssetsPackets.OrdinaryBag(0,0,[view])[5+2*ItemCore.Native+120]);
                Check.Equal((byte)0,LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(Active(seller))])[3+120]);
                NativeGameCodec.Enabled=false;
                Check.Equal(3+ItemCore.Legacy,LocalAssetsPackets.OrdinaryBagUpdate(null,[view]).Length);
            }
            finally{NativeGameCodec.Enabled=wire;}
            var bidLot=await Offer();
            third=await Apply(third,new LocalAuctionBid(bidLot.Id,id,60));
            Expire(bidLot.Id);
            third=await Apply(third,new LocalAuctionCollect());
            Check.Equal(expected,Active(third).Attributes);
            await Reject(third,new LocalAuctionList(Active(third).Slot,id,1,100));
            if(native)await store.CheckpointPlayersAsync(default);
            store=Open();await store.InitializeLocalEntryAsync(default);
            using(var scope=LocalAccountContext.Use(buyer.Account.Account))
                buyer=new(buyer.Account,await store.ReadAssetsAsync(buyer.Account,default));
            Check.Equal(expected,Active(buyer).Attributes);
            await Reject(buyer,new LocalAuctionList(Active(buyer).Slot,id,1,100));
        }

        async Task Bot()
        {
            long BotRows()
            {
                using var db=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");db.Open();
                Check.True(!JsonSerializer.Serialize(GmWebService.ReadAccounts(db)).Contains(SqliteStateStore.AuctionBotAccount));
                Check.True(!JsonSerializer.Serialize(GmWebService.ReadCharacters(db,(_,_)=>false)).Contains(SqliteStateStore.AuctionBotAccount));
                using var count=db.CreateCommand();
                count.CommandText="SELECT count(*) FROM s9a1_local_entry_characters WHERE account=$account";
                count.Parameters.AddWithValue("$account",SqliteStateStore.AuctionBotAccount);
                return (long)count.ExecuteScalar()!;
            }
            await store.OpenAuctionBotStorageAsync(default);
            Check.Equal(0L,BotRows());
            await store.EnsureAuctionBotSellerAsync(default);await store.EnsureAuctionBotSellerAsync(default);
            Check.Equal(1L,BotRows());
            var goods=new LocalItemAsset(Guid.Empty,template,10,LocalItemRules.BagLocation(template),LocalItemRules.BagFirstSlot(template),new(0,0),
                System.Collections.Immutable.ImmutableArray.Create(new byte[119]),System.Collections.Immutable.ImmutableArray<byte>.Empty);
            long offer=await store.InsertBotAuctionListingAsync(goods,10,5,24,default);
            long wealth=buyer.Assets.Gold;
            await Reject(buyer,new LocalAuctionBuy(offer,110,4,19));
            buyer=await Apply(buyer,new LocalAuctionBuy(offer,110,4,20));
            Check.Equal(wealth-20,buyer.Assets.Gold);
            Check.Equal(4u,buyer.Account.Selected!.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Single(x=>!x.Claimed).Asset.Count);
            Check.Equal(6u,(await store.AuctionPageAsync(null,[110],0,default)).Rows.Single(x=>x.Id==offer).Quantity);
            Check.Equal(1,store.DelistBotAuctionListings(110));
            Check.True((await store.AuctionPageAsync(null,[110],0,default)).Rows.All(x=>x.Id!=offer));
        }
    }
}

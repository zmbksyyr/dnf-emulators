using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const uint GiftBoxId=700001,GiftStackId=700002,GiftMaterialId=700003;
    private const long GiftExpiry=1919368800;
    private static readonly DateTimeOffset GiftNow=DateTimeOffset.FromUnixTimeSeconds(1800000000);

    private static IEnumerable<(string,Func<Task>)> GiftBoxCases()
    {
        yield return("Gift box fixed selected and complete-category rules use resource quantities and mandatory choices",GiftBoxChoices);
        yield return("Gift box source lock expiry level job full bag and consumed-slot capacity guards",GiftBoxGuards);
        yield return("Gift box PVF plain-item expiry is part of the complete119 core",GiftBoxCore);
        yield return("Gift box synthetic PVF keeps required and unknown rewards and rejects malformed source categories",GiftBoxResources);
        yield return("Gift item PVF preserves ordinary templates and rejects malformed absolute expiration",GiftItemResources);
        yield return("Gift box independent native160 request and ordinary result vectors",GiftBoxWire);
        yield return("Gift box real TCP160 ACK before inventory wrong choice full bag and reconnect",GiftBoxTcp);
        yield return("Gift box fixed SQLite all rewards rollback immediate replay and reconnect facts",()=>GiftBoxStorage(-1));
        yield return("Gift box selected SQLite opcode160 all rewards rollback replay and reconnect facts",()=>GiftBoxStorage(2));
        yield return("Gift box complete-category SQLite exact set rollback replay and reconnect facts",()=>GiftBoxStorage(0));
    }

    private static LocalItemTemplate GiftTemplate(uint id)=>id switch
    {
        GiftBoxId=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},
        GiftStackId=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash){PvfGiftItem=true,ResourceExpiration=GiftExpiry},
        GiftMaterialId=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},
        _=>new Items().Get(id)??throw new InvalidDataException("Unknown synthetic gift template")
    };
    private static LocalItemAsset GiftRow(LocalItemTemplate template,ushort slot,uint count=1)
    {
        var raw=new byte[119];
        if(template.ResourceExpiration is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
        return new(Guid.NewGuid(),template,count,0,slot,new(0,template.MaximumDurability,ExpiresAt:template.ResourceExpiration),raw.ToImmutableArray(),[]);
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) GiftState(LocalItemTemplate? sourceTemplate=null)
    {
        var character=new LocalCharacter(1,0,"GIFT",0,20,0,0,new Characters().Get(0)!.Stats,38,0,0,0,0,0,Hash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,50);
        return(account,new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Items=[GiftRow(sourceTemplate??GiftTemplate(GiftBoxId),65)],Gold=500,Cera=50});
    }
    private static LocalGiftBoxDefinition GiftDefinition(int count)=>new(GiftTemplate(GiftBoxId),count,
        [new([new(GiftStackId,7,GiftTemplate(GiftStackId)),new(20,1,GiftTemplate(20))],[]){Index=2,SubIndex=3}]);
    private static LocalCashPackageOpenCommand GiftCommand(ushort sequence,ushort slot,int count)=>new(sequence,slot)
    {
        RequestOpcode=count<0?(ushort)510:(ushort)160,Category=2,Subcategory=3,
        Selections=count<0?[]:[new(GiftStackId,0),new(20,0)]
    };

    private static Task GiftBoxChoices()
    {
        var (account,before)=GiftState();
        foreach(int count in new[]{-1,2,0})
        {
            var command=GiftCommand(900,65,count);
            var after=LocalGiftBoxRules.Open(account,before,65,command.Selections,GiftDefinition(count),GiftNow,2,3);
            Check.True(after.Items.All(row=>row.Template.TemplateId!=GiftBoxId));
            Check.Equal(2,after.Items.Length);Check.Equal(7L,after.Items.Sum(row=>(long)row.Count));
            Check.Equal(1,after.Weapons.Length);Check.Equal(20u,after.Weapons[0].Weapon.TemplateId);
            Check.Equal((ushort)45,after.Weapons[0].Weapon.Durability);
            Check.True(after.Weapons[0].Weapon.QualitySeed is >0 and <999999999);
            Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
            Check.Equal(1,before.Items.Length);Check.Equal(GiftBoxId,before.Items[0].Template.TemplateId);
        }
        var required=new LocalGiftBoxCategory([
            new(GiftStackId,7,GiftTemplate(GiftStackId)),new(20,1,GiftTemplate(20)),new(GiftMaterialId,9,GiftTemplate(GiftMaterialId))],[GiftStackId]){Index=2,SubIndex=3};
        var other=new LocalGiftBoxCategory([new(10,4,GiftTemplate(10))],[]){Index=2,SubIndex=4};
        var selectable=new LocalGiftBoxDefinition(GiftTemplate(GiftBoxId),2,[required,other]);
        var selected=LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(GiftMaterialId,0)],selectable,GiftNow,2,3);
        Check.Equal(7L,selected.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
        Check.Equal(9u,selected.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
        foreach(var choices in new ImmutableArray<LocalGiftBoxSelection>[]
        {
            default,[],[new(GiftStackId,0)],[new(GiftStackId,0),new(20,0),new(GiftMaterialId,0)],
            [new(GiftStackId,0),new(GiftStackId,0)],[new(20,0),new(GiftMaterialId,0)],
            [new(GiftStackId,0),new(10,0)],[new(GiftStackId,0),new(999,0)],
            [new(GiftStackId,0),new(0,0)],[new(GiftStackId,0),new(uint.MaxValue,0)],
            [new(GiftStackId,1),new(20,0)]
        })Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,choices,selectable,GiftNow,2,3));
        foreach(var (category,subcategory) in new (byte,byte)[]{(0,3),(2,0),(2,4)})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],selectable,GiftNow,category,subcategory));
        var complete=selectable with {SelectionCount=0};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],complete,GiftNow,2,3));
        var all=LocalGiftBoxRules.Open(account,before,65,[new(20,0),new(GiftMaterialId,0),new(GiftStackId,0)],complete,GiftNow,2,3);
        Check.Equal(17L,LocalItemRules.All(all).Sum(row=>(long)row.Count));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0)],GiftDefinition(-1),GiftNow));
        var unavailable=selectable with {Categories=[required with {UnavailableReason="unsupported category"}]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],unavailable,GiftNow,2,3));
        var unsupported=GiftDefinition(-1) with {Categories=[new([new(999,1,null,"unsupported detail")],[])]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[],unsupported,GiftNow));
        var ambiguous=selectable with {Categories=[required,required with {Rewards=required.Rewards.SetItem(0,required.Rewards[0] with {Count=8})}]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],ambiguous,GiftNow,2,3));
        return Task.CompletedTask;
    }

    private static Task GiftBoxGuards()
    {
        var (account,before)=GiftState();var source=before.Items.Single();var definition=GiftDefinition(-1);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,66,[],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},65,[],definition,GiftNow));
        var expiring=source.Template with {ResourceExpiration=GiftExpiry};var expired=GiftRow(expiring,65);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before with {Items=[expired]},65,[],definition with {Template=expiring},DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        foreach(var template in new[]{source.Template with {MinimumLevel=21},source.Template with {UsableJobs=2}})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before with {Items=[GiftRow(template,65)]},65,[],definition with {Template=template},GiftNow));
        var filler=new Items().Get(10)!;
        var full=before with {Items=before.Items.AddRange(Enumerable.Range(66,55).Select(slot=>GiftRow(filler,(ushort)slot,5)))};
        var single=definition with {Categories=[new([new(GiftStackId,1,GiftTemplate(GiftStackId))],[])]};
        var fits=LocalGiftBoxRules.Open(account,full,65,[],single,GiftNow);
        Check.Equal(56,fits.Items.Length);Check.Equal(GiftStackId,fits.Items.Single(row=>row.Slot==65).Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,full,65,[],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,full with {Items=full.Items.SetItem(0,source with {Count=2})},65,[],single,GiftNow));
        Check.Equal(56,full.Items.Length);Check.Equal(source.InstanceId,full.Items[0].InstanceId);Check.Equal(1u,full.Items[0].Count);
        return Task.CompletedTask;
    }

    private static Task GiftBoxCore()
    {
        var template=GiftTemplate(GiftStackId);var source=GiftRow(template,65);
        Check.True(LocalItemRules.ValidTemplate(template));Check.True(LocalItemRules.OrdinaryNew(source));
        Check.Equal(GiftExpiry,source.Attributes.ExpiresAt!.Value);Check.Equal((int)GiftExpiry,BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan(56,4)));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Attributes=source.Attributes with {ExpiresAt=GiftExpiry+1}}));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Raw119=source.Raw119.SetItem(60,1)}));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Detail=[1]}));
        Check.True(LocalItemRules.OrdinaryNew(GiftRow(GiftTemplate(GiftBoxId),65)));
        Check.True(!LocalItemRules.ValidTemplate(template with {PvfGiftItem=false}));
        Check.True(!LocalItemRules.ValidTemplate(template with {ResourceExpiration=-1}));
        Check.True(!LocalItemRules.ValidTemplate(template with {ResourceExpiration=(long)int.MaxValue+1}));
        var grant=LocalGiftBoxRules.Grant(template,7,GiftNow);
        Check.Equal(7u,grant.Count);Check.Equal(GiftExpiry,grant.Attributes.ExpiresAt!.Value);
        var expected=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(56),(int)GiftExpiry);
        Check.Bytes(expected,grant.Raw119.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,0,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        return Task.CompletedTask;
    }

    private sealed class GiftTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is GiftBoxId or GiftStackId or GiftMaterialId?GiftTemplate(id):new Items().Get(id);
    }
    private static Task GiftBoxResources()
    {
        const string source="[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n[booster selection num]\n2\n[booster category num]\n2 1 1\n";
        const string category="[booster select category]\n0 0\n[default select]\n1 700002\n[etc]\n700002 7 999999 3 20 1\n[/etc]\n[/booster select category]\n";
        LocalGiftBoxReward Resolve(uint id,uint count,string? reason)=>new(id,count,id==999999?null:GiftTemplate(id),reason??(id==999999?"unknown synthetic detail":null));
        LocalGiftBoxDefinition Parse(string text)=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text,Resolve);
        var definition=Parse(source+category);Check.Equal(2,definition.SelectionCount);Check.Equal(1,definition.Categories.Length);
        var group=definition.Categories.Single();Check.True(group.UnavailableReason is null);Check.Equal((byte)0,group.Index);Check.Equal((byte)0,group.SubIndex);
        Check.Equal(3,group.Rewards.Length);Check.Equal(GiftStackId,group.RequiredItems.Single());Check.Equal(7u,group.Rewards[0].Count);
        var unknown=group.Rewards.Single(reward=>reward.TemplateId==999999);Check.Equal(3u,unknown.Count);Check.True(unknown.Template is null);Check.Equal("unknown synthetic detail",unknown.UnavailableReason);
        var (account,before)=GiftState();
        var accepted=LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],definition,GiftNow);
        Check.Equal(8L,LocalItemRules.All(accepted).Sum(row=>(long)row.Count));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(999999,0)],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(20,0),new(999999,0)],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>Parse(source+category+"[unsupported use condition]\n1\n"));
        Check.Throws<InvalidDataException>(()=>Parse(source+category.Replace("[/booster select category]\n","")));
        Check.Throws<InvalidDataException>(()=>Parse(source+category+category));
        foreach(string malformed in new[]{category.Replace("700002 7","700002 0"),category.Replace("700002 7","700002 -1"),
            category.Replace("700002 7","700002 4294967296"),category.Replace("700002 7","700002"),
            category.Replace("[/etc]\n",""),category.Replace("1 700002","2 700002")})
        {
            var rejected=Parse(source+malformed);Check.True(rejected.Categories.Single().UnavailableReason is not null);
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],rejected,GiftNow));
        }
        return Task.CompletedTask;
    }
    private static Task GiftItemResources()
    {
        const string ordinary="[stackable type]\n`[waste]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n";
        var frozen=LocalPvfItemTemplates.Parse(GiftBoxId,false,ordinary,Hash);
        Check.Equal(frozen,LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,ordinary,Hash));Check.True(!frozen.PvfGiftItem);
        const string equipment="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n";
        Check.Equal(LocalPvfItemTemplates.Parse(20,true,equipment,Hash),LocalPvfGiftItemTemplates.Parse(20,true,equipment,Hash));
        string selection=ordinary.Replace("`[waste]`","`[booster selection]`");
        var intact=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection,Hash);
        Check.True(intact.PvfGiftItem);Check.True(intact.ResourceExpiration is null);Check.Equal((ushort)65,intact.FirstBagSlot);
        var expiring=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection+"[expiration date]\n`2030-10-28 06:00:00`\n",Hash);
        Check.True(expiring.PvfGiftItem);Check.Equal(GiftExpiry,expiring.ResourceExpiration!.Value);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(expiring,1,DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        foreach(string invalid in new[]{"2030 10 28","`2030-02-30 06:00:00`","`2030-10-28`","`2100-10-28 06:00:00`","`1970-01-01 00:00:00`"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection+"[expiration date]\n"+invalid+"\n",Hash));
        return Task.CompletedTask;
    }
    private static Task GiftBoxWire()
    {
        // SourceDerived160 ordinary branch; frozen synthetic IDs, quantities and attachment values.
        // U16 slot, U32 opens, U8 category/subcategory, U32 item IDs, zero attribute count and tail.
        byte[] body=Convert.FromHexString("410001000000020362AE0A0063AE0A000000");
        var request=LocalCommercePackets.ReadSelectionBoxOpen(body);
        Check.Equal((ushort)65,request.Slot);Check.Equal((byte)2,request.Category);Check.Equal((byte)3,request.Subcategory);
        Check.Equal(2,request.Items.Length);Check.Equal(GiftStackId,request.Items[0]);Check.Equal(GiftMaterialId,request.Items[1]);
        Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000030062AE0A0005000000000562AE0A0002000000000563AE0A00090000000000"),
            LocalCommercePackets.SelectionBoxOpened(GiftBoxId,65,[new(GiftStackId,5,5),new(GiftStackId,2,5),new(GiftMaterialId,9,0)]));
        Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000010014000000785634120000"),
            LocalCommercePackets.SelectionBoxOpened(GiftBoxId,65,[new(20,0x12345678,0)]));
        Check.Bytes(Convert.FromHexString("000400"),LocalCommercePackets.Rejected(4));
        Check.Bytes(Convert.FromHexString("001600"),LocalCommercePackets.Rejected(22));
        foreach(byte[] malformed in new[]{Array.Empty<byte>(),body[..10],body[..13],body[..17],body.Concat(new byte[]{0}).ToArray(),
            Convert.FromHexString("410001000000020362AE0A0062AE0A000000"),
            Convert.FromHexString("41000100000002030000000063AE0A000000"),
            Convert.FromHexString("4100010000000203FFFFFFFF63AE0A000000")})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSelectionBoxOpen(malformed));
        foreach(var (offset,value) in new (int,byte)[]{(0,64),(0,121),(2,0),(2,2),(16,1),(17,1)})
        {
            var malformed=(byte[])body.Clone();malformed[offset]=value;
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSelectionBoxOpen(malformed));
        }
        return Task.CompletedTask;
    }
    private static async Task GiftBoxTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-box-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET gold=10000,revision=revision+1");
        var definition=new LocalGiftBoxDefinition(GiftTemplate(GiftBoxId),2,
            [new([new(GiftStackId,7,GiftTemplate(GiftStackId)){AttachType=5},new(GiftMaterialId,9,GiftTemplate(GiftMaterialId)){AttachType=0}],[]){Index=2,SubIndex=3}]);
        await using var fixture=await Fixture.Create(folder,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        LocalAssetsSnapshot committed;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001),930);
            await Expected(socket,1,64,930);await Expected(socket,0,53,930);await Expected(socket,0,13,930);
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);
            Check.Equal((ushort)0,before.BagExpansion);string facts=CashCartFacts(path);
            await Send(socket,510,Convert.FromHexString("410000"),931);
            Check.Bytes(Convert.FromHexString("000400"),(await Expected(socket,1,510,931)).Body);
            await CashCartBarrier(socket,932);Check.Equal(facts,CashCartFacts(path));
            await Send(socket,160,Convert.FromHexString("410001000000020362AE0A00140000000000"),933);
            Check.Bytes(Convert.FromHexString("000400"),(await Expected(socket,1,160,933)).Body);
            await CashCartBarrier(socket,934);Check.Equal(facts,CashCartFacts(path));
            // The existing owner helper prepares the full inventory without another NPC wire matrix.
            var full=await Run(fixture.Sessions.Last(),new LocalNpcBuyCommand(935,10,155,1,2));Check.Equal(LocalCommerceStatus.Bought,full.Result);
            Check.Equal(32,full.Assets!.Items.Length);facts=CashCartFacts(path);
            byte[] open=Convert.FromHexString("410001000000020362AE0A0063AE0A000000");
            await Send(socket,160,open,936);Check.Bytes(Convert.FromHexString("001600"),(await Expected(socket,1,160,936)).Body);
            await CashCartBarrier(socket,937);Check.Equal(facts,CashCartFacts(path));
            Check.Equal(before.Items[0].InstanceId,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Single(row=>row.Template.TemplateId==GiftBoxId).InstanceId);
            var cleared=await Run(fixture.Sessions.Last(),new LocalSellCommand(938,1,2,[new(0,66,5)]));Check.Equal(LocalCommerceStatus.Sold,cleared.Result);
            await Send(socket,160,open,939);
            byte[] ack=(await Expected(socket,1,160,939)).Body;
            Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000030062AE0A0005000000000562AE0A0002000000000563AE0A00090000000000"),ack);
            byte[] bag=(await Expected(socket,0,13,939)).Body;AssertBag(bag,9235,150);Check.Equal((ushort)35,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
            await CashCartBarrier(socket,940);committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(7L,committed.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
            Check.Equal(9u,committed.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
            Check.True(committed.Items.All(row=>row.Template.TemplateId!=GiftBoxId));
        }
        using var reconnected=await fixture.Open();byte[] restoredBag=(await Enter(reconnected)).Body;AssertBag(restoredBag,9235,150);
        Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
    private sealed class GiftCatalog(LocalGiftBoxDefinition definition) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog inner=CommerceTests.FixtureCatalog();
        public LocalGiftBoxDefinition? FindGiftBox(uint template)=>template==definition.Template.TemplateId?definition:inner.FindGiftBox(template);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==900001?new(commodity,GiftBoxId,1,7):inner.ResolveCash(character,commodity);
        public LocalCashPackageOffer ResolvePackage(uint template)=>inner.ResolvePackage(template);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>inner.ResolveNpc(character,npc,shop,template);
        public uint SalePrice(uint template)=>inner.SalePrice(template);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>inner.DisassemblyRewards(template,random);
        public void RequireNpc(LocalCharacter character,uint npc)=>inner.RequireNpc(character,npc);
    }
    private static async Task GiftBoxStorage(int selectionCount)
    {
        string path=Path.Combine(Program.Work,"gift-box-"+selectionCount+".db");await Seed(path);
        var store=new SqliteStateStore(path);var boundary=new CartAssetStore(store);var catalog=new GiftCatalog(GiftDefinition(selectionCount));
        GameSession OwnerForGift(SqliteStateStore database,ILocalAssetsStore assets)=>new(8,
            new LocalCommerceExecutor(assets,catalog,new GiftTemplates(),new LocalEntryExecutor(database,new Characters()),clock:()=>GiftNow));
        LocalAssetsSnapshot committed;
        await using(var owner=OwnerForGift(store,boundary))
        {
            await Enter(owner);var purchased=await Run(owner,new LocalCashBuyCommand(910,900001));Check.Equal(LocalCommerceStatus.CashBought,purchased.Result);
            var before=purchased.Assets!;var source=before.Items.Single();Check.Equal(43L,before.Cera);string facts=CashCartFacts(path);
            var command=GiftCommand(911,source.Slot,selectionCount);
            var wrongOpcode=command with {RequestOpcode=selectionCount<0?(ushort)160:(ushort)510};
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,wrongOpcode)).Result);Check.Equal(1,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"CREATE TRIGGER reject_gift_reward BEFORE INSERT ON local_item_assets WHEN json_extract(NEW.template_json,'$.TemplateId')="+GiftStackId+" AND NEW.slot=66 BEGIN SELECT RAISE(ABORT,'gift reward rollback'); END");
            var failed=await Run(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
            Check.Equal(2,boundary.Preparations);Check.Equal(before.Revision,Account(owner).Selected!.Revision);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_gift_reward");
            var opened=await Run(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);committed=opened.Assets!;
            Check.Equal(3,boundary.Preparations);Check.Equal(before.Revision+1,committed.Revision);
            Check.Equal(before.Gold,committed.Gold);Check.Equal(before.Cera,committed.Cera);Check.Equal(before.Coin,committed.Coin);
            Check.Equal(3,LocalItemRules.All(committed).Length);Check.Equal(8L,LocalItemRules.All(committed).Sum(row=>(long)row.Count));
            Check.True(LocalItemRules.All(committed).All(row=>row.InstanceId!=Guid.Empty && row.InstanceId!=source.InstanceId));
            Check.Equal(7L,committed.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
            Check.Equal(1u,LocalItemRules.All(committed).Single(row=>row.Template.TemplateId==20).Count);
            foreach(var row in committed.Items)
            {
                Check.True(LocalItemRules.OrdinaryNew(row));Check.Equal(GiftExpiry,row.Attributes.ExpiresAt!.Value);
                Check.Equal((int)GiftExpiry,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
            }
            Check.True(LocalItemRules.SameAssets(committed,await store.ReadAssetsAsync(Account(owner),default)));facts=CashCartFacts(path);
            var replay=await Run(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            Check.Equal(3,boundary.Preparations);Check.Equal(committed.Revision,Account(owner).Selected!.Revision);
            Check.True(opened.Grants.SequenceEqual(replay.Grants));Check.True(LocalItemRules.SameAssets(committed,replay.Assets!));Check.Equal(facts,CashCartFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,GiftCommand(912,source.Slot,selectionCount))).Result);
            Check.Equal(3,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var reopenedStore=new SqliteStateStore(path);await reopenedStore.InitializeLocalEntryAsync(default);
        await using var reconnected=OwnerForGift(reopenedStore,reopenedStore);await Enter(reconnected);
        var restored=await reopenedStore.ReadAssetsAsync(Account(reconnected),default);
        Check.True(LocalItemRules.SameAssets(committed,restored));
        foreach(var row in LocalItemRules.All(committed))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(saved=>saved.InstanceId==row.InstanceId)));
        string restoredFacts=CashCartFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reconnected,GiftCommand(911,65,selectionCount))).Result);
        Check.Equal(restoredFacts,CashCartFacts(path));
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LostLandShopTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lost Land shops bind five merchant lists to camp and three actual rooms",Merchants);
        yield return("Lost Land crystal purchase and assembly share atomic payment rollback and reconnect",Trade);
        yield return("Lost Land nine jewelry drawings preserve fragment order and C25 native result",Drawings);
        yield return("C25 recipe grammar distinguishes packed input costs from vendor prices and skill recipes",DrawingCatalogTests.Grammar);
        yield return("C25 ordinary drawings handle gold, split stacks, failure refunds, empty result and remodel",OrdinaryDrawings);
        yield return("C25 ordinary drawing mastery persists with costs and honors character rank and experience gates",DrawingMastery);
        yield return("Hope C25 weapon drawing debits split costs and preserves crafted weapon on reconnect",WeaponDrawing);
        yield return("C25 equipment upgrade verifies donor shared materials gold and both outcomes",EquipmentDrawing);
        yield return("N86 drawings and equipment compounds select distinct conditions and special reinforcement preserves both fields",DrawingNotices);
    }

    private static Task DrawingNotices()
    {
        const string recipe="[stackable type]\n`[recipe]` 1\n[output item]\n305419896 1\n[/output item]\n";
        var parameters=new GiftResourceScript("[notice legacy with upgrade]\n10\n");
        var rule=LocalPvfItemTemplates.ParseDrawingNotice(new(recipe+"[broadcast type]\n1\n"),parameters)!;
        LocalItemAsset Gear(byte level)=>Stack(9,0x12345678) with {Attributes=new(9012,30,level)};
        Check.Equal(LocalDrawingNotice.None,rule.Select(Gear(9),false));
        Check.Equal(LocalDrawingNotice.Drawing,rule.Select(Gear(10),false));
        Check.Equal(LocalDrawingNotice.Compound,rule.Select(Gear(0),true));
        Check.Equal(LocalDrawingNotice.Compound,rule.Select(Gear(12),true));
        Check.Equal(LocalDrawingNotice.None,rule.Select(Stack(9,100300097),true));
        var quiet=LocalPvfItemTemplates.ParseDrawingNotice(new(recipe+"[broadcast type]\n0\n"),parameters)!;
        Check.Equal(LocalDrawingNotice.None,quiet.Select(Gear(12),true));
        Check.Bytes(Convert.FromHexString("0A013412785634120A"),LocalEquipmentNoticePackets.Drawing(0x1234,rule.Product,10));
        Check.Bytes(Convert.FromHexString("1134127856341200"),LocalEquipmentNoticePackets.Compound(0x1234,rule.Product,0));
        Check.Bytes(Convert.FromHexString("113412785634120C"),LocalEquipmentNoticePackets.Compound(0x1234,rule.Product,12));
        var core=LocalMagicSealPackets.UnsealedCore(new byte[119],[new(1,2,3),new(4,5,6),new(7,8,9)],10,new(1,11,new(12,13,14)));
        var gear=new LocalBagItemView(9,0x12345678,9012,30,core,true,12,0){Amalgamation=0x09ABCDEF};
        Check.Bytes(Convert.FromHexString("1E013412785634120C030102030405060708090A010B0C0D0EEFCDAB0902000000A1A203000000A3A4A5"),
            LocalEquipmentNoticePackets.SpecialUpgrade(0x1234,gear,[0xa3,0xa4,0xa5],[0xa1,0xa2]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentNoticePackets.SpecialUpgrade(0x1234,gear,[1],new byte[32]));
        return Task.CompletedTask;
    }

    internal static LocalItemTemplate Template(uint id)
    {
        string hash=new('D',64);
        if(id>=100000000)return new(id,LocalItemKind.Equipment,9,64,19,1,30,65,ushort.MaxValue,hash){WornSlotIsNative=true};
        bool material=id is 10001802 or >=10092844 and <=10092883;
        return new(id,LocalItemKind.Stackable,material?(ushort)121:(ushort)65,material?(ushort)176:(ushort)120,
            ushort.MaxValue,material?9999u:1000u,0,1,ushort.MaxValue,hash);
    }
    private static LocalItemAsset Stack(ushort slot,uint id,uint count=1,bool locked=false)
        =>new(Guid.NewGuid(),Template(id),count,0,slot,new(0,0,Locked:locked),new byte[119].ToImmutableArray(),[]);

    private static async Task<QuestCinematicTests.Fixture> Buyer(string name)
    {
        var f=await QuestCinematicTests.Fixture.Create("land-shop-"+name);
        await f.Save(f.Account.Selected! with {Level=25});await f.Position(40,0,845,155);
        return f;
    }
    private static async Task Commit(QuestCinematicTests.Fixture f,LocalAssetsSnapshot next)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }

    private static async Task Merchants()
    {
        var f=await Buyer("rooms");var id=Guid.NewGuid();
        await Commit(f,LocalLostLandAdmission.PlanEntry(f.Account,f.Assets,id,DateTimeOffset.UtcNow,new(LocalChannelKind.Town,true),true));
        var a=f.Account;var pending=LocalLostLandAdmission.Open(a,f.Assets,id);
        var start=pending.Load(a,pending.Visit);
        var rooms=new Dictionary<uint,LocalLostLandRun>{{start.Room.MapId,start}};
        var queue=new Queue<LocalLostLandRun>();queue.Enqueue(start);
        while(queue.TryDequeue(out var run))
            foreach(var next in run.Exits)
            {
                if(rooms.ContainsKey(next.MapId))continue;
                var moved=run.Move(a,run.Visit,new(next.X,next.Y));
                var arrived=moved.Load(a,moved.Visit);
                rooms.Add(next.MapId,arrived);queue.Enqueue(arrived);
            }
        var merchant=rooms[38039];var doctor=rooms[11250];
        var before=f.Assets with {Items=[Stack(121,10092844,30),Stack(122,10092845,10),Stack(123,10092849,10)]};
        LocalAssetsSnapshot Buy(LocalLostLandRun? run,uint shop,uint npc,uint item)
            =>LocalLostLandShop.Plan(a,before,run,new(1,item,1,npc,shop),Template);
        // 原有 122 项中的 9 件成品现由配方目录准备，不再由商店维护第二份成品表。
        Check.Equal(113,LocalLostLandShop.TemplateIds.Count());
        var outputs=Enumerable.Range(10092904,9).Select(id=>Jewelry((uint)id)!.Product);
        Check.Equal(122,LocalLostLandShop.TemplateIds.Union(outputs).Count());
        Check.Throws<InvalidDataException>(()=>Buy(pending,71,1053,10093701));
        Check.Throws<InvalidDataException>(()=>Buy(start,101,1055,10093342));
        Check.Throws<InvalidDataException>(()=>Buy(merchant,71,146,10093701));
        Check.Throws<InvalidDataException>(()=>Buy(merchant,1005,1054,10092764));
        Check.Throws<InvalidDataException>(()=>Buy(merchant,1005,1051,10092741));
        Check.Throws<InvalidDataException>(()=>Buy(doctor,1006,1054,10092913));
        Check.True(Buy(null,101,1055,10093342).Items.Any(i=>i.Template.TemplateId==10093342));
        Check.True(Buy(merchant,1005,1051,10092764).Items.Any(i=>i.Template.TemplateId==10092764));
        Check.True(Buy(merchant,1006,1054,10092741).Items.Any(i=>i.Template.TemplateId==10092741));
        foreach(var (shop,npc) in new (uint,uint)[]{(1005,1051),(1006,1054)})
            Check.True(Buy(merchant,shop,npc,10092938).Items.All(i=>i.Template.TemplateId!=10092844));
        var converted=Buy(doctor,1007,1052,10092845);
        Check.Equal(11u,converted.Items.Single(i=>i.Template.TemplateId==10092845).Count);
        Check.Equal(27u,converted.Items.Single(i=>i.Template.TemplateId==10092844).Count);
        before=before with {Items=[Stack(121,10092844,50)]};
        foreach(uint npc in new uint[]{146,1053})Check.True(Buy(start,71,npc,10093701).Items.Any(i=>i.Template.TemplateId==10093701));
        Check.Throws<InvalidDataException>(()=>Buy(null,71,1053,10093701));
        Check.True(LocalLostLandShop.WithinLevel(10092942,85));Check.True(!LocalLostLandShop.WithinLevel(10092942,86));
        Check.True(LocalLostLandShop.WithinLevel(10092896,75));Check.True(!LocalLostLandShop.WithinLevel(10092896,74));
    }

    private static async Task Trade()
    {
        var f=await Buyer("trade");
        LocalAssetGrant Grant(uint id,uint count)=>new(Template(id),count,new(0,0));
        await Commit(f,LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            Grant(10092849,100),Grant(10092863,1),Grant(10092864,1),Grant(10092865,1)));
        var command=new LocalNpcBuyCommand(7,10092905,1,146,71);
        LocalAssetsSnapshot Buy(LocalAssetsSnapshot before,LocalNpcBuyCommand request)
            =>LocalLostLandShop.Plan(f.Account,before,null,request,Template);
        var split=f.Assets with {Items=[Stack(121,10092849,40),Stack(122,10092849,60),Stack(123,10092849,200,true)]};
        var paid=Buy(split,command);
        Check.Equal(200u,paid.Items.Single(i=>i.Template.TemplateId==10092849).Count);
        Check.Throws<InvalidDataException>(()=>Buy(split,command with {Count=2}));
        Check.Throws<InvalidDataException>(()=>Buy(split,command with {Kind=1}));
        Check.Throws<InvalidDataException>(()=>Buy(split,command with {Count=0}));
        Check.Throws<InvalidDataException>(()=>Buy(split,command with {Template=10003662}));
        var planned=Buy(f.Assets,command);
        using(var discard=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default)){}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Commit(f,planned);
        Check.Throws<InvalidDataException>(()=>Buy(f.Assets,command));
        var drawing=f.Assets.Items.Single(i=>i.Template.TemplateId==10092905);
        var before=f.Assets;
        var (assembled,assembly)=LocalDrawingCraft.Plan(f.Account,before,null,drawing.Slot,Jewelry(10092905)!,Template,DateTimeOffset.UtcNow);
        using(var discard=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,assembled,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Commit(f,assembled);
        Check.Equal(drawing.Slot,assembly.Spent[0].Slot);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(1,f.Assets.Items.Count(i=>i.Template.TemplateId==100321882));
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId is not (10092905 or >=10092863 and <=10092865)));
        Check.Throws<InvalidDataException>(()=>LocalDrawingCraft.Plan(f.Account,f.Assets,null,drawing.Slot,Jewelry(10092905)!,Template,DateTimeOffset.UtcNow));
    }

    internal static LocalDrawingRecipe? Jewelry(uint paper)
    {
        if(paper is <10092904 or >10092912)return null;
        uint[] products=[100300097,100321882,100312032,100300098,100321883,100312033,100300099,100321884,100312034];
        uint[] first=[10092857,10092863,10092860,10092866,10092872,10092869,10092875,10092881,10092878];
        uint index=paper-10092904,id=first[index];
        return new(paper,0,products[index],[(id,1),(id+1,1),(id+2,1)]);
    }

    private static async Task Drawings()
    {
        var f=await Buyer("jewelry");
        uint[] products=[100300097,100321882,100312032,100300098,100321883,100312033,100300099,100321884,100312034];
        uint[] first=[10092857,10092863,10092860,10092866,10092872,10092869,10092875,10092881,10092878];
        for(int i=0;i<9;i++)
        {
            var before=f.Assets with {Items=[Stack(65,10092904u+(uint)i),Stack(124,first[i]),Stack(122,first[i]+1),Stack(121,first[i]+2)]};
            (LocalAssetsSnapshot Assets,LocalDrawingAssembly Result) Plan(LocalAssetsSnapshot source)=>
                LocalDrawingCraft.Plan(f.Account,source,null,65,Jewelry(10092904u+(uint)i)!,Template,DateTimeOffset.UtcNow);
            Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.RemoveAt(1)}));
            Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.SetItem(1,Stack(124,first[i],1,true))}));
            var (next,result)=Plan(before);var product=next.Items.Single();
            Check.Equal(products[i],product.Template.TemplateId);
            var slots=result.Spent.Select(c=>c.Slot).ToArray();
            Check.True(slots.SequenceEqual(new ushort[]{65,124,122,121}));
            var body=LocalLostLandShopPackets.Crafted(result.Spent,new(product.Slot,products[i],
                product.Attributes.QualitySeed,product.Attributes.Durability,product.Raw119.ToArray()));
            Check.Equal(186,body.Length);Check.Equal((byte)4,body[1]);
            Check.Equal(products[i],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(35)));
        }
        Check.Equal((ushort)65,LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,1,0,0,1]));
        Check.Equal((ushort)65,LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,1,0]));
        Check.Throws<ProtocolException>(()=>LocalLostLandShopPackets.ReadAssembly([65,0,0,0,1,1,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,2,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,1,0,0]));
    }

    private static async Task OrdinaryDrawings()
    {
        var f=await Buyer("ordinary-drawing");
        const uint paper=10315113,soul=10315126,product=100312940,other=10312876;
        var recipe=new LocalDrawingRecipe(paper,0,product,[(soul,400),(0,100)])
        {
            SuccessRate=1000,Failure=[(soul,100)],RemodelRandom=true,
            RemodelWeights=[(0,150),(1,400),(2,400),(3,30),(4,15),(5,5)]
        };
        LocalItemTemplate Item(uint id)=>id switch
        {
            soul or other=>Template(id) with {FirstBagSlot=121,LastBagSlot=176,StackLimit=500},
            _=>Template(id)
        };
        await Commit(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new(Item(paper),2,new(0,0)),new(Item(soul),499,new(0,0))],new(Gold:200)));
        var before=f.Assets;var now=DateTimeOffset.UtcNow;
        ushort slot=before.Items.Single(i=>i.Template.TemplateId==paper).Slot;
        var source=before.Items.Single(i=>i.Template.TemplateId==soul);
        (LocalAssetsSnapshot Assets,LocalDrawingAssembly Result) Plan(LocalAssetsSnapshot assets,LocalDrawingRecipe drawing,int roll)=>
            LocalDrawingCraft.Plan(f.Account,assets,null,slot,drawing,Item,now,max=>max==10000?roll:999);
        Check.Throws<InvalidDataException>(()=>Plan(before with {Gold=99},recipe,0));
        Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.Replace(source,source with {Count=399})},recipe,0));
        var made=Plan(before,recipe,999);
        var gear=made.Assets.Items.Single(r=>r.Template.TemplateId==product);
        Check.True(made.Result.Success&&gear.Attributes.Reinforcement==5&&gear.Raw119[10]==5);
        Check.Equal(before.Gold-100,made.Assets.Gold);
        var empty=Plan(before,recipe with {Failure=[]},1000);
        Check.True(!empty.Result.Success&&LocalDrawingCraft.Products(before,empty.Assets,empty.Result.Spent).IsEmpty);
        var ack=LocalLostLandShopPackets.CraftResults(empty.Result.Spent,[]);
        Check.Equal(4+7*empty.Result.Spent.Length,ack.Length);
        Check.Equal((byte)0,ack[^1]);Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));
        var failed=Plan(before,recipe,1000);
        var refund=LocalDrawingCraft.Products(before,failed.Assets,failed.Result.Spent).Single();
        Check.True(!failed.Result.Success&&refund.InstanceId==source.InstanceId&&refund.Granted==100);
        Check.Equal(199u,failed.Assets.Items.Single(i=>i.InstanceId==source.InstanceId).Count);
        var split=Plan(before,recipe with {Product=other,ProductCount=503,RemodelRandom=false,SuccessRate=10000},0);
        var grants=LocalDrawingCraft.Products(before,split.Assets,split.Result.Spent);
        Check.True(grants.Select(g=>g.Granted).SequenceEqual([500u,3u]));
        var packet=LocalLostLandShopPackets.CraftResults(split.Result.Spent,grants.Select(g=>
            new LocalCommerceItemView(g.Slot,g.TemplateId,g.Granted,0,new byte[119])).ToArray());
        Check.Equal(4+7*split.Result.Spent.Length+2*154,packet.Length);
        Check.Equal((byte)2,packet[3+7*split.Result.Spent.Length]);
        await Commit(f,failed.Assets);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(before.Gold-100,f.Assets.Gold);
        Check.Equal(199u,f.Assets.Items.Single(i=>i.Template.TemplateId==soul).Count);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==paper).Count);
    }

    private static async Task DrawingMastery()
    {
        var f=await Buyer("drawing-mastery");
        const uint paper=10092904,material=10092844,product=10092845;
        var recipe=new LocalDrawingRecipe(paper,0,product,[(material,2)])
        {
            MinimumLevel=25,Profession="ring",MakingLevel=1,
            SkillRules=new([(0,1),(1,10),(2,20),(3,25)],1,2)
        };
        await Commit(f,LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            new(Template(paper),5,new(0,0)),new(Template(material),10,new(0,0))));
        ushort sequence=0;
        async Task Craft(LocalDrawingRecipe drawing,string status,uint used,uint made,int xp)
        {
            var executor=new LocalLostLandExecutor(f.Store,f.Catalog,Template,LostLandChestTests.Table,new FoundationExecutor(),
                drawingRecipe:id=>id==paper?drawing:null);
            var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)
                .Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
            var slot=f.Assets.Items.Single(i=>i.Template.TemplateId==paper).Slot;
            var request=new LocalLostLandRequest(new LocalLostLandAssembleCommand(slot),Sequence:++sequence);
            var effect=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,modules)),default);
            using(var write=effect.Prepared)
            {
                var outcome=(LocalLostLandOutcome)(write?.Success.Outcome??effect.Outcome)!;
                Check.True(status==outcome.Status,outcome.Reason??outcome.Status);
                if(status=="Rejected")Check.True(write is null);
                else
                {
                    Check.True(write is not null&&write.Commit() is null);
                    f.Account=outcome.Account;f.Assets=outcome.Assets!;
                }
            }
            await f.Reconnect(Guid.NewGuid());
            uint Count(uint id)=>f.Assets.Items.SingleOrDefault(i=>i.Template.TemplateId==id)?.Count??0;
            Check.Equal(5u-used,Count(paper));Check.Equal(10u-used*2,Count(material));Check.Equal(made,Count(product));
            Check.Equal(xp,f.Account.Selected!.Gameplay.DrawingExperience?.GetValueOrDefault("ring")??0);
        }
        await Craft(recipe with {MinimumLevel=26},"Rejected",0,0,0);
        await Craft(recipe with {MakingLevel=2},"Rejected",0,0,0);
        await Craft(recipe with {SuccessRate=0},"AssemblyFailed",1,0,0);
        await Craft(recipe,"Assembled",2,1,1);
        await Craft(recipe,"Assembled",3,2,2);
        // 当前熟练度 3 级，超过此配方 2 级。经验仍低于上限，制作成功也不再增加。
        await Craft(recipe,"Assembled",4,3,2);
    }

    private static async Task WeaponDrawing()
    {
        var recipe=new LocalDrawingRecipe(10308631,101030820,101030833,[(10158964,10),(10307438,100)]);
        LocalItemTemplate Item(uint id)=>id switch
        {
            101030820 or 101030833=>new(id,LocalItemKind.Weapon,9,64,12,1,45,95,ushort.MaxValue,new('A',64))
                {WeaponQualification=LocalWeaponQualification.None},
            10158964 or 10307438=>Template(id) with {FirstBagSlot=121,LastBagSlot=176,StackLimit=60},
            _=>Template(id)
        };
        var f=await Buyer("weapon");
        var raw=new byte[119];raw[10]=11;raw[0x57]=8;raw[19]=2;raw[20]=63;
        await Commit(f,LocalAssetMutations.PlanGrant(f.Account,f.Assets,new(Item(recipe.Paper),2,new(0,0)),
            new(Item(recipe.Source),1,new(7777,43,11,8,2,63){InitialAmplification=true},raw.ToImmutableArray()),
            new(Item(10158964),10,new(0,0)),new(Item(10307438),115,new(0,0))));
        var crafted=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==recipe.Source);
        var before=f.Assets;
        ushort slot=before.Items.Single(i=>i.Template.TemplateId==recipe.Paper).Slot;
        (LocalAssetsSnapshot Assets,LocalEquipmentAssembly Result) Plan(LocalAssetsSnapshot assets)=>
            LocalDrawingCraft.PlanEquipmentAssembly(f.Account,assets,null,slot,recipe,Item,DateTimeOffset.UtcNow);
        var rows=LocalItemRules.All(before);
        raw[14]=123;raw[18]=2;
        var enchanted=crafted with {Attributes=crafted.Attributes with {Enchantment=123,EnchantUpgradeCount=2},Raw119=raw.ToImmutableArray()};
        var sample=Plan(LocalItemRules.WithItems(before,rows.Select(i=>i.InstanceId==crafted.InstanceId?enchanted:i)));
        Check.True(LocalItemRules.Same(enchanted with {Template=Item(recipe.Product)},
            LocalItemRules.All(sample.Assets).Single(i=>i.InstanceId==crafted.InstanceId)));
        Check.Throws<InvalidDataException>(()=>Plan(LocalItemRules.WithItems(before,rows.Where(i=>i.Template.TemplateId!=10158964))));
        Check.Throws<InvalidDataException>(()=>Plan(LocalItemRules.WithItems(before,rows.Select(i=>i.Template.TemplateId==recipe.Source
            ?i with {Attributes=i.Attributes with {Locked=true}}:i))));
        Check.Throws<InvalidDataException>(()=>Plan(LocalItemRules.WithItems(before,rows.Add(crafted with {InstanceId=Guid.NewGuid(),Slot=39}))));
        var (next,result)=Plan(before);
        var proof=new LocalEquipmentAssemblyProof(slot,id=>id==recipe.Paper?recipe:null,Item,DateTimeOffset.UtcNow,result.Roll);
        Check.Throws<InvalidDataException>(()=>proof.Verify(f.Account,before,next with {Items=before.Items}));
        using(var discard=await f.Store.PrepareEquipmentAssemblyAsync(f.Account,before,next,proof,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var executor=new LocalLostLandExecutor(f.Store,f.Catalog,Item,LostLandChestTests.Table,new FoundationExecutor(),
            drawingRecipe:proof.Drawings);
        var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)
            .Add(typeof(LocalAssetsSnapshot),before).Add(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town));
        var body=new PacketWriter().U32(slot).U8(0).U16(1).U8(0).U8(1).Bytes();
        var request=new LocalLostLandRequest(new LocalLostLandAssembleCommand(LocalLostLandShopPackets.ReadAssembly(body)),Sequence:12);
        var effect=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,modules)),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,(effect.Outcome as LocalLostLandOutcome)?.Reason??"Missing C25 transaction");
            var outcome=(LocalLostLandOutcome)prepared!.Success.Outcome!;
            Check.True(prepared.Commit() is null);
            Check.True(outcome.EquipmentAssembly!.Spent.SequenceEqual(result.Spent));
            f.Account=outcome.Account;f.Assets=outcome.Assets!;
        }
        await f.Reconnect(Guid.NewGuid());
        var weapon=LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==result.Equipment);
        Check.True(LocalItemRules.Same(crafted with {Template=Item(recipe.Product)},weapon));
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==recipe.Paper).Count);
        Check.Equal(15u,f.Assets.Items.Single(i=>i.Template.TemplateId==10307438).Count);
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId!=10158964));
        Check.Throws<InvalidDataException>(()=>Plan(f.Assets));
        var ack=LocalLostLandShopPackets.Crafted(result.Spent,new(weapon.Slot,recipe.Product,
            weapon.Attributes.QualitySeed,weapon.Attributes.Durability,weapon.Raw119.ToArray()));
        Check.Equal((byte)5,ack[1]);Check.Equal(193,ack.Length);
        Check.True(result.Spent.Select(p=>p.Count).SequenceEqual([1u,1u,10u,60u,40u]));
        Check.Equal(recipe.Product,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(42)));
        Check.Equal((byte)11,ack[50]);Check.Equal((byte)8,ack[40+0x57]);
    }
}

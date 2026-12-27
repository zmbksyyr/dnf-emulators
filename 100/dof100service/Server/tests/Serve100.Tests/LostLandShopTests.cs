using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LostLandShopTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lost Land shops bind five merchant lists to camp and three actual rooms",Merchants);
        yield return("Lost Land crystal purchase and assembly share atomic payment rollback and reconnect",Trade);
        yield return("Lost Land nine jewelry drawings preserve fragment order and C25 native result",Drawings);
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
        Check.Equal(122,LocalLostLandShop.TemplateIds.Count());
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
        var assembled=LocalLostLandShop.PlanAssembly(f.Account,before,null,drawing.Slot,Template);
        using(var discard=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,assembled,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Commit(f,assembled);
        Check.Equal(drawing.Slot,LocalLostLandShop.AssemblySlots(before,f.Assets,drawing.Slot)[0]);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(1,f.Assets.Items.Count(i=>i.Template.TemplateId==100321882));
        Check.True(f.Assets.Items.All(i=>i.Template.TemplateId is not (10092905 or >=10092863 and <=10092865)));
        Check.Throws<InvalidDataException>(()=>LocalLostLandShop.PlanAssembly(f.Account,f.Assets,null,drawing.Slot,Template));
    }

    private static async Task Drawings()
    {
        var f=await Buyer("jewelry");
        uint[] products=[100300097,100321882,100312032,100300098,100321883,100312033,100300099,100321884,100312034];
        uint[] first=[10092857,10092863,10092860,10092866,10092872,10092869,10092875,10092881,10092878];
        for(int i=0;i<9;i++)
        {
            var before=f.Assets with {Items=[Stack(65,10092904u+(uint)i),Stack(124,first[i]),Stack(122,first[i]+1),Stack(121,first[i]+2)]};
            LocalAssetsSnapshot Plan(LocalAssetsSnapshot source)=>LocalLostLandShop.PlanAssembly(f.Account,source,null,65,Template);
            Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.RemoveAt(1)}));
            Check.Throws<InvalidDataException>(()=>Plan(before with {Items=before.Items.SetItem(1,Stack(124,first[i],1,true))}));
            var next=Plan(before);var product=next.Items.Single();
            Check.Equal(products[i],product.Template.TemplateId);
            var slots=LocalLostLandShop.AssemblySlots(before,next,65);
            Check.True(slots.SequenceEqual(new ushort[]{65,124,122,121}));
            var body=LocalLostLandShopPackets.Assembled(slots,new(product.Slot,products[i],
                product.Attributes.QualitySeed,product.Attributes.Durability,product.Raw119.ToArray()));
            Check.Equal(186,body.Length);Check.Equal((byte)4,body[1]);
            Check.Equal(products[i],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(35)));
        }
        Check.Equal((ushort)65,LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,1,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,2,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalLostLandShopPackets.ReadAssembly([65,0,0,0,0,1,0,0]));
    }
}

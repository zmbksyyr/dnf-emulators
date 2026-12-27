using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class MainlineDungeonResourceTests
{
    private static Task SpecialMaterials()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        const int budget=1048576;
        var maps=resources.ReadIndex("map",budget).Entries;
        var dungeons=resources.ReadIndex("dungeon",budget).Entries;
        var templates=new LocalPvfItemTemplates(resources);
        foreach(var (id,map,code,item,chance,count) in new (uint,uint,uint,uint,int,int)[]
            {(101,42106,11230,3341,1500,4),(190,58485,68001,10099829,2600,2)})
        {
            var definition=LocalDungeonCatalog.ParseDefinition(id,resources.ReadText(dungeons[id],budget),
                m=>resources.ReadDungeonMapText(maps[m],budget),_=>true,null,true,_=>true)!;
            var room=LocalDungeonNavigation.OrderedRooms(definition).First(r=>r.MapId==map);
            var rows=room.SpecialMaterials.Where(s=>s.Code==code).ToArray();
            Check.Equal(count,rows.Length);
            Check.Equal(count,rows.Select(r=>r.Slot).Distinct().Count());
            Check.True(rows.All(r=>r.Item==item&&r.Weight==chance));
            Check.True(!room.PassiveObjectCodes.Contains(code));
            templates.PrepareGm(item);
            Check.True(templates.Get(item) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        }
        return Task.CompletedTask;
    }
}

internal static partial class DungeonDropIntegrationTests
{
    private static int MaterialReceiptCount(Fixture f)=>f.Assets.Receipts.Keys
        .Count(k=>k.StartsWith("special-material:",StringComparison.Ordinal));

    private static byte[] MaterialReport(uint code,ushort stamp)
    {
        byte[] body=Death(0,ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body,code);
        body[37]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(39),stamp);
        return body;
    }

    private static LocalDungeonDefinition MaterialDungeon()
    {
        var room=new LocalDungeonRoom(0,0,100,[new(101,5,0,false)])
        {
            SpecialMaterials=[new(11230,0,3341,10000),new(11230,1,3341,10000),
                new(68001,2,10099829,0),new(68001,3,10099829,10000)]
        };
        return new(3,1,0,2,0,room){Rooms=[room,new(1,0,101,[]),new(2,0,102,[new(103,5,3)])],ResourceHash=Hash};
    }

    private static async Task SpecialMaterialTcp()
    {
        await using var f=await Fixture.Create(definition:MaterialDungeon(),materialItems:SealTemplate);
        using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"HARVEST",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        await MaterialRoomLoaded(socket);
        var body=MaterialReport(11230,19);
        body[37]=0;
        await LocalEntryTests.Send(socket,39,body,18);await LocalEntryTests.ReadExpected(socket,1,39,18);
        body[37]=1;
        Sql(f.Database,"CREATE TRIGGER material_failure BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'material failure'); END;");
        await LocalEntryTests.Send(socket,39,body,19);await LocalEntryTests.ReadExpected(socket,1,39,19);
        Check.Equal(0,MaterialReceiptCount(f));Check.True(f.Assets.Items.IsEmpty);
        Sql(f.Database,"DROP TRIGGER material_failure");
        await LocalEntryTests.Send(socket,39,body,20);await LocalEntryTests.ReadExpected(socket,0,13,20);
        Check.Equal(3341U,f.Assets.Items.Single().Template.TemplateId);
        long revision=f.Character.Revision;body[73]=1;
        await LocalEntryTests.Send(socket,39,body,21);await Barrier(socket,22);
        Check.Equal(revision,f.Character.Revision);
        await LocalEntryTests.Send(socket,39,MaterialReport(11230,20),23);await LocalEntryTests.ReadExpected(socket,0,13,23);
        await LocalEntryTests.Send(socket,39,MaterialReport(11230,21),24);await LocalEntryTests.ReadExpected(socket,1,39,24);
        Check.Equal(2U,f.Assets.Items.Single().Count);
        await LocalEntryTests.Send(socket,39,MaterialReport(68001,19),25);await Barrier(socket,26);
        Check.Equal(3,MaterialReceiptCount(f));Check.Equal(1,f.Assets.Items.Length);
        await LocalEntryTests.Send(socket,39,MaterialReport(68001,19),27);await Barrier(socket,28);
        await LocalEntryTests.Send(socket,39,MaterialReport(68001,20),29);await LocalEntryTests.ReadExpected(socket,0,13,29);
        await Barrier(socket,30);
        Check.True(f.Run.DeadActors.IsEmpty&&f.Run.DeadPassiveObjects.IsEmpty&&f.Run.GroundDrops.IsEmpty);
        Check.Equal(4,MaterialReceiptCount(f));
        Guid run=f.Run.RunId;
        foreach(byte x in new byte[]{1,0})
        {
            await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(x,0),f.Token);
            Check.Equal(LocalDungeonPhase.Loading,f.Run.Phase);
            await f.Owner.SubmitAsync(new LocalDungeonLoadedCommand(),f.Token);
            Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
            Check.Equal(x,f.Run.Room!.X);Check.Equal(run,f.Run.RunId);
            ushort seq=(ushort)(32-x);
            await LocalEntryTests.Send(socket,39,MaterialReport(11230,33),seq);
            await LocalEntryTests.ReadExpected(socket,1,39,seq);
            Check.Equal(4,MaterialReceiptCount(f));
        }
        await LocalEntryTests.Send(socket,39,body,33);await Barrier(socket,34);
        Check.Equal(2U,f.Assets.Items.Single(a=>a.Template.TemplateId==3341).Count);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        Check.Equal(4,MaterialReceiptCount(f));
        Check.Equal(1U,f.Assets.Items.Single(a=>a.Template.TemplateId==10099829).Count);
        Check.Equal(2U,f.Assets.Items.Single(a=>a.Template.TemplateId==3341).Count);
    }

    private static async Task SpecialMaterialMail()
    {
        await using var f=await Fixture.Create(definition:MaterialDungeon(),materialItems:SealTemplate);
        ushort id=await SeedSealInventory(f,Enumerable.Range(0,32).Select(i=>new LocalAssetGrant(SealTemplate((uint)(5000+i)),1,new(0,0))).ToArray());
        using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        await MaterialRoomLoaded(socket);
        var body=MaterialReport(11230,22);
        await LocalEntryTests.Send(socket,39,body,20);await LocalEntryTests.ReadExpected(socket,0,99,20);
        await LocalEntryTests.Send(socket,39,body,21);await Barrier(socket,22);
        Check.Equal(1,MaterialReceiptCount(f));Check.Equal(32,f.Assets.Items.Length);
        var reward=f.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.Equal(3341U,reward.Template.TemplateId);Check.Equal(1U,reward.Count);
    }

    // A room without blocking monsters projects quest state on load, before C39.
    private static async Task MaterialRoomLoaded(System.Net.Sockets.Socket socket)
    {
        await LocalEntryTests.ReadExpected(socket,0,561,10);
        await LocalEntryTests.ReadExpected(socket,0,21,10);
        await LocalEntryTests.ReadExpected(socket,0,356,0);
    }
}

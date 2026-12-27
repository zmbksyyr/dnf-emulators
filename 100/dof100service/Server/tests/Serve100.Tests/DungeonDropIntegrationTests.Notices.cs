using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static Task DungeonNoticeFields()
    {
        Check.Bytes(Convert.FromHexString("0534120403020114131211"),LocalEntryPackets.DungeonPickupNotice(0x1234,0x01020304,0x11121314));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.DungeonPickupNotice(0,1,1));
        Check.Bytes(Convert.FromHexString("0B0D0002000000B0B204000000BCD7D2D206"),LocalEntryPackets.DespairNotice(13,"安","甲乙"));
        Check.Bytes(Convert.FromHexString("0C04000000BCD7D2D2"),LocalEntryPackets.PhantomDespairNotice(100,"甲乙"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.DespairNotice(101,"安","甲乙"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.DespairNotice(1,"","甲乙"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.PhantomDespairNotice(99,"甲乙"));
        return Task.CompletedTask;
    }

    private static async Task EventPickupNotice()
    {
        foreach(var (eventDungeon,rarity,expected) in new[]{(true,2,true),(true,3,true),(true,4,true),(true,1,false),(true,6,false),(false,4,false)})
        {
            var path=ResourceCacheTests.Write($"event-dungeon-notice-{eventDungeon}-{rarity}",
                ("list/equipment.lst","120 `equipment/coat.equ`\n"u8.ToArray(),0),
                ("equipment/coat.equ",System.Text.Encoding.ASCII.GetBytes($"[rarity]\n{rarity}\n"),0));
            using var pvf=new PvfResourceProvider(path);
            TcpServer? server=null;
            using var announcements=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
                new LocalPvfItemTemplates(pvf),route:s=>server?.GameRoute(s));
            var map=new LocalDungeonDefinition(3,1,0,1,0,new(0,0,100,[new(101,5,0),new(102,5,0)]))
                {Rooms=[new(1,0,101,[new(103,5,3)])],ResourceHash=Hash,EventDungeon=eventDungeon};
            await using var f=await Fixture.Create(definition:map,announcements:announcements);
            server=f.Server;
            using var socket=await f.Open();
            await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"EVENTTCP",2);
            await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            await Kill(socket,Death(402,id),20,10);
            // 报文中的字节不能把普通装备伪装成史诗，也不能压掉真实的掉落播报。
            var body=ItemPickup.ToArray();body[5]=expected?(byte)0:(byte)4;
            Sql(f.Database,"UPDATE local_entry_characters SET gold=1");
            await LocalEntryTests.Send(socket,43,body,21);
            Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,21)).Body);
            await Barrier(socket,22);
            Sql(f.Database,"UPDATE local_entry_characters SET gold=0");
            await Pickup(socket,body,23,id,false,0);
            if(expected)Check.Bytes(LocalEntryPackets.DungeonPickupNotice(id,120,3),
                (await LocalEntryTests.ReadExpected(socket,0,86,0)).Body);
            await Barrier(socket,24);
            await Pickup(socket,body,25,id,false,0,replay:true);
            await Barrier(socket,26);
            await Kill(socket,Death(403,id),27,20);
            await Pickup(socket,GoldPickup,28,id,true,17);
            await Barrier(socket,29);
            Check.Equal(1,f.Assets.Items.Length);
        }
    }
}

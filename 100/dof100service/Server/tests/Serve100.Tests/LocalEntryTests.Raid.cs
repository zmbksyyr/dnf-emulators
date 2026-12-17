using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private sealed class RaidActivityShop : ILocalFateExchangeCatalog
    {
        public LocalFateExchangeDefinition? Definition=>FateExchangeStorageTests.Definition();
    }

    private static async Task RaidLobbyTcp()
    {
        await using var f=await Fixture.Create(raidChannels:true);
        // Use a nontrivial actor in the isolated character store, distinct from the first raid number.
        Sql(f.Database,"UPDATE sqlite_sequence SET seq=734 WHERE name='local_entry_characters';"+
            "INSERT INTO sqlite_sequence(name,seq) SELECT 'local_entry_characters',734 WHERE changes()=0;");
        using(var seed=await Open(f))
        {
            await List(seed);Check.Equal((ushort)735,await Create(seed,"RAIDLEAD",2));
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        // Keep a funded shop in the character's saved town. Neither the normal town merchant
        // nor the activity shop may acquire transaction rights through the temporary lobby.
        Sql(f.Database,"UPDATE local_entry_characters SET level=95,area=0,gold=500 WHERE id=735");
        string underLevel=DatabaseRows(f.Database,charactersOnly:true);
        using(var early=await Client(f.Server.GameChannelPort(78)))
        {
            await ReadExpected(early,1,1,0);
            await Send(early,4,[0,0],1);Check.Bytes([0,0],(await ReadExpected(early,1,4,1)).Body);
            Check.True(f.GameSessions.Last().Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
            Check.Equal(underLevel,DatabaseRows(f.Database,charactersOnly:true));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(var (channel,town,level,kind,waitingY,hex) in new (byte,byte,byte,LocalChannelKind,ushort,string)[]
        {
            (67,83,95,LocalChannelKind.Prey,243,"06060000005351554144210000000700"),
            (78,98,100,LocalChannelKind.Siroco,376,"07060000005351554144210100030700")
        })
        {
            if(channel==78)Sql(f.Database,"UPDATE local_entry_characters SET level=100,area=1 WHERE id=735");
            string saved=DatabaseRows(f.Database,charactersOnly:true);
            using var client=await Client(f.Server.GameChannelPort(channel));
            Check.Equal(channel,(await ReadExpected(client,1,1,0)).Body[3]);
            await Send(client,4,[0,0],2);
            var selection=await ReadExpected(client,1,4,2);
            Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(selection.Body.AsSpan(206)));
            Check.Bytes([level,0,0,0],(await ReadExpected(client,0,1378,2)).Body);
            await Send(client,120,[],3);await ReadExpected(client,1,120,3);
            foreach(ushort op in new ushort[]{376,2,2,124,9,120,22,23,53})await ReadExpected(client,0,op,3);
            CheckTown((await ReadExpected(client,0,24,3)).Body,town,0,439,262);
            await Send(client,120,[],4);await ReadConfirmation(client,4);
            var owner=f.GameSessions.Last();
            Check.Equal(kind,owner.Snapshot.Get<LocalChannelState>()!.Kind);
            Check.Equal(new LocalTownPoint(town,0,439,262,0),owner.Snapshot.Get<LocalChannelState>()!.Position);
            string ready=DatabaseRows(f.Database);

            await Walk(31,0,1,30,299);
            if(channel==78)
            {
                await Walk(32,1,2,485,445);
                await Send(client,707,[0,0xE4,0xF5,5],33);
                Check.Bytes([0,0,0],(await ReadExpected(client,1,707,33)).Body);
                await Walk(34,2,1,673,141);
            }
            else
            {
                await Send(client,707,[255,255,255,255],33);
                Check.Bytes([0,7,0],(await ReadExpected(client,1,707,33)).Body);
            }

            byte[] request=Convert.FromHexString(hex);
            byte[] wrong=(byte[])request.Clone();wrong[0]=(byte)(channel==67?7:6);
            await Send(client,656,wrong,5);Check.Bytes([0,19,0],(await ReadExpected(client,1,656,5)).Body);
            await Send(client,35,Position(442,260),6);
            byte[] key=await CreateRaid(7);
            Check.Bytes(key,await CreateRaid(8));
            uint number=BinaryPrimitives.ReadUInt32LittleEndian(key);
            Check.Equal(number,owner.Snapshot.Get<LocalRaidState>()!.Key);
            Check.Equal(new LocalTownPoint(town,2,560,waitingY,0),owner.Snapshot.Get<LocalChannelState>()!.Position);
            await Send(client,36,Transfer(2,1,673,141),35);
            Check.Bytes([0,0,0,town,0,0,0,1],(await ReadExpected(client,1,36,35)).Body);
            await Send(client,707,channel==67?[255,255,255,255]:[0,0xE4,0xF5,5],36);
            Check.Bytes(channel==67?[0,7,0]:[1,..new byte[16]],(await ReadExpected(client,1,707,36)).Body);
            byte[] savedNpc=new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(savedNpc,channel==67?1u:400001285u);
            await Send(client,707,savedNpc,37);Check.Bytes([0,0,0],(await ReadExpected(client,1,707,37)).Body);
            await Send(client,21,Convert.FromHexString("0A00000001000000020000000100000000"),38);
            Check.Bytes([0,4,0],(await ReadExpected(client,1,21,38)).Body);
            await Send(client,1353,[1,key[0],key[1],channel,1],9);
            Check.Bytes([0,19,0],(await ReadExpected(client,1,1353,9)).Body);
            await Send(client,1353,[1,..key],10);
            var detail=(await ReadExpected(client,1,1353,10)).Body;
            Check.Bytes([1,1,..key,1,0xDF,2,0,8,0,0,0,.. "RAIDLEAD"u8.ToArray()],detail[..22]);
            Check.Equal(level,detail[32]);
            foreach(byte mode in new byte[]{0,1})
            {
                ushort seq=(ushort)(11+mode);
                await Send(client,650,[mode],seq);
                Check.Bytes([1,0,0,0,0xDF,2,0,0,0],(await ReadExpected(client,0,585,seq)).Body);
                foreach(ushort op in new ushort[]{1434,1448,1449,1615})await ReadExpected(client,0,op,seq);
                Check.Bytes([1],(await ReadExpected(client,1,650,seq)).Body);
            }
            foreach(ushort seq in new ushort[]{13,14})
            {
                await Send(client,658,[],seq);
                Check.Bytes([0,2,0],(await ReadExpected(client,1,658,seq)).Body);
            }
            await Send(client,657,[0xE0,2],15);Check.Bytes([0,19,0],(await ReadExpected(client,1,657,15)).Body);
            Check.Equal(number,owner.Snapshot.Get<LocalRaidState>()!.Key);
            await CounterTests.Write(client,[..Frame(657,[0xDF,2],16),..Frame(13,new byte[4],17)]);
            Check.Bytes([1,0],(await ReadExpected(client,1,657,16)).Body);
            Check.Bytes([..key,1,0,0,0],(await ReadExpected(client,0,578,16)).Body);
            Check.Bytes([0,0xFF],(await ReadExpected(client,0,574,16)).Body);
            await ReadArea(16,0,439,262);
            Check.Bytes([1],(await ReadExpected(client,1,13,17)).Body);
            Check.Equal(0u,owner.Snapshot.Get<LocalRaidState>()!.Key);
            Check.Equal(ready,DatabaseRows(f.Database));
            byte[] replacement=await CreateRaid(18);
            Check.True(!key.SequenceEqual(replacement));
            await Send(client,7,[],19);Check.Bytes([1],(await ReadExpected(client,1,7,19)).Body);
            AssertRoster(await ReadExpected(client,0,2,19),1,"RAIDLEAD");
            Check.Equal(0u,owner.Snapshot.Get<LocalRaidState>()!.Key);
            Check.Equal(saved,DatabaseRows(f.Database,charactersOnly:true));
            await Send(client,3,[1],20);await ReadExpected(client,1,3,20);
            client.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);

            byte[] Transfer(byte from,byte to,ushort x,ushort y)=>
                [town,0,0,0,to,(byte)x,(byte)(x>>8),(byte)y,(byte)(y>>8),5,town,0,0,0,from,0,0,0,0,0,0];
            async Task Walk(ushort sequence,byte from,byte to,ushort x,ushort y)
            {
                await Send(client,36,Transfer(from,to,x,y),sequence);
                await ReadExpected(client,0,23,sequence);
                CheckTown((await ReadExpected(client,0,24,sequence)).Body,town,to,x,y);
                Check.Equal(new LocalTownPoint(town,to,x,y,5),owner.Snapshot.Get<LocalChannelState>()!.Position);
            }
            async Task<byte[]> CreateRaid(ushort sequence)
            {
                await Send(client,656,request,sequence);
                var roster=(await ReadExpected(client,0,578,sequence)).Body;
                byte[] id=roster[..4];
                Check.True(BinaryPrimitives.ReadUInt16LittleEndian(id) is >0 and <ushort.MaxValue);
                Check.Equal(channel,id[2]);Check.Equal((byte)0,id[3]);
                Check.Bytes([..id,0,0,0,0,..id,6,0,0,0,.. "SQUAD!"u8.ToArray(),request[0]],roster[..23]);
                Check.Equal((ushort)735,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(41)));
                Check.Bytes([1,..id],(await ReadExpected(client,1,656,sequence)).Body);
                await ReadArea(sequence,2,560,waitingY);
                return id;
            }
            async Task ReadArea(ushort sequence,byte area,ushort x,ushort y)
            {
                var scene=(await ReadExpected(client,0,23,sequence)).Body;
                Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(scene.AsSpan(2)));
                Check.Equal(area,scene[6]);
                CheckTown((await ReadExpected(client,0,24,sequence)).Body,town,area,x,y);
                await ReadExpected(client,0,1434,sequence);
            }
        }

        static void CheckTown(byte[] body,byte town,byte area,ushort x,ushort y)
        {
            Check.Equal(town,body[0]);Check.Equal(area,body[1]);
            Check.Equal((ushort)735,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)));
            Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6)));
            Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(8)));
        }
    }
}

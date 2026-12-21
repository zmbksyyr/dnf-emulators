using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    internal static async Task LobbyVitalsTcp()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},new(),NullLogger.Instance);
        await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true,partyWorld:world);
        f.TownRoutes=new LocalTownRoutes(resources);
        var socket=await f.Open();await f.EnterTcp(socket);
        var client=new OculusRetreatTests.Client(socket);
        string before=DatabaseImage(f.Database);
        foreach(var (hex,area) in new[]{
            ("51000000033603C100055100000001000000000000",3),
            ("51000000015A004101055100000003000000000000",1),
            ("5100000000BD017901055100000001000000000000",0)})
        {
            var walked=await client.Request(36,Convert.FromHexString(hex));
            Check.True(walked.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,23),(0,24)}),"Target area "+area+" received "+string.Join(",",walked.Select(p=>p.Opcode)));
            Check.Equal((byte)81,walked[1].Body[0]);Check.Equal((byte)area,walked[1].Body[1]);
        }
        Check.Equal(before,DatabaseImage(f.Database));
        await client.Request(7,[]);await f.EnterTcp(socket,20);
        Check.Equal(0,(await client.Request(166,[])).Count);
        var created=await client.Request(12,NormalCreate);
        Check.True(created.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,12),(0,9),(0,153)}));
        byte condition=LocalEntryModule.View(f.Account.Selected!).Stats[84];
        Check.Bytes([1,1,0,condition,0,0,0],created[2].Body);
        async Task Refresh()
        {
            var reply=(await client.Request(166,[0,0,0])).Single();
            Check.Equal((ushort)153,reply.Opcode);Check.Equal((byte)0,reply.Class);Check.Bytes(created[2].Body,reply.Body);
        }
        await Refresh();await client.Request(36,Wait);await Refresh();
        await client.Request(13,new byte[4]);Check.Equal(0,(await client.Request(166,[])).Count);
        await client.Request(12,GuideCreate);await Refresh();
        await client.Request(7,[]);await f.EnterTcp(socket,50);
        Check.Equal(0,(await client.Request(166,[])).Count);
        Check.Equal(before,DatabaseImage(f.Database));Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }

    private static async Task NativePartyProfileTcp()
    {
        foreach(ushort mode in new ushort[]{2,6})
        {
            await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true);
            var socket=await f.Open();await f.EnterTcp(socket);
            string before=DatabaseImage(f.Database);
            byte[] expected=Convert.FromHexString("01000F2701000000000000000000000000000001000000000500000006020000000000000000000000000000010001000000000000000000000000000000000000000600000000000000");
            expected[7]=63;expected[29]=(byte)mode;
            Guid? id=null;
            foreach(ushort sequence in new ushort[]{10,11})
            {
                await LocalEntryTests.Send(socket,12,mode==2?GuideCreate:SoloCreate,sequence);
                Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,sequence)).Body);
                var notice=await LocalEntryTests.ReadExpected(socket,0,9,sequence);
                Check.Bytes(expected,notice.Body);Check.Equal(74,notice.Body.Length);
                var vitals=await LocalEntryTests.ReadExpected(socket,0,153,sequence);
                Check.Bytes([1,1,0,LocalEntryModule.View(f.Account.Selected!).Stats[84],0,0,0],vitals.Body);
                id??=f.Party.PartyId;Check.Equal(id.Value,f.Party.PartyId);Check.Equal(1,f.Party.Members.Length);
                if(sequence==10)
                    await File.WriteAllTextAsync(Path.Combine(Program.Work,$"native-party-notice-mode{mode}.json"),
                        JsonSerializer.Serialize(new{Synthetic=true,Mode=mode,BodyHex=Convert.ToHexString(notice.Body)}));
            }
            await Transfer(socket,Wait,12,2);
            await LocalEntryTests.Send(socket,1736,[],13);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1736,13)).Body);
            var armed=await LocalEntryTests.ReadExpected(socket,0,1771,13);
            Check.Equal((byte)1,armed.Body[0]);Check.Equal(LocalOculusPhase.Starting,f.Party.Phase);
            Check.Equal(before,DatabaseImage(f.Database));
            await LocalEntryTests.Send(socket,1735,[],14);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,14)).Body);
            Check.Equal((byte)5,(await LocalEntryTests.ReadExpected(socket,0,1771,14)).Body[0]);
            await LocalEntryTests.Send(socket,7,[],15);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,7,15)).Body);
            await LocalEntryTests.ReadExpected(socket,0,2,15);await f.EnterTcp(socket,20);
            await LocalEntryTests.Send(socket,1736,[],23);
            Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,1736,23)).Body);
            await ReadFailureNotice(socket,23,"请先创建洞察之眼队伍。");
            await Barrier(socket,24);Check.Equal(before,DatabaseImage(f.Database));
            Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        }
    }
}

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task NativeEquipmentNotice()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,0);
        var b=new Peer(2,"BETA",38,0);
        var c=new Peer(3,"GAMMA",38,2);
        var d=new Peer(4,"DELTA",38,0);
        foreach(var peer in new[]{a,b,c})
        {
            await Register(world,peer,(uint)(10+peer.Actor),"acc"+peer.Actor);
            await Enter(world,peer);
        }
        await world.RegisterAsync(d.Session,d.Send,new IPEndPoint(IPAddress.Loopback,40004),35,"acc4",14,default);
        await world.EnterTownAsync(d.Session,d.View() with {Channel=35},d.Profile(),default);
        byte[] body=[0,1,0,12];
        byte[] notice=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,86,0,body);
        async Task Expect(Peer peer,bool temporary)
        {
            peer.Clear();
            Check.True(await world.SendActorNoticeAsync(a.Session.Id,a.Actor,peer.Session,notice,default));
            var frames=peer.Frames();
            Check.True(frames.All(f=>f.Class==0));
            Check.Bytes(body,frames.Single(f=>f.Opcode==86).Body);
            if(!temporary){Check.Equal(1,frames.Count);return;}
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,86,6}));
            Check.Bytes(a.Profile(),frames[0].Body);
            Check.Bytes([1,0],frames[2].Body);
        }
        await Expect(a,false);
        await Expect(b,false);
        await Expect(c,true);
        await Expect(d,true);
        await Expect(d,true);
        c.Clear();
        Check.True(await world.ViewableAsync(c.Session,a.Actor,default)==a.Session);
        Check.True(c.Frames().Any(f=>f.Opcode==2));
        await Expect(c,false);
        Check.True(await world.ViewableAsync(c.Session,a.Actor,default)==a.Session);
        Check.Equal(1,c.Frames().Count);
        b.Clear();
        Check.True(!await world.SendActorNoticeAsync(d.Session.Id,a.Actor,b.Session,notice,default));
        Check.Equal(0,b.Frames().Count);
    }
}

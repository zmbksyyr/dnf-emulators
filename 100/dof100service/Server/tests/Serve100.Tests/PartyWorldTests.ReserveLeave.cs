using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task ReserveLeaveNotices()
    {
        Check.True(LocalPartyWorldPackets.ReadReserveLeave([1]));
        Check.True(!LocalPartyWorldPackets.ReadReserveLeave([0]));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadReserveLeave([2]));
        Check.Throws<ProtocolException>(()=>LocalPartyWorldPackets.ReadReserveLeave([1,0]));
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=new Peer(1,"ALPHA",38,0);
        var b=new Peer(2,"BETA",38,0);
        var c=new Peer(3,"GAMMA",38,0);
        foreach(var peer in new[]{a,b,c})
        {
            await Register(world,peer,(uint)(10+peer.Actor),"acc"+peer.Actor);
            await Enter(world,peer);
        }
        await world.InviteAsync(a.Session,new(b.Actor,0,0,0,0),1,default);
        await world.AnswerAsync(b.Session,new(a.Actor,0,false),2,default);
        void Clear(){a.Clear();b.Clear();c.Clear();}
        Clear();
        await world.ReserveLeaveAsync(b.Session,true,3,default);
        foreach(var peer in new[]{a,b})
        {
            var frames=peer.Frames();
            Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{683,86}));
            Check.Bytes([1,1,2,0],frames[0].Body);
            Check.Bytes([23],frames[1].Body);
            Check.True(frames[0].Class==1&&frames[1].Class==0);
        }
        Check.Equal(0,c.Frames().Count);
        Clear();
        await world.ReserveLeaveAsync(b.Session,true,3,default);
        Check.Equal(0,a.Frames().Count);
        Check.Bytes([1,1,2,0],b.Frames().Single().Body);
        Clear();
        await world.ReserveLeaveAsync(b.Session,false,4,default);
        Check.Bytes([1,0,2,0],a.Frames().Single().Body);
        await world.CompleteReservedLeavesAsync(a.Session,default);
        Check.True((await world.PartyOfAsync(a.Session,default))?.Members.Count==2);
        Clear();
        await world.ReserveLeaveAsync(a.Session,true,5,default);
        Check.Equal((byte)0,a.Frames().Single().Body[0]);
        await world.ReserveLeaveAsync(b.Session,true,6,default);
        await world.CompleteReservedLeavesAsync(b.Session,default);
        Check.True((await world.PartyOfAsync(a.Session,default))?.Members.Count==2);
        Clear();
        await world.CompleteReservedLeavesAsync(a.Session,default);
        Check.True(await world.PartyOfAsync(b.Session,default) is null);
        Check.True(b.Frames().Any(frame=>frame.Opcode==9&&frame.Class==0));
        Check.True(!b.Frames().Any(frame=>frame.Opcode==13));
        Clear();
        await world.CompleteReservedLeavesAsync(a.Session,default);
        Check.Equal(0,b.Frames().Count);
    }

    private static Task EventNoticeBodies()
    {
        Check.Bytes([9,2,1,132,231,40,0],LocalEventNoticePackets.FemaleGunnerGift(258));
        Check.Bytes([16,2,0x34,0x12,3,0,0,0,65,66,67],LocalEventNoticePackets.Hourglass(2,0x1234,"ABC"));
        Check.Bytes([19,2,1,4,3,2,1],LocalEventNoticePackets.CongratulateItem(258,0x01020304));
        Check.Bytes([21,2,1],LocalEventNoticePackets.BurningFatigue(258));
        Check.Throws<ProtocolException>(()=>LocalEventNoticePackets.BurningFatigue(0));
        Check.Bytes([24,2,1,4,3,2,1],LocalEventNoticePackets.AcquiredItem(258,0x01020304));
        Check.Bytes([25],LocalEventNoticePackets.JoannTicket());
        Check.Bytes([26,4,3,2,1],LocalEventNoticePackets.DoubleGift(0x01020304));
        Check.Bytes([27,1,0,0,0,2,0,0,0,3,0,0,0,4,0,0,0,5,0,0,0,6,0,0,0],
            LocalEventNoticePackets.Supply(1,[(3,4),(5,6)]));
        Check.Bytes([31,2,1,4,3,2,1,1],LocalEventNoticePackets.FeaturedItem(258,0x01020304,true));
        Check.Bytes([32,2,1,3,2,0,8,0,0,0,10,7,0,0,0],LocalEventNoticePackets.ActorSlots(258,3,[(0,8),(10,7)]));
        Check.Throws<ProtocolException>(()=>LocalEventNoticePackets.ActorSlots(258,3,[(11,8)]));
        Check.Throws<ProtocolException>(()=>LocalEventNoticePackets.ActorSlots(258,3,[(0,8),(0,7)]));
        Check.Bytes([33,4,3,2,1],LocalEventNoticePackets.EventValue(0x01020304));
        Check.Bytes([34,2,1,7],LocalEventNoticePackets.ActorEventValue(258,7));
        return Task.CompletedTask;
    }
}

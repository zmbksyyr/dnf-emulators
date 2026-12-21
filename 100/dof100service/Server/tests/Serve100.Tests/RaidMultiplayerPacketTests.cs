using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Tests;

internal static class RaidMultiplayerPacketTests
{
    private const uint Key=0x01430003;
    private static readonly LocalRaidMember Leader=new(0x1234,"测试",4,0x82,100);
    private static readonly LocalRaidSeat First=new(Leader,2,0,true,5,0,1,2,3,87,150,1);
    private static readonly LocalRaidSeat Second=new(new(7,"B",1,2,98),2,1);
    private static readonly LocalRaidListing Listing=new(Key,new(6,"room",0,1,0,5),First);

    private static Task Board()
    {
        var body=new PacketWriter().U32(1).U32(7).I32(100000231).Bytes();
        var order=ReadMapOrder(6,[..body,0,0,0,0]);
        Check.Equal(new LocalRaidMapOrder(true,7,100000231),order);
        Check.Bytes([6,1,0,0,0,..body],MapOrder(6,order));
        Check.Throws<ProtocolException>(()=>ReadMapOrder(7,body));
        Check.Throws<ProtocolException>(()=>ReadMapOrder(6,[..body,1,0,0,0]));
        Check.Throws<ProtocolException>(()=>ReadMapOrder(6,[..body[..8],255,255,255,255]));
        var a=new LocalRaidRoom(1,12,[7,8],3);
        var b=new LocalRaidRoom(2,12,[9],0);
        Check.Bytes([2,12,0,0,0,0,2,7,0,8,0,12,0,0,0,2,1,9,0],Participation([(a,0),(b,2)]));
        Check.Bytes([1,12,0,0,0,4,2,7,0,8,0],Participation([(a,4)]));
        Check.Bytes([1,1,0,2,7,0,8,0,3,0,0,0,0,0,0,0,0],SquadStatus([a,b with {Squad=0}]));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string Name,Func<Task> Run)> Cases()
    {
        yield return ("Raid command C1634 N1786, grouped N571 participation and N621 squad coins",Board);
        yield return ("Raid recruitment C656/659/661/662/825/1353 fields and padding",Requests);
        yield return ("Raid N577/578/743 and ACK1353 listing and member boundaries",Directory);
        yield return ("Raid C814 N745 and C10/11 application decisions",Applicants);
        yield return ("Raid N579/580/585 and C660 N823/2034 reconnect",WaitingAndRejoin);
    }

    private static Task Requests()
    {
        byte[] create=Convert.FromHexString("0604000000726F6F6D00010005");
        Check.Equal(Listing.Request,ReadRecruitmentCreate([..create,0,0,0]));
        for(int n=0;n<create.Length;n++)Check.Throws<ProtocolException>(()=>ReadRecruitmentCreate(create.AsSpan(0,n)));
        Check.Throws<ProtocolException>(()=>ReadRecruitmentCreate([..create,1]));
        Check.Throws<ProtocolException>(()=>ReadRecruitmentCreate([..create,..new byte[16]]));
        Check.Throws<ProtocolException>(()=>ReadRecruitmentCreate([6,65,0,0,0,..new byte[69]]));
        Check.Equal(((byte)7,"测试",(byte)6),ReadModification([7,4,0,0,0,0xB2,0xE2,0xCA,0xD4,6,0]));
        Check.Throws<ProtocolException>(()=>ReadModification([7,1,0,0,0,0x81,3]));
        Check.Throws<ProtocolException>(()=>ReadModification([7,1,0,0,0,32,3]));
        Check.Throws<ProtocolException>(()=>ReadModification([7,1,0,0,0,65,8]));
        Check.Throws<ProtocolException>(()=>ReadModification([7,1,0,0,0,65,7,9]));
        Check.Equal((byte)6,ReadWaiting([0,6,0,0]));
        Check.Throws<ProtocolException>(()=>ReadWaiting([1,6]));
        Check.Throws<ProtocolException>(()=>ReadWaiting([0,6,1]));
        Check.Equal((0u,0x1234u,3u),ReadManagement([0,0,0,0,0x34,0x12,0,0,3,0,0,0]));
        Check.Equal((1u,0x12345u,0u),ReadManagement([1,0,0,0,0x45,0x23,1,0,0,0,0,0]));
        Check.Throws<ProtocolException>(()=>ReadManagement(new byte[11]));
        Check.Throws<ProtocolException>(()=>ReadManagement([..new byte[12],1]));
        Check.Equal(((byte)2,Key),ReadInformation([2,3,0,67,1]));
        Check.Throws<ProtocolException>(()=>ReadInformation([3,3,0,67,1]));
        Check.Throws<ProtocolException>(()=>ReadInformation([2,3,0,67,1,2]));
        byte[] search=[0,33,0,0,0,0,0,0,0,3,0,0,0,4,0,0,0,114,111,111,109];
        Check.Equal((33u,(byte)3,"room"),ReadRecruitmentSearch(search)!.Value);
        Check.Equal((0u,(byte)0,""),ReadRecruitmentSearch(new byte[17])!.Value);
        Check.True(ReadRecruitmentSearch([1,0,0]) is null);
        Check.Throws<ProtocolException>(()=>ReadRecruitmentSearch([1,0,1]));
        Check.Throws<ProtocolException>(()=>ReadRecruitmentSearch(search[..^1]));
        Check.Throws<ProtocolException>(()=>ReadRecruitmentSearch([..search,1]));
        search[9]=8;
        Check.Throws<ProtocolException>(()=>ReadRecruitmentSearch(search));
        // 引导频道旧查找仍在偏移 17 读取字符串长度。
        Check.Equal((0u,(byte)7,"A"),ReadSearch([..new byte[9],7,..new byte[7],1,0,0,0,65]));
        return Task.CompletedTask;
    }

    private static Task Directory()
    {
        // 独立构造行。职业信息后的偏移 17 为已通关次数，24 为小队长标记，58 为刻印。
        byte[] first=new byte[70+4];
        Convert.FromHexString("34120004000000B2E2CAD404820200").CopyTo(first,0);
        first[17+4]=5;
        first[24+4]=1;
        Convert.FromHexString("010203570000009600000001").CopyTo(first,58+4);
        byte[] second=new byte[70+1];
        Convert.FromHexString("070000010000004201020201").CopyTo(second,0);
        byte[] listing=[3,0,67,1,4,0,0,0,114,111,111,109,6,0,0,0,0,0,0,0,1,0,0,0,0,0,0,5,0,0,0,..first];
        Check.Bytes(new byte[4],Records([]));
        Check.Bytes([1,0,0,0,..listing,0],Records([Listing]));
        Check.Bytes([3,0,67,1,2,0,0,0,..listing],Updated(Listing));
        Check.Bytes([3,0,67,1,3,0,0,0,2,..first,..second],Members(Key,[First,Second]));
        Check.Bytes([3,0,67,1,1,0,0,0],Removed(Key));
        Check.Bytes([1,0,3,0,67,1,..listing],Information(0,Listing,[]));
        Check.Bytes([1,1,3,0,67,1,2,..first,..second],Information(1,Listing,[First,Second]));
        Check.Bytes([1,2,3,0,67,1,..listing,2,..first,..second],Information(2,Listing,[First,Second]));
        Check.Bytes([0,21,0,2,3,0,67,1],InformationFailure(2,Key));
        Check.Bytes([0,21,0,0,0,0,0,0],InformationFailure(0,0));
        Check.Bytes([34,0,0,0,33,0,0,0,1,0,0,0,..listing,2,..new byte[10]],SearchResults(34,33,[(Listing,2)]));
        Check.Bytes([1,0,0,0,1,0,0,0,0,0,0,0],SearchResults(1,1,[]));
        Check.Throws<ProtocolException>(()=>SearchResults(1,1,[(Listing,2)]));
        Check.Throws<ProtocolException>(()=>SearchResults(34,0,Enumerable.Repeat((Listing,1),34).ToArray()));
        Check.Throws<ProtocolException>(()=>Records([Listing,Listing]));
        Check.Throws<ProtocolException>(()=>Members(Key,[]));
        Check.Throws<ProtocolException>(()=>Members(Key,[First,First]));
        Check.Throws<ProtocolException>(()=>Members(Key,[First with{Squad=5}]));
        Check.Throws<ProtocolException>(()=>Information(3,Listing,[First]));
        return Task.CompletedTask;
    }

    private static Task Applicants()
    {
        byte[] request=[2,67,3,0,1,1,76,10,0,1,1,0,0,0,0,0,0,1];
        var withdrawn=ReadApplication([..request,..new byte[6]]);
        Check.True(withdrawn.Withdraw&&withdrawn.Keys.SequenceEqual(new uint[]{Key,0x014C000A}));
        var apply=ReadApplication([1,67,3,0,1,1,0,0,0,0,0,0,0]);
        Check.True(!apply.Withdraw&&apply.Keys is [Key]);
        Check.Throws<ProtocolException>(()=>ReadApplication([0]));
        Check.Throws<ProtocolException>(()=>ReadApplication([21]));
        Check.Throws<ProtocolException>(()=>ReadApplication(request[..^1]));
        Check.Throws<ProtocolException>(()=>ReadApplication([..request,1]));
        Check.Throws<ProtocolException>(()=>ReadApplication([..request,..new byte[7]]));
        Check.Throws<ProtocolException>(()=>ReadApplication([..request[..^1],2]));
        Check.Throws<ProtocolException>(()=>ReadApplication([2,67,3,0,1,1,67,3,0,1,1,..new byte[7]]));
        Check.Throws<ProtocolException>(()=>ReadApplication([1,67,255,255,1,1,..new byte[7]]));
        Check.Equal(0x00430003u,ReadApplication([1,67,3,0,0,0,..new byte[7]]).Keys.Single());
        Check.Throws<ProtocolException>(()=>ReadApplication([1,0,3,0,0,0,..new byte[7]]));
        var row=new byte[78];
        Convert.FromHexString("34120000430104030201").CopyTo(row,0);
        Convert.FromHexString("64000482B2E2CAD4").CopyTo(row,16);
        Check.Bytes(row,Applicant(Leader,1,67,0x01020304));
        row[51]=1;
        Check.Bytes(row,Applicant(Leader,1,67,0x01020304,true));
        var longName=Applicant(Leader with{Name=new string('测',15)},1,67);
        Check.Bytes([0xB2,0xE2,0,0],longName[46..50]);
        byte[] invite=[0x34,0x12,10,201,0,0,0,0,0,0,0,0,0];
        Check.Equal((Leader.Actor,201u),ReadRaidInvitation(invite));
        Check.Bytes(invite,RaidPeerNotice(Leader.Actor,201,true));
        Check.Bytes(invite[..7],RaidPeerNotice(Leader.Actor,201,false));
        Check.Equal((Leader.Actor,201u,true),ReadRaidDecision([..invite[..7],0x85,0]));
        Check.Equal((Leader.Actor,1u,false),ReadRaidDecision([0x34,0x12,10,1,0,0,0]));
        Check.Bytes([1,0x34,0x12,10],RaidDecisionAccepted(Leader.Actor));
        Check.Bytes([0,19,0,10],RaidPeerRejected());
        Check.Throws<ProtocolException>(()=>ReadRaidInvitation(invite[..12]));
        Check.Throws<ProtocolException>(()=>ReadRaidInvitation([..invite,1]));
        Check.Throws<ProtocolException>(()=>ReadRaidDecision([..invite[..7],0x85]));
        Check.Throws<ProtocolException>(()=>ReadRaidDecision([..invite[..7],0x85,0,2]));
        Check.Throws<ProtocolException>(()=>ReadRaidDecision([1,0,1,0,0,0,0]));
        return Task.CompletedTask;
    }

    private static Task WaitingAndRejoin()
    {
        Check.Bytes([2,0,3,0,6,0,0,0,7,0,6,0,0,0],Waiting([(3,6),(7,6)]));
        Check.Bytes([0,3,0,6,0,0,0],WaitingChanged(3,6,true));
        Check.Bytes([1,3,0],WaitingChanged(3,6,false));
        Check.Throws<ProtocolException>(()=>Waiting([(3,6),(3,6)]));
        Check.Throws<ProtocolException>(()=>Waiting([(0,6)]));
        Check.Bytes([2,0,0,0,3,0,1,255,127,7,0,0,0,0],EntryCosts([(3,32767),(7,0)]));
        var notices=RejoinNotices(0x014C000A,7,1,76);
        Check.Equal(2,notices.Length);
        Check.Equal((ushort)823,notices[0].Opcode);
        Check.Bytes([10,0,76,1,0,0,0],notices[0].Body);
        Check.Equal((ushort)2034,notices[1].Opcode);
        Check.Bytes([10,0,76,1,7,0,0,0,0,0,1,76,0,0,0],notices[1].Body);
        Check.Equal(0x014C000Au,ReadRejoin(notices[0].Body));
        Check.Throws<ProtocolException>(()=>ReadRejoin([1,0,67]));
        Check.Throws<ProtocolException>(()=>ReadRejoin([1,0,67,1,2]));
        Check.Throws<ProtocolException>(()=>ReadRejoin([1,0,67,1,..new byte[16]]));
        return Task.CompletedTask;
    }
}

using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AdventurePacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Adventure self and class selector request boundaries",Requests);
        yield return("Adventure 1331 overview and 1395 share both capsule layouts",Overview);
        yield return("Adventure 1337 absolute level experience and capsule progress",Progress);
        yield return("Adventure 1468 candidate row and empty result",Candidates);
    }

    private static Task Requests()
    {
        Check.Equal((ushort)0x1234,LocalAdventurePackets.ReadQuery([0x34,0x12,0,0,0,0]));
        Check.Equal((ushort)7,LocalAdventurePackets.ReadQuery([7,..new byte[15]]));
        foreach(byte[] body in new byte[][]{[],[1,0],[1,0,0,0,0],[0,0,0,0,0,0],[1,0,1,0,0,0],[1,..new byte[14],1]})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadQuery(body));
        Check.Equal(((byte)4,(byte)3,(byte)2),LocalAdventurePackets.ReadCandidates([4,0x23]));
        Check.Equal(((byte)0,(byte)1,(byte)2),LocalAdventurePackets.ReadCandidates([0,0x21,..new byte[14]]));
        foreach(byte[] body in new byte[][]{[],[1],[1,0x80],[1,2,0],[1,2,..new byte[13],1]})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadCandidates(body));
        return Task.CompletedTask;
    }

    private static Task Overview()
    {
        LocalAdventureMember member=new(41,"晴空",2,3,2,100,41);
        var view=new LocalAdventureView("测试团",8,0x102030405,[member],0x1234,20260203,9999,250,10000,
            new Dictionary<uint,uint>{{9,2},{3,4}},Days:5,Server:7);
        var expected=new byte[7397];
        Convert.FromHexString("34126B2535010000000000000000C01C000008000000000000000504030201000000").CopyTo(expected,0);
        expected[38]=5;
        expected[86]=1;
        Convert.FromHexString("020300002900000000000000C7E7BFD5").CopyTo(expected,90);
        Convert.FromHexString("07000200000064000000").CopyTo(expected,132);
        expected[5290]=250;
        Convert.FromHexString("0F27").CopyTo(expected,5298);
        Convert.FromHexString("1027").CopyTo(expected,5314);
        Convert.FromHexString("03000000040000000900000002000000").CopyTo(expected,5330);
        Convert.FromHexString("06000000B2E2CAD4CDC5").CopyTo(expected,7378);
        Check.Bytes(expected,LocalAdventurePackets.Profile(view));
        Check.Bytes([1,..expected],LocalAdventurePackets.QueryReply(view));

        var extended=new byte[7473];
        Array.Copy(expected,extended,7378);
        extended[14]=0x0C;
        extended[15]=0x1D;
        Convert.FromHexString("4E61BC000000000040420F0006000000B2E2CAD4CDC5").CopyTo(extended,7442);
        var capsule=view with {CapsuleExperience=12345678,CapsuleProgress=1000000};
        Check.Bytes(extended,LocalAdventurePackets.Profile(capsule));
        Check.Bytes([1,..extended],LocalAdventurePackets.QueryReply(capsule));
        foreach(var invalid in new[]{view with {Name=new string('月',9)},view with {Name="A\0B"},
            view with {Level=41},view with {Actor=0},view with {Honor=10000},view with {Valor=251},
            view with {Coins=10001},view with {Members=[member with {Grow=0}]},
            view with {Members=Enumerable.Repeat(member,101).ToArray()},
            view with {Purchases=Enumerable.Range(1,257).ToDictionary(x=>(uint)x,_=>1u)}})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Profile(invalid));
        return Task.CompletedTask;
    }

    private static Task Progress()
    {
        Check.Equal((ushort)1337,LocalAdventurePackets.ProgressOpcode);
        // Synthetic high words keep both 64-bit counters distinct from adjacent reserved fields.
        Check.Bytes(Convert.FromHexString("341228000000280000000000000005040302010000000000000000000000"
            +"887766554433221140420F000000000000000000000000000000"),
            LocalAdventurePackets.Progress(0x1234,40,0x102030405,0x1122334455667788,1000000));
        Check.Bytes([5,0,40,0,0,0,1,..new byte[49]],LocalAdventurePackets.Progress(5,1,0,0,0));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Progress(0,1,0,0,0));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Progress(1,0,0,0,0));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Progress(1,41,0,0,0));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Progress(1,1,0,0,1));
        return Task.CompletedTask;
    }

    private static Task Candidates()
    {
        Check.Bytes([1,0],LocalAdventurePackets.CandidatesReply([]));
        LocalAdventureMember first=new(0x1234,"晴空",0,1,0,1),second=new(9,"春月",0,1,0,1);
        var expected=new byte[108];
        Convert.FromHexString("01010702").CopyTo(expected,0);
        Convert.FromHexString("010000003412000000000000C7E7BFD5").CopyTo(expected,12);
        Convert.FromHexString("010000000900000000000000B4BAD4C2").CopyTo(expected,64);
        Check.Bytes(expected,LocalAdventurePackets.CandidatesReply([first,second],7));
        Check.True(LocalAdventurePackets.CanList(new string('a',29)));
        Check.True(!LocalAdventurePackets.CanList(new string('月',15)));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.CandidatesReply([first with {Name="xx\0"}]));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.CandidatesReply(Enumerable.Repeat(first,101).ToArray()));
        return Task.CompletedTask;
    }
}

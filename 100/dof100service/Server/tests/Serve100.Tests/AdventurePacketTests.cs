using System.Buffers.Binary;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class AdventurePacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Adventure self and class selector request boundaries",Requests);
        yield return("Adventure 1331 overview and 1395 share both capsule layouts",Overview);
        yield return("Adventure 1337 absolute level experience and capsule progress",Progress);
        yield return("Adventure 1468 candidate row and empty result",Candidates);
        yield return("Adventure 433 expedition state keeps 112 template and projects one idle candidate",Expedition);
        yield return("Adventure 1795 trait apply, initialize and 1878 state boundaries",Traits);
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

    private static Task Traits()
    {
        byte[] apply=Convert.FromHexString("00000000010000000000000000000000");
        byte[] initialize=Convert.FromHexString("04000000000000000000000000000000");
        Check.Equal(1,LocalAdventurePackets.ReadTraits(apply));
        Check.Equal(4,LocalAdventurePackets.ReadTraits(initialize));
        var mutated=(byte[])apply.Clone();mutated[0]=1;
        var tail=(byte[])apply.Clone();tail[15]=1;
        var wrongLevel=(byte[])apply.Clone();wrongLevel[4]=2;
        var wrongInit=(byte[])initialize.Clone();wrongInit[4]=1;
        foreach(var bad in new byte[][]{[],[0],apply[..15],apply[..8],apply.Concat(new byte[1]).ToArray(),
            new byte[16],mutated,tail,wrongLevel,wrongInit})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadTraits(bad));
        Check.Bytes(Convert.FromHexString("01000000000000000000000000000000"),LocalAdventurePackets.TraitsReply(1));
        Check.Bytes(Convert.FromHexString("01040000000000000000000000000000"),LocalAdventurePackets.TraitsReply(4));
        Check.Bytes(new byte[16],LocalAdventurePackets.TraitsReply(0,false));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.TraitsReply(0));
        // The native codec zero-pads the 12-byte logical body to the captured 16-byte wire block.
        Check.Bytes(Convert.FromHexString("040000000000000000000000"),LocalMercenaryPackets.TraitState(4,0));
        Check.Bytes(Convert.FromHexString("030000000100000000000000"),LocalMercenaryPackets.TraitState(3,1));
        Check.Bytes(Convert.FromHexString("060000000100000000000000"),LocalMercenaryPackets.TraitState(6,1));
        Check.Bytes(Convert.FromHexString("070000000000000000000000"),LocalMercenaryPackets.TraitState(7,0));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.TraitState(0,-1));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.TraitState(-1,0));
        var frames=LocalMercenaryPackets.State([],0,0,false,[],2000000000,true,3,1);
        Check.Bytes(Convert.FromHexString("030000000100000000000000"),frames.Single(f=>f.Op==1878).Body);
        return Task.CompletedTask;
    }

    private static Task Expedition()
    {
        // 3060 real captures: 145343's 112-byte reply and 022507's 136-byte reply differ only by the
        // area-0 candidate row (autofin01), its member count and the tail. Feeding the 112-byte base
        // captured before the candidate appeared must reproduce the 136-byte capture byte for byte.
        byte[] base112B=Convert.FromHexString("0107000000000000000000000000000100000000000000000001FF000002000000000000000000021015000003000000000000000000030C0F140000040000000000000000000406131401000005000000000000000000040D0F16080000060000000000000000000405121711000000");
        byte[] captured136B=Convert.FromHexString("0107000000000000000000000001000100090000006175746F66696E3031640000000003030100000000000000000001FF000002000000000000000000021015000003000000000000000000030C0F140000040000000000000000000406131401000005000000000000000000040D0F160800000600000000000000000004051217110000000000");
        LocalAdventureExpeditionCandidate candidate=new(1,"autofin01",100,0,3);
        Check.Equal(112,base112B.Length);
        Check.Equal(136,captured136B.Length);
        Check.Bytes(captured136B,LocalAdventureExpeditionPackets.Info(base112B,candidate));

        // The production template is the verified 112-byte shape; its own area 1-6 attributes are
        // kept verbatim and no rotated attribute set is guessed from a newer capture.
        var template=Convert.FromHexString(NativeFinishedTemplates.FixedReplies[433]);
        var before=(byte[])template.Clone();
        Check.Bytes(template,LocalAdventureExpeditionPackets.Info(template));
        var empty=LocalAdventureExpeditionPackets.Info(template,null);
        Check.Bytes(template,empty);
        empty[0]=0;
        Check.Bytes(before,template);

        var built=LocalAdventureExpeditionPackets.Info(template,candidate);
        Check.Equal(136,built.Length);
        Check.Bytes(template[..13],built[..13]);
        Check.Bytes([1,0],built[13..15]);
        Check.Bytes([1,0,9,0,0,0],built[15..21]);
        Check.Bytes("autofin01"u8.ToArray(),built[21..30]);
        Check.Bytes([100,0,0,0,0,3,3],built[30..37]);
        Check.Bytes(template[15..111],built[37..133]);
        Check.Bytes([0,0,0],built[133..136]);
        Check.Bytes(before,template);

        // The row is length-prefixed: names shorter or longer than "autofin01" resize the reply.
        var two=LocalAdventureExpeditionPackets.Info(template,candidate with {Name="ab"});
        Check.Equal(129,two.Length);
        Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(two.AsSpan(17)));
        Check.Bytes("ab"u8.ToArray(),two[21..23]);
        Check.Bytes(template[15..111],two[30..126]);
        Check.Bytes([0,0,0],two[126..129]);
        var thirty=LocalAdventureExpeditionPackets.Info(template,candidate with {Name=new string('A',30)});
        Check.Equal(157,thirty.Length);
        Check.Equal(30u,BinaryPrimitives.ReadUInt32LittleEndian(thirty.AsSpan(17)));
        Check.Bytes(thirty[58..155],template[15..112]);
        Check.Bytes([0,0],thirty[155..157]);
        // 15 GB18030 Chinese characters are exactly the 30-byte limit; 16 exceed it.
        var chinese=LocalAdventureExpeditionPackets.Info(template,candidate with {Name=new string('月',15)});
        Check.Equal(157,chinese.Length);
        Check.Equal(30u,BinaryPrimitives.ReadUInt32LittleEndian(chinese.AsSpan(17)));
        Check.True(LocalAdventureExpeditionPackets.CanName(new string('月',15)));
        Check.True(!LocalAdventureExpeditionPackets.CanName(new string('月',16)));
        Check.True(!LocalAdventureExpeditionPackets.CanName(new string('A',31)));
        Check.True(!LocalAdventureExpeditionPackets.CanName("A"));
        Check.True(!LocalAdventureExpeditionPackets.CanName(""));
        Check.True(!LocalAdventureExpeditionPackets.CanName("A\0B"));
        Check.True(!LocalAdventureExpeditionPackets.CanName("A\tB"));
        Check.True(!LocalAdventureExpeditionPackets.CanName("\uD800"));
        foreach(var name in new[]{"A",new string('A',31),new string('月',16),"A\0B","A\tB","\uD800",""})
            Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(template,candidate with {Name=name}));

        // Level is the 100-level ceiling of this client; job and low-nibble grow type are 0-15.
        Check.Bytes(built,LocalAdventureExpeditionPackets.Info(template,candidate with {Level=100}));
        Check.Equal(136,LocalAdventureExpeditionPackets.Info(template,candidate with {Level=1}).Length);
        foreach(var invalid in new[]{candidate with {Level=0},candidate with {Level=101},candidate with {Job=16},
            candidate with {Grow=16}})
            Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(template,invalid));
        Check.Equal(136,LocalAdventureExpeditionPackets.Info(template,candidate with {Job=15,Grow=15,Status=7}).Length);
        Check.Equal((byte)7,LocalAdventureExpeditionPackets.Info(template,candidate with {Status=7})[36]);

        // A template that is not the verified 112-byte no-candidate shape is refused.
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(template[..111],candidate));
        var broken=(byte[])template.Clone();broken[0]=0;
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(broken,candidate));
        var oneArea=(byte[])template.Clone();oneArea[1]=6;
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(oneArea,null));
        var occupied=(byte[])template.Clone();occupied[13]=1;
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(occupied,candidate));
        return Task.CompletedTask;
    }
}

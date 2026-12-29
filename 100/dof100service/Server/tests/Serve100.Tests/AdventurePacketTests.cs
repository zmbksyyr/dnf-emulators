using System.Buffers.Binary;
using Serve100.Game;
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
        yield return("Adventure 433 expedition state lists every idle candidate and the daily attributes",Expedition);
        yield return("Adventure 1795 trait apply, initialize and 1878 state boundaries",Traits);
        yield return("Raid squad 1718 record round-trips through 1762 and rejects malformed members",RaidSquad);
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
        var registered=LocalAdventurePackets.ReadBook([0,0x34,0x12,0,0,4,0x23,0],true);
        Check.Equal(((byte)4,(byte)3,(byte)2,(uint?)0x1234),registered);
        Check.True(LocalAdventurePackets.ReadBook([9,0x20,..new byte[14]],false).Character==null);
        foreach(byte[] body in new byte[][]{[],[0,1,0,0,0,0],[1,0,0,0,0,0,0x21],[2,1,0,0,0,0,0x21],
            [1,1,0,0,0,16,0x21],[1,1,0,0,0,1,0x11],[1,1,0,0,0,1,0x21,1]})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadBook(body,true));
        foreach(byte[] body in new byte[][]{[0,0],[1,0x20],[1,0x13],[1,0x23,1],[0,0x21,..new byte[13],1]})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadBook(body,false));
        return Task.CompletedTask;
    }

    private static Task Overview()
    {
        LocalAdventureMember member=new(41,"晴空",2,3,2,100,41,41);
        var view=new LocalAdventureView("测试团",8,0x102030405,[member],0x1234,20260203,9999,250,10000,
            new Dictionary<uint,uint>{{9,2},{3,4}},Days:5,Server:7);
        var expected=new byte[7397];
        Convert.FromHexString("34126B2535010000000000000000C01C000008000000000000000504030201000000").CopyTo(expected,0);
        expected[38]=5;
        Convert.FromHexString("0203000029000000").CopyTo(expected,74);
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
        // 没有熟练度时，名册行和“熟练度最高角色”都为 0；登记状态不进 N1331。
        var plain=LocalAdventurePackets.Profile(view with {Members=[member with {Proficiency=0}]});
        Check.Bytes(new byte[8],plain[74..82]);
        Check.Bytes(new byte[4],plain[94..98]);
        foreach(var invalid in new[]{view with {Name=new string('月',9)},view with {Name="A\0B"},
            view with {Level=41},view with {Honor=10000},view with {Valor=251},
            view with {Coins=10001},view with {Members=[member with {Grow=0}]},
            view with {Members=Enumerable.Repeat(member,101).ToArray()},
            view with {Purchases=Enumerable.Range(1,257).ToDictionary(x=>(uint)x,_=>1u)}})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.Profile(invalid));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.QueryReply(view with {Actor=0}));
        return Task.CompletedTask;
    }

    private static Task Progress()
    {
        Check.Equal(0u,LocalAdventureGrowthCapsule.Preview(LocalAdventureGrowthCapsule.Unit-1));
        Check.Equal(2_000_000u,LocalAdventureGrowthCapsule.Preview(2*LocalAdventureGrowthCapsule.Unit));
        Check.Equal(10_000_000u,LocalAdventureGrowthCapsule.Preview(ulong.MaxValue));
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
        LocalAdventureMember first=new(0x1234,"晴空",0,1,3,100,0,7),second=new(9,"春月",0,1,0,1);
        var expected=new byte[108];
        Convert.FromHexString("01010702").CopyTo(expected,0);
        Convert.FromHexString("07000000640000003412000000000000C7E7BFD5").CopyTo(expected,8);
        expected[54]=3;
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
        static byte[] Request(uint index,uint level)
        {
            var body=new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(body,index);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),level);
            return body;
        }
        Check.Equal((0,6),LocalAdventurePackets.ReadTraits(Request(0,6)));
        Check.Equal((1,5),LocalAdventurePackets.ReadTraits(Request(1,5)));
        Check.Equal((3,40),LocalAdventurePackets.ReadTraits(Request(3,40)));
        Check.Equal((4,0),LocalAdventurePackets.ReadTraits(Request(4,0)));
        var tail=Request(0,1);tail[15]=1;
        foreach(var bad in new byte[][]{[],[0],Request(0,1)[..15],[..Request(0,1),0],
            Request(0,0),Request(4,1),Request(5,1),Request(0,41),Request(0,0x80000001),tail})
            Check.Throws<ProtocolException>(()=>LocalAdventurePackets.ReadTraits(bad));
        Check.Bytes(Convert.FromHexString("01000000000000000000000000000000"),LocalAdventurePackets.TraitsReply(0));
        Check.Bytes(Convert.FromHexString("01010000000000000000000000000000"),LocalAdventurePackets.TraitsReply(1));
        Check.Bytes(Convert.FromHexString("01040000000000000000000000000000"),LocalAdventurePackets.TraitsReply(4));
        Check.Bytes(new byte[16],LocalAdventurePackets.TraitsReply(0,false));
        Check.Throws<ProtocolException>(()=>LocalAdventurePackets.TraitsReply(5));
        // The native codec zero-pads the 12-byte logical body to the captured 16-byte wire block.
        Check.Bytes(Convert.FromHexString("060000000000000000000000"),LocalMercenaryPackets.TraitState(6,[0,0,0,0]));
        Check.Bytes(Convert.FromHexString("000000000600000000000000"),LocalMercenaryPackets.TraitState(0,[6,0,0,0]));
        Check.Bytes(Convert.FromHexString("000000000100050000000000"),LocalMercenaryPackets.TraitState(0,[1,5,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.TraitState(0,[-1,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.TraitState(-1,[0,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.TraitState(1,[0,0,0]));
        return Task.CompletedTask;
    }

    private static Task RaidSquad()
    {
        // 自造编成：种类 2，空位、本账号角色 7（技能 1..30）、剧情角色 4 和 3。
        var body=new byte[531];
        body[0x0D]=2;
        body[0x11]=body[0x12]=1;
        body[0x13+8]=4;body[0x13+12]=3;
        for(int i=0;i<4;i++)BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x23+4*i),i==1?7:-1);
        for(int n=0;n<30;n++)BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0x33+4*(30+n)),n+1);
        var (kind,rows)=LocalRaidSquadPackets.Read([..body,0]);
        Check.Equal(2,kind);
        Check.True(rows[0] is null&&rows[1] is {IsEventApc:false,CharacterId:7}&&rows[2] is {IsEventApc:true,EventApcId:4}&&rows[3]!.EventApcId==3);
        Check.Equal(30,rows[1]!.Skills[29]);
        Check.Bytes([1,..body],LocalRaidSquadPackets.State([(kind,rows)]));
        var both=LocalRaidSquadPackets.State([(1,new LocalRaidSquadRow?[4]),(kind,rows)]);
        Check.Equal(1+2*531,both.Length);
        Check.Equal((byte)2,both[0]);
        Check.Bytes(body,both[532..]);
        Check.Bytes(new byte[16],LocalRaidSquadPackets.State([]));
        byte[] With(int at,byte value){var copy=(byte[])body.Clone();copy[at]=value;return copy;}
        foreach(var bad in new[]{body[..530],[..body,1],With(0x0D,0),With(0x0D,4),With(0x10,2),With(0x10,1)})
            Check.Throws<ProtocolException>(()=>LocalRaidSquadPackets.Read(bad));
        return Task.CompletedTask;
    }

    private static Task Expedition()
    {
        // 属性取自两次抓包的轮换表，角色名为自造。没有候选 112 字节，一名 9 字节名字的候选 136 字节。
        byte[] base112=Convert.FromHexString("0107000000000000000000000000000100000000000000000001FF000002000000000000000000021015000003000000000000000000030C0F140000040000000000000000000406131401000005000000000000000000040D0F16080000060000000000000000000405121711000000");
        byte[] one136=Convert.FromHexString("0107000000000000000000000001000100090000006175746F66696E3031640000000003030100000000000000000001FF000002000000000000000000021015000003000000000000000000030C0F140000040000000000000000000406131401000005000000000000000000040D0F160800000600000000000000000004051217110000000000");
        byte[][] attributes=[[0xFF],[0x10,0x15],[0x0C,0x0F,0x14],[6,0x13,0x14,1],[0x0D,0x0F,0x16,8],[5,0x12,0x17,0x11]];
        LocalAdventureExpeditionCandidate candidate=new(1,"autofin01",100,0,3);
        Check.Bytes(base112,LocalAdventureExpeditionPackets.Info(attributes,[]));
        Check.Bytes(one136,LocalAdventureExpeditionPackets.Info(attributes,[candidate]));
        // 每名满级角色一行，首字段相同；成员行紧接着排，区域表整体后移。
        var two=LocalAdventureExpeditionPackets.Info(attributes,[candidate,candidate with {Name="ab",Job=13,Grow=1}]);
        Check.Equal(152,two.Length);
        Check.Bytes([2,0],two[13..15]);
        Check.Bytes(one136[15..37],two[15..37]);
        Check.Bytes([1,0,2,0,0,0,(byte)'a',(byte)'b',100,0,0,0,13,1,3],two[37..52]);
        Check.Bytes(base112[15..111],two[52..148]);
        // 角色多的账号不能因为回包变长而断线。
        Check.Equal((111+100*43+7)/8*8,LocalAdventureExpeditionPackets.Info(attributes,Enumerable.Repeat(candidate with {Name=new string('月',15)},100).ToArray()).Length);
        // 15 个汉字正好是 30 字节上限。
        Check.True(LocalAdventureExpeditionPackets.CanName(new string('月',15)));
        foreach(var name in new[]{"A",new string('A',31),new string('月',16),"A\0B","A\tB","\uD800",""})
        {
            Check.True(!LocalAdventureExpeditionPackets.CanName(name));
            Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(attributes,[candidate with {Name=name}]));
        }
        foreach(var invalid in new[]{candidate with {Level=0},candidate with {Level=101},candidate with {Job=16},
            candidate with {Grow=16}})
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(attributes,[invalid]));
        Check.Throws<ProtocolException>(()=>LocalAdventureExpeditionPackets.Info(attributes[..5],[]));
        // A whole account of level-100 characters is now the normal case after
        // bulk promotion. 100 maximum-length names must fit the response budget.
        var full=Enumerable.Range(0,LocalAdventureExpeditionPackets.MaximumCandidates)
            .Select(_=>candidate with {Name=new string('月',15)}).ToArray();
        var many=LocalAdventureExpeditionPackets.Info(attributes,full);
        Check.Equal((ushort)100,(ushort)(many[13]|many[14]<<8));
        Check.True(many.Length>256);
        return Task.CompletedTask;
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class RaidPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid creation and control requests preserve the 100CN tail and reject truncated fields",Requests);
        yield return("Raid leader roster and inspection share the complete 100CN member shape",Roster);
        yield return("Raid query counters, rejection, departure and state reset have independent byte vectors",Responses);
        yield return("Native raid entrance flags respect level and active quests without changing completion records",EntranceFlags);
    }

    private static Task EntranceFlags()
    {
        var character=new LocalCharacter(735,0,"RAID",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(1,7)};
        LocalCharacter With(LocalQuestState state)=>character with {Gameplay=character.Gameplay with {Quests=state}};
        var actor=With(quests);
        Check.Bytes([2,0,0,0,0,7],LocalQuestsModule.NativeCleared(actor with {Level=99}));
        var expected=new byte[4+12423];
        BinaryPrimitives.WriteUInt32LittleEndian(expected,12423);
        expected[5]=7;expected[4+12312]=1;expected[4+12422]=1;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(actor));
        Check.Equal(1,actor.Gameplay.Quests.Cleared.Count);
        Check.True(actor.Gameplay.Quests.Active.IsEmpty);
        var active=new LocalActiveQuest("active",[],ImmutableHashSet<string>.Empty);
        expected[4+12312]=0;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(quests with {Active=quests.Active.Add(12312,active)})));
        var pending=quests with {Active=quests.Active.Add(12422,active),Cleared=quests.Cleared.Add(12312,3)};
        var shortList=expected[..(4+12313)];
        BinaryPrimitives.WriteUInt32LittleEndian(shortList,12313);shortList[4+12312]=3;
        Check.Bytes(shortList,LocalQuestsModule.NativeCleared(With(pending)));
        expected[4+12312]=3;expected[4+12422]=2;
        Check.Bytes(expected,LocalQuestsModule.NativeCleared(With(quests with {Cleared=pending.Cleared.Add(12422,2)})));
        return Task.CompletedTask;
    }

    private static Task Requests()
    {
        var squad=Convert.FromHexString("0705000000B9A5BCE1580100030700");
        var request=new LocalRaidCreateRequest(7,"攻坚X",1,0,3,7);
        Check.Equal(request,LocalRaidPackets.ReadCreate(squad));
        Check.Equal(new LocalRaidCreateRequest(6,"ABC123",0,0,0,7),
            LocalRaidPackets.ReadCreate(Convert.FromHexString("06060000004142433132330000000700")));
        Check.Equal(new LocalRaidCreateRequest(7,"X",1,4,3,0x1234),
            LocalRaidPackets.ReadCreate(Convert.FromHexString("0701000000580104033412")));

        bool previous=NativeGameCodec.Enabled;
        NativeGameCodec.Enabled=true;
        try
        {
            for(int i=0;i<squad.Length;i++)
                Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(squad.AsSpan(0,i)));
            foreach(string bad in new[]{"07FFFFFFFF580100030700","0701000000000100030700",
                "0701000000810100030700","07010000000A0100030700","0701000000200100030700"})
                Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate(Convert.FromHexString(bad)));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate([..squad,0]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadCreate([..squad,1]));
            Check.Equal((byte)0,LocalRaidPackets.ReadQuery([0]));
            Check.Equal((byte)1,LocalRaidPackets.ReadQuery([1]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([2]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadQuery([0,0]));
            Check.Equal(0x085D1234u,LocalRaidPackets.ReadInspect([1,0x34,0x12,0x5D,8]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([0,0x34,0x12,0x5D,8]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([1,0x34,0x12,0x5D]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadInspect([1,0,0,0x5D,8]));
            Check.Equal((ushort)735,LocalRaidPackets.ReadLeave([0xDF,2]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([1]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0,0]));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadLeave([0xFF,0xFF]));
            LocalRaidPackets.ReadStart([]);
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadStart([0]));
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }

    private static Task Roster()
    {
        const uint key=0x085D1234;
        var request=new LocalRaidCreateRequest(7,"攻坚X",1,0,3,7);
        var leader=new LocalRaidMember(735,"队长",9,0x25,97);
        // Synthetic key, title and leader. Each 74-byte member has its own name length and reserved tail.
        const string member="DF020004000000B6D3B3A40925010000000000FF0061"+
            "00000000000000000000000000000000FFFF00000000000000000000000000000000000000000000000000000000000000000000";
        const string header="34125D080000000034125D0805000000B9A5BCE1580700FF00000000010003000000070000000000";
        Check.Bytes(Convert.FromHexString(header+member+"01"+member),LocalRaidPackets.Roster(key,request,leader));
        Check.Bytes(Convert.FromHexString("010134125D0801"+member+"00"),LocalRaidPackets.Inspection(key,leader));
        Check.Bytes(Convert.FromHexString("0134125D08"),LocalRaidPackets.Created(key));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Roster(key,request with{Title=new string('团',128)},leader));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Inspection(key,leader with{Name=new string('团',16)}));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Roster(key,request,leader with{Actor=0}));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.Created(0x085DFFFF));
        return Task.CompletedTask;
    }

    private static Task Responses()
    {
        var notices=LocalRaidPackets.QueryNotifications(735).ToArray();
        Check.True(notices.Select(n=>n.Opcode).SequenceEqual(new ushort[]{585,1434,1448,1449,1615}));
        Check.Bytes(Convert.FromHexString("01000000DF02000000"),notices[0].Body);
        Check.Bytes([0,0,0,0],LocalRaidPackets.QueryNotifications(null).First().Body);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.QueryNotifications(ushort.MaxValue).First());
        var counters=new byte[64];
        counters[0]=4;counters[1]=2;counters[15]=3;counters[29]=6;counters[43]=7;
        Check.Bytes(counters,notices[1].Body);
        Check.Bytes(Convert.FromHexString("0100C74C9D0000000000A00F00000000"),notices[2].Body);
        Check.Bytes(Convert.FromHexString("0100C74C9D00000000008A0200000000"),notices[3].Body);
        Check.Bytes([0,0],notices[4].Body);
        Check.Bytes([1],LocalRaidPackets.QueryAccepted());
        Check.Bytes([0,2,0],LocalRaidPackets.StartRejected());
        Check.Bytes([0,0x34,0x12],LocalRaidPackets.Rejected(0x1234));
        Check.Bytes([1,0],LocalRaidPackets.Left());
        Check.Bytes([0x34,0x12,0x5D,8,1,0,0,0],LocalRaidPackets.Removed(0x085D1234));
        Check.Bytes([0,0xFF],LocalRaidPackets.ClearedState());
        return Task.CompletedTask;
    }
}

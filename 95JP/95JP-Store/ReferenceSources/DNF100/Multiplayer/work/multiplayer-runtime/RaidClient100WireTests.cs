using System.Buffers.Binary;
using System.Text.Json;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal static class RaidClient100WireTests
{
    internal static void Run()
    {
        // Independent fixture derived from the actual 318e262 writer; not a
        // native EXE capture and not a claim of live raid UI acceptance.
        byte[] fixture=Convert.FromHexString("02090000005769726550726F626500000007");
        var request=RaidClient100Wire.ParseCreate(fixture);
        Check(request==new RaidClient100Wire.Creation(2,"WireProbe",0,0,0,7),"Native writer field order");
        Check(RaidClient100Wire.BuildCreate(request).SequenceEqual(fixture),"Request serialization");
        foreach(int channel in new[]{45,50,67,76,78})
        {
            var value=new RaidClient100Wire.Creation(RaidClient100Wire.TypeForChannel(channel)!.Value,"联机攻坚队",0,2,3,5);
            Check(RaidClient100Wire.ParseCreate(RaidClient100Wire.BuildCreate(value))==value,"CP936 and independent fields");
        }
        Check(RaidClient100Wire.TypeForChannel(11) is null,"Ordinary channel cannot become a raid");
        for(int n=0;n<fixture.Length;n++)Reject(()=>RaidClient100Wire.ParseCreate(fixture.AsSpan(0,n)));
        var bad=fixture.ToArray();BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(1),int.MaxValue);Reject(()=>RaidClient100Wire.ParseCreate(bad));
        var suffix=fixture.Concat(new byte[]{1}).ToArray();Reject(()=>RaidClient100Wire.ParseCreate(suffix));
        var tooLong=fixture.Concat(new byte[16]).ToArray();Reject(()=>RaidClient100Wire.ParseCreate(tooLong));
        var invalidText=Convert.FromHexString("02010000008100000007");Reject(()=>RaidClient100Wire.ParseCreate(invalidText));
        // Reject the legacy u32-type request used by the old DLL diagnostic.
        var legacy=Convert.FromHexString("02000000090000005769726550726F6265");Reject(()=>RaidClient100Wire.ParseCreate(legacy));
        Check(RaidClient100Wire.ParseLeave([3,0])==3,"Self leave actor");
        Reject(()=>RaidClient100Wire.ParseLeave([]));Reject(()=>RaidClient100Wire.ParseLeave([0,0]));
        var management=Convert.FromHexString("000000000500000002000000");
        Check(RaidClient100Wire.ParseManagement(management)==new RaidClient100Wire.Management(0,5,2),"Management keeps u32 actor and argument");
        for(int n=0;n<12;n++)Reject(()=>RaidClient100Wire.ParseManagement(management.AsSpan(0,n)));
        Check(RaidClient100Wire.ParseModification(Convert.FromHexString("02010000004107"))==new RaidClient100Wire.Modification(2,"A",7),"Modification only has one trailing byte");
        Reject(()=>RaidClient100Wire.ParseModification(Convert.FromHexString("02010000008107")));
        Check(RaidClient100Wire.ParseInformation([2,1,0,45,1])==new RaidClient100Wire.InformationRequest(2,0x012d0001),"Information mode and key");
        Check(RaidClient100Wire.MissingEntryCosts([2,3]).AsSpan().SequenceEqual(new byte[]{0,17,0,2,0,0,0,2,0,0,0,3,0,0,0}),
            "Raid start cost refusal must supply the missing members after its error code");
        Reject(()=>RaidClient100Wire.ParseInformation([3,1,0,45,1]));Reject(()=>RaidClient100Wire.ParseInformation([0,1,0,45]));
        Check(RaidClient100Wire.ParseWaiting([0,2])==2,"Waiting uses mode/type bytes");
        // Native 2.2 capture r137, N574 frames 0574 and 0984.
        Check(Raids.LateRaidBoard100.State(2,1).AsSpan().SequenceEqual(new byte[]{2,1})&&
            Raids.LateRaidBoard100.MatchesState(Convert.FromHexString("03010000000000000000000000000000"),3,1)&&
            !Raids.LateRaidBoard100.MatchesState(Convert.FromHexString("03000000010000000000000000000000"),3,1),
            "Native phase is in N574's second byte");
        Check(Raids.RaidRewardCards100Wire.Read(Convert.FromHexString("0100C74C9D0078000000A00F00000000"))
                is [{Template:10308807,Quantity:120,Extra:4000}]&&
            Raids.RaidRewardCards100Wire.Read(Convert.FromHexString("0100C74C9D00780000008A0200000000"))
                is [{Template:10308807,Quantity:120,Extra:650}],"Native guide card frames from r138");
        Reject(()=>Raids.RaidRewardCards100Wire.Read(Convert.FromHexString("0200C74C9D00780000008A0200000000")));
        byte[] guideRaidCard=Convert.FromHexString("01010200000C0000004175746850726F6F6654776F000100C74C9D00780000020000000000000000");
        byte[] projectedRaidCard=Raids.RaidRewardCards100Wire.WriteCards(1,[new(2,"AuthProofTwo",0,0,
            [new(0,10308807,120,false,2)])]);
        Check(guideRaidCard.AsSpan().StartsWith(projectedRaidCard)&&
            Raids.RaidRewardCards100Wire.CardShape(guideRaidCard)==(1,1,1),"Native CN100 N587 reward row shape");
        Reject(()=>Raids.RaidRewardCards100Wire.CardShape(guideRaidCard.AsSpan(0,26)));
        Check(Convert.FromHexString("00000100000000000000000000000000").AsSpan().StartsWith(Raids.RaidRewardCards100Wire.PhaseMovie(1,76,1)),
            "Original Ozma phase-one movie from the native guide");
        Check(Convert.FromHexString("00010000000000000000000000000000").AsSpan().StartsWith(Raids.RaidRewardCards100Wire.PhaseMovie(2,76,0)),
            "Original Ozma final movie from the native guide");
        byte[] raidMaterials=new byte[160];
        Convert.FromHexString("2C01000000C74C9D0078000000").CopyTo(raidMaterials,0);
        Check(Raids.RaidMaterialInventory100Wire.Read(raidMaterials) is [{Index:0,Template:10308807,Quantity:120}],
            "Native N13 account raid material rows from r143");
        Reject(()=>Raids.RaidMaterialInventory100Wire.Read(raidMaterials.AsSpan(0,156)));
        raidMaterials[3]=64;
        Reject(()=>Raids.RaidMaterialInventory100Wire.Read(raidMaterials));
        Reject(()=>RaidClient100Wire.ParseWaiting([1,2]));Reject(()=>RaidClient100Wire.ParseWaiting([0]));
        Check(RaidClient100Wire.ParseCreateResult([1,45,0,0,0])==new RaidClient100Wire.CreationResult(true,45,null),"Create ACK key");
        Check(RaidClient100Wire.ParseCreateResult([0,19,0])==new RaidClient100Wire.CreationResult(false,null,19),"Create refusal");
        Reject(()=>RaidClient100Wire.ParseCreateResult([1,255,255,255,255]));
        byte[] material=Enumerable.Range(0,334).Select(i=>(byte)i).ToArray();
        using var wire=new NativeWire(material);
        byte[] rewardDelta=new byte[3+2*153];
        rewardDelta[1]=2;
        BinaryPrimitives.WriteUInt16LittleEndian(rewardDelta.AsSpan(3),121);
        BinaryPrimitives.WriteInt32LittleEndian(rewardDelta.AsSpan(5),10316031);
        BinaryPrimitives.WriteInt32LittleEndian(rewardDelta.AsSpan(9),4);
        BinaryPrimitives.WriteUInt16LittleEndian(rewardDelta.AsSpan(156),122);
        BinaryPrimitives.WriteInt32LittleEndian(rewardDelta.AsSpan(158),10316032);
        BinaryPrimitives.WriteInt32LittleEndian(rewardDelta.AsSpan(162),5);
        var reward=wire.Decode(14,wire.Encode(0,14,rewardDelta).AsSpan(16));
        var rewardBag=NativeTradeOfferBookTests.Snapshot(3);
        rewardBag.Observe(14,reward);
        Check(reward.Length==320&&rewardBag.Ready&&rewardBag.Rows.Any(row=>row.Key==121)&&
            rewardBag.Rows.Any(row=>row.Key==122),"Native two-slot reward update keeps the main inventory current");
        var encoded=wire.EncodeRequest(RaidClient100Wire.Create,1,fixture);
        var decoded=wire.Decode(RaidClient100Wire.Create,encoded.AsSpan(13));
        Check(RaidClient100Wire.ParseCreate(decoded)==request,"C656 cipher padding preserves schema");
        CheckLobbyReader();
        CheckChannelIdentity();
        Raids.OzmaBiddingChecks.Wire();
        Console.WriteLine(JsonSerializer.Serialize(new{raidClient100Wire="passed",create=656,leave=657,start=658,staticFixture=true,nativeExeVerified=false}));
    }
    private static void CheckLobbyReader()
    {
        byte[] flags=Enumerable.Range(1,12).Select(x=>(byte)x).ToArray();
        var leader=new RaidClient100LobbyPackets.Member(3,"WireProbeOne",2);
        var record=new RaidClient100LobbyPackets.Record(0x012d0001,"WireProbe",2,0,0,0,flags,leader);
        var packet=RaidClient100LobbyPackets.Records([record]);
        // Independent offsets from native reader: 27 + title bytes precede
        // the leader; leader consumes 70 + name bytes, then list-only u8.
        Check(packet.Length==123,"100 record/member length, not 95 layout");
        Check(BinaryPrimitives.ReadUInt32LittleEndian(packet)==1,"Native list count");
        int at=4;
        Check(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(at))==record.Key,"Native raid key");at+=4;
        ReadText(packet,ref at,"WireProbe");
        Check(packet[at]==2&&packet[at+1]==0&&packet[at+2]==0,"Type state phase");at+=7;
        Check(packet.AsSpan(at,12).SequenceEqual(flags),"Twelve native record flags");at+=12;
        Check(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(at))==3,"Leader starts after flags");at+=3;
        ReadText(packet,ref at,"WireProbeOne");
        Check(packet[at+2]==2,"Native member squad at +35");
        at+=4+4+3+4+2+4+1;
        Check(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(at))==0,"Auxiliary text length");at+=4;
        at+=1+2+4;
        Check(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(at))==0,"Retry-map count");at+=4;
        at+=26;
        Check(at==packet.Length-1&&packet[at]==0,"100 extended member tail and list-only flag");
        var members=RaidClient100LobbyPackets.Members(record.Key,[leader,new(5,"WireProbeTwo",3)]);
        Check(members.Length==9+2*(70+12)&&members[8]==2,"Two native members have no list-only flag");
        var changed=leader with{Clears=7,Sanity=new(0,150,1)};
        var four=RaidClient100LobbyPackets.Members(record.Key,[changed,new(5,"WireProbeTwo",3,0,5,new(87,100,0))]);
        int size=70+12;
        Check(four[9+12+17]==7&&four[9+size+12+17]==5&&BinaryPrimitives.ReadUInt32LittleEndian(four.AsSpan(9+size-5))==150&&
            four[9+size-1]==1&&BinaryPrimitives.ReadUInt32LittleEndian(four.AsSpan(9+2*size-9))==87,"Per-member clears and sanity survive full roster refresh");
        var gauge=Convert.FromHexString("020000000300000000000000960000000105000000570000006400000000");
        Check(LateRaidBoard100.OzmaSanity((3,new(0,150,1)),(5,new(87,100,0))).SequenceEqual(gauge),"Packed size of two native sanity rows");
        Check(LateRaidBoard100.ReadSanity(gauge)?[3]==changed.Sanity&&LateRaidBoard100.ReadSanity(gauge[..^1]) is null,"Zero sanity and truncated row");
        var repeated=gauge.ToArray();repeated[17]=3;
        Check(LateRaidBoard100.ReadSanity(repeated) is null&&LateRaidBoard100.ReadSanity([..gauge,1]) is null,"Duplicate actor and invalid cipher padding");
        Reject(()=>RaidClient100LobbyPackets.Members(record.Key,[leader,leader]));
        Reject(()=>RaidClient100LobbyPackets.Records([record,record]));
        Reject(()=>RaidClient100LobbyPackets.Records([record with{Flags=new byte[9]}]));
        Check(RaidClient100LobbyPackets.Waiting([(3,2),(5,2)]).SequenceEqual(new byte[]{2,0,3,0,2,0,0,0,5,0,2,0,0,0}),"100 waiting list has six-byte rows");
        Check(RaidClient100LobbyPackets.WaitingChanged(3,2,true).SequenceEqual(new byte[]{0,3,0,2,0,0,0}),"Waiting addition has the extra three bytes");
        Check(RaidClient100LobbyPackets.WaitingChanged(3,2,false).SequenceEqual(new byte[]{1,3,0}),"Waiting removal does not append a row");
        Reject(()=>RaidClient100LobbyPackets.Waiting([(3,2),(3,2)]));
    }
    private static void ReadText(byte[] body,ref int at,string expected)
    {
        int size=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at));at+=4;
        Check(System.Text.Encoding.ASCII.GetString(body,at,size)==expected,"Native length-prefixed text");at+=size;
    }
    private static void CheckChannelIdentity()
    {
        byte[] Frame(byte[] message)=>ChannelUdpHello.Encode(new byte[16],message);
        var identity=RaidClient100Channel.Read(Frame([0x38,1,0x40,45]));
        Check(identity==new RaidClient100Channel(1,45)&&identity.Key(1)==0x012d0001,"Native channel fields 7/8 must match key high bytes");
        Reject(()=>RaidClient100Channel.Read(Frame([0x38,1])));
        Reject(()=>RaidClient100Channel.Read(Frame([0x38,1,0x40,45,0x40,11])));
        Reject(()=>RaidClient100Channel.Read(Frame([0x38,0,0x40,45])));
        Reject(()=>RaidClient100Channel.Read(Frame([0x38,1,0x40,128,2])));
        Reject(()=>RaidClient100Channel.Read(Frame([0x38,1,0x42,1,45])));
        Reject(()=>identity.Key(0));
    }
    private static void Reject(Action action){try{action();}catch(Exception e)when(e is InvalidDataException or System.Text.DecoderFallbackException){return;}throw new Exception("Malformed raid packet was accepted");}
    private static void Check(bool value,string name){if(!value)throw new Exception(name);}
}

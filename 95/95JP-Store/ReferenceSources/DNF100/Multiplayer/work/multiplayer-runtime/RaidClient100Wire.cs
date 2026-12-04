using System.Buffers.Binary;
using System.Text;

namespace Dnf100.Multiplayer;

// Ported request structure from ServerS5A9 b113652 RaidRequests.cs, verified
// against this 100 client's writer 318e262..318e303. The reference C664 and
// legacy DfoServer C665 are NOT this client's C656. These are logical bodies;
// only zero cipher padding up to the 16-byte maximum block is accepted.
internal static class RaidClient100Wire
{
    internal const ushort EntryCost = 650, Create = 656, Leave = 657, Start = 658, Waiting = 659, Manage = 661, Modify = 662, Information = 1353;
    internal const ushort PostCharacterInfo=1220;
    internal const ushort Rejoin=660;
    internal static (ushort Opcode,byte[] Body)[] RejoinNotice(uint key,byte type,RaidClient100Channel channel)
    {
        // Original N823 and N2034 are selected by complementary client
        // feature flags. Both send C660 with the original u32 raid key.
        var legacy=new byte[7];
        var current=new byte[15];
        BinaryPrimitives.WriteUInt32LittleEndian(legacy,key);
        BinaryPrimitives.WriteUInt32LittleEndian(current,key);
        BinaryPrimitives.WriteUInt32LittleEndian(current.AsSpan(4),type);
        current[10]=channel.Group;
        BinaryPrimitives.WriteUInt32LittleEndian(current.AsSpan(11),channel.Channel);
        return [(823,legacy),(2034,current)];
    }
    internal const ushort OpenDungeon=15, EnterDungeon=16;
    internal const ushort SetSymbolOpcode=654;
    internal const int MaxTitleBytes = 64;
    private static readonly Encoding Text = CreateEncoding();
    internal sealed record Creation(byte Type, string Title, byte Mode, byte Field3B5, byte Field3B8, byte RecruitRoles);
    internal sealed record CreationResult(bool Success, uint? Key, ushort? Error);
    internal sealed record Management(uint Operation,uint Actor,uint Argument);
    internal sealed record Modification(byte Type,string Title,byte RecruitRoles);
    internal sealed record InformationRequest(byte Mode,uint Key);
    internal sealed record SearchRequest(uint Offset,byte RecruitRoles,string Title);

    internal static SearchRequest? ParseSearch(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty&&body[0]==1){RequireLength(body,1);return null;}
        if(body.Length<17||body[0]!=0)throw new InvalidDataException("Invalid recruitment search");
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[13..]);
        if(count is <0 or >MaxTitleBytes||body[9]>7)throw new InvalidDataException("Invalid raid search filters");
        RequireLength(body,17+count);
        // The finder copies its three role checkboxes into this byte (all checked = 7).
        // Normal and hard Sirocco use the same channel and raid type.
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),body[9],Text.GetString(body.Slice(17,count)));
    }

    // CN100 writer 2d537c0..2d53826 emits a u32 symbol, u32 value and u8 operator.
    internal static (uint Symbol,uint Value)? ReadSymbolAssignment(ReadOnlySpan<byte> body)=>body.Length is 9 or 12 or 16&&
        body[8..].IndexOfAnyExcept((byte)0)<0?(BinaryPrimitives.ReadUInt32LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[4..])):null;

    internal static bool MatchesGuardianHint(ReadOnlySpan<byte> body,uint symbol)=>ReadSymbolAssignment(body)==(symbol,1u);

    // Captured from the original 2.2 Ozma guide client on channel 78. The
    // selector argument is the chosen dungeon, not the camp's world-map id.
    internal static byte[] BuildOpenNativeDungeon(uint dungeon)
    {
        if(dungeon is 0 or >int.MaxValue)throw new ArgumentOutOfRangeException(nameof(dungeon));
        var body=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(body,dungeon);return body;
    }

    internal static byte[] BuildEnterNativeGuideDungeon(uint dungeon)
    {
        var body=new byte[25];BuildOpenNativeDungeon(dungeon).CopyTo(body,0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(9),ushort.MaxValue);
        return body;
    }

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // 2d4b410's channel jump table. Limit admission to the four requested
    // raid types; the client also has separate Anton/Luke/content channels.
    internal static byte? TypeForChannel(int channel) => channel switch
    {
        45 => 2, 50 => 3, 67 => 6, 76 or 78 => 7, _ => null
    };

    internal static Creation ParseCreate(ReadOnlySpan<byte> body)
    {
        if(body.Length < 9)throw new InvalidDataException("Raid creation title header is truncated");
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
        if(count is <1 or >MaxTitleBytes)throw new InvalidDataException("Raid creation title length is invalid");
        int length=9+count;
        RequireLength(body,length);
        string title=Text.GetString(body.Slice(5,count));
        if(string.IsNullOrWhiteSpace(title)||title.Any(char.IsControl))throw new InvalidDataException("Raid creation title contains invalid text");
        var tail=body[(5+count)..];
        // Keep the two independent UI bytes; their semantics must not be
        // collapsed into the known guide/squad mode or recruitment mask.
        return new(body[0],title,tail[0],tail[1],tail[2],tail[3]);
    }

    internal static byte[] BuildCreate(Creation value)
    {
        byte[] title=Text.GetBytes(value.Title);
        if(title.Length is <1 or >MaxTitleBytes)throw new InvalidDataException("Raid creation title length is invalid");
        var body=new byte[9+title.Length];
        body[0]=value.Type;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1),title.Length);
        title.CopyTo(body,5);
        body[5+title.Length]=value.Mode;body[6+title.Length]=value.Field3B5;
        body[7+title.Length]=value.Field3B8;body[8+title.Length]=value.RecruitRoles;
        _=ParseCreate(body);return body;
    }

    // 2d536a0/4ccf9d0: C657 includes a u16 character, even for self-leave.
    // The old empty C666 is a different operation and must not be reused.
    internal static ushort ParseLeave(ReadOnlySpan<byte> body)
    {
        RequireLength(body,2);
        ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(body);
        if(actor==0)throw new InvalidDataException("Raid leave character is missing");
        return actor;
    }
    internal static byte[] BuildLeave(ushort actor)
    {
        var body=new byte[2];BinaryPrimitives.WriteUInt16LittleEndian(body,actor);
        _=ParseLeave(body);return body;
    }

    // 3198d80/318b203 assignment; 4ccdcd4 leadership transfer. All three
    // fields are u32 even though a member's on-wire identity is u16.
    internal static Management ParseManagement(ReadOnlySpan<byte> body)
    {
        RequireLength(body,12);
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body),BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),BinaryPrimitives.ReadUInt32LittleEndian(body[8..]));
    }
    internal static byte[] BuildManagement(Management value)
    {
        var body=new byte[12];BinaryPrimitives.WriteUInt32LittleEndian(body,value.Operation);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),value.Actor);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),value.Argument);return body;
    }
    // 318d13c: type, CP936 length-prefixed title, recruitment mask.
    internal static Modification ParseModification(ReadOnlySpan<byte> body)
    {
        if(body.Length<6)throw new InvalidDataException("Raid modification is truncated");
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
        if(length is <1 or >MaxTitleBytes)throw new InvalidDataException("Raid modification title length differs");
        RequireLength(body,6+length);
        string title=Text.GetString(body.Slice(5,length));
        if(string.IsNullOrWhiteSpace(title)||title.Any(char.IsControl))throw new InvalidDataException("Raid modification title is invalid");
        return new(body[0],title,body[5+length]);
    }
    internal static byte[] BuildModification(Modification value)
    {
        byte[] title=Text.GetBytes(value.Title);var body=new byte[6+title.Length];body[0]=value.Type;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1),title.Length);title.CopyTo(body,5);body[^1]=value.RecruitRoles;
        _=ParseModification(body);return body;
    }
    // 2d436ed and 2d3cd77 send mode:u8/key:u32; ACK 338aab0 dispatches
    // 0=record, 1=members, 2=both, and consumes mode/key even on failure.
    internal static InformationRequest ParseInformation(ReadOnlySpan<byte> body)
    {
        RequireLength(body,5);if(body[0]>2)throw new InvalidDataException("Raid information mode differs");
        return new(body[0],BinaryPrimitives.ReadUInt32LittleEndian(body[1..]));
    }
    internal static byte[] BuildInformation(InformationRequest value)
    {
        var body=new byte[5];body[0]=value.Mode;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),value.Key);
        _=ParseInformation(body);return body;
    }
    internal static byte ParseWaiting(ReadOnlySpan<byte> body)
    {
        // 31919ce..3191a00: two u8, mode zero and current raid type.
        RequireLength(body,2);if(body[0]!=0)throw new InvalidDataException("Unknown raid waiting mode");return body[1];
    }

    internal static bool IsEntryCostQuery(ReadOnlySpan<byte> body)=>
        // 2d53665 sends a single flag for either manual or inventory-driven refresh.
        body.Length is >=1 and <=16&&body[0]<=1&&body[1..].IndexOfAnyExcept((byte)0)<0;

    internal static byte[] MissingEntryCosts(IReadOnlyList<ushort> actors)
    {
        // C658 error 17 at 2d36e2e reads a u32 count followed by one u32 per member.
        byte[] body=new byte[7+4*actors.Count];
        body[1]=17;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3),actors.Count);
        for(int i=0;i<actors.Count;i++)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7+4*i),actors[i]);
        return body;
    }

    // ACK656 registered at 2d3023a; handler 2d35b30 receives common
    // success/error prefix, then reads exactly one u32 raid key on success.
    internal static CreationResult ParseCreateResult(ReadOnlySpan<byte> body)
    {
        if(body.Length==0)throw new InvalidDataException("Raid creation result is empty");
        if(body[0]==0){RequireLength(body,3);return new(false,null,BinaryPrimitives.ReadUInt16LittleEndian(body[1..]));}
        if(body[0]!=1)throw new InvalidDataException("Raid creation result flag is invalid");
        RequireLength(body,5);
        uint key=BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if(key==uint.MaxValue)throw new InvalidDataException("Raid creation result has the unjoined sentinel");
        return new(true,key,null);
    }

    private static void RequireLength(ReadOnlySpan<byte> body,int logical)
    {
        if(body.Length<logical||body.Length-logical>15||body[logical..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Raid packet has truncated fields or unexpected trailing bytes");
    }
}

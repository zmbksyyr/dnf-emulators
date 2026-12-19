using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalPeriodConnectionRequest(uint EventId,uint Action,uint Index,uint Value);

// C1/680 is the shared event-reward command. Event 387 uses an 8-byte query
// (event, action=1) and 16-byte click bodies (event, action=2, index, value).
// The captured clicks are sign (1,0) and cumulative one-sign claim (0x65,0x65).
public static class LocalPeriodConnectionPackets
{
    public const ushort Opcode=680;
    private const uint EventId=387;
    public static LocalPeriodConnectionRequest ReadRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (8 or 16))
            throw new ProtocolException("C1/680 event 387 body must be 8 or 16 bytes");
        uint eventId=BinaryPrimitives.ReadUInt32LittleEndian(body);
        uint action=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        if(eventId==EventId)
        {
            // An 8-byte body is the query; the 16-byte click bodies end in zero
            // block padding and must not be shortened to their 8-byte prefix.
            if(body.Length==8&&action!=1)
                throw new ProtocolException("C1/680 event 387 query must use action 1");
            if(body.Length==16&&action!=2)
                throw new ProtocolException("C1/680 event 387 click must use action 2");
        }
        return body.Length==8
            ?new(eventId,action,0,0)
            :new(eventId,action,BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(body[12..]));
    }

    // S1/680 success: 01, event id, echoed index, reward template, reward count,
    // then zero tail to the captured fixed 48-byte body.
    public static byte[] Reply(uint index,uint rewardTemplate,uint rewardCount)
    {
        var body=new byte[48];
        body[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),EventId);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),index);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),rewardTemplate);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),rewardCount);
        return body;
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalGameOptionPackets
{
    public const ushort SaveOpcode=197, NotificationOpcode=173;
    public const int DataLength=372;
    public static ImmutableArray<byte> ReadSave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=DataLength+4 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=DataLength)
            throw new ProtocolException("Invalid native game option snapshot length");
        return ImmutableArray.CreateRange(body[4..].ToArray());
    }
    public static byte[] Restore(ReadOnlySpan<byte> options)
    {
        if(options.Length!=DataLength)throw new ArgumentException("Expected native game option snapshot",nameof(options));
        // Native 173 reads the option block followed by two quick-chat blocks.
        // Their zero lengths leave the client's existing quick-chat buffers intact.
        var body=new byte[4+DataLength+8];
        BinaryPrimitives.WriteUInt32LittleEndian(body,DataLength);options.CopyTo(body.AsSpan(4));
        return body;
    }
}

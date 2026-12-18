using System.Security.Cryptography;

namespace Dnf100.Multiplayer;

// CHANNELINFO protobuf fields 7/8 are the native group/channel. Preserve
// them rather than deriving the raid key from a TCP port or channel type.
internal sealed record RaidClient100Channel(byte Group,byte Channel)
{
    internal uint Key(ushort sequence)
    {
        if(Group==0||Channel==0||sequence==0)throw new InvalidDataException("Missing raid channel identity");
        return ((uint)Group<<24)|((uint)Channel<<16)|sequence;
    }
    internal static RaidClient100Channel Read(byte[] hello)
    {
        byte[] plain=ChannelUdpHello.Decode(hello);
        try
        {
            int at=4;ulong? group=null,channel=null;
            while(at<plain.Length)
            {
                ulong tag=ChannelUdpHello.ReadVarint(plain,ref at);
                int field=checked((int)(tag>>3));
                if(field==0)throw new InvalidDataException("Invalid native channel field");
                if((tag&7)==0)
                {
                    ulong value=ChannelUdpHello.ReadVarint(plain,ref at);
                    if(field==7){if(group is not null)throw new InvalidDataException("Repeated native group");group=value;}
                    if(field==8){if(channel is not null)throw new InvalidDataException("Repeated native channel");channel=value;}
                }
                else
                {
                    if(field is 7 or 8)throw new InvalidDataException("Native channel field has the wrong type");
                    int size=(tag&7) switch{1=>8,2=>checked((int)ChannelUdpHello.ReadVarint(plain,ref at)),5=>4,_=>throw new InvalidDataException("Native channel wire type differs")};
                    if(size<0||size>plain.Length-at)throw new InvalidDataException("Truncated native channel field");
                    at+=size;
                }
            }
            if(group is not (>=1 and <=255)||channel is not (>=1 and <=255))throw new InvalidDataException("Native group/channel is absent or out of range");
            return new((byte)group.Value,(byte)channel.Value);
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
}

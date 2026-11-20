using System.Buffers.Binary;
namespace DnfServer.Protocol.S4;
// Fixed 128-bit key profile from the client: 12 rounds and 16-byte blocks.
internal sealed partial class S4Anubis
{
    private readonly uint[,] forward = new uint[13,4], reverse = new uint[13,4];
    private static int Octet(uint word,int lane)=>(int)((word>>(24-8*lane))&255);
    private static uint MixKey(uint value) => (T[5][Octet(value,0)]&0xff000000u)^(T[5][Octet(value,1)]&0xff0000u)^(T[5][Octet(value,2)]&0xff00u)^(T[5][Octet(value,3)]&255u);
    internal S4Anubis(ReadOnlySpan<byte> material)
    {
        if(material.Length!=16)throw new ArgumentException("Expected 16-byte key.");
        uint[] state=new uint[4],next=new uint[4];
        for(int i=0;i<4;i++)state[i]=BinaryPrimitives.ReadUInt32BigEndian(material.Slice(4*i,4));
        for(int round=0;round<=12;round++)
        {
            for(int lane=0;lane<4;lane++)
            {
                uint value=T[4][Octet(state[3],lane)];
                for(int i=2;i>=0;i--)value=T[4][Octet(state[i],lane)]^MixKey(value);
                forward[round,lane]=value;
            }
            if(round==12)break;
            for(int i=0;i<4;i++)
            {
                next[i]=0;
                for(int lane=0;lane<4;lane++)next[i]^=T[lane][Octet(state[(i-lane+4)%4],lane)];
            }
            uint constant=0;for(int lane=0;lane<4;lane++)constant^=T[lane][4*round+lane]&(0xff000000u>>(8*lane));
            next[0]^=constant;next.CopyTo(state,0);
        }
        for(int i=0;i<4;i++){reverse[0,i]=forward[12,i];reverse[12,i]=forward[0,i];}
        for(int r=1;r<12;r++)for(int i=0;i<4;i++)
        {
            uint value=forward[12-r,i],result=0;
            for(int lane=0;lane<4;lane++)result^=T[lane][T[4][Octet(value,lane)]&255];
            reverse[r,i]=result;
        }
    }
    internal byte[] Transform(byte[] input,bool decrypt)
    {
        if(input.Length%16!=0)throw new ArgumentException("Unaligned block data.");
        uint[,] schedule=decrypt?reverse:forward;byte[] output=new byte[input.Length];
        Span<uint> current=stackalloc uint[4],next=stackalloc uint[4];
        for(int offset=0;offset<input.Length;offset+=16)
        {
            for(int i=0;i<4;i++)current[i]=BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(offset+4*i,4))^schedule[0,i];
            for(int r=1;r<=12;r++)
            {
                for(int lane=0;lane<4;lane++)
                {
                    uint value=schedule[r,lane];
                    for(int i=0;i<4;i++){uint item=T[i][Octet(current[i],lane)];if(r==12)item&=0xff000000u>>(8*i);value^=item;}
                    next[lane]=value;
                }
                next.CopyTo(current);
            }
            for(int i=0;i<4;i++)BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset+4*i,4),current[i]);
        }
        return output;
    }
}

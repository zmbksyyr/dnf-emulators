using System.Buffers.Binary;
using System.Numerics;
namespace DnfServer.Protocol.S4;

// Native index 13: MULTI2, big-endian words and 128 elementary steps.
internal sealed class S4Multi2
{
    private readonly uint[] keys = new uint[8];
    private static uint Pi2(uint value, uint key) { unchecked { uint x=value+key, y=BitOperations.RotateLeft(x,1)+x-1; return BitOperations.RotateLeft(y,4)^y; } }
    private static uint Pi3(uint value, uint k1, uint k2) { unchecked { uint x=value+k1, y=BitOperations.RotateLeft(x,2)+x+1; uint z=(BitOperations.RotateLeft(y,8)^y)+k2, t=BitOperations.RotateLeft(z,1)-z; return BitOperations.RotateLeft(t,16)^(value|t); } }
    private static uint Pi4(uint value, uint key) { unchecked { uint x=value+key; return BitOperations.RotateLeft(x,2)+x+1; } }
    public S4Multi2(byte[] key)
    {
        var system=new uint[8];
        for(int i=0;i<8;i++) system[i]=BinaryPrimitives.ReadUInt32BigEndian(key.AsSpan(i*4));
        uint left=BinaryPrimitives.ReadUInt32BigEndian(key.AsSpan(32)), right=BinaryPrimitives.ReadUInt32BigEndian(key.AsSpan(36));
        right^=left;
        for(int group=0;group<2;group++) {
            int k=group*4;
            left^=Pi2(right,system[k]); keys[k]=left;
            right^=Pi3(left,system[k+1],system[k+2]); keys[k+1]=right;
            left^=Pi4(right,system[k+3]); keys[k+2]=left;
            right^=left; keys[k+3]=right;
        }
    }
    public byte[] Transform(byte[] input,bool decrypt)
    {
        var output=new byte[input.Length];
        for(int offset=0;offset<input.Length;offset+=8) {
            uint left=BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(offset)), right=BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(offset+4));
            for(int iteration=0;iteration<128;iteration++) {
                int step=decrypt?127-iteration:iteration, key=(step%8<4)?0:4;
                switch(step%4) {
                    case 0:right^=left;break;
                    case 1:left^=Pi2(right,keys[key]);break;
                    case 2:right^=Pi3(left,keys[key+1],keys[key+2]);break;
                    case 3:left^=Pi4(right,keys[key+3]);break;
                }
            }
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset),left);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset+4),right);
        }
        return output;
    }
}

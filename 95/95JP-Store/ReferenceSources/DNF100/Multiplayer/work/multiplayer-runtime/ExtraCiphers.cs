// Managed ports of LibTomCrypt v1.18.2 (Kasumi, original Anubis, Khazad,
// Multi2). Source, license and hashes are retained in third_party/libtomcrypt.
using System.Buffers.Binary;
using System.Numerics;

namespace Dnf100.Multiplayer;

internal interface IExtraCipher:IDisposable
{
    int BlockSize {get;}
    byte[] Transform(ReadOnlySpan<byte> input,bool encrypt);
}

internal abstract class ExtraCipher : IExtraCipher
{
    public abstract int BlockSize {get;}
    protected abstract void Block(ReadOnlySpan<byte> input,Span<byte> output,bool encrypt);
    public byte[] Transform(ReadOnlySpan<byte> input,bool encrypt)
    {
        if(input.Length%BlockSize!=0)throw new ArgumentException("Cipher block alignment differs");
        var output=new byte[input.Length];for(int n=0;n<input.Length;n+=BlockSize)Block(input.Slice(n,BlockSize),output.AsSpan(n,BlockSize),encrypt);return output;
    }
    public abstract void Dispose();
}

internal sealed class KasumiCipher : ExtraCipher
{
    public override int BlockSize=>8;
    private readonly uint[][] k=Enumerable.Range(0,8).Select(_=>new uint[8]).ToArray();
    internal KasumiCipher(ReadOnlySpan<byte> key)
    {
        if(key.Length!=16)throw new ArgumentException("Kasumi key size");
        uint[] constants=[0x0123,0x4567,0x89ab,0xcdef,0xfedc,0xba98,0x7654,0x3210];var u=new uint[8];var p=new uint[8];
        for(int n=0;n<8;n++){u[n]=BinaryPrimitives.ReadUInt16BigEndian(key.Slice(2*n));p[n]=u[n]^constants[n];}
        for(int n=0;n<8;n++){k[0][n]=Rol(u[n],1);k[1][n]=p[(n+2)&7];k[2][n]=Rol(u[(n+1)&7],5);k[3][n]=Rol(u[(n+5)&7],8);k[4][n]=Rol(u[(n+6)&7],13);k[5][n]=p[(n+4)&7];k[6][n]=p[(n+3)&7];k[7][n]=p[(n+7)&7];}
        Array.Clear(u);Array.Clear(p);
    }
    private static uint Rol(uint v,int n)=>((v<<n)|(v>>(16-n)))&65535;
    private static uint Fi(uint value,uint key)
    {
        uint nine=(value>>7)&511,seven=value&127;
        nine=CipherTables.KasumiS9[nine]^seven;seven=CipherTables.KasumiS7[seven]^(nine&127);seven^=key>>9;nine^=key&511;
        nine=CipherTables.KasumiS9[nine]^seven;seven=CipherTables.KasumiS7[seven]^(nine&127);return (seven<<9)+nine;
    }
    private uint Fo(uint v,int n){uint l=v>>16,r=v&65535;l=Fi(l^k[2][n],k[5][n])^r;r=Fi(r^k[3][n],k[6][n])^l;l=Fi(l^k[4][n],k[7][n])^r;return (r<<16)+l;}
    private uint Fl(uint v,int n){uint l=v>>16,r=v&65535;r^=Rol(l&k[0][n],1);l^=Rol(r|k[1][n],1);return (l<<16)+r;}
    protected override void Block(ReadOnlySpan<byte> input,Span<byte> output,bool encrypt)
    {
        uint l=BinaryPrimitives.ReadUInt32BigEndian(input),r=BinaryPrimitives.ReadUInt32BigEndian(input[4..]);
        if(encrypt)for(int n=0;n<8;n+=2){r^=Fo(Fl(l,n),n);l^=Fl(Fo(r,n+1),n+1);}
        else for(int n=7;n>=0;n-=2){l^=Fl(Fo(r,n),n);r^=Fo(Fl(l,n-1),n-1);}
        BinaryPrimitives.WriteUInt32BigEndian(output,l);BinaryPrimitives.WriteUInt32BigEndian(output[4..],r);
    }
    public override void Dispose(){foreach(var row in k)Array.Clear(row);}
}

internal sealed class KhazadCipher : ExtraCipher
{
    public override int BlockSize=>8;
    private static readonly ulong[][] T=[CipherTables.KhazadT0,CipherTables.KhazadT1,CipherTables.KhazadT2,CipherTables.KhazadT3,CipherTables.KhazadT4,CipherTables.KhazadT5,CipherTables.KhazadT6,CipherTables.KhazadT7];
    private readonly ulong[] enc=new ulong[9],dec=new ulong[9];
    private static ulong Mix(ulong v,bool inverseKey=false,bool last=false){ulong result=0;for(int n=0;n<8;n++){int b=(byte)(v>>(56-8*n));if(inverseKey)b=(byte)T[7][b];ulong value=T[n][b];if(last)value&=0xffUL<<(56-8*n);result^=value;}return result;}
    internal KhazadCipher(ReadOnlySpan<byte> key)
    {
        if(key.Length!=16)throw new ArgumentException("Khazad key size");ulong k2=BinaryPrimitives.ReadUInt64BigEndian(key),k1=BinaryPrimitives.ReadUInt64BigEndian(key[8..]);
        for(int n=0;n<=8;n++){enc[n]=Mix(k1)^CipherTables.Khazadc[n]^k2;k2=k1;k1=enc[n];}
        dec[0]=enc[8];dec[8]=enc[0];for(int n=1;n<8;n++)dec[n]=Mix(enc[8-n],true);
    }
    protected override void Block(ReadOnlySpan<byte> input,Span<byte> output,bool encrypt){var keys=encrypt?enc:dec;ulong v=BinaryPrimitives.ReadUInt64BigEndian(input)^keys[0];for(int n=1;n<8;n++)v=Mix(v)^keys[n];v=Mix(v,last:true)^keys[8];BinaryPrimitives.WriteUInt64BigEndian(output,v);}
    public override void Dispose(){Array.Clear(enc);Array.Clear(dec);}
}

internal sealed class AnubisCipher : ExtraCipher
{
    public override int BlockSize=>16;
    private static readonly uint[][] T=[CipherTables.AnubisT0,CipherTables.AnubisT1,CipherTables.AnubisT2,CipherTables.AnubisT3,CipherTables.AnubisT4,CipherTables.AnubisT5];
    private readonly uint[][] enc,dec;
    private readonly int rounds;
    private static uint KeyMix(uint value){uint result=0;for(int j=0;j<4;j++)result^=T[5][(byte)(value>>(24-8*j))]&(0xff000000u>>(8*j));return result;}
    internal AnubisCipher(ReadOnlySpan<byte> key)
    {
        if(key.Length<16||key.Length>40||key.Length%4!=0)throw new ArgumentException("Anubis key size");int count=key.Length/4;rounds=8+count;
        enc=Enumerable.Range(0,rounds+1).Select(_=>new uint[4]).ToArray();dec=Enumerable.Range(0,rounds+1).Select(_=>new uint[4]).ToArray();
        var k=new uint[count];var next=new uint[count];for(int n=0;n<count;n++)k[n]=BinaryPrimitives.ReadUInt32BigEndian(key.Slice(4*n));
        for(int r=0;r<=rounds;r++){
            for(int j=0;j<4;j++){uint v=T[4][(byte)(k[count-1]>>(24-8*j))];for(int n=count-2;n>=0;n--)v=T[4][(byte)(k[n]>>(24-8*j))]^KeyMix(v);enc[r][j]=v;}
            if(r==rounds)break;
            for(int n=0;n<count;n++){uint v=0;for(int j=0;j<4;j++)v^=T[j][(byte)(k[(n-j+count)%count]>>(24-8*j))];next[n]=v;}
            k[0]=next[0]^CipherTables.Anubisrc[r];for(int n=1;n<count;n++)k[n]=next[n];
        }
        enc[rounds].CopyTo(dec[0],0);enc[0].CopyTo(dec[rounds],0);
        for(int r=1;r<rounds;r++)for(int n=0;n<4;n++){uint v=enc[rounds-r][n],result=0;for(int j=0;j<4;j++)result^=T[j][T[4][(byte)(v>>(24-8*j))]&255];dec[r][n]=result;}
        Array.Clear(k);Array.Clear(next);
    }
    protected override void Block(ReadOnlySpan<byte> input,Span<byte> output,bool encrypt)
    {
        var keys=encrypt?enc:dec;Span<uint> state=stackalloc uint[4],next=stackalloc uint[4];for(int n=0;n<4;n++)state[n]=BinaryPrimitives.ReadUInt32BigEndian(input.Slice(4*n))^keys[0][n];
        for(int r=1;r<=rounds;r++){
            for(int n=0;n<4;n++){uint v=keys[r][n];for(int j=0;j<4;j++){uint value=T[j][(byte)(state[j]>>(24-8*n))];if(r==rounds)value&=0xff000000u>>(8*j);v^=value;}next[n]=v;}
            next.CopyTo(state);
        }
        for(int n=0;n<4;n++)BinaryPrimitives.WriteUInt32BigEndian(output.Slice(4*n),state[n]);
    }
    public override void Dispose(){foreach(var row in enc)Array.Clear(row);foreach(var row in dec)Array.Clear(row);}
}

internal sealed class Multi2Cipher : ExtraCipher
{
    public override int BlockSize=>8;
    private readonly uint[] keys=new uint[8];private readonly int rounds;
    internal Multi2Cipher(ReadOnlySpan<byte> key,int rounds=128)
    {
        if(key.Length!=40||rounds<=0)throw new ArgumentException("Multi2 key or rounds");this.rounds=rounds;var system=new uint[8];for(int n=0;n<8;n++)system[n]=BinaryPrimitives.ReadUInt32BigEndian(key.Slice(4*n));uint l=BinaryPrimitives.ReadUInt32BigEndian(key[32..]),r=BinaryPrimitives.ReadUInt32BigEndian(key[36..]);
        Pi(ref l,ref r,system,0,0);Pi(ref l,ref r,system,0,1);keys[0]=l;Pi(ref l,ref r,system,0,2);keys[1]=r;Pi(ref l,ref r,system,0,3);keys[2]=l;Pi(ref l,ref r,system,0,0);keys[3]=r;Pi(ref l,ref r,system,4,1);keys[4]=l;Pi(ref l,ref r,system,4,2);keys[5]=r;Pi(ref l,ref r,system,4,3);keys[6]=l;Pi(ref l,ref r,system,4,0);keys[7]=r;Array.Clear(system);
    }
    private static void Pi(ref uint l,ref uint r,uint[] k,int offset,int phase)
    {
        unchecked{uint t;switch(phase){
            case 0:r^=l;break;
            case 1:t=r+k[offset];t=BitOperations.RotateLeft(t,1)+t-1;t=BitOperations.RotateLeft(t,4)^t;l^=t;break;
            case 2:t=l+k[offset+1];t=BitOperations.RotateLeft(t,2)+t+1;t=BitOperations.RotateLeft(t,8)^t;t+=k[offset+2];t=BitOperations.RotateLeft(t,1)-t;t=BitOperations.RotateLeft(t,16)^(l|t);r^=t;break;
            case 3:t=r+k[offset+3];t=BitOperations.RotateLeft(t,2)+t+1;l^=t;break;
        }}
    }
    protected override void Block(ReadOnlySpan<byte> input,Span<byte> output,bool encrypt){uint l=BinaryPrimitives.ReadUInt32BigEndian(input),r=BinaryPrimitives.ReadUInt32BigEndian(input[4..]);if(encrypt)for(int n=0;n<rounds;n++)Pi(ref l,ref r,keys,((n/4)&1)*4,n%4);else for(int n=rounds-1;n>=0;n--)Pi(ref l,ref r,keys,((n/4)&1)*4,n%4);BinaryPrimitives.WriteUInt32BigEndian(output,l);BinaryPrimitives.WriteUInt32BigEndian(output[4..],r);}
    public override void Dispose(){Array.Clear(keys);}
}

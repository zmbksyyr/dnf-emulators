using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer;

internal readonly record struct NativeDeathContributor(ushort ActorType,ushort EntityId,ulong Amount,ushort Hits);

// The actual 100-version op39 schema. Its folded MD5 covers the business
// payload in addition to the encrypted request's outer sequence/CRC envelope.
internal sealed class NativeDeathReport
{
    private readonly byte[] business;
    internal uint Entity=>BinaryPrimitives.ReadUInt32LittleEndian(business);
    internal ushort Killer=>BinaryPrimitives.ReadUInt16LittleEndian(business.AsSpan(4));
    internal byte ContributorCount=>business[30];
    internal ImmutableArray<NativeDeathContributor> Contributors {get;}

    internal NativeDeathReport(ReadOnlySpan<byte> padded)
    {
        if(padded.Length<80||padded[30]>80)throw new InvalidDataException("Truncated or excessive native death contributors");
        int length=70+14*padded[30];int checksum=length<=400?4:0;int used=length+checksum;
        if(padded.Length!=(used+7)/8*8||padded[used..].IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native death report length or padding differs");
        if(checksum!=0&&BinaryPrimitives.ReadUInt32LittleEndian(padded[length..])!=Fold(padded[..length]))throw new InvalidDataException("Native death report folded checksum differs");
        if(padded[31+14*padded[30]+6]!=0)throw new InvalidDataException("Native death sender kind is unsupported");
        business=padded[..length].ToArray();
        if(Entity is 0 or >=ushort.MaxValue)throw new InvalidDataException("Native death actor is outside the admitted world");
        var contributors=ImmutableArray.CreateBuilder<NativeDeathContributor>(ContributorCount);
        for(int i=0;i<ContributorCount;i++)
        {
            ReadOnlySpan<byte> row=business.AsSpan(31+14*i,14);
            contributors.Add(new(BinaryPrimitives.ReadUInt16LittleEndian(row),BinaryPrimitives.ReadUInt16LittleEndian(row[2..]),
                BinaryPrimitives.ReadUInt64LittleEndian(row[4..]),BinaryPrimitives.ReadUInt16LittleEndian(row[12..])));
        }
        Contributors=contributors.MoveToImmutable();
    }

    internal byte[] ForCarrier(ushort nativeActor,ushort recipientActor,IReadOnlySet<ushort> admittedPlayers)
    {
        if(nativeActor is 0 or ushort.MaxValue||recipientActor is 0 or ushort.MaxValue||!admittedPlayers.Contains(recipientActor)||
           Killer!=ushort.MaxValue&&!admittedPlayers.Contains(Killer)||
           Contributors.Any(row=>!admittedPlayers.Contains(row.EntityId))||
           Contributors.Select(row=>row.EntityId).Distinct().Count()!=ContributorCount)
            throw new InvalidDataException("Death report member identity is not admitted");
        var mapped=business.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(mapped,nativeActor);
        if(Killer!=ushort.MaxValue)BinaryPrimitives.WriteUInt16LittleEndian(mapped.AsSpan(4),recipientActor);
        return Seal(mapped);
    }

    // Native-only diagnostic input; callers restrict it to reserved identities.
    internal static byte[] Diagnostic(ushort monster,ushort player)
    {
        var bytes=new byte[70];BinaryPrimitives.WriteUInt32LittleEndian(bytes,monster);BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),player);return Seal(bytes);
    }

    // The room owner uses the native no-player owner for an automatic removal.
    // Keep combat contribution empty. The native carrier decides drops/rewards.
    internal static byte[] BossRoomCleanup(ushort nativeActor)
    {
        var bytes=new byte[70];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,nativeActor);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),ushort.MaxValue);
        return Seal(bytes);
    }
    internal static byte[] Seal(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<70||bytes[30]>80||bytes.Length!=70+14*bytes[30])throw new InvalidDataException("Invalid native death business envelope");
        int checksum=bytes.Length<=400?4:0;var result=new byte[(bytes.Length+checksum+7)/8*8];bytes.CopyTo(result);
        if(checksum!=0)BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(bytes.Length),Fold(bytes));return result;
    }
    internal static uint Fold(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length is <1 or >400)throw new ArgumentException("Folded MD5 business envelope differs");
        Span<byte> d=stackalloc byte[16];MD5.HashData(bytes,d);
        return (uint)((d[0]^d[10]^d[8]^d[13]^0x81)|((d[1]^d[9]^d[5]^d[12]^0x78)<<8)|((d[2]^d[6]^d[4]^d[14]^0x1a)<<16)|((d[3]^d[11]^d[7]^d[15]^0xbf)<<24));
    }
}

using System;
using System.Security.Cryptography;

namespace DNF115CN.Pvf;

/// <summary>
/// Reversible AES-CBC codec for the existing Paged115 page guard regions.
/// This does NOT create a new page-key table or sk.dat, and does NOT support
/// changing the number of pages. Intended for independent same-size fixtures.
/// </summary>
public static class Pvf115PageGuardCodec
{
    public static void EncryptGuards(Span<byte> archive, ReadOnlySpan<byte> pageKeys)
    {
        Transform(archive, pageKeys, encrypt: true);
    }

    public static void DecryptGuards(Span<byte> archive, ReadOnlySpan<byte> pageKeys)
    {
        Transform(archive, pageKeys, encrypt: false);
    }

    private static void Transform(Span<byte> archive, ReadOnlySpan<byte> pageKeys, bool encrypt)
    {
        int totalPages=checked((int)(((long)archive.Length+Pvf115Container.PageSize-1)/Pvf115Container.PageSize));
        if (archive.Length < 48 || pageKeys.Length != checked(totalPages*Pvf115Container.PageKeySize))
            throw new ArgumentException("Page-key table count does not match archive length.");
        int finalPageBytes = archive.Length - (totalPages-1)*Pvf115Container.PageSize;
        if (finalPageBytes < Pvf115Container.PageGuardSize)
            throw new NotSupportedException("Final PVF page is smaller than a guard region.");
        for (int page=0;page<totalPages;page++)
        {
            int offset=checked(page*Pvf115Container.PageSize);
            int guardBytes=Math.Min(Pvf115Container.PageGuardSize,archive.Length-offset);
            // Do not silently transform a truncated final guard region.
            if (guardBytes != Pvf115Container.PageGuardSize)
                throw new NotSupportedException("Final PVF page is smaller than a guard region.");
            Span<byte> data=archive.Slice(offset,Pvf115Container.PageGuardSize);
            byte[] dataCopy=data.ToArray();
            using var aes=Aes.Create();
            aes.Key=pageKeys.Slice(page*Pvf115Container.PageKeySize,Pvf115Container.PageKeySize).ToArray();
            Span<byte> iv=stackalloc byte[16];
            iv.Clear();
            if (encrypt)
                aes.EncryptCbc(dataCopy,iv,data,PaddingMode.None);
            else
                aes.DecryptCbc(dataCopy,iv,data,PaddingMode.None);
        }
    }
}

// Channel selector crypto: date key + AES-128-ECB + zlib.
// Key = ASCII(UTC yyyyMMdd + "000006"), zero-padded to 16 bytes.
// Server -> client body: ZlibCompress(Aes128EncryptECB(ZeroPad16(plaintext), key)).
// The 37.8 client enforces the date key.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DnfServer.Protocol;

public static class ChannelCrypto
{
    public static byte[] DateKey(DateTime? utcNow = null)
    {
        DateTime now = utcNow ?? DateTime.UtcNow;
        byte[] key = new byte[16];
        Encoding.ASCII.GetBytes(now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "000006")
            .CopyTo(key, 0);
        return key;
    }

    public static byte[] EncryptPayload(byte[] plaintext, byte[] key)
    {
        byte[] padded = ZeroPad16(plaintext);
        byte[] encrypted = Aes128EncryptEcb(padded, key);
        return ZlibCompress(encrypted);
    }

    public static byte[] DecryptPayload(byte[] wire, byte[] key)
    {
        byte[] decompressed = ZlibDecompress(wire);
        return Aes128DecryptEcb(decompressed, key);
    }

    public static byte[] ZeroPad16(byte[] data)
    {
        int rem = data.Length % 16;
        if (rem == 0)
            return data;
        byte[] padded = new byte[data.Length + (16 - rem)];
        data.CopyTo(padded, 0);
        return padded;
    }

    public static byte[] Aes128EncryptEcb(byte[] data, byte[] key)
    {
        using Aes aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        using ICryptoTransform enc = aes.CreateEncryptor();
        return enc.TransformFinalBlock(data, 0, data.Length);
    }

    public static byte[] Aes128DecryptEcb(byte[] data, byte[] key)
    {
        using Aes aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        using ICryptoTransform dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(data, 0, data.Length);
    }

    public static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zs.Write(data, 0, data.Length);
        }
        return ms.ToArray();
    }

    public static byte[] ZlibDecompress(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var zs = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zs.CopyTo(output);
        return output.ToArray();
    }
}

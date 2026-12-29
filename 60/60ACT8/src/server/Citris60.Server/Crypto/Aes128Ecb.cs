using System.Security.Cryptography;

namespace Citris60.Server;

/// <summary>
/// AES-128-ECB 加解密封装（固定 16 字节密钥，无填充块级加密与零填充 EncryptPadded，对应 C++ crypto/aes.h）。
/// </summary>
public sealed class Aes128Ecb : IDisposable
{
    private Aes? _aes;

    public bool Ok { get; private set; }

    public Aes128Ecb()
    {
        _aes = Aes.Create();
        _aes.KeySize = 128;
        _aes.BlockSize = 128;
        _aes.Mode = CipherMode.ECB;
        _aes.Padding = PaddingMode.None;
        Ok = true;
    }

    public bool SetKey(ReadOnlySpan<byte> key)
    {
        if (!Ok || _aes is null || key.Length < 16) return false;
        _aes.Key = key[..16].ToArray();
        return true;
    }

    public bool Encrypt(Span<byte> data)
    {
        if (!Ok || _aes is null || data.IsEmpty || (data.Length % 16) != 0)
            return false;
        try
        {
            return _aes.TryEncryptEcb(data, data, PaddingMode.None, out int written) && written == data.Length;
        }
        catch
        {
            return false;
        }
    }

    public bool Decrypt(Span<byte> data)
    {
        if (!Ok || _aes is null || data.IsEmpty || (data.Length % 16) != 0)
            return false;
        try
        {
            return _aes.TryDecryptEcb(data, data, PaddingMode.None, out int written) && written == data.Length;
        }
        catch
        {
            return false;
        }
    }

    public static byte[] EncryptPadded(ReadOnlySpan<byte> plain, ReadOnlySpan<byte> key)
    {
        if (key.Length < 16) return [];
        using var aes = new Aes128Ecb();
        if (!aes.SetKey(key)) return [];

        int padded = plain.IsEmpty ? 16 : ((plain.Length + 15) / 16) * 16;
        byte[] output = new byte[padded];
        plain.CopyTo(output);
        return aes.Encrypt(output) ? output : [];
    }

    public void Dispose()
    {
        _aes?.Dispose();
        _aes = null;
        Ok = false;
    }
}

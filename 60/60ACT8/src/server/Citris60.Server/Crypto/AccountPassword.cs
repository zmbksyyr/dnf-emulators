using System.Security.Cryptography;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 账号口令 PBKDF2-SHA256 (600,000 轮) 哈希与校验，兼容旧版明文口令常量时间比对（对应 C++ crypto/account_password.h）。
/// </summary>
public static class AccountPassword
{
    private const string Prefix = "$citris$pbkdf2-sha256$600000$";
    // 对照原版 A12：假人账号(robot*)存的是同算法、同轮数、只是前缀不同的哈希（盐按 hex 解码）。
    private const string A12Prefix = "$a12$pbkdf2-sha256$600000$";
    private const int Iterations = 600_000;
    // 3000+ 个假人共用约 100 种哈希；缓存校验通过的 (哈希, 口令摘要)，避免成批上线时每个都跑 60 万轮。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> VerifiedCache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim ConcurrencyGate = new(
        Math.Max(4, Environment.ProcessorCount),
        Math.Max(4, Environment.ProcessorCount));

    public static bool VerifyAccountPassword(string stored, string password)
    {
        if (stored is null || password is null) return false;

        string prefix = stored.StartsWith(A12Prefix, StringComparison.Ordinal) ? A12Prefix : Prefix;
        if (!stored.StartsWith("$citris$", StringComparison.Ordinal) && prefix != A12Prefix)
        {
            byte[] a = Encoding.UTF8.GetBytes(stored);
            byte[] b = Encoding.UTF8.GetBytes(password);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        if (!stored.StartsWith(prefix, StringComparison.Ordinal) ||
            stored.Length != prefix.Length + 32 + 1 + 64 ||
            stored[prefix.Length + 32] != '$')
        {
            return false;
        }

        string cacheKey = stored + "\0" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
        if (VerifiedCache.ContainsKey(cacheKey))
            return true;

        ConcurrencyGate.Wait();

        try
        {
            byte[] salt = Convert.FromHexString(stored.AsSpan(prefix.Length, 32));
            byte[] expected = Convert.FromHexString(stored.AsSpan(prefix.Length + 33, 64));
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, Iterations, HashAlgorithmName.SHA256, 32);
            bool ok = CryptographicOperations.FixedTimeEquals(actual, expected);
            CryptographicOperations.ZeroMemory(actual);
            CryptographicOperations.ZeroMemory(expected);
            if (ok && VerifiedCache.Count < 4096)
                VerifiedCache.TryAdd(cacheKey, 0);
            return ok;
        }
        catch
        {
            return false;
        }
        finally
        {
            ConcurrencyGate.Release();
        }
    }

    public static bool HashAccountPassword(string password, out string encoded)
    {
        encoded = string.Empty;
        if (password is null) return false;
        try
        {
            Span<byte> salt = stackalloc byte[16];
            RandomNumberGenerator.Fill(salt);
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            byte[] derived = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, Iterations, HashAlgorithmName.SHA256, 32);
            encoded = string.Concat(Prefix, Convert.ToHexString(salt), "$", Convert.ToHexString(derived));
            CryptographicOperations.ZeroMemory(derived);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

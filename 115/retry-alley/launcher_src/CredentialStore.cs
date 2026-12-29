using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NativeLauncher;

/// <summary>Current-Windows-user DPAPI store; the persisted file contains ciphertext only.</summary>
public static class CredentialStore
{
    private const int UiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AradUnified.Credentials.v1");

    private sealed record StoredCredentials(int Version, string Account, string Password);

    public static string FilePath
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("DNF_LAUNCHER_CREDENTIAL_PATH");
            return Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AradUnified", "credentials.dpapi")
                : configured);
        }
    }

    public static Credentials? Load()
    {
        var path = FilePath;
        if (!File.Exists(path)) return null;
        try
        {
            var clear = Unprotect(File.ReadAllBytes(path));
            try
            {
                var stored = JsonSerializer.Deserialize<StoredCredentials>(clear);
                if (stored is null || stored.Version != 1) return null;
                var credentials = new Credentials(stored.Account, stored.Password);
                AccountClient.Validate(credentials);
                return credentials;
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static void Save(Credentials credentials)
    {
        AccountClient.Validate(credentials);
        var clear = JsonSerializer.SerializeToUtf8Bytes(new StoredCredentials(1, credentials.Account, credentials.Password));
        try
        {
            var protectedBytes = Protect(clear);
            var path = FilePath;
            var directory = Path.GetDirectoryName(path) ?? throw new IOException("凭据文件路径无效");
            Directory.CreateDirectory(directory);
            var temporary = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(protectedBytes);
                    stream.Flush(true);
                }
                File.Move(temporary, path, true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedBytes);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public static void Delete()
    {
        var path = FilePath;
        if (File.Exists(path)) File.Delete(path);
        var temporary = path + ".tmp";
        if (File.Exists(temporary)) File.Delete(temporary);
    }

    private static byte[] Protect(byte[] clear)
    {
        var input = Blob.From(clear);
        var entropy = Blob.From(Entropy);
        try
        {
            if (!CryptProtectData(ref input.Value, "Arad launcher credentials", ref entropy.Value,
                    IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output))
                throw new CryptographicException(Marshal.GetLastWin32Error());
            return CopyAndFree(output);
        }
        finally { input.Dispose(); entropy.Dispose(); }
    }

    private static byte[] Unprotect(byte[] protectedBytes)
    {
        var input = Blob.From(protectedBytes);
        var entropy = Blob.From(Entropy);
        try
        {
            if (!CryptUnprotectData(ref input.Value, IntPtr.Zero, ref entropy.Value,
                    IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output))
                throw new CryptographicException(Marshal.GetLastWin32Error());
            return CopyAndFree(output);
        }
        finally { input.Dispose(); entropy.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Length; public IntPtr Data; }

    private static byte[] CopyAndFree(DataBlob output)
    {
        try
        {
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
            return result;
        }
        finally { if (output.Data != IntPtr.Zero) LocalFree(output.Data); }
    }

    private sealed class Blob : IDisposable
    {
        public DataBlob Value;
        private Blob(byte[] bytes)
        {
            Value.Length = bytes.Length;
            Value.Data = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, Value.Data, bytes.Length);
        }
        public static Blob From(byte[] bytes) => new(bytes);
        public byte[] ToArrayAndFree()
        {
            var result = new byte[Value.Length];
            Marshal.Copy(Value.Data, result, 0, result.Length);
            Marshal.Copy(new byte[Value.Length], 0, Value.Data, Value.Length);
            LocalFree(Value.Data);
            Value.Data = IntPtr.Zero;
            return result;
        }
        public void Dispose()
        {
            if (Value.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[Value.Length], 0, Value.Data, Value.Length);
                Marshal.FreeHGlobal(Value.Data);
                Value.Data = IntPtr.Zero;
            }
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

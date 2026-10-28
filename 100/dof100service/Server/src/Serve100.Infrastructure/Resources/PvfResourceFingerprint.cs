using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Cheap identities used by the PVF watcher and the on-disk index cache.
/// They deliberately sample fixed-size windows instead of hashing the whole
/// archive on every 250ms watcher tick.  The complete directory identity is
/// still calculated by <see cref="NativePvf100.PvfArchive"/> when an archive
/// is opened.
/// </summary>
internal static class PvfResourceFingerprint
{
    private const int WindowBytes = 32 * 1024;
    private const int WindowCount = 16;

    internal static string SampleFile(string path)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists || info.Length <= 0) throw new FileNotFoundException("PVF resource not found", path);

        using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            WindowBytes, FileOptions.RandomAccess);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, info.Length);
        Append(hash, info.LastWriteTimeUtc.Ticks);
        var offsets = new HashSet<long>();
        for (var i = 0; i < WindowCount; i++)
        {
            var offset = info.Length <= WindowBytes
                ? 0
                : Math.Min(info.Length - WindowBytes, checked((long)((double)(info.Length - WindowBytes) * i / (WindowCount - 1))));
            if (!offsets.Add(offset)) continue;
            stream.Position = offset;
            var length = checked((int)Math.Min(WindowBytes, info.Length - offset));
            var bytes = new byte[length];
            ReadExactly(stream, bytes);
            Append(hash, offset);
            Append(hash, length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static void Append(IncrementalHash hash, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0) throw new EndOfStreamException("PVF fingerprint sample ended early");
            total += read;
        }
    }
}

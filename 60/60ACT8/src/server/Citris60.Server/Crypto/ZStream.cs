using System.IO.Compression;

namespace Citris60.Server;

/// <summary>
/// 标准 Zlib (RFC 1950) 压缩与解压封装（对应 C++ crypto/zstream.h）。
/// </summary>
public static class ZStream
{
    public static byte[] Deflate(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return [];
        try
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                zlib.Write(data);
            }
            return output.ToArray();
        }
        catch
        {
            return [];
        }
    }

    public static byte[] Inflate(ReadOnlySpan<byte> data, int maxOutput = 8 * 1024 * 1024)
    {
        if (data.IsEmpty) return [];
        try
        {
            using var input = new MemoryStream(data.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] chunk = new byte[8192];
            int total = 0;
            int read;
            while ((read = zlib.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > maxOutput)
                    return [];
                output.Write(chunk, 0, read);
            }
            return output.ToArray();
        }
        catch
        {
            return [];
        }
    }
}

using System;
using System.IO;
using System.IO.Compression;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// Pure .NET 3.5 RFC-1950 zlib, GZip, and CRC32 helpers.
    /// </summary>
    public static class ZlibHelper
    {
        private const uint AdlerMod = 65521;
        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }
                table[i] = c;
            }
            return table;
        }

        public static uint ComputeCrc32(byte[] data, int offset = 0, int count = -1)
        {
            if (data == null) return 0;
            if (count < 0) count = data.Length - offset;
            uint crc = 0xFFFFFFFFu;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }

        public static uint ComputeAdler32(byte[] data, int offset, int length)
        {
            uint s1 = 1;
            uint s2 = 0;
            int end = offset + length;
            for (int i = offset; i < end; i++)
            {
                s1 = (s1 + data[i]) % AdlerMod;
                s2 = (s2 + s1) % AdlerMod;
            }
            return (s2 << 16) | s1;
        }

        public static byte[] Compress(byte[] rawData)
        {
            if (rawData == null) return new byte[0];

            using (var output = new MemoryStream())
            {
                output.WriteByte(0x78);
                output.WriteByte(0x9C);

                using (var deflate = new DeflateStream(output, CompressionMode.Compress, true))
                {
                    deflate.Write(rawData, 0, rawData.Length);
                }

                uint adler = ComputeAdler32(rawData, 0, rawData.Length);
                output.WriteByte((byte)((adler >> 24) & 0xFF));
                output.WriteByte((byte)((adler >> 16) & 0xFF));
                output.WriteByte((byte)((adler >> 8) & 0xFF));
                output.WriteByte((byte)(adler & 0xFF));
                return output.ToArray();
            }
        }

        public static byte[] Decompress(byte[] zlibData)
        {
            if (zlibData == null || zlibData.Length < 2) return new byte[0];

            int startOffset = 2;
            byte cmf = zlibData[0];
            byte flg = zlibData[1];
            if ((cmf & 0x0F) == 8 && (((cmf << 8) + flg) % 31) == 0)
            {
                if ((flg & 0x20) != 0 && zlibData.Length >= 6)
                {
                    startOffset = 6;
                }
            }
            else
            {
                startOffset = 0;
            }

            int payloadLen = zlibData.Length - startOffset;
            if (payloadLen <= 0) return new byte[0];

            using (var input = new MemoryStream(zlibData, startOffset, payloadLen))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        }

        public static byte[] GzipCompress(byte[] rawData)
        {
            if (rawData == null) return new byte[0];
            using (var output = new MemoryStream())
            {
                using (var gz = new GZipStream(output, CompressionMode.Compress, true))
                {
                    gz.Write(rawData, 0, rawData.Length);
                }
                return output.ToArray();
            }
        }

        public static byte[] GzipDecompress(byte[] gzData)
        {
            if (gzData == null || gzData.Length == 0) return new byte[0];
            using (var input = new MemoryStream(gzData))
            using (var gz = new GZipStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                byte[] buffer = new byte[16384];
                int read;
                while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        }
    }
}

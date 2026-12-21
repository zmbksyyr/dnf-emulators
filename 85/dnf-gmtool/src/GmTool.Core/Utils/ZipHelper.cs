using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// Pure .NET 3.5 standard single/multi-entry ZIP reader & writer (stored or deflate)
    /// using System.IO.Compression.DeflateStream + CRC32.
    /// </summary>
    public static class ZipHelper
    {
        public static void CreateSingleFileZip(string zipPath, string entryName, byte[] rawContent)
        {
            string dir = Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            byte[] nameBytes = Encoding.UTF8.GetBytes(entryName.Replace('\\', '/'));
            uint crc = ZlibHelper.ComputeCrc32(rawContent);
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionMode.Compress, true))
                {
                    ds.Write(rawContent, 0, rawContent.Length);
                }
                compressed = ms.ToArray();
            }

            ushort method = 8; // Deflate
            byte[] data = compressed;
            if (compressed.Length >= rawContent.Length)
            {
                method = 0; // Store
                data = rawContent;
            }

            DateTime now = DateTime.Now;
            ushort dosTime = (ushort)(((now.Hour & 0x1F) << 11) | ((now.Minute & 0x3F) << 5) | ((now.Second >> 1) & 0x1F));
            ushort dosDate = (ushort)((((Math.Max(1980, now.Year) - 1980) & 0x7F) << 9) | ((now.Month & 0x0F) << 5) | (now.Day & 0x1F));

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                // Local file header
                bw.Write(0x04034B50u);
                bw.Write((ushort)20);
                bw.Write((ushort)0x0800); // UTF-8 flag
                bw.Write(method);
                bw.Write(dosTime);
                bw.Write(dosDate);
                bw.Write(crc);
                bw.Write((uint)data.Length);
                bw.Write((uint)rawContent.Length);
                bw.Write((ushort)nameBytes.Length);
                bw.Write((ushort)0);
                bw.Write(nameBytes);
                bw.Write(data);

                long cdOffset = fs.Position;

                // Central directory header
                bw.Write(0x02014B50u);
                bw.Write((ushort)20);
                bw.Write((ushort)20);
                bw.Write((ushort)0x0800);
                bw.Write(method);
                bw.Write(dosTime);
                bw.Write(dosDate);
                bw.Write(crc);
                bw.Write((uint)data.Length);
                bw.Write((uint)rawContent.Length);
                bw.Write((ushort)nameBytes.Length);
                bw.Write((ushort)0);
                bw.Write((ushort)0);
                bw.Write((ushort)0);
                bw.Write((ushort)0);
                bw.Write(0u);
                bw.Write(0u);
                bw.Write(nameBytes);

                long cdSize = fs.Position - cdOffset;

                // End of central directory
                bw.Write(0x06054B50u);
                bw.Write((ushort)0);
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)1);
                bw.Write((uint)cdSize);
                bw.Write((uint)cdOffset);
                bw.Write((ushort)0);
            }
        }

        public static byte[] ReadFirstMatchingEntry(string zipPath, string suffix)
        {
            byte[] fileBytes = File.ReadAllBytes(zipPath);
            int eocd = FindEocd(fileBytes);
            if (eocd < 0)
            {
                // Fallback: walk local file headers from start
                return ReadViaLocalHeaders(fileBytes, suffix);
            }

            uint cdOffset = BitConverter.ToUInt32(fileBytes, eocd + 16);
            ushort entries = BitConverter.ToUInt16(fileBytes, eocd + 10);
            int pos = (int)cdOffset;
            for (int i = 0; i < entries && pos + 46 <= fileBytes.Length; i++)
            {
                uint sig = BitConverter.ToUInt32(fileBytes, pos);
                if (sig != 0x02014B50u) break;
                ushort flags = BitConverter.ToUInt16(fileBytes, pos + 8);
                ushort method = BitConverter.ToUInt16(fileBytes, pos + 10);
                uint compSize = BitConverter.ToUInt32(fileBytes, pos + 20);
                ushort nameLen = BitConverter.ToUInt16(fileBytes, pos + 28);
                ushort extraLen = BitConverter.ToUInt16(fileBytes, pos + 30);
                ushort commentLen = BitConverter.ToUInt16(fileBytes, pos + 32);
                uint localOffset = BitConverter.ToUInt32(fileBytes, pos + 42);
                Encoding enc = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.GetEncoding(936);
                string name = enc.GetString(fileBytes, pos + 46, nameLen);
                pos += 46 + nameLen + extraLen + commentLen;

                if (string.IsNullOrEmpty(suffix) || name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return ExtractAtLocalHeader(fileBytes, (int)localOffset, method, (int)compSize);
                }
            }
            throw new InvalidDataException("ZIP 压缩包内未找到匹配文件: " + suffix);
        }

        private static int FindEocd(byte[] buf)
        {
            int min = Math.Max(0, buf.Length - 65557);
            for (int i = buf.Length - 22; i >= min; i--)
            {
                if (buf[i] == 0x50 && buf[i + 1] == 0x4B && buf[i + 2] == 0x05 && buf[i + 3] == 0x06)
                {
                    return i;
                }
            }
            return -1;
        }

        private static byte[] ReadViaLocalHeaders(byte[] fileBytes, string suffix)
        {
            int pos = 0;
            while (pos + 30 <= fileBytes.Length)
            {
                uint sig = BitConverter.ToUInt32(fileBytes, pos);
                if (sig != 0x04034B50u) break;
                ushort flags = BitConverter.ToUInt16(fileBytes, pos + 6);
                ushort method = BitConverter.ToUInt16(fileBytes, pos + 8);
                int compSize = (int)BitConverter.ToUInt32(fileBytes, pos + 18);
                int nameLen = BitConverter.ToUInt16(fileBytes, pos + 26);
                int extraLen = BitConverter.ToUInt16(fileBytes, pos + 28);
                Encoding enc = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.GetEncoding(936);
                string name = enc.GetString(fileBytes, pos + 30, nameLen);
                int dataStart = pos + 30 + nameLen + extraLen;
                if (string.IsNullOrEmpty(suffix) || name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return DecompressEntry(fileBytes, dataStart, compSize, method);
                }
                pos = dataStart + compSize;
            }
            throw new InvalidDataException("ZIP 压缩包内未找到文件: " + suffix);
        }

        private static byte[] ExtractAtLocalHeader(byte[] fileBytes, int localOffset, ushort method, int compSize)
        {
            if (localOffset + 30 > fileBytes.Length || BitConverter.ToUInt32(fileBytes, localOffset) != 0x04034B50u)
            {
                throw new InvalidDataException("无效的 ZIP 文件头");
            }
            int nameLen = BitConverter.ToUInt16(fileBytes, localOffset + 26);
            int extraLen = BitConverter.ToUInt16(fileBytes, localOffset + 28);
            int dataStart = localOffset + 30 + nameLen + extraLen;
            int localComp = (int)BitConverter.ToUInt32(fileBytes, localOffset + 18);
            int size = compSize > 0 ? compSize : localComp;
            return DecompressEntry(fileBytes, dataStart, size, method);
        }

        private static byte[] DecompressEntry(byte[] buf, int offset, int size, ushort method)
        {
            if (offset + size > buf.Length) size = buf.Length - offset;
            if (method == 0)
            {
                byte[] copy = new byte[size];
                Buffer.BlockCopy(buf, offset, copy, 0, size);
                return copy;
            }
            if (method == 8)
            {
                using (var ms = new MemoryStream(buf, offset, size))
                using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                using (var outMs = new MemoryStream())
                {
                    byte[] tmp = new byte[8192];
                    int r;
                    while ((r = ds.Read(tmp, 0, tmp.Length)) > 0) outMs.Write(tmp, 0, r);
                    return outMs.ToArray();
                }
            }
            throw new NotSupportedException("不支持的 ZIP 压缩方式: " + method);
        }
    }
}

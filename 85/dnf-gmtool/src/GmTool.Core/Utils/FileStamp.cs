using System;
using System.IO;
using System.Text;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// 文件快速指纹（大小 + 修改时间）与 64 位 FNV 哈希。
    /// 用途：PVF / NPK 判断「文件变没变」时先比这个，不用每次把几百 MB 读一遍算 MD5。
    /// </summary>
    public static class FileStamp
    {
        /// <summary>文件大小 + 最后修改时间（UTC ticks）；文件不存在返回 false。</summary>
        public static bool TryGet(string path, out long size, out long mtimeTicks)
        {
            size = 0;
            mtimeTicks = 0;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return false;
                size = fi.Length;
                mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public const ulong FnvOffset = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        public static ulong Fnv(ulong h, string s)
        {
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    h ^= s[i];
                    h *= FnvPrime;
                }
            }
            // 分隔符，避免 "ab"+"c" 与 "a"+"bc" 撞
            h ^= 0xFFFF;
            h *= FnvPrime;
            return h;
        }

        public static ulong Fnv(ulong h, long v)
        {
            for (int i = 0; i < 8; i++)
            {
                h ^= (byte)(v >> (i * 8));
                h *= FnvPrime;
            }
            return h;
        }

        /// <summary>文件完整 MD5（小写 hex）。</summary>
        public static string Md5Hex(string path)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            {
                byte[] hash = md5.ComputeHash(fs);
                var sb = new StringBuilder(32);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}

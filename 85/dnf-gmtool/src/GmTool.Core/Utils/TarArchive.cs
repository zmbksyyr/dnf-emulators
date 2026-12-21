using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// 最小 tar 打包 / 解包（.NET 3.5 没有自带）。服务器页「压缩上传 / 打包下载」用：
    /// 本地打成 tar(.gz) 一次传完再在 Linux 上 tar -x，比逐个文件走 SFTP 快很多（小文件多时尤其明显）。
    /// 文件名用 UTF-8；超过 100 字节的路径用 GNU 长名（'L' 记录），Linux 的 GNU tar / busybox tar 都认。
    /// </summary>
    public static class TarArchive
    {
        public sealed class Entry
        {
            public string LocalPath;   // 本地文件（目录为 null）
            public string Name;        // 包内路径，用 / 分隔
            public bool IsDir;
            public long Size;
            public DateTime MTimeUtc;
        }

        /// <summary>收集要打包的条目。sources 可以是文件或目录；目录会整棵放进去（包内以目录名开头）。</summary>
        public static List<Entry> Collect(IEnumerable<string> sources)
        {
            var list = new List<Entry>();
            foreach (string src in sources)
            {
                if (string.IsNullOrEmpty(src)) continue;
                string full = Path.GetFullPath(src).TrimEnd('\\', '/');
                if (Directory.Exists(full)) AddDir(list, full, Path.GetFileName(full));
                else if (File.Exists(full)) AddFile(list, full, Path.GetFileName(full));
            }
            return list;
        }

        private static void AddFile(List<Entry> list, string path, string name)
        {
            var fi = new FileInfo(path);
            list.Add(new Entry { LocalPath = path, Name = name, Size = fi.Length, MTimeUtc = fi.LastWriteTimeUtc });
        }

        private static void AddDir(List<Entry> list, string dir, string name)
        {
            list.Add(new Entry { Name = name, IsDir = true, MTimeUtc = Directory.GetLastWriteTimeUtc(dir) });
            foreach (string f in Directory.GetFiles(dir)) AddFile(list, f, name + "/" + Path.GetFileName(f));
            foreach (string d in Directory.GetDirectories(dir)) AddDir(list, d, name + "/" + Path.GetFileName(d));
        }

        public static long TotalSize(List<Entry> entries)
        {
            long n = 0;
            foreach (var e in entries) n += e.Size;
            return n;
        }

        /// <summary>
        /// 抽样判断值不值得 gzip：取最大的几个文件头部压一下，压缩后还剩 90% 以上就不压（PVF/NPK/zip 这类压不动，
        /// .NET 3.5 的 GZipStream 还可能越压越大）。
        /// </summary>
        public static bool WorthCompressing(List<Entry> entries)
        {
            var files = new List<Entry>();
            foreach (var e in entries) if (!e.IsDir && e.Size > 0) files.Add(e);
            if (files.Count == 0) return false;
            files.Sort((a, b) => b.Size.CompareTo(a.Size));
            long raw = 0, packed = 0;
            byte[] buf = new byte[256 * 1024];
            for (int i = 0; i < files.Count && i < 4; i++)
            {
                int n;
                try
                {
                    using (var fs = File.OpenRead(files[i].LocalPath)) n = ReadFull(fs, buf, buf.Length);
                }
                catch { continue; }
                if (n <= 0) continue;
                using (var ms = new MemoryStream())
                {
                    using (var gz = new GZipStream(ms, CompressionMode.Compress, true)) gz.Write(buf, 0, n);
                    raw += n;
                    packed += ms.Length;
                }
            }
            // 小文件很多时 tar 头本身就很好压，按条目数给一点加成
            if (raw == 0) return files.Count > 20;
            return packed < raw * 0.9;
        }

        private static int ReadFull(Stream s, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        /// <summary>写 tar（gzip=true 时外面套一层 gzip）。progress(已读源文件字节)；cancel() 返回 true 时抛 OperationCanceledException。</summary>
        public static void Write(Stream output, List<Entry> entries, bool gzip, Action<long> progress, Func<bool> cancel)
        {
            Stream outer = gzip ? (Stream)new GZipStream(output, CompressionMode.Compress, true) : output;
            try
            {
                var bs = new BufferedStream(outer, 256 * 1024);
                byte[] buf = new byte[256 * 1024];
                long done = 0;
                foreach (var e in entries)
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    string name = e.IsDir ? e.Name.TrimEnd('/') + "/" : e.Name;
                    long size = e.IsDir ? 0 : e.Size;
                    WriteHeader(bs, name, size, e.MTimeUtc, e.IsDir ? '5' : '0');
                    if (e.IsDir) continue;
                    long left = size;
                    using (var fs = new FileStream(e.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        while (left > 0)
                        {
                            if (cancel != null && cancel()) throw new OperationCanceledException();
                            int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (n <= 0) break;
                            bs.Write(buf, 0, n);
                            left -= n;
                            done += n;
                            if (progress != null) progress(done);
                        }
                    }
                    // 文件打包途中被改小了：补零，保证块对齐（大小以头里写的为准）
                    while (left > 0)
                    {
                        int n = (int)Math.Min(buf.Length, left);
                        Array.Clear(buf, 0, n);
                        bs.Write(buf, 0, n);
                        left -= n;
                    }
                    Pad(bs, size);
                }
                bs.Write(new byte[1024], 0, 1024); // 结尾两个空块
                bs.Flush();
            }
            finally
            {
                if (gzip) outer.Dispose();
            }
        }

        private static void Pad(Stream s, long size)
        {
            int rem = (int)(size % 512);
            if (rem != 0) s.Write(new byte[512 - rem], 0, 512 - rem);
        }

        private static void WriteHeader(Stream s, string name, long size, DateTime mtimeUtc, char type)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            if (nameBytes.Length > 100)
            {
                // GNU 长名：先写一个 ././@LongLink 记录，内容是完整路径
                byte[] longName = new byte[nameBytes.Length + 1];
                Buffer.BlockCopy(nameBytes, 0, longName, 0, nameBytes.Length);
                WriteRawHeader(s, Encoding.ASCII.GetBytes("././@LongLink"), longName.Length, DateTime.MinValue, 'L');
                s.Write(longName, 0, longName.Length);
                Pad(s, longName.Length);
                byte[] cut = new byte[100];
                Buffer.BlockCopy(nameBytes, 0, cut, 0, 100);
                nameBytes = cut;
            }
            WriteRawHeader(s, nameBytes, size, mtimeUtc, type);
        }

        private static void WriteRawHeader(Stream s, byte[] name, long size, DateTime mtimeUtc, char type)
        {
            byte[] h = new byte[512];
            Buffer.BlockCopy(name, 0, h, 0, Math.Min(100, name.Length));
            Octal(h, 100, 8, type == '5' ? 493 : 420);       // 0755 / 0644
            Octal(h, 108, 8, 0);                               // uid
            Octal(h, 116, 8, 0);                               // gid
            if (size > 077777777777L) BinarySize(h, 124, size); // 超过 8GB 用 base-256
            else Octal(h, 124, 12, size);
            long unix = mtimeUtc <= new DateTime(1970, 1, 1) ? 0 : (long)(mtimeUtc - new DateTime(1970, 1, 1)).TotalSeconds;
            Octal(h, 136, 12, unix);
            for (int i = 148; i < 156; i++) h[i] = (byte)' ';
            h[156] = (byte)type;
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("ustar  \0"), 0, h, 257, 8); // GNU 格式魔数
            long sum = 0;
            for (int i = 0; i < 512; i++) sum += h[i];
            Octal(h, 148, 7, sum);
            h[155] = (byte)' ';
            s.Write(h, 0, 512);
        }

        private static void Octal(byte[] h, int off, int len, long value)
        {
            string o = Convert.ToString(value, 8).PadLeft(len - 1, '0');
            byte[] b = Encoding.ASCII.GetBytes(o);
            Buffer.BlockCopy(b, 0, h, off, len - 1);
            h[off + len - 1] = 0;
        }

        private static void BinarySize(byte[] h, int off, long value)
        {
            h[off] = 0x80;
            for (int i = 11; i >= 4; i--) { h[off + i] = (byte)(value & 0xFF); value >>= 8; }
        }

        /// <summary>解包到 destDir（gzip 自动按魔数识别）。返回解出的文件数。防 ../ 越界。</summary>
        public static int Extract(Stream input, string destDir, Action<long> progress, Func<bool> cancel)
        {
            var bin = new BufferedStream(input, 64 * 1024);
            int b1 = bin.ReadByte(), b2 = bin.ReadByte();
            bin.Seek(0, SeekOrigin.Begin);
            Stream src = (b1 == 0x1f && b2 == 0x8b) ? (Stream)new GZipStream(bin, CompressionMode.Decompress, true) : bin;
            string root = Path.GetFullPath(destDir);
            Directory.CreateDirectory(root);
            int count = 0;
            long done = 0;
            byte[] h = new byte[512];
            byte[] buf = new byte[256 * 1024];
            string pendingLong = null;
            while (true)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                if (ReadFull(src, h, 512) < 512) break;
                bool empty = true;
                for (int i = 0; i < 512; i++) if (h[i] != 0) { empty = false; break; }
                if (empty) break;
                char type = (char)h[156];
                long size = ParseSize(h, 124);
                string name;
                if (pendingLong != null) { name = pendingLong; pendingLong = null; }
                else
                {
                    name = CString(h, 0, 100);
                    string prefix = CString(h, 345, 155);
                    if (prefix.Length > 0 && h[257] == 'u' && h[262] == 0) name = prefix + "/" + name; // POSIX ustar 前缀
                }
                if (type == 'L')
                {
                    byte[] ln = new byte[size];
                    ReadFull(src, ln, (int)size);
                    Skip(src, Padding(size));
                    pendingLong = Encoding.UTF8.GetString(ln).TrimEnd('\0');
                    continue;
                }
                string rel = name.Replace('\\', '/').TrimStart('/');
                string target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                bool inside = target.StartsWith(root, StringComparison.OrdinalIgnoreCase);
                if (type == '5')
                {
                    if (inside) Directory.CreateDirectory(target);
                }
                else if ((type == '0' || type == '\0' || type == '7') && inside)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var fs = new FileStream(target, FileMode.Create, FileAccess.Write))
                    {
                        long left = size;
                        while (left > 0)
                        {
                            if (cancel != null && cancel()) throw new OperationCanceledException();
                            int n = src.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (n <= 0) throw new EndOfStreamException("tar 包不完整");
                            fs.Write(buf, 0, n);
                            left -= n;
                            done += n;
                            if (progress != null) progress(done);
                        }
                    }
                    long unix = ParseOctal(h, 136, 12);
                    if (unix > 0) try { File.SetLastWriteTimeUtc(target, new DateTime(1970, 1, 1).AddSeconds(unix)); } catch { }
                    Skip(src, Padding(size));
                    count++;
                    continue;
                }
                // 其它类型（软链接、设备、pax 扩展头等）跳过内容
                Skip(src, size + Padding(size));
            }
            return count;
        }

        private static long Padding(long size)
        {
            int rem = (int)(size % 512);
            return rem == 0 ? 0 : 512 - rem;
        }

        private static void Skip(Stream s, long n)
        {
            byte[] tmp = new byte[8192];
            while (n > 0)
            {
                int r = s.Read(tmp, 0, (int)Math.Min(tmp.Length, n));
                if (r <= 0) break;
                n -= r;
            }
        }

        private static string CString(byte[] h, int off, int len)
        {
            int end = off;
            while (end < off + len && h[end] != 0) end++;
            return Encoding.UTF8.GetString(h, off, end - off);
        }

        private static long ParseSize(byte[] h, int off)
        {
            if ((h[off] & 0x80) != 0)
            {
                long v = 0;
                for (int i = 1; i < 12; i++) v = (v << 8) | h[off + i];
                return v;
            }
            return ParseOctal(h, off, 12);
        }

        private static long ParseOctal(byte[] h, int off, int len)
        {
            long v = 0;
            for (int i = off; i < off + len; i++)
            {
                byte c = h[i];
                if (c == 0 || c == (byte)' ') { if (v > 0) break; else continue; }
                if (c < (byte)'0' || c > (byte)'7') break;
                v = v * 8 + (c - '0');
            }
            return v;
        }
    }
}

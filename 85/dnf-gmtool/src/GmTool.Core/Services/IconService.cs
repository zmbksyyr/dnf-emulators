using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using GmTool.Core.Models;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class IconService
    {
        private readonly ConfigService _config;
        private readonly PvfService _pvf;
        private readonly object _lock = new object();

        // File-name XOR key from Neople NPK specification (256 bytes, index 255 = 0)
        private static readonly byte[] FilenameKey = BuildFilenameKey();

        private string _packsPath = "";
        private int _npkCount;
        private bool _ready;
        private string _message = "未设置贴图目录";

        // imgPathLower -> entry in NPK
        private readonly Dictionary<string, NpkImgEntry> _index =
            new Dictionary<string, NpkImgEntry>(StringComparer.OrdinalIgnoreCase);

        // short filename fallback ("icon/sword.img" etc.) -> full key
        private readonly Dictionary<string, string> _tailIndex =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<int, string> _memoryDataUriCache = new Dictionary<int, string>();
        private string _memoryPvfMd5 = "";

        // NPK 文件 → 修改时间（图标磁盘缓存比它旧就重新解码）
        private readonly Dictionary<string, long> _npkMtime = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _indexing;

        private sealed class NpkImgEntry
        {
            public string NpkPath;
            public uint Offset;
            public uint Size;
        }

        private sealed class ImgFrameHeader
        {
            public int Format;      // 14=1555, 15=4444, 16=8888, 17=LINK, 18=DXT1, 19=DXT3, 20=DXT5
            public int Compress;    // 5=raw, 6=zlib, 7=DDS_ZLIB
            public int Width;
            public int Height;
            public int DataSize;
            public int KeyX;
            public int KeyY;
            public int MaxW;
            public int MaxH;
            public int LinkIndex;
            public int DdsIndex;
            public int DdsLeft;
            public int DdsTop;
            public int DdsRight;
            public int DdsBottom;
            public long DataOffset;
        }

        private sealed class DdsTexture
        {
            public int DdsCodec; // 1=DXT1, 3=DXT3, 5=DXT5
            public int Width;
            public int Height;
            public byte[] CompressedData;
        }

        public IconService(ConfigService config, PvfService pvf)
        {
            _config = config;
            _pvf = pvf;

            // 建索引改由 GmApiDispatcher 启动后放后台做（StartIndexInBackground），不卡启动
        }

        /// <summary>后台建索引（启动时 / 登录器换了客户端目录时）。正在建时返回 false。</summary>
        public bool StartIndexInBackground(string path, bool saveConfig)
        {
            if (StringHelper.IsNullOrWhiteSpace(path)) return false;
            lock (_lock)
            {
                if (_indexing) return false;
                _indexing = true;
                _message = "正在建立贴图索引…";
            }
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { SetImagePacksPath(path, saveConfig); }
                catch (Exception ex) { lock (_lock) _message = "贴图索引失败：" + ex.Message; }
                finally { _indexing = false; }
            });
            return true;
        }

        private static byte[] BuildFilenameKey()
        {
            const string prefix = "puchikon@neople dungeon and fighter DNF";
            byte[] key = new byte[256];
            byte[] p = Encoding.ASCII.GetBytes(prefix);
            Array.Copy(p, key, Math.Min(p.Length, 255));
            byte[] dnf = new byte[] { (byte)'D', (byte)'N', (byte)'F' };
            for (int i = p.Length; i < 255; i++)
                key[i] = dnf[(i - p.Length) % 3];
            key[255] = 0;
            return key;
        }

        public bool IsReady { get { lock (_lock) return _ready; } }
        public string ImagePacksPath { get { lock (_lock) return _packsPath; } }

        public Dictionary<string, object> GetStatus()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    { "path", _packsPath ?? "" },
                    { "ready", _ready },
                    { "npk_count", _npkCount },
                    { "img_count", _index.Count },
                    { "message", _message ?? "" },
                    { "indexing", _indexing },
                };
            }
        }

        public Dictionary<string, object> SetImagePacksPath(string path, bool saveConfig = true)
        {
            string resolved = ResolvePacksDirectory(path);
            if (string.IsNullOrEmpty(resolved) || !Directory.Exists(resolved))
            {
                lock (_lock)
                {
                    _packsPath = path ?? "";
                    _ready = false;
                    _npkCount = 0;
                    _index.Clear();
                    _tailIndex.Clear();
                    _message = "目录不存在或未找到 ImagePacks2";
                }
                return GetStatus();
            }

            string[] npks = Directory.GetFiles(resolved, "*.npk", SearchOption.TopDirectoryOnly);
            if (npks.Length == 0)
                npks = Directory.GetFiles(resolved, "*.NPK", SearchOption.TopDirectoryOnly);

            var newIndex = new Dictionary<string, NpkImgEntry>(StringComparer.OrdinalIgnoreCase);
            var newTail = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var newMtime = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            // 增量：上次的索引按「文件名 + 大小 + 修改时间」对得上就直接用，只重扫有变化的 NPK
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var cached = NpkIndexCache.Load(NpkIndexCachePath, resolved);
            var fresh = new NpkIndexCache { Dir = resolved };
            int rescanned = 0;
            foreach (string npk in npks)
            {
                long size, mtime;
                if (!FileStamp.TryGet(npk, out size, out mtime)) continue;
                string fn = Path.GetFileName(npk);
                NpkIndexCache.FileRec rec;
                if (cached == null || !cached.Files.TryGetValue(fn, out rec) || rec.Size != size || rec.Mtime != mtime)
                {
                    rec = new NpkIndexCache.FileRec { Size = size, Mtime = mtime };
                    try { ReadNpkEntries(npk, rec.Entries); }
                    catch { }
                    rescanned++;
                }
                fresh.Files[fn] = rec;
                newMtime[npk] = mtime;
                foreach (var e in rec.Entries)
                    AddIndexEntry(e.Name, new NpkImgEntry { NpkPath = npk, Offset = e.Offset, Size = e.Size }, newIndex, newTail);
            }
            if (rescanned > 0 || cached == null || cached.Files.Count != fresh.Files.Count)
            {
                try { fresh.Save(NpkIndexCachePath); } catch { }
            }

            lock (_lock)
            {
                _packsPath = resolved;
                _npkCount = npks.Length;
                _index.Clear();
                foreach (var kv in newIndex) _index[kv.Key] = kv.Value;
                _tailIndex.Clear();
                foreach (var kv in newTail) _tailIndex[kv.Key] = kv.Value;
                _npkMtime.Clear();
                foreach (var kv in newMtime) _npkMtime[kv.Key] = kv.Value;
                _ready = npks.Length > 0;
                _message = _ready
                    ? string.Format("已索引 {0} 个 NPK ({1} 个 IMG，重扫 {2} 个，{3}ms)", npks.Length, newIndex.Count, rescanned, sw.ElapsedMilliseconds)
                    : "所选目录下未找到 NPK 文件";
                _memoryDataUriCache.Clear();
            }

            if (saveConfig && _ready)
            {
                _config.SetValue("imagepacks_path", resolved);
                _config.SaveConfig();
            }
            return GetStatus();
        }

        public Dictionary<string, object> GetItemIcons(IEnumerable<int> itemIds)
        {
            var icons = new Dictionary<string, string>();
            if (itemIds != null)
            {
                foreach (int id in itemIds)
                {
                    if (id <= 0) continue;
                    string uri = ResolveIconDataUri(id);
                    if (!string.IsNullOrEmpty(uri))
                        icons[id.ToString()] = uri;
                }
            }
            return new Dictionary<string, object>
            {
                { "icons", icons },
                { "ready", IsReady },
            };
        }

        private string ResolveIconDataUri(int itemId)
        {
            if (itemId <= 0) return "";

            string pvfMd5 = _pvf.CurrentMd5;
            lock (_lock)
            {
                // 换了 PVF：图标路径可能变了，内存缓存作废
                if (!string.Equals(_memoryPvfMd5, pvfMd5, StringComparison.Ordinal))
                {
                    _memoryDataUriCache.Clear();
                    _memoryPvfMd5 = pvfMd5;
                }
                string cached;
                if (_memoryDataUriCache.TryGetValue(itemId, out cached))
                    return cached;
            }

            PvfItemEntry item;
            if (!_pvf.TryGetItem(itemId, out item) || string.IsNullOrEmpty(item.IconPath))
                return ""; // PVF 还没加载好时不记缓存，加载好再查

            // 1. 磁盘缓存：按「贴图路径 + 帧」存（同一张图多个道具共用；PVF 改了图标路径自然换文件）。
            //    贴图索引就绪时，比对应 NPK 旧的缓存作废重解。
            string pngPath = Path.Combine(_config.IconCacheDir, IconCacheName(item.IconPath, item.IconFrame));
            NpkImgEntry entry = IsReady ? LookupImgEntry(item.IconPath) : null;
            if (File.Exists(pngPath) && !IsStale(pngPath, entry))
            {
                try
                {
                    byte[] raw = File.ReadAllBytes(pngPath);
                    string uri = "data:image/png;base64," + Convert.ToBase64String(raw);
                    lock (_lock) _memoryDataUriCache[itemId] = uri;
                    return uri;
                }
                catch { }
            }

            // 2. Decode from NPK using PVF icon metadata
            if (!IsReady)
                return ""; // 贴图索引还在后台建，不记缓存，建好后会清空重查

            byte[] png = entry != null ? ExtractIconPng(entry, item.IconFrame) : null;
            if (png == null || png.Length == 0)
            {
                lock (_lock) _memoryDataUriCache[itemId] = "";
                return "";
            }

            try
            {
                Directory.CreateDirectory(_config.IconCacheDir);
                File.WriteAllBytes(pngPath, png);
            }
            catch { }

            string dataUri = "data:image/png;base64," + Convert.ToBase64String(png);
            lock (_lock) _memoryDataUriCache[itemId] = dataUri;
            return dataUri;
        }

        private static string IconCacheName(string iconPath, int frame)
        {
            string norm = (iconPath ?? "").ToLowerInvariant().Replace('\\', '/').TrimStart('/');
            ulong h = FileStamp.Fnv(FileStamp.Fnv(FileStamp.FnvOffset, norm), frame);
            return "i_" + h.ToString("x16") + ".png";
        }

        private bool IsStale(string pngPath, NpkImgEntry entry)
        {
            if (entry == null) return false;
            long npkMtime;
            lock (_lock)
            {
                if (!_npkMtime.TryGetValue(entry.NpkPath, out npkMtime)) return false;
            }
            try { return File.GetLastWriteTimeUtc(pngPath).Ticks < npkMtime; }
            catch { return false; }
        }

        private byte[] ExtractIconPng(NpkImgEntry entry, int frameIndex)
        {
            if (entry == null) return null;

            byte[] imgBytes;
            using (var fs = new FileStream(entry.NpkPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (entry.Offset + entry.Size > fs.Length) return null;
                fs.Seek(entry.Offset, SeekOrigin.Begin);
                imgBytes = new byte[entry.Size];
                int read = 0;
                while (read < imgBytes.Length)
                {
                    int n = fs.Read(imgBytes, read, imgBytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            return DecodeImgFrameToPng(imgBytes, frameIndex);
        }

        private NpkImgEntry LookupImgEntry(string iconImgPath)
        {
            string norm = (iconImgPath ?? "").ToLowerInvariant().Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm)) return null;

            lock (_lock)
            {
                NpkImgEntry entry;
                if (_index.TryGetValue(norm, out entry)) return entry;
                if (!norm.StartsWith("sprite/"))
                {
                    if (_index.TryGetValue("sprite/" + norm, out entry)) return entry;
                    if (_index.TryGetValue("sprite/item/" + norm, out entry)) return entry;
                }
                string full;
                if (_tailIndex.TryGetValue(norm, out full) && _index.TryGetValue(full, out entry))
                    return entry;
                string fileOnly = Path.GetFileName(norm);
                if (!string.IsNullOrEmpty(fileOnly) && _tailIndex.TryGetValue(fileOnly, out full) && _index.TryGetValue(full, out entry))
                    return entry;
            }
            return null;
        }

        private static string ResolvePacksDirectory(string path)
        {
            if (StringHelper.IsNullOrWhiteSpace(path)) return "";
            string p = path.Trim().Trim('"');
            if (!Directory.Exists(p)) return "";
            string sub = Path.Combine(p, "ImagePacks2");
            if (Directory.Exists(sub)) return sub;
            string[] direct = Directory.GetFiles(p, "*.npk", SearchOption.TopDirectoryOnly);
            if (direct.Length > 0) return p;
            return Directory.Exists(p) ? p : "";
        }

        private string NpkIndexCachePath
        {
            get { return Path.Combine(_config.IconCacheDir, "npk_index.bin"); }
        }

        /// <summary>读一个 NPK 的文件表（名字 + 偏移 + 大小），按文件里的顺序。</summary>
        private static void ReadNpkEntries(string npkPath, List<NpkIndexCache.Entry> output)
        {
            using (var fs = new FileStream(npkPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var br = new BinaryReader(fs))
            {
                if (fs.Length < 20) return;
                string magic = Encoding.ASCII.GetString(br.ReadBytes(16));
                if (magic != "NeoplePack_Bill\0") return;

                int count = br.ReadInt32();
                if (count <= 0 || count > 200000) return;

                for (int i = 0; i < count; i++)
                {
                    if (fs.Position + 264 > fs.Length) break;
                    uint off = br.ReadUInt32();
                    uint size = br.ReadUInt32();
                    byte[] encName = br.ReadBytes(256);
                    string name = DecodeEntryName(encName);
                    if (string.IsNullOrEmpty(name)) continue;
                    output.Add(new NpkIndexCache.Entry
                    {
                        Name = name.ToLowerInvariant().Replace('\\', '/').TrimStart('/'),
                        Offset = off,
                        Size = size,
                    });
                }
            }
        }

        private static void AddIndexEntry(
            string norm, NpkImgEntry entry,
            Dictionary<string, NpkImgEntry> index,
            Dictionary<string, string> tailIndex)
        {
            index[norm] = entry;

            int slash = norm.IndexOf('/');
            if (slash >= 0)
            {
                string tail = norm.Substring(slash + 1);
                if (!tailIndex.ContainsKey(tail)) tailIndex[tail] = norm;
            }
            string fn = Path.GetFileName(norm);
            if (!string.IsNullOrEmpty(fn) && !tailIndex.ContainsKey(fn))
                tailIndex[fn] = norm;
        }

        /// <summary>NPK 文件表的磁盘缓存（config/iconCache/npk_index.bin）：每个 NPK 的 大小 + 修改时间 + 文件表。</summary>
        private sealed class NpkIndexCache
        {
            public sealed class Entry
            {
                public string Name;
                public uint Offset;
                public uint Size;
            }

            public sealed class FileRec
            {
                public long Size;
                public long Mtime;
                public readonly List<Entry> Entries = new List<Entry>();
            }

            public string Dir = "";
            public readonly Dictionary<string, FileRec> Files = new Dictionary<string, FileRec>(StringComparer.OrdinalIgnoreCase);

            public static NpkIndexCache Load(string path, string dir)
            {
                if (!File.Exists(path)) return null;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                    using (var br = new BinaryReader(fs, Encoding.UTF8))
                    {
                        if (br.ReadInt32() != 0x504E4D47 || br.ReadInt32() != 1) return null; // "GMNP"
                        var c = new NpkIndexCache { Dir = br.ReadString() };
                        if (!string.Equals(c.Dir, dir, StringComparison.OrdinalIgnoreCase)) return null;
                        int files = br.ReadInt32();
                        for (int i = 0; i < files; i++)
                        {
                            string fn = br.ReadString();
                            var rec = new FileRec { Size = br.ReadInt64(), Mtime = br.ReadInt64() };
                            int n = br.ReadInt32();
                            if (n < 0 || n > 200000) return null;
                            for (int k = 0; k < n; k++)
                                rec.Entries.Add(new Entry { Name = br.ReadString(), Offset = br.ReadUInt32(), Size = br.ReadUInt32() });
                            c.Files[fn] = rec;
                        }
                        return c;
                    }
                }
                catch
                {
                    return null;
                }
            }

            public void Save(string path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                using (var bw = new BinaryWriter(fs, Encoding.UTF8))
                {
                    bw.Write(0x504E4D47);
                    bw.Write(1);
                    bw.Write(Dir ?? "");
                    bw.Write(Files.Count);
                    foreach (var kv in Files)
                    {
                        bw.Write(kv.Key);
                        bw.Write(kv.Value.Size);
                        bw.Write(kv.Value.Mtime);
                        bw.Write(kv.Value.Entries.Count);
                        foreach (var e in kv.Value.Entries)
                        {
                            bw.Write(e.Name ?? "");
                            bw.Write(e.Offset);
                            bw.Write(e.Size);
                        }
                    }
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
        }

        private static string DecodeEntryName(byte[] enc)
        {
            byte[] dec = new byte[enc.Length];
            int len = 0;
            for (int i = 0; i < enc.Length; i++)
            {
                byte b = (byte)(enc[i] ^ FilenameKey[i]);
                if (b == 0) break;
                dec[len++] = b;
            }
            if (len == 0) return "";
            return Encoding.ASCII.GetString(dec, 0, len);
        }

        // ==================== IMG Decoder (v1/v2/v4/v5/v6) ====================

        private static byte[] DecodeImgFrameToPng(byte[] imgBytes, int frameIndex)
        {
            if (imgBytes == null || imgBytes.Length < 28) return null;

            string flag = ReadNullTerminatedAscii(imgBytes, 0, Math.Min(20, imgBytes.Length));
            int pos;
            int version;
            int count;
            int indexSize = 0;

            if (flag == "Neople Img File")
            {
                pos = 16; // 15 chars + \0
                indexSize = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                pos += 4; // keep1
                version = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                count = BitConverter.ToInt32(imgBytes, pos); pos += 4;
            }
            else if (flag == "Neople Image File")
            {
                version = 1;
                pos = 24;
                indexSize = BitConverter.ToInt32(imgBytes, pos - 8);
                count = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                pos = 28; // standard v1 header size before index table
                if (imgBytes.Length >= 32)
                {
                    indexSize = BitConverter.ToInt32(imgBytes, 18);
                    version = BitConverter.ToInt32(imgBytes, 24);
                    count = BitConverter.ToInt32(imgBytes, 28);
                    pos = 32;
                }
            }
            else
            {
                return null;
            }

            if (count <= 0) return null;
            if (frameIndex < 0 || frameIndex >= count) frameIndex = 0;

            var ddsTextures = new List<DdsTexture>();
            var palettes = new List<uint[]>();

            if (version == 4)
            {
                int palSize = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                var pal = new uint[palSize];
                for (int i = 0; i < palSize && pos + 4 <= imgBytes.Length; i++)
                {
                    pal[i] = ReadPaletteRgba(imgBytes, pos);
                    pos += 4;
                }
                palettes.Add(pal);
            }
            else if (version == 5)
            {
                int ddsCount = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                pos += 4; // total file size
                int palSize = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                var pal = new uint[palSize];
                for (int i = 0; i < palSize && pos + 4 <= imgBytes.Length; i++)
                {
                    pal[i] = ReadPaletteRgba(imgBytes, pos);
                    pos += 4;
                }
                if (palSize > 0) palettes.Add(pal);

                for (int d = 0; d < ddsCount && pos + 28 <= imgBytes.Length; d++)
                {
                    int fourCc = BitConverter.ToInt32(imgBytes, pos + 4);
                    int ddsCodec = fourCc == 0x31545844 ? 1 : (fourCc == 0x33545844 ? 3 : 5);
                    int compressedLen = BitConverter.ToInt32(imgBytes, pos + 12);
                    int dw = BitConverter.ToInt32(imgBytes, pos + 20);
                    int dh = BitConverter.ToInt32(imgBytes, pos + 24);
                    pos += 28;
                    ddsTextures.Add(new DdsTexture { DdsCodec = ddsCodec, Width = dw, Height = dh, CompressedData = new byte[0] });
                    // compressed length stored after header table below
                    ddsTextures[ddsTextures.Count - 1].CompressedData = new byte[compressedLen];
                }
            }
            else if (version == 6)
            {
                int palGroupCount = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                for (int g = 0; g < palGroupCount && pos + 4 <= imgBytes.Length; g++)
                {
                    int palSize = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    var pal = new uint[palSize];
                    for (int i = 0; i < palSize && pos + 4 <= imgBytes.Length; i++)
                    {
                        pal[i] = ReadPaletteRgba(imgBytes, pos);
                        pos += 4;
                    }
                    palettes.Add(pal);
                }
            }

            long indexStart = pos;
            var headers = new ImgFrameHeader[count];
            for (int i = 0; i < count && pos + 8 <= imgBytes.Length; i++)
            {
                var h = new ImgFrameHeader();
                h.Format = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                if (h.Format == 17) // ARGB_LINK
                {
                    h.LinkIndex = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                }
                else
                {
                    h.Compress = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.Width = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.Height = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.DataSize = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.KeyX = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.KeyY = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.MaxW = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    h.MaxH = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    if (version == 5 && h.Compress == 7 && pos + 24 <= imgBytes.Length)
                    {
                        pos += 4; // skip
                        h.DdsIndex = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                        h.DdsLeft = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                        h.DdsTop = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                        h.DdsRight = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                        h.DdsBottom = BitConverter.ToInt32(imgBytes, pos); pos += 4;
                    }
                }
                headers[i] = h;
            }

            // Advance to payload region
            long payloadPos = pos;
            if (version == 2)
                payloadPos = indexStart + indexSize;

            if (version == 5)
            {
                foreach (var dds in ddsTextures)
                {
                    int clen = dds.CompressedData.Length;
                    if (payloadPos + clen <= imgBytes.Length)
                    {
                        byte[] compressed = new byte[clen];
                        Array.Copy(imgBytes, (int)payloadPos, compressed, 0, clen);
                        dds.CompressedData = ZlibDecompressSafe(compressed);
                        payloadPos += clen;
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                var h = headers[i];
                if (h == null || h.Format == 17) continue;
                if (version == 5 && h.Compress == 7) continue;
                h.DataOffset = payloadPos;
                if (h.Compress == 5 && h.DataSize == 0)
                {
                    int bpp = h.Format == 16 ? 4 : 2;
                    h.DataSize = h.Width * h.Height * bpp;
                }
                payloadPos += h.DataSize;
            }

            // Resolve LINK chain
            int guard = 0;
            int idx = frameIndex;
            while (idx >= 0 && idx < headers.Length && headers[idx] != null && headers[idx].Format == 17 && guard < 16)
            {
                idx = headers[idx].LinkIndex;
                guard++;
            }
            if (idx < 0 || idx >= headers.Length || headers[idx] == null || headers[idx].Format == 17)
                return null;

            var target = headers[idx];
            if (target.Width <= 0 || target.Height <= 0 || target.Width > 2048 || target.Height > 2048)
                return null;

            // v5 DDS atlas crop
            if (version == 5 && target.Compress == 7)
            {
                if (target.DdsIndex < 0 || target.DdsIndex >= ddsTextures.Count) return null;
                var dds = ddsTextures[target.DdsIndex];
                byte[] fullRgba = DecodeDds(dds.CompressedData, dds.Width, dds.Height, dds.DdsCodec);
                if (fullRgba == null) return null;
                int cw = target.DdsRight - target.DdsLeft;
                int ch = target.DdsBottom - target.DdsTop;
                if (cw <= 0 || ch <= 0) return null;
                byte[] cropped = CropRgba(fullRgba, dds.Width, dds.Height, target.DdsLeft, target.DdsTop, cw, ch);
                return PngHelper.EncodeRgba(cw, ch, cropped);
            }

            if (target.DataOffset < 0 || target.DataOffset + target.DataSize > imgBytes.Length)
                return null;

            byte[] frameRaw = new byte[target.DataSize];
            Array.Copy(imgBytes, (int)target.DataOffset, frameRaw, 0, target.DataSize);
            if (target.Compress == 6)
                frameRaw = ZlibDecompressSafe(frameRaw);

            byte[] rgba;
            if ((version == 4 || version == 5 || version == 6) && palettes.Count > 0 && frameRaw.Length >= target.Width * target.Height)
            {
                rgba = DecodePaletted(frameRaw, target.Width, target.Height, palettes[0]);
            }
            else if (target.Format == 16) // ARGB_8888 (little-endian BGRA in memory)
            {
                rgba = DecodeArgb8888(frameRaw, target.Width, target.Height);
            }
            else if (target.Format == 15) // ARGB_4444
            {
                rgba = DecodeArgb4444(frameRaw, target.Width, target.Height);
            }
            else if (target.Format == 14) // ARGB_1555
            {
                rgba = DecodeArgb1555(frameRaw, target.Width, target.Height);
            }
            else
            {
                return null;
            }

            return rgba != null ? PngHelper.EncodeRgba(target.Width, target.Height, rgba) : null;
        }

        private static string ReadNullTerminatedAscii(byte[] data, int offset, int maxLen)
        {
            int end = offset;
            int limit = Math.Min(data.Length, offset + maxLen);
            while (end < limit && data[end] != 0) end++;
            return Encoding.ASCII.GetString(data, offset, end - offset);
        }

        private static uint ReadPaletteRgba(byte[] buf, int pos)
        {
            byte r = buf[pos];
            byte g = buf[pos + 1];
            byte b = buf[pos + 2];
            byte a = buf[pos + 3];
            return (uint)((a << 24) | (b << 16) | (g << 8) | r);
        }

        private static byte[] DecodePaletted(byte[] indices, int w, int h, uint[] palette)
        {
            int px = w * h;
            if (indices.Length < px) return null;
            byte[] rgba = new byte[px * 4];
            for (int i = 0; i < px; i++)
            {
                uint c = indices[i] < palette.Length ? palette[indices[i]] : 0u;
                int p = i * 4;
                rgba[p] = (byte)(c & 0xFF);
                rgba[p + 1] = (byte)((c >> 8) & 0xFF);
                rgba[p + 2] = (byte)((c >> 16) & 0xFF);
                rgba[p + 3] = (byte)((c >> 24) & 0xFF);
            }
            return rgba;
        }

        private static byte[] DecodeArgb8888(byte[] raw, int w, int h)
        {
            int need = w * h * 4;
            if (raw.Length < need) return null;
            byte[] rgba = new byte[need];
            for (int i = 0; i < need; i += 4)
            {
                rgba[i] = raw[i + 2];     // R
                rgba[i + 1] = raw[i + 1]; // G
                rgba[i + 2] = raw[i];     // B
                rgba[i + 3] = raw[i + 3]; // A
            }
            return rgba;
        }

        private static byte[] DecodeArgb4444(byte[] raw, int w, int h)
        {
            int px = w * h;
            if (raw.Length < px * 2) return null;
            byte[] rgba = new byte[px * 4];
            for (int i = 0; i < px; i++)
            {
                ushort v = (ushort)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                int a = ((v >> 12) & 0xF) * 17;
                int r = ((v >> 8) & 0xF) * 17;
                int g = ((v >> 4) & 0xF) * 17;
                int b = (v & 0xF) * 17;
                int p = i * 4;
                rgba[p] = (byte)r;
                rgba[p + 1] = (byte)g;
                rgba[p + 2] = (byte)b;
                rgba[p + 3] = (byte)a;
            }
            return rgba;
        }

        private static byte[] DecodeArgb1555(byte[] raw, int w, int h)
        {
            int px = w * h;
            if (raw.Length < px * 2) return null;
            byte[] rgba = new byte[px * 4];
            for (int i = 0; i < px; i++)
            {
                ushort v = (ushort)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                int a = ((v >> 15) & 0x1) != 0 ? 255 : 0;
                int r = (((v >> 10) & 0x1F) * 255) / 31;
                int g = (((v >> 5) & 0x1F) * 255) / 31;
                int b = ((v & 0x1F) * 255) / 31;
                int p = i * 4;
                rgba[p] = (byte)r;
                rgba[p + 1] = (byte)g;
                rgba[p + 2] = (byte)b;
                rgba[p + 3] = (byte)a;
            }
            return rgba;
        }

        private static byte[] ZlibDecompressSafe(byte[] compressed)
        {
            try { return ZlibHelper.Decompress(compressed); }
            catch { return compressed; }
        }

        private static byte[] DecodeDds(byte[] data, int width, int height, int codec)
        {
            if (data == null || width <= 0 || height <= 0) return null;
            int bw = (width + 3) / 4;
            int bh = (height + 3) / 4;
            int blockSize = codec == 1 ? 8 : 16;
            if (data.Length < bw * bh * blockSize) return null;

            byte[] rgba = new byte[width * height * 4];
            int pos = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    byte[] alphaBlock = null;
                    ulong alpha64 = 0;
                    byte a0 = 0, a1 = 0;

                    if (codec == 3)
                    {
                        alphaBlock = new byte[8];
                        Array.Copy(data, pos, alphaBlock, 0, 8);
                        pos += 8;
                    }
                    else if (codec == 5)
                    {
                        a0 = data[pos];
                        a1 = data[pos + 1];
                        alpha64 = 0;
                        for (int k = 0; k < 6; k++)
                            alpha64 |= ((ulong)data[pos + 2 + k]) << (8 * k);
                        pos += 8;
                    }

                    ushort c0 = (ushort)(data[pos] | (data[pos + 1] << 8));
                    ushort c1 = (ushort)(data[pos + 2] | (data[pos + 3] << 8));
                    uint code = (uint)(data[pos + 4] | (data[pos + 5] << 8) | (data[pos + 6] << 16) | (data[pos + 7] << 24));
                    pos += 8;

                    byte[] palette = new byte[16];
                    Rgb565(c0, out palette[0], out palette[1], out palette[2]); palette[3] = 255;
                    Rgb565(c1, out palette[4], out palette[5], out palette[6]); palette[7] = 255;
                    if (codec == 1 && c0 <= c1)
                    {
                        palette[8] = (byte)((palette[0] + palette[4]) / 2);
                        palette[9] = (byte)((palette[1] + palette[5]) / 2);
                        palette[10] = (byte)((palette[2] + palette[6]) / 2);
                        palette[11] = 255;
                        palette[15] = 0;
                    }
                    else
                    {
                        palette[8] = (byte)((2 * palette[0] + palette[4]) / 3);
                        palette[9] = (byte)((2 * palette[1] + palette[5]) / 3);
                        palette[10] = (byte)((2 * palette[2] + palette[6]) / 3);
                        palette[11] = 255;
                        palette[12] = (byte)((palette[0] + 2 * palette[4]) / 3);
                        palette[13] = (byte)((palette[1] + 2 * palette[5]) / 3);
                        palette[14] = (byte)((palette[2] + 2 * palette[6]) / 3);
                        palette[15] = 255;
                    }

                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        if (y >= height) continue;
                        for (int px = 0; px < 4; px++)
                        {
                            int x = bx * 4 + px;
                            if (x >= width) continue;
                            int pi = py * 4 + px;
                            int ci = (int)((code >> (2 * pi)) & 0x3) * 4;
                            byte a = palette[ci + 3];
                            if (codec == 3 && alphaBlock != null)
                            {
                                int nibble = (alphaBlock[pi >> 1] >> ((pi & 1) * 4)) & 0xF;
                                a = (byte)(nibble * 17);
                            }
                            else if (codec == 5)
                            {
                                int ai = (int)((alpha64 >> (3 * pi)) & 0x7);
                                if (ai == 0) a = a0;
                                else if (ai == 1) a = a1;
                                else if (a0 > a1) a = (byte)(((8 - ai) * a0 + (ai - 1) * a1) / 7);
                                else if (ai == 6) a = 0;
                                else if (ai == 7) a = 255;
                                else a = (byte)(((6 - ai) * a0 + (ai - 1) * a1) / 5);
                            }

                            int outIdx = (y * width + x) * 4;
                            rgba[outIdx] = palette[ci];
                            rgba[outIdx + 1] = palette[ci + 1];
                            rgba[outIdx + 2] = palette[ci + 2];
                            rgba[outIdx + 3] = a;
                        }
                    }
                }
            }
            return rgba;
        }

        private static void Rgb565(ushort c, out byte r, out byte g, out byte b)
        {
            r = (byte)(((c >> 11) & 0x1F) * 255 / 31);
            g = (byte)(((c >> 5) & 0x3F) * 255 / 63);
            b = (byte)((c & 0x1F) * 255 / 31);
        }

        private static byte[] CropRgba(byte[] src, int sw, int sh, int left, int top, int cw, int ch)
        {
            byte[] dst = new byte[cw * ch * 4];
            for (int y = 0; y < ch; y++)
            {
                int sy = top + y;
                if (sy < 0 || sy >= sh) continue;
                for (int x = 0; x < cw; x++)
                {
                    int sx = left + x;
                    if (sx < 0 || sx >= sw) continue;
                    int s = (sy * sw + sx) * 4;
                    int d = (y * cw + x) * 4;
                    dst[d] = src[s];
                    dst[d + 1] = src[s + 1];
                    dst[d + 2] = src[s + 2];
                    dst[d + 3] = src[s + 3];
                }
            }
            return dst;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json;

namespace GmTool.Core.Services
{
    /// <summary>
    /// PVF 跟随登录器 + 增量加载（参考 pvf-studio：只解密目录树，条目按目录树里的 CRC 判断变没变）。
    ///
    /// 三层「能不读就不读」：
    ///   1. sources.json：记住每个 PVF 路径的 大小 + 修改时间 → MD5。没变就直接用缓存，不用读 300MB 算 MD5。
    ///   2. &lt;md5&gt;.gmidx：每个道具 / 装备来自哪个文件、CRC 多少。PVF 变了时，CRC 没变的条目直接复用上一版，不读不解。
    ///   3. 算 MD5 和解析并行跑（MD5 只用来给新缓存起名字）。
    /// </summary>
    public sealed partial class PvfService
    {
        // ==================== 增量解析用的数据结构 ====================

        internal sealed class ParseStats
        {
            public bool Incremental;
            public string FallbackReason = "";
            public int Reused;
            public int Parsed;
            public long TreeMs, StringsMs, StrTableMs, BaselineWaitMs, ItemsMs, ExtraMs;

            public string Describe()
            {
                string head = Incremental
                    ? string.Format("增量：复用 {0} 条，重新解析 {1} 条", Reused, Parsed)
                    : string.Format("全量解析 {0} 条{1}", Parsed, string.IsNullOrEmpty(FallbackReason) ? "" : "（" + FallbackReason + "）");
                return string.Format("{0}；目录 {1}ms / 字符串 {2}ms（其中字符串表 {6}ms）/ 等基准 {3}ms / 道具装备 {4}ms / 任务副本 {5}ms",
                    head, TreeMs, StringsMs, BaselineWaitMs, ItemsMs, ExtraMs, StrTableMs);
            }
        }

        /// <summary>每个条目对应的 PVF 内部文件 + CRC（.gmidx 文件内容）。</summary>
        internal sealed class ParseIndex
        {
            /// <summary>
            /// 解析代码的身份：用 GmTool.Core.dll 的模块 ID（每次编译都变）。
            /// 工具一更新就不复用旧条目，避免改了解析规则还拿旧结果——宁可多解析一次。
            /// </summary>
            public static readonly string CurrentParserId = typeof(PvfService).Module.ModuleVersionId.ToString("N");

            public string ParserId = CurrentParserId;
            public string Encode = "";
            public int StrCount;
            public ulong StrHash;
            public ulong NStrHash;
            public readonly Dictionary<string, LeafRef> Entries = new Dictionary<string, LeafRef>(StringComparer.Ordinal);

            public void Add(string category, int id, string leafKey, PvfLeaf leaf)
            {
                if (leafKey == null || leaf == null) return;
                Entries[category + ":" + id] = new LeafRef { Leaf = leafKey, Crc = leaf.Crc32, Len = leaf.AlignedLength };
            }
        }

        internal struct LeafRef
        {
            public string Leaf;
            public uint Crc;
            public int Len;
        }

        /// <summary>上一版：它的 .gmidx + 它缓存里的条目。</summary>
        internal sealed class ParseBaseline
        {
            public string Md5;
            public ParseIndex Index;
            public Dictionary<string, PvfItemEntry> Items;

            public PvfItemEntry TryReuse(string category, int id, string leafKey, PvfLeaf leaf)
            {
                if (leafKey == null || leaf == null) return null;
                string key = category + ":" + id;
                LeafRef r;
                if (!Index.Entries.TryGetValue(key, out r)) return null;
                if (r.Crc != leaf.Crc32 || r.Len != leaf.AlignedLength || !string.Equals(r.Leaf, leafKey, StringComparison.Ordinal))
                    return null;
                PvfItemEntry it;
                return Items.TryGetValue(key, out it) ? it : null;
            }
        }

        /// <summary>与 readEntry 相同的查找顺序：先原路径，再加目录前缀。</summary>
        private static string ResolveLeafKey(Dictionary<string, PvfLeaf> leaves, string lstPath, string dirPrefix, out PvfLeaf leaf)
        {
            leaf = null;
            if (string.IsNullOrEmpty(lstPath)) return null;
            string k1 = lstPath.ToLowerInvariant().Replace('\\', '/').TrimStart('/');
            if (leaves.TryGetValue(k1, out leaf) && leaf.AlignedLength > 0) return k1;
            string k2 = (dirPrefix + lstPath).ToLowerInvariant().Replace('\\', '/').TrimStart('/');
            if (leaves.TryGetValue(k2, out leaf) && leaf.AlignedLength > 0) return k2;
            leaf = null;
            return null;
        }

        private static ulong HashStrings(string[] table, int count)
        {
            ulong h = FileStamp.FnvOffset;
            if (table == null) return h;
            int n = Math.Min(count, table.Length);
            for (int i = 0; i < n; i++) h = FileStamp.Fnv(h, table[i] ?? "");
            return h;
        }

        /// <summary>n_string.lst 及它引用的每个文件的 CRC 合成一个值。</summary>
        private static ulong HashNStringDeps(byte[] nStrLst, string[] strTable, Dictionary<string, PvfLeaf> leaves)
        {
            ulong h = FileStamp.FnvOffset;
            PvfLeaf leaf;
            h = FileStamp.Fnv(h, leaves.TryGetValue("n_string.lst", out leaf) ? leaf.Crc32 : 0L);
            if (nStrLst == null) return h;
            foreach (var kv in ParseLstEntries(nStrLst, strTable))
            {
                string k = (kv.Value ?? "").ToLowerInvariant().Replace('\\', '/').TrimStart('/');
                h = FileStamp.Fnv(h, kv.Key);
                h = FileStamp.Fnv(h, k);
                h = FileStamp.Fnv(h, leaves.TryGetValue(k, out leaf) ? ((long)leaf.Crc32 << 32 | (uint)leaf.AlignedLength) : -1L);
            }
            return h;
        }

        // ==================== .gmidx 读写 ====================

        private string GetIndexFilePath(string md5)
        {
            return Path.Combine(_config.PvfCacheDir, md5 + ".gmidx");
        }

        private static void WriteParseIndex(string path, ParseIndex idx)
        {
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(0x58494D47); // "GMIX"
                bw.Write(1);
                bw.Write(idx.ParserId ?? "");
                bw.Write(idx.Encode ?? "");
                bw.Write(idx.StrCount);
                bw.Write(idx.StrHash);
                bw.Write(idx.NStrHash);
                bw.Write(idx.Entries.Count);
                foreach (var kv in idx.Entries)
                {
                    bw.Write(kv.Key);
                    bw.Write(kv.Value.Leaf ?? "");
                    bw.Write(kv.Value.Crc);
                    bw.Write(kv.Value.Len);
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static ParseIndex ReadParseIndex(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                using (var br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (br.ReadInt32() != 0x58494D47 || br.ReadInt32() != 1) return null;
                    var idx = new ParseIndex
                    {
                        ParserId = br.ReadString(),
                        Encode = br.ReadString(),
                        StrCount = br.ReadInt32(),
                        StrHash = br.ReadUInt64(),
                        NStrHash = br.ReadUInt64(),
                    };
                    int n = br.ReadInt32();
                    if (n < 0 || n > 4000000) return null;
                    for (int i = 0; i < n; i++)
                    {
                        string key = br.ReadString();
                        idx.Entries[key] = new LeafRef { Leaf = br.ReadString(), Crc = br.ReadUInt32(), Len = br.ReadInt32() };
                    }
                    return idx;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>读上一版做增量基准；缺 .gmidx / 二进制缓存，或解析代码已更新时返回 null（走全量）。</summary>
        private ParseBaseline LoadBaseline(string md5)
        {
            if (string.IsNullOrEmpty(md5)) return null;
            var idx = ReadParseIndex(GetIndexFilePath(md5));
            if (idx == null || !string.Equals(idx.ParserId, ParseIndex.CurrentParserId, StringComparison.Ordinal)) return null;
            string bin = GetBinCacheFilePath(md5);
            if (!File.Exists(bin)) return null;
            try
            {
                CachePayload payload;
                if (!TryReadBinaryCache(bin, out payload) || payload == null || payload.Items == null) return null;
                var items = new Dictionary<string, PvfItemEntry>(payload.Items.Count, StringComparer.Ordinal);
                foreach (var it in payload.Items)
                {
                    if (it == null) continue;
                    items[(it.Category ?? "") + ":" + it.Id] = it;
                }
                return new ParseBaseline { Md5 = md5, Index = idx, Items = items };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 整包内容指纹：哈希 文件长度 + 头部 + 加密的目录树原文（不用解密）。
        /// 目录树记录了每个文件的 CRC32、长度、偏移，任何文件内容变了这里都会变。
        /// 只读头部和目录树（几十 MB），比整包 MD5 快一个数量级。返回 "t" + 16 位十六进制。
        /// </summary>
        internal static string ComputeTreeKey(string pvfPath)
        {
            using (var fs = new FileStream(pvfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            using (var br = new BinaryReader(fs))
            {
                ulong h = FileStamp.Fnv(FileStamp.FnvOffset, fs.Length);
                int uuidLen = br.ReadInt32();
                if (uuidLen < 0 || uuidLen > 4096) throw new InvalidDataException("无效 PVF 头 uuidLen");
                byte[] head = br.ReadBytes(uuidLen + 16);
                if (head.Length < uuidLen + 16) throw new InvalidDataException("PVF 头不完整");
                int treeLen = BitConverter.ToInt32(head, uuidLen + 4);
                if (treeLen < 0 || treeLen > fs.Length) throw new InvalidDataException("无效 PVF 目录树长度");
                h = HashBytes(h, head, head.Length);
                byte[] buf = new byte[1 << 20];
                int left = treeLen;
                while (left > 0)
                {
                    int n = br.Read(buf, 0, Math.Min(buf.Length, left));
                    if (n <= 0) break;
                    h = HashBytes(h, buf, n);
                    left -= n;
                }
                return "t" + h.ToString("x16");
            }
        }

        private static ulong HashBytes(ulong h, byte[] b, int len)
        {
            const ulong prime = 1099511628211UL;
            int i = 0;
            for (; i + 4 <= len; i += 4)
            {
                h ^= (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));
                h *= prime;
                h ^= h >> 31; // 让高位也回流到低位（纯 FNV 乘法只往高位扩散）
            }
            for (; i < len; i++)
            {
                h ^= b[i];
                h *= prime;
            }
            return h;
        }

        // ==================== sources.json：路径 → 大小/时间/MD5 ====================

        private sealed class SourceStamp
        {
            public string path { get; set; }
            public long size { get; set; }
            public long mtime { get; set; }
            public string md5 { get; set; }
        }

        private readonly object _sourcesLock = new object();

        private string SourcesFilePath
        {
            get { return Path.Combine(_config.PvfCacheDir, "sources.json"); }
        }

        private List<SourceStamp> LoadSources()
        {
            try
            {
                if (File.Exists(SourcesFilePath))
                    return JsonConvert.DeserializeObject<List<SourceStamp>>(File.ReadAllText(SourcesFilePath, Encoding.UTF8)) ?? new List<SourceStamp>();
            }
            catch { }
            return new List<SourceStamp>();
        }

        private static string NormSourcePath(string p)
        {
            try { return Path.GetFullPath(p).ToLowerInvariant(); }
            catch { return (p ?? "").ToLowerInvariant(); }
        }

        /// <summary>大小和修改时间都对得上时返回记住的 MD5，否则 null（要重新算）。</summary>
        private string LookupStampMd5(string pvfPath)
        {
            long size, mtime;
            if (!FileStamp.TryGet(pvfPath, out size, out mtime)) return null;
            string key = NormSourcePath(pvfPath);
            lock (_sourcesLock)
            {
                foreach (var s in LoadSources())
                    if (s.path == key && s.size == size && s.mtime == mtime && !string.IsNullOrEmpty(s.md5))
                        return s.md5;
            }
            return null;
        }

        /// <summary>这个路径上次对应的 MD5（不管文件有没有变）。</summary>
        private string PreviousMd5ForPath(string pvfPath)
        {
            string key = NormSourcePath(pvfPath);
            lock (_sourcesLock)
            {
                foreach (var s in LoadSources())
                    if (s.path == key) return s.md5;
            }
            return null;
        }

        private void RememberStamp(string pvfPath, string md5)
        {
            long size, mtime;
            if (string.IsNullOrEmpty(md5) || !FileStamp.TryGet(pvfPath, out size, out mtime)) return;
            string key = NormSourcePath(pvfPath);
            lock (_sourcesLock)
            {
                var list = LoadSources();
                list.RemoveAll(s => s.path == key);
                list.Insert(0, new SourceStamp { path = key, size = size, mtime = mtime, md5 = md5 });
                if (list.Count > 50) list.RemoveRange(50, list.Count - 50);
                try
                {
                    Directory.CreateDirectory(_config.PvfCacheDir);
                    File.WriteAllText(SourcesFilePath, JsonConvert.SerializeObject(list, Formatting.Indented), new UTF8Encoding(false));
                }
                catch { }
            }
        }

        // ==================== 跟随登录器自动加载 ====================

        private string _followPath = "";
        private string _followReason = "";

        /// <summary>
        /// 启动时 / 登录器复制完 PVF 后调用。
        /// followPath 没变：直接用它的缓存（不算 MD5，约 0.2 秒）；
        /// 变了：先用上次的缓存顶着（工具马上能用），后台增量解析新版，好了自动换上。
        /// followPath 为空：退回原来的「上次用的缓存」。
        /// </summary>
        public Dictionary<string, object> AutoLoadFollow(string followPath, string reason)
        {
            if (StringHelper.IsNullOrWhiteSpace(followPath) || !File.Exists(followPath))
            {
                var last = AutoLoadLast();
                last["follow"] = false;
                return last;
            }

            lock (_lock)
            {
                _followPath = followPath;
                _followReason = reason ?? "";
            }

            string md5 = LookupStampMd5(followPath);
            if (md5 != null && HasCache(md5))
            {
                Dictionary<string, object> r;
                if (IsLoaded && string.Equals(CurrentMd5, md5, StringComparison.OrdinalIgnoreCase))
                {
                    r = GetCacheStatus();
                    r["pvf_loaded"] = true;
                    r["already"] = true;
                }
                else
                {
                    r = UseCache(md5, _config.GetBool("pvf_load_detail", true));
                }
                r["follow"] = true;
                r["source"] = followPath;
                r["source_reason"] = reason ?? "";
                return r;
            }

            // 有变化（或第一次）：先把上次的缓存挂上，再后台增量更新
            Dictionary<string, object> res = IsLoaded ? GetCacheStatus() : AutoLoadLast();
            if (IsLoaded) res["pvf_loaded"] = true;
            res["follow"] = true;
            res["source"] = followPath;
            res["source_reason"] = reason ?? "";
            if (_importJob.IsRunning)
            {
                res["importing"] = true;
                res["message"] = "PVF 正在后台解析";
                return res;
            }
            try
            {
                StartImportPvf(followPath, "auto", "", true);
                res["importing"] = true;
                res["message"] = md5 == null && PreviousMd5ForPath(followPath) != null
                    ? "检测到" + reason + "有变化，正在后台增量更新"
                    : "正在后台解析" + reason;
            }
            catch (Exception ex)
            {
                res["message"] = ex.Message;
            }
            return res;
        }

        public Dictionary<string, object> GetFollowStatus()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    { "source", _followPath },
                    { "source_reason", _followReason },
                };
            }
        }

        /// <summary>同一路径的旧版缓存（未改过名的）在新版就绪后删掉，免得每改一次 PVF 就多 20MB。</summary>
        private void DropSupersededCache(string oldMd5, string newMd5, string pvfPath)
        {
            if (string.IsNullOrEmpty(oldMd5) || string.Equals(oldMd5, newMd5, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var meta = ReadMeta(oldMd5);
                if (meta == null) return;
                string defName = Path.GetFileNameWithoutExtension(pvfPath ?? "");
                if (!string.Equals(meta.Name ?? "", defName, StringComparison.Ordinal)) return; // 用户改过名，保留
                if (!string.Equals(NormSourcePath(meta.PvfPath ?? ""), NormSourcePath(pvfPath ?? ""), StringComparison.Ordinal)) return;
                foreach (string f in new[] { GetCacheFilePath(oldMd5), GetMetaFilePath(oldMd5), GetBinCacheFilePath(oldMd5), GetIndexFilePath(oldMd5) })
                {
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
                }
                LogService.Append("已清理同一 PVF 的旧版缓存 " + oldMd5.Substring(0, 8), "info", "pvf");
            }
            catch { }
        }
    }
}

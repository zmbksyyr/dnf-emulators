using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using GmTool.Core.Models;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    /// <summary>
    /// PVF 炸弹检测：按台服服务端加载 Script.pvf 的流程找出会让服务端起不来、
    /// 或让某个文件读不出来的错误，并给出出错文件与位置。
    ///
    /// 依据（服务端源码）：
    ///   PackSet::open        —— 目录树解密 + CRC32（种子 = 文件数）失败即 PACK_ERROR，整包打不开
    ///   IndexEntry::get_content —— 每个文件解密 + CRC32（种子 = 文件编号）失败 "CRC failed"，该文件读不出
    ///   CItemList::load_item_files —— 任一装备/道具脚本导入失败或 verify 失败，整个道具表加载失败（服务端起不来）
    ///   CStackableItem::verify —— [usable period]≠0 且堆叠上限≠1；[booster]/[cera booster] 没有 [booster info]
    ///   ImportStackableScript / ImportEquipmentScript —— 指定标签后必须是数字（ScanInt 失败 return false）
    ///   CDataManager::Verify —— 职业技能 [required level range] 为 0 时启动校验失败
    ///   CDataManager::init —— 启动必读的 .lst 缺失
    /// </summary>
    public sealed class PvfCheckService
    {
        private readonly ConfigService _config;
        private readonly PvfService _pvf;
        private readonly BackgroundJob _job = new BackgroundJob();

        private const int MaxFindings = 5000;
        private const int MaxPerFile = 6;

        /// <summary>CDataManager::init 中加载失败即返回 false 的列表文件。</summary>
        private static readonly System.Text.RegularExpressions.Regex PathLike =
            new System.Text.RegularExpressions.Regex(@"^[^:=]+\.[A-Za-z0-9]{2,5}$");

        private static readonly string[] RequiredLists =
        {
            "character/character.lst", "monster/monster.lst", "passiveobject/passiveobject.lst",
            "equipment/equipment.lst", "stackable/stackable.lst", "map/map.lst", "n_quest/quest.lst",
            "skill/skilllist.lst", "aicharacter/aicharacter.lst", "creature/creature.lst",
            "etc/towerlist.lst", "etc/vendingmachine.lst", "etc/itemgroupname.tbl",
        };

        /// <summary>道具脚本中“标签后必须跟 N 个数字”，否则 ImportStackableScript 返回 false（从源码 ScanInt(&amp;ok)+return false 提取）。</summary>
        private static readonly Dictionary<string, int> StkStrictInt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "[equipment reinforcement ticket]", 2 }, { "[check usable itemlevel]", 2 },
            { "[equipment amplify reinforcement ticket]", 2 },
            { "[npc gift disallowance]", 1 }, { "[usable first growtype]", 1 }, { "[arad_use]", 1 },
            { "[evolution creature]", 1 }, { "[type]", 1 }, { "[portable disjoint]", 1 }, { "[shop doll]", 1 },
            { "[unseal scroll level limit]", 1 }, { "[monstercard bind]", 1 }, { "[alchemist extraction]", 1 },
            { "[enchanter extraction]", 1 }, { "[doll_controller extraction]", 1 }, { "[unlimited waste]", 1 },
            { "[usable game server type]", 1 }, { "[levelup range]", 1 }, { "[lottery use cost]", 1 },
            { "[chat notice gold]", 2 },
        };

        private static readonly Dictionary<string, int> EquStrictInt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "[avatar func filter]", 1 }, { "[npc gift disallowance]", 1 }, { "[epic routing]", 1 },
        };

        public PvfCheckService(ConfigService config, PvfService pvf)
        {
            _config = config;
            _pvf = pvf;
        }

        public Dictionary<string, object> Poll(int since = 0) { return _job.Snapshot(since); }

        public Dictionary<string, object> Cancel()
        {
            _job.RequestCancel();
            return _job.Snapshot();
        }

        public Dictionary<string, object> Start(string pvfPath)
        {
            string path = (pvfPath ?? "").Trim();
            if (path.Length == 0)
            {
                var meta = _pvf.CurrentMeta;
                if (meta != null) path = meta.PvfPath ?? "";
            }
            if (path.Length == 0 || !File.Exists(path))
                throw new FileNotFoundException("请选择要检测的 PVF 文件" + (path.Length > 0 ? "（找不到 " + path + "）" : ""));

            _job.EnsureIdle();
            _job.Reset("pvf_check");
            _job.Update(true, "open", "正在读取 PVF 头...", 0, 100);
            string target = path;
            var t = new Thread((ThreadStart)delegate
            {
                try
                {
                    var findings = Run(target);
                    if (_job.IsCancelled)
                    {
                        _job.Update(false, "cancelled", "已取消", 0, 0, "cancelled");
                        return;
                    }
                    int fatal = 0, error = 0;
                    foreach (var f in findings)
                    {
                        string lv = (string)f["level"];
                        if (lv == "fatal") fatal++;
                        else if (lv == "error") error++;
                        _job.AddItem(f);
                    }
                    string msg = findings.Count == 0
                        ? "检测完成：未发现会导致服务端加载失败的错误"
                        : string.Format("检测完成：致命 {0} 处，错误 {1} 处，提示 {2} 处{3}", fatal, error, findings.Count - fatal - error,
                            findings.Count >= MaxFindings ? "（结果过多，只显示前 " + MaxFindings + " 条）" : "");
                    LogService.Append("PVF 炸弹检测 " + Path.GetFileName(target) + "：" + msg, fatal > 0 ? "warn" : "info", "pvf");
                    _job.Update(false, "done", msg, 100, 100, "done");
                }
                catch (Exception ex)
                {
                    _job.Update(false, "error", ex.Message, 0, 0, "error", ex.Message);
                }
            })
            { IsBackground = true, Name = "pvf-check" };
            t.Start();
            return _job.Snapshot();
        }

        // ================================================================== 主流程

        private sealed class Entry
        {
            public uint Fn;
            public string Name;
            public int Size;
            public int Aligned;
            public uint Crc;
            public uint Offset;
            public bool CrcOk;
            public bool Readable;
            public byte[] Data;
        }

        private sealed class Ctx
        {
            public List<Dictionary<string, object>> Findings = new List<Dictionary<string, object>>();
            public Dictionary<string, int> PerFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, Entry> Files = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            public string[] Strings = new string[0];
            public int StringCount;
            public Func<Entry, byte[]> Load;
            public bool Full { get { return Findings.Count >= MaxFindings; } }
        }

        private List<Dictionary<string, object>> Run(string path)
        {
            var ctx = new Ctx();
            string encName = PvfService.DetectPvfEncoding(path);
            Encoding enc = DnfEncoding.GetEncodingByName(encName);

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var br = new BinaryReader(fs))
            {
                long fileLen = fs.Length;
                if (fileLen < 24) { Add(ctx, "fatal", "文件头", "", 0, "", "文件只有 " + fileLen + " 字节，不是 PVF", "服务端无法打开 PVF"); return ctx.Findings; }

                int uuidLen = br.ReadInt32();
                if (uuidLen < 0 || uuidLen >= 0x104 || 4 + uuidLen + 16 > fileLen)
                {
                    Add(ctx, "fatal", "文件头", "", 0, "", "头部标识长度 " + uuidLen + " 非法（服务端 _fread_str 要求 < 0x104）", "服务端无法打开 PVF");
                    return ctx.Findings;
                }
                br.ReadBytes(uuidLen);
                br.ReadInt32(); // revision
                int treeLen = br.ReadInt32();
                uint treeCrc = br.ReadUInt32();
                int fileCount = br.ReadInt32();
                long headerSize = 4 + uuidLen + 16 + (long)treeLen;
                if (treeLen <= 0 || headerSize > fileLen || fileCount < 0)
                {
                    Add(ctx, "fatal", "目录树", "", 4 + uuidLen + 4, "", string.Format("目录树长度 {0} / 文件数 {1} 超出文件范围", treeLen, fileCount), "服务端无法打开 PVF");
                    return ctx.Findings;
                }
                if ((treeLen & 3) != 0)
                {
                    Add(ctx, "fatal", "目录树", "", 4 + uuidLen + 4, "", "目录树长度 " + treeLen + " 不是 4 的倍数（_decrypt_N_crc32 直接失败）", "服务端无法打开 PVF");
                    return ctx.Findings;
                }

                _job.Update(true, "tree", "正在校验目录树...", 3, 100);
                byte[] tree = PvfService.DecryptBytes(br.ReadBytes(treeLen), treeCrc);
                uint treeCalc = Crc32Seeded((uint)fileCount, tree, 0, tree.Length);
                if (treeCalc != treeCrc)
                {
                    Add(ctx, "fatal", "目录树", "", 4 + uuidLen + 12, "",
                        string.Format("目录树 CRC 不符（记录 0x{0:X8}，实际 0x{1:X8}）", treeCrc, treeCalc),
                        "服务端 PackSet::open 返回 PACK_ERROR，整个 PVF 打不开");
                }

                // ---- 目录项
                var entries = new List<Entry>(Math.Max(0, Math.Min(fileCount, 500000)));
                int pos = 0;
                for (int i = 0; i < fileCount; i++)
                {
                    if (pos + 8 > tree.Length) { Add(ctx, "fatal", "目录树", "", pos, "", string.Format("第 {0}/{1} 个目录项越界（目录树被截断）", i, fileCount), "服务端读目录时越界"); break; }
                    uint fn = BitConverter.ToUInt32(tree, pos); pos += 4;
                    int nameLen = BitConverter.ToInt32(tree, pos); pos += 4;
                    if (nameLen < 0 || nameLen > 0x400 || pos + nameLen + 12 > tree.Length)
                    {
                        Add(ctx, "fatal", "目录树", "", pos - 4, "", string.Format("第 {0} 个目录项文件名长度 {1} 非法", i, nameLen), "服务端读目录时越界");
                        break;
                    }
                    string name = Encoding.ASCII.GetString(tree, pos, nameLen).Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                    pos += nameLen;
                    var e = new Entry
                    {
                        Fn = fn, Name = name,
                        Size = BitConverter.ToInt32(tree, pos),
                        Crc = BitConverter.ToUInt32(tree, pos + 4),
                        Offset = BitConverter.ToUInt32(tree, pos + 8),
                    };
                    pos += 12;
                    e.Aligned = (int)((e.Size + 3L) & ~3L);
                    if (e.Size < 0 || headerSize + e.Offset + (long)e.Aligned > fileLen)
                    {
                        Add(ctx, "error", "文件越界", name, e.Offset, "",
                            string.Format("数据区越界：偏移 {0}，大小 {1}，PVF 只有 {2} 字节", e.Offset, e.Size, fileLen),
                            "服务端读取该文件 fread 失败");
                        e.Readable = false;
                    }
                    else e.Readable = true;

                    if (ctx.Files.ContainsKey(name))
                        Add(ctx, "warn", "重复文件", name, 0, "", "目录中有同名文件，服务端只会命中其中一个", "");
                    else
                        ctx.Files[name] = e;
                    entries.Add(e);
                }

                Func<Entry, byte[]> load = delegate(Entry e)
                {
                    if (!e.Readable) return null;
                    if (e.Aligned == 0) return new byte[0];
                    fs.Seek(headerSize + e.Offset, SeekOrigin.Begin);
                    byte[] dec = PvfService.DecryptBytes(br.ReadBytes(e.Aligned), e.Crc);
                    return dec;
                };
                ctx.Load = delegate(Entry e)
                {
                    byte[] d = load(e);
                    if (d != null && d.Length > e.Size) Array.Resize(ref d, e.Size);
                    return d;
                };

                // ---- 字符串表（脚本结构检查要用）
                _job.Update(true, "strings", "正在读取字符串表...", 5, 100);
                Entry st;
                byte[] stData = ctx.Files.TryGetValue("stringtable.bin", out st) ? ctx.Load(st) : null;
                if (stData == null || stData.Length < 4)
                {
                    Add(ctx, "fatal", "缺少文件", "stringtable.bin", 0, "", "缺少 stringtable.bin 或无法读取", "所有脚本的字符串都无法解析");
                }
                else
                {
                    ctx.StringCount = (int)Math.Min(BitConverter.ToUInt32(stData, 0), int.MaxValue);
                    ctx.Strings = PvfService.LoadStringTable(stData, enc);
                    if ((long)ctx.StringCount * 4 + 4 > stData.Length)
                        Add(ctx, "fatal", "字符串表", "stringtable.bin", 0, "", "stringtable.bin 记录的字符串数 " + ctx.StringCount + " 超出文件长度", "字符串索引全部错位");
                }

                // ---- 逐文件解密 + CRC + 脚本结构（按数据偏移顺序读，减少寻道；只缓存 .lst）
                var ordered = new List<Entry>(entries);
                ordered.Sort((a, b) => a.Offset.CompareTo(b.Offset));
                int done = 0;
                foreach (var e in ordered)
                {
                    if (_job.IsCancelled) return ctx.Findings;
                    done++;
                    if (done % 4000 == 0)
                        _job.Update(true, "crc", string.Format("正在校验文件 CRC 与脚本结构 {0}/{1}...", done, ordered.Count), 8 + done * 70 / Math.Max(1, ordered.Count), 100);
                    if (!e.Readable) continue;
                    byte[] dec = load(e);
                    if (dec == null) continue;
                    uint calc = Crc32Seeded(e.Fn, dec, 0, dec.Length);
                    e.CrcOk = calc == e.Crc;
                    if (!e.CrcOk)
                    {
                        Add(ctx, "error", "CRC 校验失败", e.Name, 0, "",
                            string.Format("文件 CRC 不符（记录 0x{0:X8}，实际 0x{1:X8}，编号 {2}）", e.Crc, calc, e.Fn),
                            "服务端 get_content 报 \"CRC failed\"，该文件读不出来");
                        continue;
                    }
                    if (!IsScriptName(e.Name) || ctx.Full) continue;
                    if (dec.Length > e.Size) Array.Resize(ref dec, e.Size);
                    e.Data = dec;
                    CheckTokens(ctx, e);
                    e.Data = e.Name.EndsWith(".lst") ? dec : null;
                }

                if (_job.IsCancelled) return ctx.Findings;
                RunTail(ctx);
            }

            // 排序：致命 → 错误 → 提示
            ctx.Findings.Sort((a, b) =>
            {
                int c = Rank((string)a["level"]).CompareTo(Rank((string)b["level"]));
                if (c != 0) return c;
                return string.CompareOrdinal((string)a["file"], (string)b["file"]);
            });
            return ctx.Findings;
        }

        private void RunTail(Ctx ctx)
        {
            // ---- 启动必读列表
            foreach (var req in RequiredLists)
            {
                Entry e;
                if (!ctx.Files.TryGetValue(req, out e))
                    Add(ctx, "fatal", "缺少文件", req, 0, "", "服务端启动必读文件不存在", "CDataManager::init 加载失败，服务端起不来");
                else if (!e.CrcOk)
                    Escalate(ctx, req, "服务端启动必读文件读不出来（CRC 失败），服务端起不来");
            }

            // ---- 道具表 / 技能表
            if (!_job.IsCancelled && !ctx.Full)
            {
                _job.Update(true, "items", "正在按服务端规则检查装备/道具脚本...", 82, 100);
                CheckItemList(ctx, "equipment/equipment.lst", "equipment/", false);
                CheckItemList(ctx, "stackable/stackable.lst", "stackable/", true);
                _job.Update(true, "skills", "正在检查职业技能表...", 92, 100);
                CheckSkills(ctx);
                CheckOtherLists(ctx);
            }

        }

        private static int Rank(string lv)
        {
            return lv == "fatal" ? 0 : lv == "error" ? 1 : 2;
        }

        private static bool IsScriptName(string name)
        {
            string ext = Path.GetExtension(name ?? "");
            if (string.IsNullOrEmpty(ext)) return false;
            switch (ext.ToLowerInvariant())
            {
                case ".bin": case ".ani": case ".img": case ".npk": case ".ogg": case ".wav": case ".txt":
                case ".png": case ".jpg": case ".str": case ".nut": case ".xml": case ".ui": case ".kor": case ".chn":
                    return false;
            }
            return true;
        }

        // ================================================================== 二进制脚本 token 结构

        private sealed class Tok
        {
            public byte Type;
            public int Value;
            public int Offset;
        }

        private static string TokenTypeName(int t)
        {
            switch (t)
            {
                case 2: return "整数";
                case 3: return "整数(扩展)";
                case 4: return "浮点";
                case 5: return "标签";
                case 6: return "命令";
                case 7: return "字符串";
                case 8: return "命令分隔";
                case 9: return "链接编号";
                case 10: return "链接字符串";
            }
            return "未知类型" + t;
        }

        /// <summary>解析二进制脚本为 token 列表；结构错误直接记录。返回 null 表示不是二进制脚本。</summary>
        private List<Tok> Tokenize(Ctx ctx, Entry e, bool report)
        {
            byte[] d = e.Data ?? (ctx.Load != null && e.CrcOk ? ctx.Load(e) : null);
            if (d == null || d.Length < 2 || d[0] != 0xB0 || d[1] != 0xD0) return null;
            var list = new List<Tok>((d.Length - 2) / 5);
            int bad = 0;
            for (int p = 2; p + 5 <= d.Length; p += 5)
            {
                var t = new Tok { Type = d[p], Value = BitConverter.ToInt32(d, p + 1), Offset = p };
                if (report && bad < 3)
                {
                    if (t.Type < 2 || t.Type > 10)
                    {
                        AddAt(ctx, "error", "非法 token", e.Name, p, list, "token 类型字节 " + t.Type + " 不存在（合法 2~10）", "脚本从此处开始无法解析");
                        bad++;
                    }
                    else if ((t.Type == 5 || t.Type == 6 || t.Type == 7 || t.Type == 8 || t.Type == 10) && ctx.StringCount > 0 &&
                             (t.Value < 0 || t.Value >= ctx.StringCount))
                    {
                        AddAt(ctx, "error", "字符串越界", e.Name, p, list,
                            string.Format("{0} 引用字符串 #{1}，stringtable 只有 {2} 条", TokenTypeName(t.Type), t.Value, ctx.StringCount),
                            "读到乱码或越界，标签/路径失效");
                        bad++;
                    }
                }
                list.Add(t);
            }
            if (report && ((d.Length - 2) % 5) != 0)
                AddAt(ctx, "warn", "token 残缺", e.Name, d.Length - ((d.Length - 2) % 5), list,
                    string.Format("文件末尾多出 {0} 字节，不足一个 token", (d.Length - 2) % 5), "");
            return list;
        }

        private string Str(Ctx ctx, int i)
        {
            return i >= 0 && i < ctx.Strings.Length ? (ctx.Strings[i] ?? "") : "";
        }

        private void CheckTokens(Ctx ctx, Entry e)
        {
            // 只检查服务端解析器真正会出错的内容（token 类型 / 字符串越界 / 残缺）。
            // 标签配对不做：官方脚本大量复用同名标签（如 [TRIGGER] 既做块又做标记），服务端按标签查找，不校验配对，实测全是误报。
            Tokenize(ctx, e, true);
        }

        // ================================================================== 道具表

        private sealed class ScriptView
        {
            public List<Tok> Toks;
            public Dictionary<string, List<int>> TagAt = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        }

        private ScriptView View(Ctx ctx, Entry e)
        {
            var toks = Tokenize(ctx, e, false);
            if (toks == null) return null;
            var v = new ScriptView { Toks = toks };
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Type != 5) continue;
                string s = Str(ctx, toks[i].Value);
                List<int> l;
                if (!v.TagAt.TryGetValue(s, out l)) { l = new List<int>(); v.TagAt[s] = l; }
                l.Add(i);
            }
            return v;
        }

        private static bool IsNumberTok(Tok t) { return t.Type == 2 || t.Type == 3 || t.Type == 4; }

        private static int IntOf(Tok t)
        {
            if (t.Type == 4) return (int)BitConverter.ToSingle(BitConverter.GetBytes(t.Value), 0);
            return t.Value;
        }

        private List<KeyValuePair<int, string>> ReadLst(Ctx ctx, Entry e)
        {
            var list = new List<KeyValuePair<int, string>>();
            var toks = Tokenize(ctx, e, false);
            if (toks == null) return list;
            for (int i = 0; i + 1 < toks.Count; i += 2)
            {
                var a = toks[i];
                var b = toks[i + 1];
                if (a.Type == 2 && (b.Type == 7 || b.Type == 6)) list.Add(new KeyValuePair<int, string>(a.Value, Str(ctx, b.Value)));
                else if (b.Type == 2 && (a.Type == 7 || a.Type == 6)) list.Add(new KeyValuePair<int, string>(b.Value, Str(ctx, a.Value)));
            }
            return list;
        }

        private Entry Resolve(Ctx ctx, string baseDir, string rel)
        {
            string r = (rel ?? "").Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            Entry e;
            if (ctx.Files.TryGetValue(baseDir + r, out e)) return e;
            if (ctx.Files.TryGetValue(r, out e)) return e;
            return null;
        }

        private void CheckItemList(Ctx ctx, string lstName, string baseDir, bool stackable)
        {
            Entry lst;
            if (!ctx.Files.TryGetValue(lstName, out lst) || !lst.CrcOk) return;
            var seen = new Dictionary<int, string>();
            var strict = stackable ? StkStrictInt : EquStrictInt;
            string what = stackable ? "道具" : "装备";

            foreach (var kv in ReadLst(ctx, lst))
            {
                if (_job.IsCancelled || ctx.Full) return;
                string prev;
                if (seen.TryGetValue(kv.Key, out prev))
                    Add(ctx, "warn", "编号重复", lstName, 0, "", string.Format("{0}编号 {1} 重复：{2} / {3}，后者覆盖前者", what, kv.Key, prev, kv.Value), "", kv.Key);
                seen[kv.Key] = kv.Value;

                Entry f = Resolve(ctx, baseDir, kv.Value);
                if (f == null)
                {
                    Add(ctx, "fatal", "文件缺失", baseDir + kv.Value, 0, "",
                        string.Format("{0} 里 {1} 号{2}指向的文件不存在", lstName, kv.Key, what),
                        "load_item_files 导入失败，服务端起不来", kv.Key);
                    continue;
                }
                if (!f.CrcOk || !f.Readable)
                {
                    Escalate(ctx, f.Name, what + "脚本读不出来，load_item_files 返回 false，服务端起不来", kv.Key);
                    continue;
                }
                var v = View(ctx, f);
                if (v == null)
                {
                    Add(ctx, "fatal", "不是脚本", f.Name, 0, "", what + "文件不是二进制脚本（缺 B0 D0 头）", "导入失败，服务端起不来", kv.Key);
                    continue;
                }

                // 顶层（不在任何块内）出现的严格数字标签
                var depthOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tag in v.TagAt.Keys)
                    if (tag.StartsWith("[/")) depthOpen.Add("[" + tag.Substring(2));
                int depth = 0;
                var openStack = new List<string>();
                for (int i = 0; i < v.Toks.Count; i++)
                {
                    var t = v.Toks[i];
                    if (t.Type != 5) continue;
                    string s = Str(ctx, t.Value);
                    if (s.StartsWith("[/"))
                    {
                        int k = openStack.LastIndexOf("[" + s.Substring(2));
                        if (k >= 0) { openStack.RemoveRange(k, openStack.Count - k); depth = openStack.Count; }
                        continue;
                    }
                    if (depthOpen.Contains(s)) { openStack.Add(s); depth = openStack.Count; }
                    int need;
                    if (depth == 0 || (depth == 1 && openStack[0].Equals(s, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (strict.TryGetValue(s, out need))
                        {
                            for (int n = 1; n <= need; n++)
                            {
                                if (i + n >= v.Toks.Count || !IsNumberTok(v.Toks[i + n]))
                                {
                                    var bt = i + n < v.Toks.Count ? v.Toks[i + n] : null;
                                    AddAt(ctx, "fatal", "数值格式", f.Name, bt != null ? bt.Offset : t.Offset, v.Toks.GetRange(0, i + 1),
                                        string.Format("{0} 后第 {1} 个值应为数字，实际是{2}", s, n,
                                            bt == null ? "文件结尾" : TokenTypeName(bt.Type) + (bt.Type == 7 || bt.Type == 5 ? " \"" + Str(ctx, bt.Value) + "\"" : "")),
                                        "Import" + (stackable ? "Stackable" : "Equipment") + "Script 返回 false，服务端起不来", kv.Key);
                                    break;
                                }
                            }
                        }
                    }
                }

                if (stackable) CheckStackableVerify(ctx, f, v, kv.Key);
            }
        }

        /// <summary>CStackableItem::verify 的两条硬规则。</summary>
        private void CheckStackableVerify(Ctx ctx, Entry f, ScriptView v, int id)
        {
            int stackLimit = ServerItemRules.DefaultStackLimit;
            int period = 0;
            string stkType = "";
            List<int> at;
            if (v.TagAt.TryGetValue("[stack limit]", out at) && at[0] + 1 < v.Toks.Count && IsNumberTok(v.Toks[at[0] + 1]))
                stackLimit = IntOf(v.Toks[at[0] + 1]);
            if (v.TagAt.TryGetValue("[usable period]", out at) && at[0] + 1 < v.Toks.Count && IsNumberTok(v.Toks[at[0] + 1]))
                period = IntOf(v.Toks[at[0] + 1]);
            if (v.TagAt.TryGetValue("[stackable type]", out at) && at[0] + 1 < v.Toks.Count)
                stkType = Str(ctx, v.Toks[at[0] + 1].Value).ToLowerInvariant();

            if (period != 0 && stackLimit != 1)
            {
                Add(ctx, "fatal", "道具校验", f.Name, v.TagAt["[usable period]"].Count > 0 ? v.Toks[v.TagAt["[usable period]"][0]].Offset : 0, "[usable period]",
                    string.Format("有使用期限 [usable period]={0}，但堆叠上限是 {1}（必须为 1，未写 [stack limit] 时默认 9999999）", period, stackLimit),
                    "CStackableItem::verify 失败，服务端起不来", id);
            }
            if (stkType == "[booster]" || stkType == "[cera booster]")
            {
                List<int> bi;
                bool empty = !v.TagAt.TryGetValue("[booster info]", out bi);
                if (!empty)
                {
                    int i = bi[0] + 1;
                    empty = i >= v.Toks.Count || (v.Toks[i].Type == 5 && Str(ctx, v.Toks[i].Value).StartsWith("[/booster info"));
                }
                if (empty)
                    Add(ctx, "fatal", "道具校验", f.Name, 0, "[booster info]",
                        "礼包类型为 " + stkType + "，但没有 [booster info] 或内容为空",
                        "CStackableItem::verify 失败，服务端起不来", id);
            }
        }

        // ================================================================== 技能表（CDataManager::Verify）

        private void CheckSkills(Ctx ctx)
        {
            Entry list;
            if (!ctx.Files.TryGetValue("skill/skilllist.lst", out list) || !list.CrcOk) return;
            foreach (var job in ReadLst(ctx, list))
            {
                if (ctx.Full) return;
                if (job.Key < 0 || job.Key > 10) continue; // Verify 只检查 11 个职业
                Entry jl = Resolve(ctx, "skill/", job.Value);
                if (jl == null)
                {
                    Add(ctx, "fatal", "文件缺失", "skill/" + job.Value, 0, "", "skilllist.lst 中职业 " + job.Key + " 的技能列表不存在", "技能加载失败，服务端起不来");
                    continue;
                }
                if (!jl.CrcOk) continue;
                string dir = jl.Name.Contains("/") ? jl.Name.Substring(0, jl.Name.LastIndexOf('/') + 1) : "skill/";
                foreach (var sk in ReadLst(ctx, jl))
                {
                    if (ctx.Full) return;
                    Entry sf = Resolve(ctx, dir, sk.Value) ?? Resolve(ctx, "skill/", sk.Value);
                    if (sf == null)
                    {
                        Add(ctx, "error", "文件缺失", dir + sk.Value, 0, "", string.Format("{0} 中技能 {1} 指向的文件不存在", jl.Name, sk.Key), "该技能加载失败", sk.Key);
                        continue;
                    }
                    if (!sf.CrcOk) continue;
                    var v = View(ctx, sf);
                    if (v == null) continue;
                    // STSkillScript::m_34 默认 1（不写标签没事），只有显式写 0 才会让 Verify 失败
                    List<int> at;
                    if (!v.TagAt.TryGetValue("[required level range]", out at)) continue;
                    if (at[0] + 1 < v.Toks.Count && IsNumberTok(v.Toks[at[0] + 1]) && IntOf(v.Toks[at[0] + 1]) == 0)
                        Add(ctx, "fatal", "技能校验", sf.Name, v.Toks[at[0]].Offset, "[required level range]",
                            string.Format("职业 {0} 技能 {1} 的 [required level range] 为 0", job.Key, sk.Key),
                            "CDataManager::Verify 输出 \"Verifying Skills fail\"，服务端启动失败", sk.Key);
                }
            }
        }

        /// <summary>其它 .lst：引用文件缺失（对应加载器一般直接返回 false）。</summary>
        private void CheckOtherLists(Ctx ctx)
        {
            foreach (var e in new List<Entry>(ctx.Files.Values))
            {
                if (ctx.Full || _job.IsCancelled) return;
                if (!e.Name.EndsWith(".lst") || !e.CrcOk) continue;
                if (e.Name == "equipment/equipment.lst" || e.Name == "stackable/stackable.lst" || e.Name == "skill/skilllist.lst") continue;
                if (e.Name == "n_string.lst") continue;
                string dir = e.Name.Contains("/") ? e.Name.Substring(0, e.Name.LastIndexOf('/') + 1) : "";
                int missing = 0;
                string sample = "";
                foreach (var kv in ReadLst(ctx, e))
                {
                    if (string.IsNullOrEmpty(kv.Value) || !PathLike.IsMatch(kv.Value)) continue; // 名称表（itemname.lst 等）不是文件列表
                    if (Resolve(ctx, dir, kv.Value) == null)
                    {
                        missing++;
                        if (missing <= 3) sample += (sample.Length > 0 ? "、" : "") + kv.Key + ":" + kv.Value;
                    }
                }
                if (missing > 0)
                {
                    // loadRDARScriptListFile 只登记路径、脚本按需加载，缺文件不会让启动失败；
                    // 真用到该编号时（刷怪/放物件/进图）才会读失败，所以只给提示。
                    Add(ctx, "warn", "文件缺失", e.Name, 0, "",
                        string.Format("有 {0} 个条目指向的文件不存在，例如 {1}", missing, sample),
                        "用到这些编号时加载失败（可能掉线或物件不出现），不影响服务端启动");
                }
            }
        }

        // ================================================================== 结果

        private void Escalate(Ctx ctx, string file, string impact, int itemId = 0)
        {
            foreach (var f in ctx.Findings)
            {
                if (string.Equals((string)f["file"], file, StringComparison.OrdinalIgnoreCase) && (string)f["category"] == "CRC 校验失败")
                {
                    f["level"] = "fatal";
                    f["level_zh"] = "致命";
                    f["impact"] = impact;
                    if (itemId > 0) f["item_id"] = itemId;
                    return;
                }
            }
            Add(ctx, "fatal", "无法读取", file, 0, "", "文件数据越界或 CRC 失败", impact, itemId);
        }

        private void AddAt(Ctx ctx, string level, string category, string file, int offset, List<Tok> before, string detail, string impact, int itemId = 0)
        {
            string section = "";
            int tagNo = 0;
            if (before != null)
            {
                for (int i = before.Count - 1; i >= 0; i--)
                {
                    if (before[i].Type != 5) continue;
                    if (section.Length == 0) section = Str(ctx, before[i].Value);
                    tagNo++;
                }
            }
            if (section.Length > 0) detail = string.Format("{0}（位于第 {1} 个标签 {2} 内）", detail, tagNo, section);
            Add(ctx, level, category, file, offset, section, detail, impact, itemId);
        }

        private void Add(Ctx ctx, string level, string category, string file, long offset, string section, string detail, string impact, int itemId = 0)
        {
            if (ctx.Full) return;
            int n;
            string key = (file ?? "") + "|" + category;
            ctx.PerFile.TryGetValue(key, out n);
            if (n >= MaxPerFile) return;
            ctx.PerFile[key] = n + 1;
            ctx.Findings.Add(new Dictionary<string, object>
            {
                { "level", level },
                { "level_zh", level == "fatal" ? "致命" : level == "error" ? "错误" : "提示" },
                { "category", category },
                { "file", file ?? "" },
                { "offset", offset },
                { "offset_hex", "0x" + offset.ToString("X") },
                { "section", section ?? "" },
                { "detail", detail ?? "" },
                { "impact", impact ?? "" },
                { "item_id", itemId },
            });
        }

        // ================================================================== CRC32（服务端 _decrypt_N_crc32 口径：种子续算）

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        public static uint Crc32Seeded(uint seed, byte[] data, int off, int len)
        {
            uint crc = ~seed;
            for (int i = off; i < off + len; i++)
                crc = (crc >> 8) ^ CrcTable[(data[i] ^ crc) & 0xff];
            return ~crc;
        }
    }
}

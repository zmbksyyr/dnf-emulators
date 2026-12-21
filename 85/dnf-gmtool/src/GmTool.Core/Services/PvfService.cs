using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    public sealed partial class PvfService
    {
        private readonly ConfigService _config;
        private readonly object _lock = new object();
        private readonly BackgroundJob _importJob = new BackgroundJob();

        private readonly Dictionary<int, PvfItemEntry> _items = new Dictionary<int, PvfItemEntry>();
        private readonly Dictionary<int, string> _magicSeals = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _dungeons = new Dictionary<int, string>();
        private readonly List<Dictionary<string, object>> _quests = new List<Dictionary<string, object>>();
        private readonly Dictionary<int, Dictionary<string, object>> _jobDict = new Dictionary<int, Dictionary<string, object>>();
        private readonly List<long> _expTable = new List<long>();
        private readonly HashSet<int> _avatarIds = new HashSet<int>();
        private readonly List<PvfItemEntry> _orderedItems = new List<PvfItemEntry>();
        private List<Dictionary<string, object>> _catalogCategories = new List<Dictionary<string, object>>();

        private PvfCacheMeta _currentMeta;
        private bool _loaded;
        private int _stkCount;
        private int _equCount;
        private bool _loadDetail;

        private static readonly Dictionary<string, string> EquCategoryZh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "[weapon]", "武器" },
            { "[title name]", "称号" },
            { "[coat]", "上衣" },
            { "[shoulder]", "头肩" },
            { "[pants]", "下装" },
            { "[shoes]", "鞋" },
            { "[waist]", "腰带" },
            { "[amulet]", "项链" },
            { "[wrist]", "手镯" },
            { "[ring]", "戒指" },
            { "[support]", "辅助装备" },
            { "[magic stone]", "魔法石" },
            { "[artifact red]", "红宠物装备" },
            { "[artifact blue]", "蓝宠物装备" },
            { "[artifact green]", "绿宠物装备" },
            { "[creature]", "宠物" },
            { "[aura avatar]", "光环" },
            { "[aurora avatar]", "光环" },
            { "[skin avatar]", "皮肤" },
            { "[cap avatar]", "帽子装扮" },
            { "[hat avatar]", "帽子装扮" },
            { "[hair avatar]", "头发装扮" },
            { "[face avatar]", "脸部装扮" },
            { "[neck avatar]", "胸部装扮" },
            { "[breast avatar]", "胸部装扮" },
            { "[coat avatar]", "上衣装扮" },
            { "[pants avatar]", "下装装扮" },
            { "[waist avatar]", "腰带装扮" },
            { "[shoes avatar]", "鞋子装扮" },
        };

        // Server CInventory::GetItemType + ImportStackableScript mapping:
        // 1=Material->3, 2=MaterialExpertJob->10, 8=Quest->4, 9=Creature(stk)->7, 0x14=AvatarEmblem->9, all other stackables->2.
        private static readonly Dictionary<string, KeyValuePair<int, string>> StkCategoryMap =
            new Dictionary<string, KeyValuePair<int, string>>(StringComparer.OrdinalIgnoreCase)
            {
                { "[waste]", new KeyValuePair<int, string>(2, "消耗品") },
                { "[throw]", new KeyValuePair<int, string>(2, "投掷消耗品") },
                { "[feed]", new KeyValuePair<int, string>(2, "宠物饲料") },
                { "[creature food]", new KeyValuePair<int, string>(2, "宠物饲料") },
                { "[unlimited waste]", new KeyValuePair<int, string>(2, "无限消耗品") },
                { "[town and dungeon]", new KeyValuePair<int, string>(2, "城镇地下城道具") },
                { "[unlimited town and dungeon]", new KeyValuePair<int, string>(2, "无限消耗品") },
                { "[teleport potion]", new KeyValuePair<int, string>(2, "移动药剂") },
                { "[expert town potion]", new KeyValuePair<int, string>(2, "副职业药剂") },
                { "[booster]", new KeyValuePair<int, string>(2, "礼包/魔盒") },
                { "[booster random]", new KeyValuePair<int, string>(2, "随机礼盒") },
                { "[booster selection]", new KeyValuePair<int, string>(2, "自选礼盒") },
                { "[cera package]", new KeyValuePair<int, string>(2, "商城礼包") },
                { "[usable cera package]", new KeyValuePair<int, string>(2, "可使用礼包") },
                { "[cera booster]", new KeyValuePair<int, string>(2, "点券魔盒") },
                { "[cera]", new KeyValuePair<int, string>(2, "商城道具") },
                { "[upgradable legacy]", new KeyValuePair<int, string>(2, "传承礼盒") },
                { "[multi upgradable legacy]", new KeyValuePair<int, string>(2, "传承礼盒") },
                { "[multi upgradable legacy bonus cera]", new KeyValuePair<int, string>(2, "点券传承礼盒") },
                { "[random upgradable legacy]", new KeyValuePair<int, string>(2, "随机传承礼盒") },
                { "[legacy]", new KeyValuePair<int, string>(2, "传承礼盒") },
                { "[stackable legacy]", new KeyValuePair<int, string>(2, "传承礼盒") },
                { "[random box]", new KeyValuePair<int, string>(2, "礼盒") },
                { "[material]", new KeyValuePair<int, string>(3, "材料") },
                { "[craft]", new KeyValuePair<int, string>(3, "材料") },
                { "[compound]", new KeyValuePair<int, string>(3, "材料") },
                { "[multi use]", new KeyValuePair<int, string>(2, "复合消耗品") },
                { "[material expert job]", new KeyValuePair<int, string>(10, "副职业材料") },
                { "[expert material]", new KeyValuePair<int, string>(10, "副职业材料") },
                { "[quest]", new KeyValuePair<int, string>(4, "任务物品") },
                { "[quest receive]", new KeyValuePair<int, string>(2, "任务礼盒") },
                { "[recipe]", new KeyValuePair<int, string>(2, "设计图") },
                { "[expert recipe]", new KeyValuePair<int, string>(2, "副职业设计图") },
                { "[avatar emblem]", new KeyValuePair<int, string>(9, "徽章") },
                { "[emblem]", new KeyValuePair<int, string>(9, "徽章") },
                { "[enchant waste]", new KeyValuePair<int, string>(2, "宝珠/附魔消耗") },
                { "[card]", new KeyValuePair<int, string>(3, "附魔卡片") },
                { "[bead]", new KeyValuePair<int, string>(2, "宝珠") },
                { "[upgrade]", new KeyValuePair<int, string>(3, "材料/道具") },
                { "[upgrade limit cube]", new KeyValuePair<int, string>(2, "魔盒/魔方") },
                { "[contract]", new KeyValuePair<int, string>(2, "契约") },
                { "[disguise]", new KeyValuePair<int, string>(2, "伪装道具") },
                { "[global effect]", new KeyValuePair<int, string>(2, "全局效果") },
                { "[only effect]", new KeyValuePair<int, string>(2, "效果道具") },
                { "[tarot card]", new KeyValuePair<int, string>(2, "塔罗牌") },
                { "[tarot card lottery]", new KeyValuePair<int, string>(2, "塔罗牌礼盒") },
                { "[dye]", new KeyValuePair<int, string>(2, "染料") },
                { "[etc]", new KeyValuePair<int, string>(2, "其它道具") },
                { "[unlimited etc]", new KeyValuePair<int, string>(2, "无限杂物") },
                { "[set]", new KeyValuePair<int, string>(2, "套装礼盒") },
                { "[stackable]", new KeyValuePair<int, string>(2, "堆叠道具") },
                { "[creature expitem]", new KeyValuePair<int, string>(2, "成长胶囊/经验") },
                { "[creature]", new KeyValuePair<int, string>(7, "宠物消耗品") },
            };

        private static readonly string[] RarityNames =
        {
            "普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"
        };

        public PvfService(ConfigService config)
        {
            _config = config;
        }

        public bool IsLoaded { get { lock (_lock) return _loaded; } }
        public string CurrentMd5 { get { lock (_lock) return _currentMeta != null ? _currentMeta.Md5 : ""; } }
        public PvfCacheMeta CurrentMeta { get { lock (_lock) return _currentMeta; } }
        public int StkCount { get { lock (_lock) return _stkCount; } }
        public int EquCount { get { lock (_lock) return _equCount; } }

        public Dictionary<string, object> GetCacheStatus()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    { "loaded", _loaded },
                    { "pvf_loaded", _loaded },
                    { "current_md5", _currentMeta != null ? _currentMeta.Md5 : "" },
                    { "name", _currentMeta != null ? _currentMeta.Name : "" },
                    { "stk_num", _stkCount },
                    { "equ_num", _equCount },
                    { "load_detail", _loadDetail },
                    { "cache_dir", _config.PvfCacheDir },
                };
            }
        }

        public Dictionary<string, object> AutoLoadLast()
        {
            try
            {
                string lastMd5 = _config.GetString("pvf_last_md5", "");
                bool detail = _config.GetBool("pvf_load_detail", true);
                if (!StringHelper.IsNullOrWhiteSpace(lastMd5))
                {
                    if (HasCache(lastMd5))
                    {
                        return UseCache(lastMd5, detail);
                    }
                }

                // Fallback: load newest valid cache if only one exists or any exists
                var list = ScanCacheMetas();
                if (list.Count > 0)
                {
                    return UseCache(list[0].Md5, detail);
                }
            }
            catch (Exception ex)
            {
                LogService.Append("自动加载 PVF 缓存失败: " + ex.Message, "warn", "pvf");
            }
            return GetCacheStatus();
        }

        public Dictionary<string, object> ListCaches()
        {
            var metas = ScanCacheMetas();
            string curMd5 = CurrentMd5;
            var rows = new List<Dictionary<string, object>>();
            foreach (var m in metas)
            {
                rows.Add(new Dictionary<string, object>
                {
                    { "md5", m.Md5 },
                    { "name", StringHelper.IsNullOrWhiteSpace(m.Name) ? "未命名" : m.Name },
                    { "pvf_path", m.PvfPath ?? "" },
                    { "encode", m.Encode ?? "big5" },
                    { "stk_num", m.StkCount },
                    { "equ_num", m.EquCount },
                    { "cache_size", m.CacheSize },
                    { "file_name", Path.GetFileName(m.CacheFile ?? "") },
                    { "exists", File.Exists(m.CacheFile ?? "") },
                    { "loaded", _loaded && string.Equals(curMd5, m.Md5, StringComparison.OrdinalIgnoreCase) },
                    { "create_time", m.CreatedAt ?? "" },
                    { "imported_text", m.CreatedAt ?? "" },
                });
            }

            return new Dictionary<string, object>
            {
                { "caches", rows },
                { "current_md5", curMd5 },
                { "cache_dir", _config.PvfCacheDir },
                { "load_detail", _config.GetBool("pvf_load_detail", true) },
                { "pvf_loaded", _loaded },
            };
        }

        public Dictionary<string, object> RenameCache(string keyword, string name)
        {
            string md5 = ResolveCacheMd5(keyword);
            if (string.IsNullOrEmpty(md5))
                throw new InvalidOperationException("未找到指定的 PVF 缓存");

            var meta = ReadMeta(md5);
            if (meta == null)
                throw new InvalidOperationException("缓存元数据不存在");

            meta.Name = (name ?? "").Trim();
            if (string.IsNullOrEmpty(meta.Name)) meta.Name = "未命名";
            WriteMeta(meta);

            lock (_lock)
            {
                if (_currentMeta != null && string.Equals(_currentMeta.Md5, md5, StringComparison.OrdinalIgnoreCase))
                    _currentMeta.Name = meta.Name;
            }
            return new Dictionary<string, object> { { "ok", true }, { "md5", md5 }, { "name", meta.Name } };
        }

        public Dictionary<string, object> DeleteCache(string keyword)
        {
            string md5 = ResolveCacheMd5(keyword);
            if (string.IsNullOrEmpty(md5))
                throw new InvalidOperationException("未找到指定的 PVF 缓存");
            if (_loaded && string.Equals(CurrentMd5, md5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("该缓存正在使用中，请先切换到其它缓存再删除");

            string gz = GetCacheFilePath(md5);
            string metaPath = GetMetaFilePath(md5);
            string binPath = GetBinCacheFilePath(md5);
            if (File.Exists(gz)) File.Delete(gz);
            if (File.Exists(metaPath)) File.Delete(metaPath);
            if (File.Exists(binPath)) File.Delete(binPath);
            string idxPath = GetIndexFilePath(md5);
            if (File.Exists(idxPath)) File.Delete(idxPath);
            return new Dictionary<string, object> { { "ok", true }, { "md5", md5 } };
        }

        private Dictionary<string, object> FinalizeUseCache(string resolved, CachePayload payload, bool useDetail)
        {
            var diskMeta = ReadMeta(resolved);
            if (diskMeta != null && !StringHelper.IsNullOrWhiteSpace(diskMeta.Name))
                payload.Meta.Name = diskMeta.Name;

            ApplyLoadedPayload(payload, useDetail);
            _config.SetValue("pvf_last_md5", resolved);
            _config.SetValue("pvf_load_detail", useDetail);
            _config.SaveConfig();

            LogService.Append(
                string.Format("已加载 PVF 缓存「{0}」: 消耗/材料 {1}, 装备 {2}, 魔封 {3}, 任务 {4}",
                    payload.Meta.Name, payload.Meta.StkCount, payload.Meta.EquCount,
                    _magicSeals.Count, _quests.Count),
                "info", "pvf");

            return new Dictionary<string, object>
            {
                { "md5", resolved },
                { "name", payload.Meta.Name ?? "未命名" },
                { "stk_num", payload.Meta.StkCount },
                { "equ_num", payload.Meta.EquCount },
                { "pvf_loaded", true },
            };
        }

        private Dictionary<string, object> TryUseBinaryCache(string resolved, string gzPath, bool useDetail)
        {
            string binPath = GetBinCacheFilePath(resolved);
            if (!File.Exists(binPath)) return null;
            try
            {
                // 老缓存以 gz 为准：bin 比 gz 旧说明过期；新缓存只有 bin
                if (File.Exists(gzPath) && File.GetLastWriteTimeUtc(binPath) < File.GetLastWriteTimeUtc(gzPath))
                    return null;
                CachePayload payload;
                if (TryReadBinaryCache(binPath, out payload) && payload != null)
                    return FinalizeUseCache(resolved, payload, useDetail);
            }
            catch { }
            return null;
        }

        public Dictionary<string, object> UseCache(string md5, bool useDetail = false)
        {
            string resolved = ResolveCacheMd5(md5);
            if (string.IsNullOrEmpty(resolved))
                throw new FileNotFoundException("未找到 PVF 缓存: " + md5);

            string gzPath = GetCacheFilePath(resolved);
            var fast = TryUseBinaryCache(resolved, gzPath, useDetail);
            if (fast != null) return fast;
            if (!File.Exists(gzPath))
                throw new FileNotFoundException("缓存文件不存在或已损坏，请重新导入 PVF: " + GetBinCacheFilePath(resolved));

            CachePayload payload;
            using (var fs = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var sr = new StreamReader(gz, Encoding.UTF8))
            using (var jr = new JsonTextReader(sr))
            {
                var ser = new JsonSerializer();
                payload = ser.Deserialize<CachePayload>(jr);
            }

            if (payload == null)
                throw new InvalidDataException("PVF 缓存损坏");

            try { WriteBinaryCache(GetBinCacheFilePath(resolved), payload); } catch { }
            return FinalizeUseCache(resolved, payload, useDetail);
        }

        public Dictionary<string, object> SetLoadDetail(bool useDetail)
        {
            lock (_lock)
            {
                _loadDetail = useDetail;
            }
            _config.SetValue("pvf_load_detail", useDetail);
            _config.SaveConfig();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "load_detail", useDetail },
            };
        }

        public Dictionary<string, object> ImportStatus() { return _importJob.Snapshot(); }
        public Dictionary<string, object> ImportCancel() { _importJob.RequestCancel(); return _importJob.Snapshot(); }

        public Dictionary<string, object> StartImportPvf(string pvfPath, string encode = "auto", string alias = "", bool autoFollow = false)
        {
            if (string.IsNullOrEmpty(pvfPath) || !File.Exists(pvfPath))
                throw new FileNotFoundException("PVF 文件不存在: " + pvfPath);
            _importJob.EnsureIdle("PVF 正在解析导入中，请稍候或先取消");
            _importJob.Reset("import", "pvf", 100, "正在校验文件 MD5...");

            var t = new Thread((ThreadStart)delegate
            {
                try
                {
                    var result = ImportPvfInternal(pvfPath, encode, alias, _importJob, autoFollow);
                    bool reused = result.ContainsKey("reused") && Convert.ToBoolean(result["reused"]);
                    string name = StringHelper.AsText(result.ContainsKey("name") ? result["name"] : null, "未命名");
                    int stk = result.ContainsKey("stk_num") ? StringHelper.AsInt(result["stk_num"]) : 0;
                    int equ = result.ContainsKey("equ_num") ? StringHelper.AsInt(result["equ_num"]) : 0;
                    string msg = string.Format("{0}「{1}」· 装备 {2} · 物品 {3}",
                        reused ? "已启用现有缓存" : "导入成功", name, equ, stk);
                    if (result.ContainsKey("parse_note")) msg += " · " + result["parse_note"];
                    _importJob.Update(state: "done", phase: "done", current: 100, total: 100, percent: 100, message: msg, result: result);
                }
                catch (OperationCanceledException)
                {
                    _importJob.Update(false, "cancelled", "已取消导入 PVF", 0, 100, "cancelled");
                }
                catch (Exception ex)
                {
                    LogService.Append("PVF 导入失败: " + ex.Message, "error", "pvf");
                    _importJob.Update(false, "error", ex.Message, 0, 100, "error", ex.Message);
                }
            }) { IsBackground = true, Name = "pvf-import" };
            t.Start();

            return _importJob.Snapshot();
        }

        public Dictionary<string, object> ImportPvf(string pvfPath, string encode = "big5", string alias = "")
        {
            return ImportPvfInternal(pvfPath, encode, alias, null);
        }

        private Dictionary<string, object> ImportPvfInternal(string pvfPath, string encode, string alias, BackgroundJob job, bool autoFollow = false)
        {
            if (string.IsNullOrEmpty(pvfPath) || !File.Exists(pvfPath))
                throw new FileNotFoundException("PVF 文件不存在: " + pvfPath);
            var swTotal = System.Diagnostics.Stopwatch.StartNew();

            // 1. 大小 + 修改时间没变 → 直接拿记住的 MD5，不读整个文件
            string md5 = LookupStampMd5(pvfPath);
            if (md5 != null && HasCache(md5))
                return UseExistingCache(md5, alias, job);

            // 2. 文件变了：用目录树指纹当缓存键（目录树里有每个文件的 CRC 和长度，等于整包内容指纹），
            //    只读几十 MB 的目录树，不用把几百 MB 全读一遍算 MD5。换回以前某一版时这里直接命中。
            if (md5 == null)
            {
                if (job != null) job.Update(true, "hash", "正在读取 PVF 目录树指纹...", 4, 100);
                md5 = ComputeTreeKey(pvfPath);
                if (HasCache(md5))
                {
                    RememberStamp(pvfPath, md5);
                    return UseExistingCache(md5, alias, job);
                }
            }

            string encName = string.IsNullOrEmpty(encode) ? "big5" : encode.Trim().ToLowerInvariant();
            if (encName == "auto")
                encName = DetectPvfEncoding(pvfPath);

            // 增量基准：同一路径上一版 → 当前已加载的。后台读，和解密目录树 / 字符串表同时进行（实测比串行快约 0.2 秒）
            string prevMd5 = PreviousMd5ForPath(pvfPath);
            string curMd5 = CurrentMd5;
            ParseBaseline baseline = null;
            var baselineThread = new Thread((ThreadStart)delegate
            {
                try
                {
                    baseline = LoadBaseline(prevMd5);
                    if (baseline == null && !string.IsNullOrEmpty(curMd5) && !string.Equals(curMd5, prevMd5, StringComparison.OrdinalIgnoreCase))
                        baseline = LoadBaseline(curMd5);
                }
                catch { baseline = null; }
            }) { IsBackground = true, Name = "pvf-baseline" };
            baselineThread.Start();
            Func<ParseBaseline> getBaseline = delegate { baselineThread.Join(); return baseline; };

            long tBaseline = swTotal.ElapsedMilliseconds;
            LogService.Append(string.Format("开始解析 PVF ({0}, {1})...", Path.GetFileName(pvfPath), encName), "info", "pvf");
            var outIndex = new ParseIndex();
            var stats = new ParseStats();
            var payload = ParsePvfToPayload(pvfPath, md5, encName, job, getBaseline, outIndex, stats);
            if (!StringHelper.IsNullOrWhiteSpace(alias))
                payload.Meta.Name = alias.Trim();

            long tParse = swTotal.ElapsedMilliseconds;
            if (job != null && job.IsCancelled) throw new OperationCanceledException();
            payload.Meta.Md5 = md5;
            long tMd5 = swTotal.ElapsedMilliseconds;

            if (job != null) job.Update(true, "save", "正在写入缓存...", 92, 100);
            Directory.CreateDirectory(_config.PvfCacheDir);
            string binPath = GetBinCacheFilePath(md5);
            WriteBinaryCache(binPath, payload);
            try { WriteParseIndex(GetIndexFilePath(md5), outIndex); } catch { }

            // 先让工具用上新数据，再写较慢的 gz 备份
            ApplyLoadedPayload(payload, _config.GetBool("pvf_load_detail", true));
            long tApply = swTotal.ElapsedMilliseconds;

            // 只写二进制缓存（以前还写一份 gz 版 JSON，要 0.8 秒、5MB，读的时候也用不上）
            payload.Meta.CacheFile = binPath;
            payload.Meta.CacheSize = new FileInfo(binPath).Length;
            WriteMeta(payload.Meta);

            _config.SetValue("pvf_last_md5", md5);
            _config.SaveConfig();
            RememberStamp(pvfPath, md5);
            if (autoFollow) DropSupersededCache(prevMd5, md5, pvfPath);

            string note = stats.Describe() + string.Format("；准备 {0}ms / 解析 {1}ms / 校验 {2}ms / 写缓存+应用 {3}ms / 收尾 {4}ms",
                tBaseline, tParse - tBaseline, tMd5 - tParse, tApply - tMd5, swTotal.ElapsedMilliseconds - tApply);
            LogService.Append(
                string.Format("PVF 导入完成: 物品 {0}, 装备 {1}, 缓存大小 {2}, 总耗时 {3}ms；{4}",
                    payload.Meta.StkCount, payload.Meta.EquCount, StringHelper.FormatSize(payload.Meta.CacheSize),
                    swTotal.ElapsedMilliseconds, note),
                "info", "pvf");

            return new Dictionary<string, object>
            {
                { "md5", md5 },
                { "name", payload.Meta.Name },
                { "stk_num", payload.Meta.StkCount },
                { "equ_num", payload.Meta.EquCount },
                { "pvf_loaded", true },
                { "reused", false },
                { "incremental", stats.Incremental },
                { "reused_items", stats.Reused },
                { "parsed_items", stats.Parsed },
                { "elapsed_ms", swTotal.ElapsedMilliseconds },
                { "parse_detail", note },
                { "parse_note", stats.Incremental
                    ? string.Format("增量更新 {0} 条，复用 {1} 条，用时 {2:0.0} 秒", stats.Parsed, stats.Reused, swTotal.ElapsedMilliseconds / 1000.0)
                    : string.Format("用时 {0:0.0} 秒", swTotal.ElapsedMilliseconds / 1000.0) },
            };
        }

        private Dictionary<string, object> UseExistingCache(string md5, string alias, BackgroundJob job)
        {
            if (!StringHelper.IsNullOrWhiteSpace(alias))
            {
                try { RenameCache(md5, alias); } catch { }
            }
            if (job != null) job.Update(true, "load", "命中已有缓存，正在加载...", 85, 100);
            var used = UseCache(md5, _config.GetBool("pvf_load_detail", true));
            used["reused"] = true;
            return used;
        }

        public Dictionary<string, object> ExportCsv(string kind, string outPath)
        {
            if (string.IsNullOrEmpty(outPath))
                return new Dictionary<string, object> { { "cancelled", true } };

            List<PvfItemEntry> snapshot;
            string pvfName;
            lock (_lock)
            {
                if (!_loaded) throw new InvalidOperationException("请先加载 PVF 缓存");
                snapshot = new List<PvfItemEntry>(_orderedItems);
                pvfName = _currentMeta != null ? _currentMeta.Name : "pvf";
            }

            bool wantEqu = string.Equals(kind, "equipment", StringComparison.OrdinalIgnoreCase);
            bool wantStk = string.Equals(kind, "stackable", StringComparison.OrdinalIgnoreCase);
            int rows = 0;

            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(true)))
            {
                sw.WriteLine("ID,名称,大类,子类,稀有度,使用等级,堆叠上限,标签");
                foreach (var it in snapshot)
                {
                    if (wantEqu && it.Category != "equipment") continue;
                    if (wantStk && it.Category != "stackable") continue;
                    string rarity = it.Rarity >= 0 && it.Rarity < RarityNames.Length ? RarityNames[it.Rarity] : it.Rarity.ToString();
                    sw.WriteLine(string.Format("{0},{1},{2},{3},{4},{5},{6},{7}",
                        it.Id,
                        CsvEscape(it.Name),
                        CsvEscape(it.Category == "equipment" ? "装备" : "物品"),
                        CsvEscape(it.ItemTypeZh),
                        CsvEscape(rarity),
                        it.MinLevel,
                        it.StackLimit,
                        CsvEscape(it.TypeTag)));
                    rows++;
                }
            }

            string msg = string.Format("已导出 {0} 条{1}记录 -> {2}", rows, wantEqu ? "装备" : (wantStk ? "物品" : "代码表"), Path.GetFileName(outPath));
            LogService.Append(msg, "info", "pvf");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "cancelled", false },
                { "rows", rows },
                { "path", outPath },
                { "pvf_name", pvfName },
                { "message", msg },
            };
        }

        private static string CsvEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        public List<Dictionary<string, object>> SearchItems(string keyword, int limit = 200)
        {
            var results = new List<Dictionary<string, object>>();
            if (limit <= 0) limit = 200;
            string kw = (keyword ?? "").Trim();

            lock (_lock)
            {
                if (!_loaded) return results;

                if (StringHelper.IsAllDigits(kw))
                {
                    int exactId = StringHelper.AsInt(kw);
                    PvfItemEntry exact;
                    if (_items.TryGetValue(exactId, out exact))
                    {
                        results.Add(ToItemDto(exact));
                        if (results.Count >= limit) return results;
                    }
                }

                var kwVariants = new List<string>();
                if (!string.IsNullOrEmpty(kw))
                {
                    kwVariants.Add(kw);
                    string simp = StringHelper.ToSimplifiedChinese(kw);
                    string trad = StringHelper.ToTraditionalChinese(kw);
                    if (!string.Equals(simp, kw, StringComparison.OrdinalIgnoreCase)) kwVariants.Add(simp);
                    if (!string.Equals(trad, kw, StringComparison.OrdinalIgnoreCase)) kwVariants.Add(trad);
                }

                foreach (var kv in _items)
                {
                    if (results.Count >= limit) break;
                    var item = kv.Value;
                    if (results.Count > 0 && StringHelper.IsAllDigits(kw) && item.Id.ToString() == kw)
                        continue;

                    if (kwVariants.Count == 0)
                    {
                        results.Add(ToItemDto(item));
                        continue;
                    }

                    bool matched = false;
                    string idStr = item.Id.ToString();
                    if (idStr.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                        matched = true;
                    else if (!string.IsNullOrEmpty(item.Name))
                    {
                        foreach (var v in kwVariants)
                        {
                            if (item.Name.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                matched = true;
                                break;
                            }
                        }
                    }

                    if (matched)
                        results.Add(ToItemDto(item));
                }
            }
            return results;
        }

        public Dictionary<string, object> QueryCatalog(JObject filter)
        {
            string kw = filter != null ? StringHelper.AsText(filter["keyword"], "").Trim() : "";
            string category = filter != null ? StringHelper.AsText(filter["category"], "all").Trim() : "all";
            if (string.IsNullOrEmpty(category)) category = "all";
            int minLevel = filter != null ? StringHelper.AsInt(filter["min_level"], 0) : 0;
            int maxLevel = filter != null ? StringHelper.AsInt(filter["max_level"], 0) : 0;
            int rarity = filter != null ? StringHelper.AsInt(filter["rarity"], -1) : -1;
            string job = filter != null ? StringHelper.AsText(filter["job"], "").Trim().ToLowerInvariant() : "";
            int page = filter != null ? Math.Max(1, StringHelper.AsInt(filter["page"], 1)) : 1;
            int pageSize = filter != null ? StringHelper.AsInt(filter["page_size"], 35) : 35;
            if (pageSize < 10) pageSize = 10;
            if (pageSize > 200) pageSize = 200;

            var matched = new List<PvfItemEntry>();
            List<Dictionary<string, object>> categories;
            bool loaded;
            bool fastAll = string.IsNullOrEmpty(kw) && category == "all" &&
                           minLevel <= 0 && maxLevel <= 0 && rarity < 0 && string.IsNullOrEmpty(job);

            int total = 0;
            int pageCount = 1;
            var pageDtos = new List<Dictionary<string, object>>();

            lock (_lock)
            {
                loaded = _loaded;
                categories = BuildCategorySnapshotLocked();
                if (_loaded)
                {
                    if (fastAll)
                    {
                        total = _orderedItems.Count;
                        pageCount = Math.Max(1, (total + pageSize - 1) / pageSize);
                        if (page > pageCount) page = pageCount;
                        int start = (page - 1) * pageSize;
                        int take = Math.Min(pageSize, Math.Max(0, total - start));
                        pageDtos.Capacity = take;
                        for (int i = 0; i < take; i++)
                            pageDtos.Add(ToItemDto(_orderedItems[start + i]));
                    }
                    else
                    {
                        var kwVariants = BuildKeywordVariants(kw);
                        bool digitsOnly = StringHelper.IsAllDigits(kw);
                        int exactId = digitsOnly ? StringHelper.AsInt(kw, -1) : -1;
                        PvfItemEntry exactEntry = null;
                        if (exactId > 0 && _items.TryGetValue(exactId, out exactEntry))
                        {
                            if (MatchesCatalogFilter(exactEntry, category, minLevel, maxLevel, rarity, job))
                                matched.Add(exactEntry);
                        }

                        for (int i = 0; i < _orderedItems.Count; i++)
                        {
                            var item = _orderedItems[i];
                            if (exactEntry != null && item.Id == exactEntry.Id) continue;
                            if (!MatchesCatalogFilter(item, category, minLevel, maxLevel, rarity, job)) continue;
                            if (kwVariants.Count > 0 && !MatchesKeyword(item, kw, kwVariants)) continue;
                            matched.Add(item);
                        }

                        total = matched.Count;
                        pageCount = Math.Max(1, (total + pageSize - 1) / pageSize);
                        if (page > pageCount) page = pageCount;
                        int start = (page - 1) * pageSize;
                        int take = Math.Min(pageSize, Math.Max(0, total - start));
                        pageDtos.Capacity = take;
                        for (int i = 0; i < take; i++)
                            pageDtos.Add(ToItemDto(matched[start + i]));
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "items", pageDtos },
                { "total", total },
                { "page", page },
                { "page_size", pageSize },
                { "page_count", pageCount },
                { "pvf_loaded", loaded },
                { "categories", categories },
            };
        }

        public void SetTestItems(IEnumerable<PvfItemEntry> entries)
        {
            var list = new List<PvfItemEntry>();
            int equ = 0;
            int stk = 0;
            if (entries != null)
            {
                foreach (var e in entries)
                {
                    if (e == null) continue;
                    list.Add(e);
                    if (string.Equals(e.Category, "equipment", StringComparison.OrdinalIgnoreCase) ||
                        e.ItemType == 1 || e.IsAvatar || e.ItemType == 5 || e.ItemType == 6 || e.ItemType == 8)
                        equ++;
                    else
                        stk++;
                }
            }
            var payload = new CachePayload
            {
                Meta = new PvfCacheMeta
                {
                    Md5 = "test-md5",
                    Name = "test",
                    StkCount = stk,
                    EquCount = equ,
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                },
                Items = list,
            };
            ApplyLoadedPayload(payload, false);
        }

        private static List<string> BuildKeywordVariants(string kw)
        {
            var kwVariants = new List<string>();
            if (!string.IsNullOrEmpty(kw))
            {
                kwVariants.Add(kw);
                string simp = StringHelper.ToSimplifiedChinese(kw);
                string trad = StringHelper.ToTraditionalChinese(kw);
                if (!string.Equals(simp, kw, StringComparison.OrdinalIgnoreCase)) kwVariants.Add(simp);
                if (!string.Equals(trad, kw, StringComparison.OrdinalIgnoreCase)) kwVariants.Add(trad);
            }
            return kwVariants;
        }

        private static bool MatchesKeyword(PvfItemEntry item, string kw, List<string> kwVariants)
        {
            if (item.Id.ToString().IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (string.IsNullOrEmpty(item.Name)) return false;
            for (int i = 0; i < kwVariants.Count; i++)
            {
                if (item.Name.IndexOf(kwVariants[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public Dictionary<string, object> GetItemInfo(int itemId)
        {
            lock (_lock)
            {
                PvfItemEntry entry;
                if (_items.TryGetValue(itemId, out entry))
                {
                    var dto = ToItemDto(entry);
                    dto["found"] = true;
                    dto["pvf_loaded"] = _loaded;
                    return dto;
                }
            }

            return new Dictionary<string, object>
            {
                { "id", itemId },
                { "name", itemId.ToString() },
                { "type", 0 },
                { "type_zh", "" },
                { "category", "" },
                { "type_tag", "" },
                { "sub_type", 0 },
                { "min_level", 0 },
                { "usable_jobs", "" },
                { "rarity", 0 },
                { "rarity_name", RarityNames[0] },
                { "stack_limit", 1 },
                { "attach_type", "" },
                { "is_avatar", false },
                { "icon_path", "" },
                { "icon_frame", 0 },
                { "found", false },
                { "pvf_loaded", IsLoaded },
            };
        }

        public bool TryGetItem(int itemId, out PvfItemEntry entry)
        {
            lock (_lock)
                return _items.TryGetValue(itemId, out entry);
        }

        public string GetItemName(int itemId)
        {
            lock (_lock)
            {
                PvfItemEntry entry;
                return _items.TryGetValue(itemId, out entry) ? (entry.Name ?? itemId.ToString()) : itemId.ToString();
            }
        }

        public int GetItemRarity(int itemId)
        {
            lock (_lock)
            {
                PvfItemEntry entry;
                return _items.TryGetValue(itemId, out entry) ? entry.Rarity : 0;
            }
        }

        public Dictionary<string, int> GetItemRarities(IEnumerable<int> itemIds)
        {
            var res = new Dictionary<string, int>();
            if (itemIds == null) return res;
            lock (_lock)
            {
                foreach (int id in itemIds)
                {
                    PvfItemEntry entry;
                    res[id.ToString()] = _items.TryGetValue(id, out entry) ? entry.Rarity : 0;
                }
            }
            return res;
        }

        public List<Dictionary<string, object>> SearchMagicSeals(string keyword = "", int limit = 60)
        {
            var list = new List<Dictionary<string, object>>();
            if (limit <= 0) limit = 60;
            string kw = (keyword ?? "").Trim();
            lock (_lock)
            {
                foreach (var kv in _magicSeals)
                {
                    if (list.Count >= limit) break;
                    if (!string.IsNullOrEmpty(kw))
                    {
                        bool hit = kv.Key.ToString().IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   (kv.Value != null && kv.Value.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (!hit) continue;
                    }
                    list.Add(new Dictionary<string, object>
                    {
                        { "id", kv.Key },
                        { "name", kv.Value ?? ("属性 #" + kv.Key) },
                    });
                }
            }
            list.Sort((a, b) => Convert.ToInt32(a["id"]).CompareTo(Convert.ToInt32(b["id"])));
            if (list.Count > limit) list.RemoveRange(limit, list.Count - limit);
            return list;
        }

        public Dictionary<int, string> GetMagicSealSnapshot()
        {
            lock (_lock) return new Dictionary<int, string>(_magicSeals);
        }

        public List<Dictionary<string, object>> SearchQuests(string keyword = "", int limit = 400)
        {
            if (limit <= 0) limit = 400;
            string kw = (keyword ?? "").Trim();
            var list = new List<Dictionary<string, object>>();
            lock (_lock)
            {
                foreach (var q in _quests)
                {
                    if (list.Count >= limit) break;
                    if (!string.IsNullOrEmpty(kw))
                    {
                        string id = Convert.ToString(q["id"]);
                        string name = Convert.ToString(q["name"] ?? "");
                        string qtype = Convert.ToString(q["type"] ?? "");
                        if (id.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0 &&
                            name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0 &&
                            qtype.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                    }
                    list.Add(new Dictionary<string, object>(q));
                }
            }
            return list;
        }

        public Dictionary<int, string> GetDungeonsSnapshot()
        {
            lock (_lock) return new Dictionary<int, string>(_dungeons);
        }

        private Dictionary<string, object> ToItemDto(PvfItemEntry item)
        {
            int r = item.Rarity;
            string rName = (r >= 0 && r < RarityNames.Length) ? RarityNames[r] : ("稀有度" + r);
            return new Dictionary<string, object>
            {
                { "id", item.Id },
                { "name", item.Name ?? item.Id.ToString() },
                { "category", item.Category ?? "" },
                { "type_tag", item.TypeTag ?? "" },
                { "type", item.ItemType },
                { "type_zh", item.ItemTypeZh ?? "" },
                { "sub_type", item.SubType },
                { "min_level", item.MinLevel },
                { "usable_jobs", item.UsableJobs ?? "" },
                { "rarity", item.Rarity },
                { "rarity_name", rName },
                { "stack_limit", item.StackLimit > 0 ? item.StackLimit : 1 },
                { "attach_type", item.AttachType ?? "" },
                { "is_avatar", item.IsAvatar || _avatarIds.Contains(item.Id) },
                { "icon_path", item.IconPath ?? "" },
                { "icon_frame", item.IconFrame },
            };
        }

        private void ApplyLoadedPayload(CachePayload payload, bool useDetail)
        {
            lock (_lock)
            {
                _items.Clear();
                _magicSeals.Clear();
                _dungeons.Clear();
                _quests.Clear();
                _avatarIds.Clear();
                _orderedItems.Clear();

                if (payload.Items != null)
                {
                    foreach (var it in payload.Items)
                    {
                        NormalizeLoadedEntry(it);
                        _items[it.Id] = it;
                        if (it.IsAvatar) _avatarIds.Add(it.Id);
                    }
                    _orderedItems.AddRange(_items.Values);
                    _orderedItems.Sort((a, b) => a.Id.CompareTo(b.Id));
                }
                if (payload.MagicSeals != null)
                {
                    foreach (var kv in payload.MagicSeals)
                        _magicSeals[kv.Key] = kv.Value;
                }
                if (payload.Dungeons != null)
                {
                    foreach (var kv in payload.Dungeons)
                        _dungeons[kv.Key] = kv.Value;
                }
                if (payload.Quests != null)
                {
                    _quests.AddRange(payload.Quests);
                }

                _catalogCategories = BuildCatalogCategoryDefsLocked();
                _currentMeta = payload.Meta;
                ServerItemRules.LegacyStackLimits = payload.Meta == null || payload.Meta.RulesVer < 2;
                _stkCount = payload.Meta != null ? payload.Meta.StkCount : 0;
                _equCount = payload.Meta != null ? payload.Meta.EquCount : 0;
                _loadDetail = useDetail;
                _loaded = true;
            }
        }

        private static void NormalizeLoadedEntry(PvfItemEntry it)
        {
            if (it == null) return;
            string zh = it.ItemTypeZh ?? "";
            string tag = (it.TypeTag ?? "").ToLowerInvariant();
            it.TypeTag = tag;

            // Backward-compatible migration for older .gmcache.gz files
            if (it.IsAvatar || it.ItemType == 8 && EquCategoryZh.ContainsValue(zh))
            {
                if (it.IsAvatar && it.ItemType == 10)
                    it.ItemType = 8;
            }
            if (string.IsNullOrEmpty(it.Category))
            {
                if (it.ItemType == 1 || it.IsAvatar || it.ItemType == 5 || it.ItemType == 6 || EquCategoryZh.ContainsValue(zh))
                    it.Category = "equipment";
                else
                    it.Category = "stackable";
            }
            if (string.Equals(it.Category, "equipment", StringComparison.OrdinalIgnoreCase))
            {
                if (it.IsAvatar && it.ItemType == 10) it.ItemType = 8;
                if (zh == "宠物" || tag == "[creature]") it.ItemType = 5;
                else if (zh.IndexOf("宠物装备", StringComparison.Ordinal) >= 0 || tag.IndexOf("artifact", StringComparison.Ordinal) >= 0) it.ItemType = 6;
                else if (it.ItemType <= 0) it.ItemType = it.IsAvatar ? 8 : 1;
            }
            else
            {
                if (it.ItemType == 8 && (zh.IndexOf("副职业材料", StringComparison.Ordinal) >= 0 || tag.IndexOf("expert", StringComparison.Ordinal) >= 0))
                    it.ItemType = 10;
                else if (it.ItemType == 8 && zh.IndexOf("设计图", StringComparison.Ordinal) >= 0)
                    it.ItemType = 2;
                else if (zh == "徽章" && it.ItemType == 3)
                    it.ItemType = 9;
            }
        }

        private static bool IsEquipmentEntry(PvfItemEntry it)
        {
            return string.Equals(it.Category, "equipment", StringComparison.OrdinalIgnoreCase)
                || it.ItemType == 1 || it.ItemType == 5 || it.ItemType == 6 || it.ItemType == 8 || it.IsAvatar;
        }

        private static string ResolveCatalogBucket(PvfItemEntry it)
        {
            string tag = (it.TypeTag ?? "").ToLowerInvariant();
            string zh = it.ItemTypeZh ?? "";
            if (IsEquipmentEntry(it))
            {
                if (it.IsAvatar || it.ItemType == 8 || tag.IndexOf("avatar", StringComparison.Ordinal) >= 0) return "equ_avatar";
                if (it.ItemType == 5 || it.ItemType == 6 || tag == "[creature]" || tag.IndexOf("artifact", StringComparison.Ordinal) >= 0 || zh.IndexOf("宠物", StringComparison.Ordinal) >= 0) return "equ_creature";
                if (tag == "[weapon]" || zh == "武器") return "equ_weapon";
                if (tag == "[title name]" || zh == "称号") return "equ_title";
                if (tag == "[coat]" || zh == "上衣") return "equ_coat";
                if (tag == "[shoulder]" || zh == "头肩") return "equ_shoulder";
                if (tag == "[pants]" || zh == "下装") return "equ_pants";
                if (tag == "[shoes]" || zh == "鞋") return "equ_shoes";
                if (tag == "[waist]" || zh == "腰带") return "equ_waist";
                if (tag == "[amulet]" || zh == "项链") return "equ_amulet";
                if (tag == "[wrist]" || zh == "手镯") return "equ_wrist";
                if (tag == "[ring]" || zh == "戒指") return "equ_ring";
                if (tag == "[support]" || zh == "辅助装备") return "equ_support";
                if (tag == "[magic stone]" || zh == "魔法石") return "equ_magic_stone";
                return "equ_other";
            }

            if (it.ItemType == 9 || tag.IndexOf("emblem", StringComparison.Ordinal) >= 0 || zh == "徽章") return "stk_emblem";
            if (it.ItemType == 10 || tag == "[material expert job]" || tag == "[expert material]" || zh == "副职业材料") return "stk_expert";
            if (it.ItemType == 4 || tag == "[quest]" || zh == "任务物品") return "stk_quest";
            if (it.ItemType == 7 || tag == "[creature]" || zh == "宠物消耗品") return "stk_creature";
            if (tag.IndexOf("recipe", StringComparison.Ordinal) >= 0 || zh.IndexOf("设计图", StringComparison.Ordinal) >= 0) return "stk_recipe";
            if (tag.IndexOf("enchant", StringComparison.Ordinal) >= 0 || tag == "[card]" || tag == "[bead]" || zh.IndexOf("宝珠", StringComparison.Ordinal) >= 0 || zh.IndexOf("卡片", StringComparison.Ordinal) >= 0 || zh.IndexOf("附魔", StringComparison.Ordinal) >= 0) return "stk_enchant";
            if (tag.IndexOf("booster", StringComparison.Ordinal) >= 0 || tag.IndexOf("package", StringComparison.Ordinal) >= 0 || tag.IndexOf("legacy", StringComparison.Ordinal) >= 0 || tag == "[random box]" || tag == "[set]" || tag == "[quest receive]" || tag == "[tarot card lottery]" || tag == "[upgrade limit cube]" || tag == "[cera]" || zh.IndexOf("礼盒", StringComparison.Ordinal) >= 0 || zh.IndexOf("礼包", StringComparison.Ordinal) >= 0 || zh.IndexOf("魔盒", StringComparison.Ordinal) >= 0) return "stk_booster";
            if (it.ItemType == 3 || tag == "[material]" || tag == "[craft]" || tag == "[compound]" || zh == "材料") return "stk_material";
            if (tag == "[contract]" || tag == "[etc]" || tag == "[unlimited etc]" || tag == "[disguise]" || tag == "[global effect]" || tag == "[only effect]" || tag == "[tarot card]" || tag == "[dye]") return "stk_other";
            return "stk_waste";
        }

        private List<Dictionary<string, object>> BuildCatalogCategoryDefsLocked()
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            int equTotal = 0;
            int stkTotal = 0;
            for (int i = 0; i < _orderedItems.Count; i++)
            {
                var it = _orderedItems[i];
                if (IsEquipmentEntry(it)) equTotal++;
                else stkTotal++;
                string b = ResolveCatalogBucket(it);
                int c;
                counts.TryGetValue(b, out c);
                counts[b] = c + 1;
            }

            var defs = new List<Dictionary<string, object>>();
            Action<string, string, string, int> addCat = (key, label, group, cnt) =>
            {
                defs.Add(new Dictionary<string, object>
                {
                    { "key", key },
                    { "label", label },
                    { "group", group },
                    { "count", cnt },
                });
            };
            Func<string, int> cntOf = (k) => { int v; return counts.TryGetValue(k, out v) ? v : 0; };

            addCat("all", "全部物品", "总览", _orderedItems.Count);
            addCat("equ_all", "全部装备", "装备", equTotal);
            addCat("equ_weapon", "武器", "装备", cntOf("equ_weapon"));
            addCat("equ_title", "称号", "装备", cntOf("equ_title"));
            addCat("equ_coat", "上衣", "装备", cntOf("equ_coat"));
            addCat("equ_shoulder", "头肩", "装备", cntOf("equ_shoulder"));
            addCat("equ_pants", "下装", "装备", cntOf("equ_pants"));
            addCat("equ_shoes", "鞋子", "装备", cntOf("equ_shoes"));
            addCat("equ_waist", "腰带", "装备", cntOf("equ_waist"));
            addCat("equ_amulet", "项链", "装备", cntOf("equ_amulet"));
            addCat("equ_wrist", "手镯", "装备", cntOf("equ_wrist"));
            addCat("equ_ring", "戒指", "装备", cntOf("equ_ring"));
            addCat("equ_support", "辅助装备", "装备", cntOf("equ_support"));
            addCat("equ_magic_stone", "魔法石", "装备", cntOf("equ_magic_stone"));
            addCat("equ_avatar", "时装 / 光环", "装备", cntOf("equ_avatar"));
            addCat("equ_creature", "宠物 / 装备", "装备", cntOf("equ_creature"));
            if (cntOf("equ_other") > 0) addCat("equ_other", "其他装备", "装备", cntOf("equ_other"));

            addCat("stk_all", "全部道具", "道具", stkTotal);
            addCat("stk_waste", "消耗品", "道具", cntOf("stk_waste"));
            addCat("stk_booster", "礼盒 / 魔盒", "道具", cntOf("stk_booster"));
            addCat("stk_material", "材料", "道具", cntOf("stk_material"));
            addCat("stk_enchant", "宝珠 / 附魔", "道具", cntOf("stk_enchant"));
            addCat("stk_emblem", "徽章", "道具", cntOf("stk_emblem"));
            addCat("stk_recipe", "设计图", "道具", cntOf("stk_recipe"));
            addCat("stk_expert", "副职业材料", "道具", cntOf("stk_expert"));
            addCat("stk_quest", "任务物品", "道具", cntOf("stk_quest"));
            addCat("stk_creature", "宠物消耗品", "道具", cntOf("stk_creature"));
            if (cntOf("stk_other") > 0) addCat("stk_other", "契约 / 杂物", "道具", cntOf("stk_other"));

            return defs;
        }

        private List<Dictionary<string, object>> BuildCategorySnapshotLocked()
        {
            if (_catalogCategories == null || _catalogCategories.Count == 0)
                _catalogCategories = BuildCatalogCategoryDefsLocked();
            var list = new List<Dictionary<string, object>>(_catalogCategories.Count);
            for (int i = 0; i < _catalogCategories.Count; i++)
                list.Add(new Dictionary<string, object>(_catalogCategories[i]));
            return list;
        }

        private static bool MatchesCatalogFilter(
            PvfItemEntry item, string category, int minLevel, int maxLevel, int rarity, string job)
        {
            if (rarity >= 0 && item.Rarity != rarity) return false;
            if (minLevel > 0 && item.MinLevel < minLevel) return false;
            if (maxLevel > 0 && item.MinLevel > maxLevel) return false;

            if (!string.IsNullOrEmpty(category) && category != "all")
            {
                if (category == "equ_all")
                {
                    if (!IsEquipmentEntry(item)) return false;
                }
                else if (category == "stk_all")
                {
                    if (IsEquipmentEntry(item)) return false;
                }
                else if (!string.Equals(ResolveCatalogBucket(item), category, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(job))
            {
                string jobs = item.UsableJobs ?? "";
                if (!string.IsNullOrEmpty(jobs) && jobs.IndexOf("[all]", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    if (!MatchesJobToken(jobs, job)) return false;
                }
            }
            return true;
        }

        private static bool MatchesJobToken(string jobs, string job)
        {
            if (job == "swordman") return jobs.IndexOf("[swordman]", StringComparison.OrdinalIgnoreCase) >= 0 || jobs.IndexOf("[demonic swordman]", StringComparison.OrdinalIgnoreCase) >= 0;
            if (job == "fighter") return jobs.IndexOf("[fighter]", StringComparison.OrdinalIgnoreCase) >= 0 || jobs.IndexOf("[at fighter]", StringComparison.OrdinalIgnoreCase) >= 0;
            if (job == "gunner") return jobs.IndexOf("[gunner]", StringComparison.OrdinalIgnoreCase) >= 0 || jobs.IndexOf("[at gunner]", StringComparison.OrdinalIgnoreCase) >= 0;
            if (job == "mage") return jobs.IndexOf("[mage]", StringComparison.OrdinalIgnoreCase) >= 0 || jobs.IndexOf("[at mage]", StringComparison.OrdinalIgnoreCase) >= 0 || jobs.IndexOf("[creator mage]", StringComparison.OrdinalIgnoreCase) >= 0;
            if (job == "priest") return jobs.IndexOf("[priest]", StringComparison.OrdinalIgnoreCase) >= 0;
            if (job == "thief") return jobs.IndexOf("[thief]", StringComparison.OrdinalIgnoreCase) >= 0;
            return jobs.IndexOf(job, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void AppendJobToken(List<string> jobs, string token)
        {
            if (string.IsNullOrEmpty(token)) return;
            string norm = token.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(norm) && !jobs.Contains(norm))
                jobs.Add(norm);
        }

        // ==================== PVF Binary Parser ====================

        private sealed class CachePayload
        {
            public PvfCacheMeta Meta { get; set; }
            public List<PvfItemEntry> Items { get; set; }
            public Dictionary<int, string> MagicSeals { get; set; }
            public Dictionary<int, string> Dungeons { get; set; }
            public List<Dictionary<string, object>> Quests { get; set; }
        }

        internal sealed class PvfLeaf
        {
            public string FilePath;
            public uint Crc32;
            public int AlignedLength;
            public uint RelativeOffset;
        }

        internal static byte[] DecryptBytes(byte[] input, uint crc)
        {
            if (input == null || input.Length < 4) return new byte[0];
            uint xorKey = crc ^ 0x81A79011u;
            int words = input.Length / 4;
            byte[] output = new byte[words * 4];
            for (int i = 0; i < words; i++)
            {
                int off = i * 4;
                uint v = (uint)(input[off] | (input[off + 1] << 8) | (input[off + 2] << 16) | (input[off + 3] << 24));
                uint x = v ^ xorKey;
                uint d = ((x & 0x3Fu) << 26) | (x >> 6);
                output[off] = (byte)(d & 0xFF);
                output[off + 1] = (byte)((d >> 8) & 0xFF);
                output[off + 2] = (byte)((d >> 16) & 0xFF);
                output[off + 3] = (byte)((d >> 24) & 0xFF);
            }
            return output;
        }

        /// <summary>
        /// 识别 PVF 文本编码（big5 台服 / gbk 国服 / utf-8）。
        /// 解密 stringtable.bin，用每种编码解出来，数常用汉字（简繁都算）命中多少，取最多的。
        /// 台服包的字符串表里还夹着大量韩文注释，所以只数命中、不按乱码扣分（.NET 的 Big5 会把韩文字节解成私用区字符）。
        /// 实测台服包 Big5 命中约 65 万、GBK 约 3 万，差距很大。
        /// （以前是采样目录树后面的数据，那段是加密的，结果等于随机，台服包会被认成 GBK 导致道具名乱码。）
        /// </summary>
        internal static string DetectPvfEncoding(string pvfPath)
        {
            try
            {
                byte[] st = ReadSingleEntry(pvfPath, "stringtable.bin");
                if (st == null || st.Length < 8) return "big5";
                // 开头是 [数量][偏移表]，文本从第一个偏移指向的位置开始
                long dataStart = 4L + BitConverter.ToUInt32(st, 4);
                if (dataStart < 8 || dataStart >= st.Length) dataStart = 8;
                int len = (int)Math.Min(st.Length - dataStart, 8 << 20);
                string best = "big5";
                long bestScore = long.MinValue;
                foreach (string name in new[] { "big5", "gbk", "utf-8" })
                {
                    string text = DnfEncoding.GetEncodingByName(name).GetString(st, (int)dataStart, len);
                    long score = 0;
                    foreach (char c in text)
                        if (CommonHanziMap[c]) score++;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = name;
                    }
                }
                return best;
            }
            catch { }
            return "big5";
        }

        // 常用字（简繁各一份）+ DNF 道具文本高频字
        private static readonly bool[] CommonHanziMap = BuildHanziMap();

        private static bool[] BuildHanziMap()
        {
            var map = new bool[65536];
            foreach (char c in CommonHanzi) map[c] = true;
            return map;
        }

        private const string CommonHanzi =
            "的一是不了人我在有他這这中大來来上個个國国到說说們们為为子和你地出道也時时年得就那要下以生會会自著着去之過过家學学對对可她裡里後后小心多天而能好都然沒没日於于起還还發发成事只作當当想看文無无開开手十用主行方又如前所本見见經经頭头面公同三已老從从動动兩两長长" +
            "攻擊击力量智體体精神防禦御物品裝装備备武器魔法等級级技能效果增加減减少秒間间劍剑鎧铠甲寶宝石強强化傷伤害屬属性抗暴率速度移恢復复點点金幣币材料卷軸轴藥药水箱禮礼盒時装稱称號号";

        /// <summary>目录树里的路径（可能带开头斜杠 / 反斜杠 / 大写）是否等于 want（小写、正斜杠）。</summary>
        private static bool PathBytesEqual(byte[] tree, int pos, int len, byte[] want)
        {
            while (len > 0 && (tree[pos] == (byte)'/' || tree[pos] == (byte)'\\')) { pos++; len--; }
            if (len != want.Length) return false;
            for (int i = 0; i < len; i++)
            {
                byte c = tree[pos + i];
                if (c >= (byte)'A' && c <= (byte)'Z') c = (byte)(c + 32);
                else if (c == (byte)'\\') c = (byte)'/';
                if (c != want[i]) return false;
            }
            return true;
        }

        /// <summary>只读 PVF 里的一个文件（不建整棵目录树的字典），找不到返回 null。</summary>
        internal static byte[] ReadSingleEntry(string pvfPath, string entryPath)
        {
            byte[] want = Encoding.ASCII.GetBytes(entryPath.ToLowerInvariant().Replace('\\', '/').TrimStart('/'));
            using (var fs = new FileStream(pvfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
            using (var br = new BinaryReader(fs))
            {
                int uuidLen = br.ReadInt32();
                if (uuidLen < 0 || uuidLen > 4096) return null;
                br.ReadBytes(uuidLen);
                br.ReadInt32(); // version
                int dirTreeLen = br.ReadInt32();
                uint dirTreeCrc = br.ReadUInt32();
                int fileCount = br.ReadInt32();
                if (dirTreeLen <= 0 || dirTreeLen > fs.Length) return null;
                long filePackBase = fs.Position + dirTreeLen;
                byte[] tree = DecryptBytes(br.ReadBytes(dirTreeLen), dirTreeCrc);
                int pos = 0;
                for (int i = 0; i < fileCount && pos + 8 <= tree.Length; i++)
                {
                    pos += 4;
                    int pathLen = BitConverter.ToInt32(tree, pos); pos += 4;
                    if (pathLen < 0 || pos + pathLen + 12 > tree.Length) break;
                    bool match = PathBytesEqual(tree, pos, pathLen, want);
                    pos += pathLen;
                    int rawLen = BitConverter.ToInt32(tree, pos); pos += 4;
                    uint crc = BitConverter.ToUInt32(tree, pos); pos += 4;
                    uint relOff = BitConverter.ToUInt32(tree, pos); pos += 4;
                    if (!match) continue;
                    long offset = filePackBase + relOff;
                    int aligned = (int)((rawLen + 3L) & 0xFFFFFFFC);
                    if (aligned <= 0 || offset < 0 || offset + aligned > fs.Length) return null;
                    fs.Seek(offset, SeekOrigin.Begin);
                    return DecryptBytes(br.ReadBytes(aligned), crc);
                }
            }
            return null;
        }

        /// <summary>
        /// 解析 PVF。baseline 不为空时走增量：道具 / 装备文件的 CRC 没变、字符串表只在末尾追加、
        /// n_string 没变，就直接复用上一版缓存里的条目，不读不解（思路来自 pvf-studio：只解密目录树，条目按需读）。
        /// outIndex 收集本次每个条目对应的文件和 CRC，写成 .gmidx 供下次增量用。
        /// </summary>
        private CachePayload ParsePvfToPayload(string pvfPath, string md5, string encName, BackgroundJob job = null,
            Func<ParseBaseline> getBaseline = null, ParseIndex outIndex = null, ParseStats stats = null)
        {
            Encoding enc = DnfEncoding.GetEncodingByName(encName);
            var swAll = System.Diagnostics.Stopwatch.StartNew();
            if (stats == null) stats = new ParseStats();
            // 键一律是小写 + 正斜杠（下面就地转换），所有查找也先转小写，所以用 Ordinal 比 IgnoreCase 快
            var leaves = new Dictionary<string, PvfLeaf>(StringComparer.Ordinal);

            using (var fs = new FileStream(pvfPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            using (var br = new BinaryReader(fs))
            {
                if (job != null) job.Update(true, "tree", "正在解密 PVF 文件目录树...", 12, 100);
                int uuidLen = br.ReadInt32();
                if (uuidLen < 0 || uuidLen > 4096) throw new InvalidDataException("无效 PVF 头 uuidLen");
                br.ReadBytes(uuidLen);
                int version = br.ReadInt32();
                int dirTreeLen = br.ReadInt32();
                uint dirTreeCrc = br.ReadUInt32();
                int fileCount = br.ReadInt32();
                long filePackBase = fs.Position + dirTreeLen;

                byte[] encTree = br.ReadBytes(dirTreeLen);
                byte[] tree = DecryptBytes(encTree, dirTreeCrc);

                int pos = 0;
                for (int i = 0; i < fileCount && pos + 8 <= tree.Length; i++)
                {
                    pos += 4; // fn
                    int pathLen = BitConverter.ToInt32(tree, pos); pos += 4;
                    if (pathLen < 0 || pos + pathLen + 12 > tree.Length) break;
                    int ps = pos, pe = pos + pathLen;
                    for (int k = ps; k < pe; k++)
                    {
                        byte c = tree[k];
                        if (c >= (byte)'A' && c <= (byte)'Z') tree[k] = (byte)(c + 32);
                        else if (c == (byte)'\\') tree[k] = (byte)'/';
                        else if (c >= 0x80) tree[k] = (byte)'?'; // 与 Encoding.ASCII 的替换字符一致
                    }
                    if (pe > ps && tree[ps] == (byte)'/') ps++;
                    string path = Encoding.ASCII.GetString(tree, ps, pe - ps);
                    pos += pathLen;
                    int rawLen = BitConverter.ToInt32(tree, pos); pos += 4;
                    uint crc = BitConverter.ToUInt32(tree, pos); pos += 4;
                    uint relOff = BitConverter.ToUInt32(tree, pos); pos += 4;

                    leaves[path] = new PvfLeaf
                    {
                        FilePath = path,
                        Crc32 = crc,
                        AlignedLength = (int)((rawLen + 3L) & 0xFFFFFFFC),
                        RelativeOffset = relOff,
                    };
                }

                Func<string, byte[]> readEntry = delegate(string relPath)
                {
                    if (string.IsNullOrEmpty(relPath)) return null;
                    string key = relPath.ToLowerInvariant().Replace('\\', '/').TrimStart('/');
                    PvfLeaf leaf;
                    if (!leaves.TryGetValue(key, out leaf) || leaf.AlignedLength <= 0) return null;
                    long offset = filePackBase + leaf.RelativeOffset;
                    if (offset < 0 || offset >= fs.Length) return null;
                    fs.Seek(offset, SeekOrigin.Begin);
                    int toRead = (int)Math.Min(leaf.AlignedLength, fs.Length - offset);
                    byte[] raw = br.ReadBytes(toRead);
                    return DecryptBytes(raw, leaf.Crc32);
                };

                if (job != null && job.IsCancelled) throw new OperationCanceledException();
                if (job != null) job.Update(true, "strings", "正在解析字符串表 (stringtable / n_string)...", 20, 100);

                stats.TreeMs = swAll.ElapsedMilliseconds;
                // Load stringtable.bin
                string[] strTable = LoadStringTable(readEntry("stringtable.bin"), enc);
                stats.StrTableMs = swAll.ElapsedMilliseconds - stats.TreeMs;
                // Load n_string.lst
                byte[] nStrLst = readEntry("n_string.lst");
                var nStringCache = LoadNStrings(nStrLst, strTable, readEntry, enc);
                stats.StringsMs = swAll.ElapsedMilliseconds - stats.TreeMs;

                // 增量前提：解析代码、编码、n_string 都没变，字符串表旧部分没变（只在末尾追加）
                ulong nStrHash = HashNStringDeps(nStrLst, strTable, leaves);
                if (outIndex != null)
                {
                    outIndex.Encode = encName;
                    outIndex.StrCount = strTable.Length;
                    outIndex.StrHash = HashStrings(strTable, strTable.Length);
                    outIndex.NStrHash = nStrHash;
                }
                long tWait = swAll.ElapsedMilliseconds;
                ParseBaseline baseline = getBaseline != null ? getBaseline() : null;
                stats.BaselineWaitMs = swAll.ElapsedMilliseconds - tWait;
                bool canReuse = baseline != null && baseline.Index != null && baseline.Items != null
                    && string.Equals(baseline.Index.ParserId, ParseIndex.CurrentParserId, StringComparison.Ordinal)
                    && string.Equals(baseline.Index.Encode, encName, StringComparison.OrdinalIgnoreCase)
                    && baseline.Index.NStrHash == nStrHash
                    && baseline.Index.StrCount <= strTable.Length
                    && HashStrings(strTable, baseline.Index.StrCount) == baseline.Index.StrHash;
                stats.Incremental = canReuse;
                if (baseline != null && !canReuse)
                    stats.FallbackReason = "字符串表或 n_string 有改动（或工具已更新）";


                var items = new List<PvfItemEntry>();
                int equCount = 0;
                int stkCount = 0;

                // Stackable items
                var stkLst = ParseLstEntries(readEntry("stackable/stackable.lst"), strTable);
                var equLst = ParseLstEntries(readEntry("equipment/equipment.lst"), strTable);
                int totalItems = stkLst.Count + equLst.Count;
                int processed = 0;

                foreach (var kv in stkLst)
                {
                    if (job != null && job.IsCancelled) throw new OperationCanceledException();
                    PvfLeaf leaf;
                    string leafKey = ResolveLeafKey(leaves, kv.Value, "stackable/", out leaf);
                    PvfItemEntry reused = canReuse ? baseline.TryReuse("stackable", kv.Key, leafKey, leaf) : null;
                    if (reused != null)
                    {
                        items.Add(reused);
                        stkCount++;
                        stats.Reused++;
                        if (outIndex != null) outIndex.Add("stackable", kv.Key, leafKey, leaf);
                    }
                    else
                    {
                        byte[] stkBytes = readEntry(kv.Value);
                        if (stkBytes == null)
                            stkBytes = readEntry("stackable/" + kv.Value);
                        if (stkBytes != null)
                        {
                            var item = ParseStackableBinary(kv.Key, kv.Value, stkBytes, strTable, nStringCache);
                            stats.Parsed++;
                            if (item != null)
                            {
                                items.Add(item);
                                stkCount++;
                                if (outIndex != null) outIndex.Add("stackable", kv.Key, leafKey, leaf);
                            }
                        }
                    }
                    processed++;
                    if (job != null && (processed % 1500 == 0 || processed == stkLst.Count))
                    {
                        int pct = 25 + (totalItems > 0 ? (processed * 58) / totalItems : 30);
                        job.Update(true, "stackable", string.Format("正在解析道具 ({0}/{1})...", processed, totalItems), pct, 100);
                    }
                }

                // Equipment items
                foreach (var kv in equLst)
                {
                    if (job != null && job.IsCancelled) throw new OperationCanceledException();
                    PvfLeaf leaf;
                    string leafKey = ResolveLeafKey(leaves, kv.Value, "equipment/", out leaf);
                    PvfItemEntry reused = canReuse ? baseline.TryReuse("equipment", kv.Key, leafKey, leaf) : null;
                    if (reused != null)
                    {
                        items.Add(reused);
                        equCount++;
                        stats.Reused++;
                        if (outIndex != null) outIndex.Add("equipment", kv.Key, leafKey, leaf);
                    }
                    else
                    {
                        byte[] equBytes = readEntry(kv.Value);
                        if (equBytes == null)
                            equBytes = readEntry("equipment/" + kv.Value);
                        if (equBytes != null)
                        {
                            var item = ParseEquipmentBinary(kv.Key, kv.Value, equBytes, strTable, nStringCache);
                            stats.Parsed++;
                            if (item != null)
                            {
                                items.Add(item);
                                equCount++;
                                if (outIndex != null) outIndex.Add("equipment", kv.Key, leafKey, leaf);
                            }
                        }
                    }
                    processed++;
                    if (job != null && (processed % 1500 == 0 || processed == totalItems))
                    {
                        int pct = 25 + (totalItems > 0 ? (processed * 58) / totalItems : 58);
                        job.Update(true, "equipment", string.Format("正在解析装备 ({0}/{1})...", processed, totalItems), pct, 100);
                    }
                }

                stats.ItemsMs = swAll.ElapsedMilliseconds - stats.TreeMs - stats.StringsMs - stats.BaselineWaitMs;
                if (job != null && job.IsCancelled) throw new OperationCanceledException();
                if (job != null) job.Update(true, "extra", "正在解析魔法封印、任务与副本字典...", 86, 100);

                // Magic seals
                var seals = ParseMagicSeals(
                    readEntry("etc/randomoption/randomizedoptionoverall2.etc") ?? readEntry("etc/randomoption/randomizedoptionoverall.etc"),
                    strTable, nStringCache);

                // Quests
                var quests = ParseQuests(readEntry("n_quest/quest.lst"), strTable, readEntry, nStringCache);

                // Dungeons
                var dungeons = ParseDungeons(readEntry("dungeon/dungeon.lst"), strTable, readEntry, nStringCache);

                stats.ExtraMs = swAll.ElapsedMilliseconds - stats.TreeMs - stats.StringsMs - stats.BaselineWaitMs - stats.ItemsMs;
                var meta = new PvfCacheMeta
                {
                    Md5 = md5,
                    Name = Path.GetFileNameWithoutExtension(pvfPath),
                    PvfPath = pvfPath,
                    Encode = encName,
                    StkCount = stkCount,
                    EquCount = equCount,
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    RulesVer = 2,
                };

                return new CachePayload
                {
                    Meta = meta,
                    Items = items,
                    MagicSeals = seals,
                    Dungeons = dungeons,
                    Quests = quests,
                };
            }
        }

        private static bool HasNonAscii(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 0x7F) return true;
            }
            return false;
        }

        internal static string[] LoadStringTable(byte[] data, Encoding enc)
        {
            if (data == null || data.Length < 4) return new string[0];
            uint len = BitConverter.ToUInt32(data, 0);
            int maxPossible = (data.Length - 4) / 4;
            int totalSlots = (int)Math.Min((long)len * 2L, maxPossible);
            if (totalSlots <= 0) return new string[0];

            var arr = new string[totalSlots];
            var toSimplify = new List<int>();
            for (int n = 0; n < totalSlots - 1; n++)
            {
                int offPos = 4 + n * 4;
                if (offPos + 8 > data.Length) break;
                uint s0 = BitConverter.ToUInt32(data, offPos);
                uint s1 = BitConverter.ToUInt32(data, offPos + 4);
                long abs0 = 4L + s0;
                long abs1 = 4L + s1;
                if (abs0 < 4 || abs1 <= abs0 || abs1 > data.Length)
                {
                    arr[n] = "";
                    continue;
                }
                string decoded = enc.GetString(data, (int)abs0, (int)(abs1 - abs0));
                arr[n] = decoded;
                if (HasNonAscii(decoded)) toSimplify.Add(n);
            }
            StringHelper.ToSimplifiedChineseInPlace(arr, toSimplify);
            return arr;
        }

        private static Dictionary<int, Dictionary<string, string>> LoadNStrings(
            byte[] lstBytes, string[] strTable, Func<string, byte[]> readEntry, Encoding enc)
        {
            var dict = new Dictionary<int, Dictionary<string, string>>();
            if (lstBytes == null) return dict;
            foreach (var kv in ParseLstEntries(lstBytes, strTable))
            {
                byte[] strBytes = readEntry(kv.Value);
                if (strBytes == null || strBytes.Length == 0) continue;
                string rawText = enc.GetString(strBytes);
                string content = HasNonAscii(rawText) ? StringHelper.ToSimplifiedChinese(rawText) : rawText;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                var lines = content.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var rawLine in lines)
                {
                    string line = rawLine.TrimEnd('\r');
                    int gt = line.IndexOf('>');
                    if (gt > 0)
                    {
                        string k = line.Substring(0, gt).Trim();
                        string v = line.Substring(gt + 1);
                        if (!map.ContainsKey(k)) map[k] = v;
                    }
                }
                dict[kv.Key] = map;
            }
            return dict;
        }

        private static List<KeyValuePair<int, string>> ParseLstEntries(byte[] data, string[] strTable)
        {
            var list = new List<KeyValuePair<int, string>>();
            if (data == null || data.Length < 12) return list;
            for (int i = 2; i + 10 <= data.Length; i += 10)
            {
                byte tagA = data[i];
                int valA = BitConverter.ToInt32(data, i + 1);
                byte tagB = data[i + 5];
                int valB = BitConverter.ToInt32(data, i + 6);

                int id = 0;
                int strIdx = -1;
                if (tagA == 2) id = valA;
                else if (tagA == 7) strIdx = valA;
                if (tagB == 2) id = valB;
                else if (tagB == 7) strIdx = valB;

                string path = (strIdx >= 0 && strIdx < strTable.Length) ? (strTable[strIdx] ?? "") : "";
                if (!string.IsNullOrEmpty(path))
                    list.Add(new KeyValuePair<int, string>(id, path));
            }
            return list;
        }

        private static string GetStr(string[] table, int idx)
        {
            if (table == null || idx < 0 || idx >= table.Length) return "";
            return table[idx] ?? "";
        }

        private PvfItemEntry ParseStackableBinary(
            int id, string path, byte[] data, string[] strTable,
            Dictionary<int, Dictionary<string, string>> nStr)
        {
            var entry = new PvfItemEntry
            {
                Id = id,
                Name = Path.GetFileNameWithoutExtension(path),
                Category = "stackable",
                ItemType = 2,
                ItemTypeZh = "消耗品",
                StackLimit = ServerItemRules.DefaultStackLimit, // STStackableScript +0x364 默认值
                AttachType = "[free]",
                IsAvatar = false,
            };

            string currentSeg = "";
            string stackableTag = "";
            var jobs = new List<string>();
            int n = data.Length;
            int iconStrSeen = 0;

            for (int i = 2; i + 5 <= n; i += 5)
            {
                byte tag = data[i];
                int val = BitConverter.ToInt32(data, i + 1);
                if (tag == 5)
                {
                    currentSeg = GetStr(strTable, val);
                    iconStrSeen = 0;
                    continue;
                }

                string sVal = "";
                if (tag == 6 || tag == 7 || tag == 8)
                    sVal = GetStr(strTable, val);
                else if (tag == 9 && i + 10 <= n)
                {
                    int nextIdx = BitConverter.ToInt32(data, i + 6);
                    string k = GetStr(strTable, nextIdx);
                    Dictionary<string, string> m;
                    if (nStr.TryGetValue(val, out m))
                        m.TryGetValue(k, out sVal);
                }

                if (currentSeg == "[name]" && !string.IsNullOrEmpty(sVal))
                    entry.Name = sVal;
                else if (currentSeg == "[rarity]" && tag == 2)
                    entry.Rarity = val;
                else if (currentSeg == "[minimum level]" && tag == 2 && val > 0)
                    entry.MinLevel = val;
                else if (currentSeg == "[usable job]" && !string.IsNullOrEmpty(sVal))
                    AppendJobToken(jobs, sVal);
                else if (currentSeg == "[stack limit]" && tag == 2)
                    entry.StackLimit = val; // 服务端 ScanInt 原样写入，不过滤 0/负数
                else if (currentSeg == "[sub type]" && tag == 2)
                    entry.SubType = val;
                else if (currentSeg == "[attach type]" && !string.IsNullOrEmpty(sVal))
                    entry.AttachType = sVal;
                else if (currentSeg == "[stackable type]" && !string.IsNullOrEmpty(sVal))
                    stackableTag = sVal;
                else if (currentSeg == "[icon]")
                {
                    if ((tag == 6 || tag == 7 || tag == 8) && iconStrSeen == 0 && !string.IsNullOrEmpty(sVal))
                    {
                        entry.IconPath = sVal.ToLowerInvariant().Replace('\\', '/');
                        iconStrSeen = 1;
                    }
                    else if (tag == 2)
                    {
                        entry.IconFrame = val;
                    }
                }
            }

            if (jobs.Count > 0)
                entry.UsableJobs = string.Join(",", jobs.ToArray());

            if (!string.IsNullOrEmpty(stackableTag))
            {
                entry.TypeTag = stackableTag.ToLowerInvariant();
                KeyValuePair<int, string> mapped;
                if (StkCategoryMap.TryGetValue(stackableTag, out mapped))
                {
                    entry.ItemType = mapped.Key;
                    entry.ItemTypeZh = mapped.Value;
                }
                else
                {
                    entry.ItemType = 2;
                    entry.ItemTypeZh = stackableTag.Trim('[', ']');
                }
            }
            return entry;
        }

        private PvfItemEntry ParseEquipmentBinary(
            int id, string path, byte[] data, string[] strTable,
            Dictionary<int, Dictionary<string, string>> nStr)
        {
            var entry = new PvfItemEntry
            {
                Id = id,
                Name = Path.GetFileNameWithoutExtension(path),
                Category = "equipment",
                ItemType = 1,
                ItemTypeZh = "装备",
                StackLimit = 1,
                AttachType = "[trade]",
                IsAvatar = false,
            };

            string currentSeg = "";
            string equTag = "";
            var jobs = new List<string>();
            int n = data.Length;
            int iconStrSeen = 0;

            for (int i = 2; i + 5 <= n; i += 5)
            {
                byte tag = data[i];
                int val = BitConverter.ToInt32(data, i + 1);
                if (tag == 5)
                {
                    currentSeg = GetStr(strTable, val);
                    iconStrSeen = 0;
                    continue;
                }

                string sVal = "";
                if (tag == 6 || tag == 7 || tag == 8)
                    sVal = GetStr(strTable, val);
                else if (tag == 9 && i + 10 <= n)
                {
                    int nextIdx = BitConverter.ToInt32(data, i + 6);
                    string k = GetStr(strTable, nextIdx);
                    Dictionary<string, string> m;
                    if (nStr.TryGetValue(val, out m))
                        m.TryGetValue(k, out sVal);
                }

                if (currentSeg == "[name]" && !string.IsNullOrEmpty(sVal))
                    entry.Name = sVal;
                else if (currentSeg == "[rarity]" && tag == 2)
                    entry.Rarity = val;
                else if (currentSeg == "[minimum level]" && tag == 2 && val > 0)
                    entry.MinLevel = val;
                else if (currentSeg == "[usable job]" && !string.IsNullOrEmpty(sVal))
                    AppendJobToken(jobs, sVal);
                else if (currentSeg == "[sub type]" && tag == 2)
                    entry.SubType = val;
                else if (currentSeg == "[attach type]" && !string.IsNullOrEmpty(sVal))
                    entry.AttachType = sVal;
                else if (currentSeg == "[equipment type]" && !string.IsNullOrEmpty(sVal))
                    equTag = sVal;
                else if (currentSeg == "[icon]")
                {
                    if ((tag == 6 || tag == 7 || tag == 8) && iconStrSeen == 0 && !string.IsNullOrEmpty(sVal))
                    {
                        entry.IconPath = sVal.ToLowerInvariant().Replace('\\', '/');
                        iconStrSeen = 1;
                    }
                    else if (tag == 2)
                    {
                        entry.IconFrame = val;
                    }
                }
            }

            if (jobs.Count > 0)
                entry.UsableJobs = string.Join(",", jobs.ToArray());

            string lowerPath = (path ?? "").ToLowerInvariant();
            if (lowerPath.Contains("avatar") || equTag.IndexOf("avatar", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                entry.IsAvatar = true;
                entry.ItemType = 8;
            }
            if (!string.IsNullOrEmpty(equTag))
            {
                entry.TypeTag = equTag.ToLowerInvariant();
                string zh;
                if (EquCategoryZh.TryGetValue(equTag, out zh))
                {
                    entry.ItemTypeZh = zh;
                }
                else
                {
                    entry.ItemTypeZh = equTag.Trim('[', ']');
                }
                if (!entry.IsAvatar)
                {
                    if (string.Equals(equTag, "[creature]", StringComparison.OrdinalIgnoreCase))
                        entry.ItemType = 5;
                    else if (equTag.IndexOf("artifact", StringComparison.OrdinalIgnoreCase) >= 0)
                        entry.ItemType = 6;
                }
            }
            return entry;
        }

        private static Dictionary<int, string> ParseMagicSeals(
            byte[] data, string[] strTable, Dictionary<int, Dictionary<string, string>> nStr)
        {
            var seals = new Dictionary<int, string>();
            seals[0] = "";
            if (data == null || data.Length < 12) return seals;

            // DNF randomizedoptionoverall2.etc stores sequential (int id, string/seg "[name:...]") pairs
            // as well as optional structured blocks. Decode flat tokens first so we catch id->name reliably.
            for (int i = 2; i + 5 <= data.Length; i += 5)
            {
                byte tag = data[i];
                int val = BitConverter.ToInt32(data, i + 1);
                if (tag == 2 && val > 0 && i + 10 <= data.Length)
                {
                    byte nextTag = data[i + 5];
                    int nextVal = BitConverter.ToInt32(data, i + 6);
                    string s = "";
                    if (nextTag == 5 || nextTag == 6 || nextTag == 7 || nextTag == 8)
                        s = GetStr(strTable, nextVal);
                    else if (nextTag == 9 && i + 15 <= data.Length)
                        s = ReadStrVal(nextTag, nextVal, data, i + 5, strTable, nStr);

                    if (!string.IsNullOrEmpty(s))
                    {
                        string cleaned = s.Replace("[", "").Replace("]", "");
                        int colon = cleaned.IndexOf(':');
                        if (colon >= 0) cleaned = cleaned.Substring(0, colon);
                        cleaned = cleaned.Trim();
                        if (!string.IsNullOrEmpty(cleaned) && !cleaned.StartsWith("/"))
                        {
                            seals[val] = cleaned;
                        }
                    }
                }
            }
            return seals;
        }

        private static List<Dictionary<string, object>> ParseQuests(
            byte[] lstBytes, string[] strTable, Func<string, byte[]> readEntry,
            Dictionary<int, Dictionary<string, string>> nStr)
        {
            var quests = new List<Dictionary<string, object>>();
            if (lstBytes == null) return quests;
            foreach (var kv in ParseLstEntries(lstBytes, strTable))
            {
                byte[] qb = readEntry(kv.Value) ?? readEntry("n_quest/" + kv.Value);
                if (qb == null) continue;
                string name = Path.GetFileNameWithoutExtension(kv.Value);
                string qtype = "";
                int minLev = 1;
                string seg = "";
                for (int i = 2; i + 5 <= qb.Length; i += 5)
                {
                    byte tag = qb[i];
                    int val = BitConverter.ToInt32(qb, i + 1);
                    if (tag == 5) { seg = GetStr(strTable, val); continue; }
                    if (seg == "[name]")
                    {
                        string s = ReadStrVal(tag, val, qb, i, strTable, nStr);
                        if (!string.IsNullOrEmpty(s)) name = s;
                    }
                    else if (seg == "[type]")
                    {
                        string s = ReadStrVal(tag, val, qb, i, strTable, nStr);
                        if (!string.IsNullOrEmpty(s)) qtype = s;
                    }
                    else if ((seg == "[minimum level]" || seg == "[level]") && tag == 2 && minLev == 1)
                    {
                        minLev = val;
                    }
                }
                quests.Add(new Dictionary<string, object>
                {
                    { "id", kv.Key },
                    { "name", name },
                    { "type", qtype },
                    { "min_level", minLev },
                });
            }
            return quests;
        }

        private static Dictionary<int, string> ParseDungeons(
            byte[] lstBytes, string[] strTable, Func<string, byte[]> readEntry,
            Dictionary<int, Dictionary<string, string>> nStr)
        {
            var d = new Dictionary<int, string>();
            if (lstBytes == null) return d;
            foreach (var kv in ParseLstEntries(lstBytes, strTable))
            {
                byte[] db = readEntry(kv.Value) ?? readEntry("dungeon/" + kv.Value);
                string name = Path.GetFileNameWithoutExtension(kv.Value);
                if (db != null)
                {
                    string seg = "";
                    for (int i = 2; i + 5 <= db.Length; i += 5)
                    {
                        byte tag = db[i];
                        int val = BitConverter.ToInt32(db, i + 1);
                        if (tag == 5) { seg = GetStr(strTable, val); continue; }
                        if (seg == "[name]")
                        {
                            string s = ReadStrVal(tag, val, db, i, strTable, nStr);
                            if (!string.IsNullOrEmpty(s)) { name = s; break; }
                        }
                    }
                }
                d[kv.Key] = name;
            }
            return d;
        }

        private static string ReadStrVal(
            byte tag, int val, byte[] data, int i, string[] strTable,
            Dictionary<int, Dictionary<string, string>> nStr)
        {
            if (tag == 6 || tag == 7 || tag == 8) return GetStr(strTable, val);
            if (tag == 9 && i + 10 <= data.Length)
            {
                int nextIdx = BitConverter.ToInt32(data, i + 6);
                string k = GetStr(strTable, nextIdx);
                Dictionary<string, string> m;
                string s;
                if (nStr.TryGetValue(val, out m) && m.TryGetValue(k, out s)) return s;
            }
            return "";
        }

        /// <summary>有元数据，且有二进制缓存或老的 gz 缓存。</summary>
        private bool HasCache(string md5)
        {
            if (string.IsNullOrEmpty(md5) || !File.Exists(GetMetaFilePath(md5))) return false;
            return File.Exists(GetBinCacheFilePath(md5)) || File.Exists(GetCacheFilePath(md5));
        }

        private string GetCacheFilePath(string md5)
        {
            return Path.Combine(_config.PvfCacheDir, md5 + ".gmcache.gz");
        }

        private string GetBinCacheFilePath(string md5)
        {
            return Path.Combine(_config.PvfCacheDir, md5 + ".gmbin");
        }

        private string GetMetaFilePath(string md5)
        {
            return Path.Combine(_config.PvfCacheDir, md5 + ".meta.json");
        }

        private static void WriteBinaryCache(string binPath, CachePayload payload)
        {
            if (payload == null) return;
            string tmpPath = binPath + ".tmp";
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write((byte)'G');
                bw.Write((byte)'M');
                bw.Write((byte)'B');
                bw.Write((byte)'N');
                bw.Write(2); // format version（2 = meta 末尾追加 rules_ver）

                var m = payload.Meta ?? new PvfCacheMeta();
                bw.Write(m.Md5 ?? "");
                bw.Write(m.Name ?? "");
                bw.Write(m.PvfPath ?? "");
                bw.Write(m.Encode ?? "");
                bw.Write(m.EquCount);
                bw.Write(m.StkCount);
                bw.Write(m.CreatedAt ?? "");
                bw.Write(m.RulesVer);

                var items = payload.Items;
                int itemCount = items != null ? items.Count : 0;
                bw.Write(itemCount);
                if (items != null)
                {
                    for (int i = 0; i < itemCount; i++)
                    {
                        var it = items[i];
                        bw.Write(it.Id);
                        bw.Write(it.Name ?? "");
                        bw.Write(it.Category ?? "");
                        bw.Write(it.TypeTag ?? "");
                        bw.Write(it.SubType);
                        bw.Write(it.MinLevel);
                        bw.Write(it.UsableJobs ?? "");
                        bw.Write(it.StackLimit);
                        bw.Write(it.Rarity);
                        bw.Write(it.AttachType ?? "");
                        bw.Write(it.IconPath ?? "");
                        bw.Write(it.IconFrame);
                        bw.Write(it.AvatarSlot);
                        bw.Write(it.HasOutputIndex);
                        bw.Write(it.ItemType);
                        bw.Write(it.ItemTypeZh ?? "");
                        bw.Write(it.IsAvatar);
                    }
                }

                var seals = payload.MagicSeals;
                bw.Write(seals != null ? seals.Count : 0);
                if (seals != null)
                {
                    foreach (var kv in seals)
                    {
                        bw.Write(kv.Key);
                        bw.Write(kv.Value ?? "");
                    }
                }

                var dungeons = payload.Dungeons;
                bw.Write(dungeons != null ? dungeons.Count : 0);
                if (dungeons != null)
                {
                    foreach (var kv in dungeons)
                    {
                        bw.Write(kv.Key);
                        bw.Write(kv.Value ?? "");
                    }
                }

                var quests = payload.Quests;
                int qCount = quests != null ? quests.Count : 0;
                bw.Write(qCount);
                if (quests != null)
                {
                    for (int i = 0; i < qCount; i++)
                    {
                        var q = quests[i];
                        object v;
                        int qid = q.TryGetValue("id", out v) ? Convert.ToInt32(v) : 0;
                        string qname = q.TryGetValue("name", out v) ? Convert.ToString(v) ?? "" : "";
                        string qtype = q.TryGetValue("type", out v) ? Convert.ToString(v) ?? "" : "";
                        int qlev = q.TryGetValue("min_level", out v) ? Convert.ToInt32(v) : 1;
                        bw.Write(qid);
                        bw.Write(qname);
                        bw.Write(qtype);
                        bw.Write(qlev);
                    }
                }
            }
            if (File.Exists(binPath)) File.Delete(binPath);
            File.Move(tmpPath, binPath);
        }

        private static bool TryReadBinaryCache(string binPath, out CachePayload payload)
        {
            payload = null;
            using (var fs = new FileStream(binPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            using (var br = new BinaryReader(fs, Encoding.UTF8))
            {
                if (fs.Length < 8) return false;
                if (br.ReadByte() != (byte)'G' || br.ReadByte() != (byte)'M' ||
                    br.ReadByte() != (byte)'B' || br.ReadByte() != (byte)'N')
                    return false;
                int fmt = br.ReadInt32();
                if (fmt != 1 && fmt != 2) return false;

                var meta = new PvfCacheMeta
                {
                    Md5 = br.ReadString(),
                    Name = br.ReadString(),
                    PvfPath = br.ReadString(),
                    Encode = br.ReadString(),
                    EquCount = br.ReadInt32(),
                    StkCount = br.ReadInt32(),
                    CreatedAt = br.ReadString(),
                };
                if (fmt >= 2) meta.RulesVer = br.ReadInt32();

                int itemCount = br.ReadInt32();
                if (itemCount < 0 || itemCount > 2000000) return false;
                var items = new List<PvfItemEntry>(itemCount);
                for (int i = 0; i < itemCount; i++)
                {
                    items.Add(new PvfItemEntry
                    {
                        Id = br.ReadInt32(),
                        Name = br.ReadString(),
                        Category = br.ReadString(),
                        TypeTag = br.ReadString(),
                        SubType = br.ReadInt32(),
                        MinLevel = br.ReadInt32(),
                        UsableJobs = br.ReadString(),
                        StackLimit = br.ReadInt32(),
                        Rarity = br.ReadInt32(),
                        AttachType = br.ReadString(),
                        IconPath = br.ReadString(),
                        IconFrame = br.ReadInt32(),
                        AvatarSlot = br.ReadInt32(),
                        HasOutputIndex = br.ReadBoolean(),
                        ItemType = br.ReadInt32(),
                        ItemTypeZh = br.ReadString(),
                        IsAvatar = br.ReadBoolean(),
                    });
                }

                int sealCount = br.ReadInt32();
                var seals = new Dictionary<int, string>(Math.Max(0, sealCount));
                for (int i = 0; i < sealCount; i++)
                {
                    seals[br.ReadInt32()] = br.ReadString();
                }

                int dgnCount = br.ReadInt32();
                var dungeons = new Dictionary<int, string>(Math.Max(0, dgnCount));
                for (int i = 0; i < dgnCount; i++)
                {
                    dungeons[br.ReadInt32()] = br.ReadString();
                }

                int qCount = br.ReadInt32();
                var quests = new List<Dictionary<string, object>>(Math.Max(0, qCount));
                for (int i = 0; i < qCount; i++)
                {
                    int qid = br.ReadInt32();
                    string qname = br.ReadString();
                    string qtype = br.ReadString();
                    int qlev = br.ReadInt32();
                    quests.Add(new Dictionary<string, object>(4)
                    {
                        { "id", qid },
                        { "name", qname },
                        { "type", qtype },
                        { "min_level", qlev },
                    });
                }

                payload = new CachePayload
                {
                    Meta = meta,
                    Items = items,
                    MagicSeals = seals,
                    Dungeons = dungeons,
                    Quests = quests,
                };
                return true;
            }
        }

        private PvfCacheMeta ReadMeta(string md5)
        {
            string p = GetMetaFilePath(md5);
            if (!File.Exists(p)) return null;
            return JsonConvert.DeserializeObject<PvfCacheMeta>(File.ReadAllText(p, Encoding.UTF8));
        }

        private void WriteMeta(PvfCacheMeta meta)
        {
            Directory.CreateDirectory(_config.PvfCacheDir);
            File.WriteAllText(GetMetaFilePath(meta.Md5), JsonConvert.SerializeObject(meta, Formatting.Indented), new UTF8Encoding(false));
        }

        private List<PvfCacheMeta> ScanCacheMetas()
        {
            var list = new List<PvfCacheMeta>();
            if (!Directory.Exists(_config.PvfCacheDir)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>(Directory.GetFiles(_config.PvfCacheDir, "*.gmbin"));
            files.AddRange(Directory.GetFiles(_config.PvfCacheDir, "*.gmcache.gz"));
            foreach (string f in files)
            {
                string fn = Path.GetFileName(f);
                string md5 = fn.EndsWith(".gmbin", StringComparison.OrdinalIgnoreCase)
                    ? fn.Substring(0, fn.Length - ".gmbin".Length)
                    : fn.Substring(0, fn.Length - ".gmcache.gz".Length);
                if (!seen.Add(md5)) continue;
                PvfCacheMeta meta = null;
                try { meta = ReadMeta(md5); } catch { }
                if (meta == null)
                {
                    meta = new PvfCacheMeta { Md5 = md5, Name = md5.Substring(0, Math.Min(8, md5.Length)) };
                }
                meta.CacheFile = f;
                meta.CacheSize = new FileInfo(f).Length;
                list.Add(meta);
            }
            list.Sort((a, b) => string.Compare(b.CreatedAt ?? "", a.CreatedAt ?? "", StringComparison.Ordinal));
            return list;
        }

        private string ResolveCacheMd5(string keyword)
        {
            if (string.IsNullOrEmpty(keyword)) return "";
            string kw = keyword.Trim();
            foreach (var m in ScanCacheMetas())
            {
                if (string.Equals(m.Md5, kw, StringComparison.OrdinalIgnoreCase) ||
                    m.Md5.StartsWith(kw, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Name, kw, StringComparison.OrdinalIgnoreCase))
                {
                    return m.Md5;
                }
            }
            return "";
        }
    }
}

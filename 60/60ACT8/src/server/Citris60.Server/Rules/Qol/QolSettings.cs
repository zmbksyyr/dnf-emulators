using System.Text.Json;
using System.Text.Json.Serialization;

namespace Citris60.Server;

/// <summary>
/// 2026-12-21 phase12 "OP·105度游戏管家"（游戏内 act8qol.dll 内辅）：
///   - Guard：GM 网页「账号与角色」里按角色开关的管家授权（qol_guard.json，网页 GM 进程写、游戏服按 mtime 热读）。
///   - State：内辅面板推到服务端的按角色运行参数（3S 评分 / 自动翻牌 / 顺图 / 一键分解出售阈值等，纯内存，面板重开时重新下发）。
/// </summary>
public sealed class QolCharState
{
    public bool Score3s { get; set; }
    public int AutoCard { get; set; }
    public int FastRoom { get; set; }
    public bool FastRoomForce { get; set; }
    public int DisjointGrade { get; set; } = 2;
    public int SellGrade { get; set; } = 1;
    /// <summary>s186 快捷行囊：热键分解 / 热键出售 品质清单位图（bit0..5 = 普通/高级/稀有/神器/史诗/勇者；0=不处理）。替代旧的阈值字段。</summary>
    public int GradeMask { get; set; }
    /// <summary>s190 快捷行囊：热键分解 / 热键出售 分开的独立品质选取框位图（bit0..5 同上；0=框内为空）。旧客户端只传 grade_mask 时回落到 GradeMask。</summary>
    public int DisjMask { get; set; }
    public int SellMask { get; set; }
    /// <summary>s190 等级范围（按装备 PVF [minimum level] 过滤；0=留空 → 默认 1 / 60；min&gt;max 时服务端互换）。</summary>
    public int DisjLvMin { get; set; }
    public int DisjLvMax { get; set; }
    public int SellLvMin { get; set; }
    public int SellLvMax { get; set; }
    public bool IncludeCreature { get; set; }
    public bool Adult { get; set; }
    /// <summary>2026-12-21 无限负重：角色属性块偏移 58（InventoryLimit = 客户端「重量」条上限）改写为 InfWeightLimit。</summary>
    public bool InfWeight { get; set; }

    public QolCharState Clone() => (QolCharState)MemberwiseClone();
}

/// <summary>
/// 2026-12-20 phase13 「上帝模式」按角色持久化状态（runtime\qol_god.json，重启/重登不丢）：
///   Immune：免疫伤害（致命伤不进入死亡，瞬间满血复活）
///   Stats[30]：角色面板属性赋能调整量（有符号，单位=面板单位；索引见 QolGodStats）
/// </summary>
public sealed class QolGodState
{
    public bool Immune { get; set; }
    public int[] Stats { get; set; } = new int[QolGodStats.Count];

    public QolGodState Clone()
    {
        int[] s = new int[QolGodStats.Count];
        if (Stats is not null)
            for (int i = 0; i < s.Length && i < Stats.Length; i++) s[i] = Math.Clamp(Stats[i], -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue);
        return new QolGodState { Immune = Immune, Stats = s };
    }

    public bool HasAnyStat
    {
        get
        {
            if (Stats is null) return false;
            for (int i = 0; i < Stats.Length; i++) if (Stats[i] != 0) return true;
            return false;
        }
    }
}

public sealed class QolGodTable
{
    public Dictionary<string, QolGodState> Chars { get; set; } = [];
}

/// <summary>调试探针：把原始值写进 83 字节 USERINFO 属性块的指定偏移（仅内存，不落盘；用于定位扩展区字段）。</summary>
public sealed class QolProbeEntry
{
    public int Off { get; set; }
    public string Type { get; set; } = "u16";
    public int Val { get; set; }
}

public sealed class QolSettings
{
    /// <summary>GM 按角色授权表（与网页 GM 共享的 qol_guard.json）。</summary>
    public sealed class GuardTable
    {
        public List<long> Chars { get; set; } = [];
    }

    [JsonIgnore] public static QolSettings? Active { get; private set; }

    [JsonIgnore] public string GuardFilePath { get; private set; } = string.Empty;
    [JsonIgnore] private readonly object _guardLock = new();
    [JsonIgnore] private DateTime _guardMtime = DateTime.MinValue;
    [JsonIgnore] private readonly HashSet<long> _guard = [];

    [JsonIgnore] private readonly object _stateLock = new();
    [JsonIgnore] private readonly Dictionary<long, QolCharState> _states = [];

    [JsonIgnore] public string GodFilePath { get; private set; } = string.Empty;
    [JsonIgnore] private readonly object _godLock = new();
    [JsonIgnore] private readonly Dictionary<long, QolGodState> _god = [];
    [JsonIgnore] private readonly List<QolProbeEntry> _probe = [];

    // 2026-12-22 s161/s171 巅峰模式：模块4 强化必成（装备强化 100% 成功，长期生效直到取消勾选保存）按角色持久化到 runtime\qol_peak.json
    // 2026-12-23 s185：新增模块5 合成必中（任何装扮合成器 100% 出同部位稀有装扮，长期生效），同文件 ComposeChars 字段
    // 2026-12-24 s212：模块4/5 由「勾选开关」改为刻度尺百分比 0–100%（0=关闭，100=必成/必中）；
    //   EnhancePct / ComposePct 存 {角色id: 百分比}；旧字段 Chars / ComposeChars 兼容保留（读旧文件→按 100 迁移，写时 100 的同步写回旧字段）
    // 2026-12-24 s226：「0=关闭」语义陷阱修复 —— 滑块 0–100 是字面百分比（0=必定失败/永不出稀有，100=必成/必中）；
    //   关闭 = 字典里没有该角色（PeakEnhancePercent/PeakComposePercent 返回 -1），qol_peak.json 里 0 也会持久化
    public sealed class PeakTable
    {
        public List<long> Chars { get; set; } = [];
        public List<long> ComposeChars { get; set; } = [];
        public Dictionary<long, int> EnhancePct { get; set; } = [];
        public Dictionary<long, int> ComposePct { get; set; } = [];
        // s238：模块4 / 模块5「免金币免材料」—— 存开启该选项的角色 id 列表
        public List<long> EnhanceFree { get; set; } = [];
        public List<long> ComposeFree { get; set; } = [];
    }

    [JsonIgnore] public string PeakFilePath { get; private set; } = string.Empty;
    [JsonIgnore] private readonly object _peakLock = new();
    [JsonIgnore] private readonly Dictionary<long, int> _peakEnhance = [];
    [JsonIgnore] private readonly Dictionary<long, int> _peakCompose = [];
    [JsonIgnore] private readonly HashSet<long> _peakEnhanceFree = [];
    [JsonIgnore] private readonly HashSet<long> _peakComposeFree = [];

    public void Init(ServerConfig config)
    {
        Active = this;
        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(config.DatabasePath)) ?? ".";
            GuardFilePath = Path.Combine(dir, "qol_guard.json");
            GodFilePath = Path.Combine(dir, "qol_god.json");
            PeakFilePath = Path.Combine(dir, "qol_peak.json");
        }
        catch
        {
            GuardFilePath = string.Empty;
            GodFilePath = string.Empty;
            PeakFilePath = string.Empty;
        }
        try { ReloadGuardLocked(force: true); } catch { }
        try { LoadGodLocked(); } catch (Exception ex) { DnfLog.Warn("qol", $"load qol_god.json failed: {ex.Message}"); }
        try { LoadPeakLocked(); } catch (Exception ex) { DnfLog.Warn("qol", $"load qol_peak.json failed: {ex.Message}"); }
        DnfLog.Info("qol", $"qol settings init guardFile={GuardFilePath} guards={GuardCount()} godFile={GodFilePath} godChars={GodCount()} peakFile={PeakFilePath} peakEnhance={PeakEnhanceCount()} peakCompose={PeakComposeCount()}");
    }

    // ---------------- 巅峰模式 · 强化必成 / 合成必中 持久化（qol_peak.json） ----------------

    private void LoadPeakLocked()
    {
        lock (_peakLock)
        {
            _peakEnhance.Clear();
            _peakCompose.Clear();
            _peakEnhanceFree.Clear();
            _peakComposeFree.Clear();
            if (string.IsNullOrEmpty(PeakFilePath) || !File.Exists(PeakFilePath)) return;
            string json = File.ReadAllText(PeakFilePath);
            PeakTable? t = JsonSerializer.Deserialize<PeakTable>(json);
            if (t?.EnhanceFree is { } free1)
                foreach (long id in free1) if (id > 0) _peakEnhanceFree.Add(id);
            if (t?.ComposeFree is { } free2)
                foreach (long id in free2) if (id > 0) _peakComposeFree.Add(id);
            if (t?.Chars is { } list)
                foreach (long id in list) if (id > 0) _peakEnhance[id] = 100;
            if (t?.ComposeChars is { } list2)
                foreach (long id in list2) if (id > 0) _peakCompose[id] = 100;
            if (t?.EnhancePct is { } d1)
                foreach (var kv in d1) { if (kv.Key > 0 && kv.Value >= 0) _peakEnhance[kv.Key] = Math.Clamp(kv.Value, 0, 100); }
            if (t?.ComposePct is { } d2)
                foreach (var kv in d2) { if (kv.Key > 0 && kv.Value >= 0) _peakCompose[kv.Key] = Math.Clamp(kv.Value, 0, 100); }
        }
    }

    private void SavePeakLocked()
    {
        try
        {
            if (string.IsNullOrEmpty(PeakFilePath)) return;
            var t = new PeakTable
            {
                Chars = [.. _peakEnhance.Where(kv => kv.Value >= 100).Select(kv => kv.Key).OrderBy(x => x)],
                ComposeChars = [.. _peakCompose.Where(kv => kv.Value >= 100).Select(kv => kv.Key).OrderBy(x => x)],
                EnhancePct = _peakEnhance.ToDictionary(kv => kv.Key, kv => kv.Value),
                ComposePct = _peakCompose.ToDictionary(kv => kv.Key, kv => kv.Value),
                EnhanceFree = [.. _peakEnhanceFree.OrderBy(x => x)],
                ComposeFree = [.. _peakComposeFree.OrderBy(x => x)],
            };
            string tmp = PeakFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(t));
            File.Move(tmp, PeakFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            DnfLog.Warn("qol", $"save qol_peak.json failed: {ex.Message}");
        }
    }

    public int PeakEnhanceCount()
    {
        lock (_peakLock) return _peakEnhance.Count;
    }

    /// <summary>
    /// s231：清空所有角色的巅峰模式 模块4「强化成功率」设置（仅 _peakEnhance，不动模块5 合成必中率），返回被清空的角色数。
    /// 活动 60「装备强化乐翻天」每次 GM 保存/调整强化成功率（全服生效）时由 GameServices.RefreshEventsLocked 调用：
    /// 活动 60 的设置优先覆盖管家 —— 清空后管家模块4 在内辅读到 enhance_pct = -1 会自动取消勾选；玩家若想改用管家成功率，需自己到管家重新勾选设置并保存。
    /// </summary>
    public int ClearAllPeakEnhance()
    {
        lock (_peakLock)
        {
            int count = _peakEnhance.Count;
            bool freeChanged = _peakEnhanceFree.Count > 0;   // s238：免金币免材料同属模块4 效果，一并清空
            if (count == 0 && !freeChanged) return 0;
            _peakEnhance.Clear();
            _peakEnhanceFree.Clear();
            SavePeakLocked();
            return freeChanged ? Math.Max(count, 1) : count;
        }
    }

    public int PeakComposeCount()
    {
        lock (_peakLock) return _peakCompose.Count;
    }

    /// <summary>
    /// s232：清空所有角色的巅峰模式 模块5「合成必中率」设置（仅 _peakCompose，不动模块4 强化成功率），返回被清空的角色数。
    /// 活动 59「天空套的合同旅途」每次 GM 保存/调整合成率（全服生效）时由 GameServices.RefreshEventsLocked 调用：
    /// 活动 59 的设置优先覆盖管家 —— 清空后管家模块5 在内辅读到 compose_pct = -1 会自动取消勾选；玩家若想改用管家合成率，需自己到管家重新勾选设置并保存。
    /// </summary>
    public int ClearAllPeakCompose()
    {
        lock (_peakLock)
        {
            int count = _peakCompose.Count;
            bool freeChanged = _peakComposeFree.Count > 0;   // s238：免金币免材料同属模块5 效果，一并清空
            if (count == 0 && !freeChanged) return 0;
            _peakCompose.Clear();
            _peakComposeFree.Clear();
            SavePeakLocked();
            return freeChanged ? Math.Max(count, 1) : count;
        }
    }

    /// <summary>s226：该角色的模块4「强化成功率」百分比；-1=关闭（不干预，走原概率）；0..100=强制成功率（0=必定失败，100=必定成功）。</summary>
    public int PeakEnhancePercent(long characterId)
    {
        if (characterId <= 0) return -1;
        lock (_peakLock) return _peakEnhance.TryGetValue(characterId, out int pct) ? pct : -1;
    }

    /// <summary>s226：设置「强化成功率」百分比（-1=关闭；0..100=成功率；持久化到 qol_peak.json）。</summary>
    public bool SetPeakEnhancePercent(long characterId, int percent)
    {
        if (characterId <= 0) return false;
        percent = Math.Clamp(percent, -1, 100);
        lock (_peakLock)
        {
            if (percent < 0) _peakEnhance.Remove(characterId);
            else _peakEnhance[characterId] = percent;
            SavePeakLocked();
            return PeakEnhancePercent(characterId) == percent;
        }
    }

    /// <summary>兼容旧调用：该角色是否「强化必成」（百分比 = 100）。</summary>
    public bool IsPeakEnhanceSure(long characterId) => PeakEnhancePercent(characterId) >= 100;

    /// <summary>兼容旧调用：开=100% / 关=关闭（-1）。</summary>
    public bool SetPeakEnhanceSure(long characterId, bool on) => SetPeakEnhancePercent(characterId, on ? 100 : -1);

    /// <summary>s238：该角色模块4「强化免金币免材料」是否开启（强化不扣金币、不扣炉岩炭等材料）。</summary>
    public bool PeakEnhanceFree(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_peakLock) return _peakEnhanceFree.Contains(characterId);
    }

    /// <summary>s238：设置模块4「强化免金币免材料」（持久化到 qol_peak.json EnhanceFree）。</summary>
    public bool SetPeakEnhanceFree(long characterId, bool on)
    {
        if (characterId <= 0) return false;
        lock (_peakLock)
        {
            if (on) _peakEnhanceFree.Add(characterId);
            else _peakEnhanceFree.Remove(characterId);
            SavePeakLocked();
            return _peakEnhanceFree.Contains(characterId) == on;
        }
    }

    /// <summary>s226：该角色的模块5「合成必中率」百分比；-1=关闭（走原概率）；0..100=强制出稀有率（0=永不出稀有，100=必中）。</summary>
    public int PeakComposePercent(long characterId)
    {
        if (characterId <= 0) return -1;
        lock (_peakLock) return _peakCompose.TryGetValue(characterId, out int pct) ? pct : -1;
    }

    /// <summary>s226：设置「合成必中率」百分比（-1=关闭；0..100；持久化到 qol_peak.json）。</summary>
    public bool SetPeakComposePercent(long characterId, int percent)
    {
        if (characterId <= 0) return false;
        percent = Math.Clamp(percent, -1, 100);
        lock (_peakLock)
        {
            if (percent < 0) _peakCompose.Remove(characterId);
            else _peakCompose[characterId] = percent;
            SavePeakLocked();
            return PeakComposePercent(characterId) == percent;
        }
    }

    /// <summary>兼容旧调用：该角色是否「合成必中」（百分比 = 100）。</summary>
    public bool IsPeakComposeSure(long characterId) => PeakComposePercent(characterId) >= 100;

    /// <summary>兼容旧调用：开=100% / 关=关闭（-1）。</summary>
    public bool SetPeakComposeSure(long characterId, bool on) => SetPeakComposePercent(characterId, on ? 100 : -1);

    /// <summary>s238：该角色模块5「装扮合成免金币免材料」是否开启（合成不扣金币、不扣装扮合成器）。</summary>
    public bool PeakComposeFree(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_peakLock) return _peakComposeFree.Contains(characterId);
    }

    /// <summary>s238：设置模块5「装扮合成免金币免材料」（持久化到 qol_peak.json ComposeFree）。</summary>
    public bool SetPeakComposeFree(long characterId, bool on)
    {
        if (characterId <= 0) return false;
        lock (_peakLock)
        {
            if (on) _peakComposeFree.Add(characterId);
            else _peakComposeFree.Remove(characterId);
            SavePeakLocked();
            return _peakComposeFree.Contains(characterId) == on;
        }
    }

    // ---------------- s162 稀有装扮兑换券「自选兑换」待选标记（仅内存，不持久化） ----------------
    // 右键兑换券(2681594) 置位 → 内辅轮询 rare_peek 后自动弹自选窗 → 确认兑换 / 取消 / 下线即清除。
    [JsonIgnore] private readonly HashSet<long> _rarePending = [];

    public bool IsRarePending(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_peakLock) return _rarePending.Contains(characterId);
    }

    public void SetRarePending(long characterId, bool on)
    {
        if (characterId <= 0) return;
        lock (_peakLock)
        {
            if (on) _rarePending.Add(characterId);
            else _rarePending.Remove(characterId);
        }
    }

    // ---------------- s205 宇宙之眼的源助力自选礼盒（7750）「自选一件」待选标记（仅内存，不持久化） ----------------
    // 右键礼盒(7750) 置位 → 内辅轮询 cosmo_peek 后自动弹自选窗 → 确认兑换 / 取消 / 下线即清除。
    [JsonIgnore] private readonly HashSet<long> _cosmoPending = [];

    public bool IsCosmoPending(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_peakLock) return _cosmoPending.Contains(characterId);
    }

    public void SetCosmoPending(long characterId, bool on)
    {
        if (characterId <= 0) return;
        lock (_peakLock)
        {
            if (on) _cosmoPending.Add(characterId);
            else _cosmoPending.Remove(characterId);
        }
    }

    // ---------------- 上帝模式持久化（qol_god.json） ----------------

    private void LoadGodLocked()
    {
        lock (_godLock)
        {
            _god.Clear();
            if (string.IsNullOrEmpty(GodFilePath) || !File.Exists(GodFilePath)) return;
            string json = File.ReadAllText(GodFilePath);
            QolGodTable? t = JsonSerializer.Deserialize<QolGodTable>(json);
            if (t?.Chars is { } dict)
            {
                foreach (var kv in dict)
                {
                    if (long.TryParse(kv.Key, out long id) && id > 0 && kv.Value is not null)
                        _god[id] = kv.Value.Clone();
                }
            }
        }
    }

    private void SaveGodLocked()
    {
        try
        {
            if (string.IsNullOrEmpty(GodFilePath)) return;
            var t = new QolGodTable();
            foreach (var kv in _god) t.Chars[kv.Key.ToString()] = kv.Value;
            string tmp = GodFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(t));
            File.Move(tmp, GodFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            DnfLog.Warn("qol", $"save qol_god.json failed: {ex.Message}");
        }
    }

    public int GodCount()
    {
        lock (_godLock) return _god.Count;
    }

    /// <summary>
    /// s252：清空所有角色的上帝模式 14 项「属性赋能」调整量（保留无限霸体/热键），返回被清空的角色数。
    /// 活动 67「天界的神力」每次 GM 保存/调整（含取消勾选）时由 GameServices.RefreshEventsLocked 调用：
    /// 活动 67 开启期间管家上帝模式属性锁定（不生效且无法保存）；每次保存活动 67 同时清空全服管家残留属性。
    /// </summary>
    public int ClearAllGodStats()
    {
        lock (_godLock)
        {
            int count = 0;
            foreach (var kv in _god)
            {
                if (kv.Value is null || !kv.Value.HasAnyStat) continue;
                kv.Value.Stats = new int[QolGodStats.Count];
                count++;
            }
            if (count > 0) SaveGodLocked();
            return count;
        }
    }

    /// <summary>取该角色上帝模式状态（无记录时返回默认：免疫关、30 项全 0）。</summary>
    public QolGodState GetGod(long characterId)
    {
        if (characterId <= 0) return new QolGodState();
        lock (_godLock)
            return _god.TryGetValue(characterId, out QolGodState? s) ? s.Clone() : new QolGodState();
    }

    public QolGodState SetGod(long characterId, QolGodState state)
    {
        if (characterId <= 0) return state.Clone();
        QolGodState clean = state.Clone();
        lock (_godLock)
        {
            if (!clean.Immune && !clean.HasAnyStat) _god.Remove(characterId);
            else _god[characterId] = clean;
            SaveGodLocked();
        }
        return clean;
    }

    public bool IsGodImmune(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_godLock)
            return _god.TryGetValue(characterId, out QolGodState? s) && s.Immune;
    }

    // ---------------- s194 无限霸体药水（7748）进图自动触发：纯内存运行态 ----------------

    /// <summary>s194「无限霸体药水」stackable ID（PVF stackable.lst 7748：`[unlimited waste]` 0 / `[cool time]` 0 / `[buff]` `superarmor` 59940000 `myself`）。</summary>
    public const uint InfArmorPotionItemId = 7748;

    private sealed class InfArmorRun
    {
        public int Seq;
        public int UsedSeq;
        public bool InDungeon;
    }

    [JsonIgnore] private readonly object _infArmorLock = new();
    [JsonIgnore] private readonly Dictionary<long, InfArmorRun> _infArmor = [];

    /// <summary>进副本加载完成（已进第一间房可操作）时调用：该角色本次进本次数 +1，返回新序号。</summary>
    public int NoteInfArmorDungeonEnter(long characterId)
    {
        if (characterId <= 0) return 0;
        lock (_infArmorLock)
        {
            if (!_infArmor.TryGetValue(characterId, out InfArmorRun? run))
            {
                run = new InfArmorRun();
                _infArmor[characterId] = run;
            }
            run.Seq = run.Seq >= 1000000 ? 1 : run.Seq + 1;
            run.InDungeon = true;
            return run.Seq;
        }
    }

    public void NoteInfArmorDungeonExit(long characterId)
    {
        if (characterId <= 0) return;
        lock (_infArmorLock)
            if (_infArmor.TryGetValue(characterId, out InfArmorRun? run)) run.InDungeon = false;
    }

    /// <summary>服务端成功受理「无限霸体药水」使用（USE_STACKABLE → 不扣数量）时调用，记作本次进本已触发。</summary>
    public void NoteInfArmorPotionUsed(long characterId)
    {
        if (characterId <= 0) return;
        lock (_infArmorLock)
            if (_infArmor.TryGetValue(characterId, out InfArmorRun? run)) run.UsedSeq = run.Seq;
    }

    public (int Seq, int Used, bool InDungeon) GetInfArmorRun(long characterId)
    {
        if (characterId <= 0) return (0, 0, false);
        lock (_infArmorLock)
            return _infArmor.TryGetValue(characterId, out InfArmorRun? run) ? (run.Seq, run.UsedSeq, run.InDungeon) : (0, 0, false);
    }

    /// <summary>
    /// 该角色当前频道可用的全部上帝模式调整量：内辅「上帝模式」永久调整量（全频道）+ 活动 67「天界的神力」按频道匹配的调整量。
    /// 两者逐项相加并夹在 ±MaxAbsValue 内；都为空时返回 null。
    /// </summary>
    private int[]? CombinedGodBonus(long characterId, byte channelId)
    {
        // s252：活动 67「天界的神力」开启期间，内辅上帝模式属性赋能锁定（不生效且无法保存），全服只按活动 67 判定。
        bool eventOn = EventGodStatsRules.IsActive;
        int[]? own = null;
        if (!eventOn && characterId > 0)
        {
            lock (_godLock)
            {
                if (_god.TryGetValue(characterId, out QolGodState? s) && s.HasAnyStat)
                    own = (int[])s.Stats.Clone();
            }
        }
        int[]? eventBonus = EventGodStatsRules.BuildBonusForChannel(channelId);
        if (eventBonus is null) return own;
        if (own is null) return eventBonus;
        for (int i = 0; i < own.Length && i < eventBonus.Length; i++)
            own[i] = (int)Math.Clamp((long)own[i] + eventBonus[i], -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue);
        return own;
    }

    /// <summary>原始角色属性 + 上帝模式赋能调整量 + 活动 67「天界的神力」调整量（无调整时直接返回原对象）。channelId = 角色当前所在频道。</summary>
    public CharacterStats EffectiveStats(CharacterRecord character, byte channelId = 0)
    {
        if (character is null) return new CharacterStats();
        int[]? bonus = CombinedGodBonus(character.CharacterId, channelId);
        return bonus is null ? character.Stats : QolGodStats.Apply(character.Stats, bonus);
    }

    // ---------------- 调试探针（不落盘） ----------------

    public void SetProbe(IEnumerable<QolProbeEntry>? entries)
    {
        lock (_probe)
        {
            _probe.Clear();
            if (entries is not null) _probe.AddRange(entries);
        }
    }

    public int ProbeCount { get { lock (_probe) return _probe.Count; } }

    /// <summary>把映射到 83 字节属性块扩展区的调整量写入 raw（内辅上帝模式 + 活动 67 按频道合并，在正常字段写完之后调用）。</summary>
    public void PatchGodExtras(long characterId, byte[] raw, byte channelId = 0)
    {
        if (characterId <= 0 || raw is null || raw.Length < 83) return;
        int[]? bonus = CombinedGodBonus(characterId, channelId);
        if (bonus is not null) QolGodStats.ExtraPatch(raw, bonus);
    }

    /// <summary>把探针值写进 83 字节属性块（在正常字段写完之后调用）。</summary>
    public void ApplyProbe(byte[] raw)
    {
        if (raw is null || raw.Length < 83) return;
        lock (_probe)
        {
            foreach (QolProbeEntry e in _probe)
            {
                if (e.Off < 0 || e.Off >= 83) continue;
                if (e.Type is "u8" or "i8")
                {
                    raw[e.Off] = (byte)e.Val;
                }
                else if (e.Type is "u16" or "i16")
                {
                    if (e.Off + 2 > 83) continue;
                    raw[e.Off] = (byte)(e.Val & 0xFF); raw[e.Off + 1] = (byte)((e.Val >> 8) & 0xFF);
                }
                else if (e.Type is "u32" or "i32")
                {
                    if (e.Off + 4 > 83) continue;
                    raw[e.Off] = (byte)(e.Val & 0xFF); raw[e.Off + 1] = (byte)((e.Val >> 8) & 0xFF);
                    raw[e.Off + 2] = (byte)((e.Val >> 16) & 0xFF); raw[e.Off + 3] = (byte)((e.Val >> 24) & 0xFF);
                }
            }
        }
    }

    public int GuardCount()
    {
        lock (_guardLock) return _guard.Count;
    }

    private void ReloadGuardLocked(bool force)
    {
        if (string.IsNullOrEmpty(GuardFilePath)) return;
        DateTime mt;
        try { mt = File.GetLastWriteTimeUtc(GuardFilePath); }
        catch { return; }
        if (!force && mt == _guardMtime) return;
        _guardMtime = mt;
        _guard.Clear();
        try
        {
            if (!File.Exists(GuardFilePath)) return;
            string json = File.ReadAllText(GuardFilePath);
            GuardTable? t = JsonSerializer.Deserialize<GuardTable>(json);
            if (t?.Chars is { } list)
                foreach (long id in list) if (id > 0) _guard.Add(id);
        }
        catch (Exception ex)
        {
            DnfLog.Warn("qol", $"read qol_guard.json failed: {ex.Message}");
        }
    }

    /// <summary>该角色是否已由 GM 开启「OP·105度游戏管家」（决定游戏内 ~ 能否呼出内辅）。</summary>
    public bool IsGuardEnabled(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_guardLock)
        {
            ReloadGuardLocked(force: false);
            return _guard.Contains(characterId);
        }
    }

    /// <summary>GM 写入（游戏服进程内调用；网页 GM 直接写同格式 json 文件亦可）。</summary>
    public bool SetGuard(long characterId, bool enabled)
    {
        if (characterId <= 0) return false;
        lock (_guardLock)
        {
            ReloadGuardLocked(force: false);
            if (enabled) _guard.Add(characterId); else _guard.Remove(characterId);
            try
            {
                if (!string.IsNullOrEmpty(GuardFilePath))
                {
                    var t = new GuardTable { Chars = [.. _guard.OrderBy(x => x)] };
                    string tmp = GuardFilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(t));
                    File.Move(tmp, GuardFilePath, overwrite: true);
                    _guardMtime = File.GetLastWriteTimeUtc(GuardFilePath);
                }
            }
            catch (Exception ex)
            {
                DnfLog.Warn("qol", $"save qol_guard.json failed: {ex.Message}");
            }
            return _guard.Contains(characterId) == enabled;
        }
    }

    public QolCharState Get(long characterId)
    {
        if (characterId <= 0) return new QolCharState();
        lock (_stateLock)
            return _states.TryGetValue(characterId, out QolCharState? s) ? s.Clone() : new QolCharState();
    }

    public QolCharState Apply(long characterId, QolCharState state)
    {
        lock (_stateLock) _states[characterId] = state.Clone();
        return state;
    }

    public void Remove(long characterId)
    {
        lock (_stateLock) _states.Remove(characterId);
    }

    public bool IsScore3s(long characterId)
    {
        lock (_stateLock) return _states.TryGetValue(characterId, out QolCharState? s) && s.Score3s;
    }

    public int AutoCard(long characterId)
    {
        lock (_stateLock) return _states.TryGetValue(characterId, out QolCharState? s) ? s.AutoCard : 0;
    }

    /// <summary>无限负重的属性块改写值：偏移 58 InventoryLimit（客户端「重量」条上限，原始 400000 = 40000.0）→ 10 亿。</summary>
    public const uint InfWeightLimit = 1000000000u;

    public bool IsInfWeight(long characterId)
    {
        lock (_stateLock) return _states.TryGetValue(characterId, out QolCharState? s) && s.InfWeight;
    }
}
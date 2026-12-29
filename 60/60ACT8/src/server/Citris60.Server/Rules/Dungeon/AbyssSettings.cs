using System.Text.Json;
using System.Text.Json.Serialization;

namespace Citris60.Server;

/// <summary>
/// 深渊燃魂（OP·105度 内辅「深渊燃魂」页）服务端状态：
///   1) 深渊模式全局开关 —— 按角色永久解锁（不可撤销）：一键完成全部 [hell quest] 深渊任务 + 全部地图深渊准入放行；
///   2) 深渊装备爆率 —— [普通, 高级, 神器, 史诗] 四档（0.1% 单位，合计 1000）；null = 用 PVF 原表；
///   3) 免门票模式 —— 全局开关：深渊准入不再检查/扣除 [item condition] 门票。
/// 持久化到数据目录 abyss_settings.json。
/// </summary>
public sealed class AbyssSettings
{
    public bool FreeTicket { get; set; }
    public int[]? Rates { get; set; }
    public List<long> UnlockedCharacters { get; set; } = [];

    /// <summary>四档默认值（0.1% 单位）：由 etc/itemdropinfo_monster_hell.etc 的 [basis of rarity dicision] A 行折算
    /// （原表：高级 90.9% / 稀有 8.2% / 神器 0.2% / 史诗 0.7% / 勇者 0.02%；此处把稀有+勇者并入高级 → 四档合计 100%）。</summary>
    public static readonly int[] DefaultRates = [0, 991, 2, 7];

    public const int TotalPermille = 1000;

    [JsonIgnore] public string FilePath { get; private set; } = string.Empty;
    [JsonIgnore] public HashSet<ushort> HellQuestIds { get; } = [];

    [JsonIgnore] private readonly HashSet<long> _unlocked = [];
    [JsonIgnore] private readonly object _lock = new();

    public bool IsHellQuest(ushort questId) => HellQuestIds.Contains(questId);

    public bool IsUnlocked(long characterId)
    {
        lock (_lock) return _unlocked.Contains(characterId);
    }

    public bool Unlock(long characterId)
    {
        if (characterId <= 0) return false;
        lock (_lock)
        {
            if (!_unlocked.Add(characterId)) return false;
            UnlockedCharacters = [.. _unlocked];
        }
        Save();
        return true;
    }

    public int[] EffectiveRates() => Rates is { Length: 4 } r ? r : DefaultRates;

    public bool SetRates(int r0, int r1, int r2, int r3)
    {
        if (r0 < 0 || r1 < 0 || r2 < 0 || r3 < 0) return false;
        if (r0 + r1 + r2 + r3 != TotalPermille) return false;
        lock (_lock)
        {
            Rates = [r0, r1, r2, r3];
        }
        ApplyRatesRuntime();
        Save();
        return true;
    }

    /// <summary>恢复默认：清掉覆盖，回 PVF 原表。</summary>
    public void ResetRates()
    {
        lock (_lock) Rates = null;
        ApplyRatesRuntime();
        Save();
    }

    public void SetFreeTicket(bool on)
    {
        FreeTicket = on;
        Save();
    }

    public void ApplyRatesRuntime()
    {
        int[]? r = Rates;
        if (r is { Length: 4 })
            HellRateOverride.Thresholds = HellRateOverride.BuildFromPermille(r[0], r[1], r[2], r[3]);
        else
            HellRateOverride.Thresholds = null;
    }

    private void Save()
    {
        if (string.IsNullOrEmpty(FilePath)) return;
        try
        {
            lock (_lock)
            {
                UnlockedCharacters = [.. _unlocked];
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = false });
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, FilePath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            DnfLog.Warn("abyss", $"save abyss settings failed: {ex.Message}");
        }
    }

    public void Init(ServerConfig config, PvfReader pvf)
    {
        try
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(config.DatabasePath)) ?? ".";
            FilePath = Path.Combine(dir, "abyss_settings.json");
        }
        catch
        {
            FilePath = string.Empty;
        }

        // 1) 扫全部 worldmap 脚本，收集 [hell quest] 任务 id（与 DungeonEntryRules.ReadHellEntry 同口径）
        HellQuestIds.Clear();
        try
        {
            string listText = pvf.ReadText("worldmap/worldmap.lst");
            var wms = new List<ushort>();
            DungeonLoader.ParseDungeonIds(listText, wms);
            foreach (ushort wm in wms)
            {
                if (!DungeonLoader.FindListPath(listText, wm, out string wp)) continue;
                string ws = pvf.ReadText("worldmap/" + DungeonLoader.LowerPath(wp));
                var fields = DungeonScriptParser.ReadQuestFields(ws);
                if (DungeonScriptParser.QuestNumbers(fields, "[hell quest]", out var q))
                {
                    foreach (int id in q)
                        if (id > 0 && id <= ushort.MaxValue) HellQuestIds.Add((ushort)id);
                }
            }
        }
        catch (Exception ex)
        {
            DnfLog.Warn("abyss", $"scan [hell quest] failed: {ex.Message}");
        }

        // 2) 读持久化
        try
        {
            if (!string.IsNullOrEmpty(FilePath) && File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AbyssSettings>(File.ReadAllText(FilePath), new JsonSerializerOptions { IncludeFields = false });
                if (loaded is not null)
                {
                    FreeTicket = loaded.FreeTicket;
                    Rates = loaded.Rates is { Length: 4 } rr && rr[0] + rr[1] + rr[2] + rr[3] == TotalPermille && rr[0] >= 0 && rr[1] >= 0 && rr[2] >= 0 && rr[3] >= 0
                        ? rr : null;
                    lock (_lock)
                    {
                        _unlocked.Clear();
                        foreach (long id in loaded.UnlockedCharacters ?? []) if (id > 0) _unlocked.Add(id);
                        UnlockedCharacters = [.. _unlocked];
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DnfLog.Warn("abyss", $"load abyss settings failed: {ex.Message}");
        }

        ApplyRatesRuntime();
        DnfLog.Info("abyss",
            $"abyss settings: freeTicket={(FreeTicket ? 1 : 0)} rates={(Rates is null ? "default(pvf)" : string.Join(",", Rates!))} " +
            $"unlockedChars={_unlocked.Count} hellQuests={HellQuestIds.Count} file={FilePath}");
    }
}

/// <summary>
/// 深渊装备品质累计阈值覆盖：6 段（普通/高级/稀有/神器/史诗/勇者）万分比上限，语义与 HellDropTable.Roll 的 qualityThresholds 一致。
/// null = 使用 PVF 原表（HellRarityRules）。
/// </summary>
public static class HellRateOverride
{
    public static volatile uint[]? Thresholds;

    /// <summary>入参 0.1% 单位（合计 1000）：[普通, 高级, 神器, 史诗]；稀有/勇者 = 0。</summary>
    public static uint[]? BuildFromPermille(int common, int uncommon, int unique, int epic)
    {
        if (common < 0 || uncommon < 0 || unique < 0 || epic < 0) return null;
        if (common + uncommon + unique + epic != 1000) return null;
        uint t0 = (uint)(common * 10);
        uint t1 = t0 + (uint)(uncommon * 10);
        uint t3 = t1 + (uint)(unique * 10);
        uint t4 = t3 + (uint)(epic * 10);
        if (t4 != 10000) return null;
        return [t0, t1, t1, t3, t4, t4];
    }
}
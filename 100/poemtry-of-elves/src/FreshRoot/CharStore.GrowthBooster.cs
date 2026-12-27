using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

// 升级加速作战（活动 368）账号级状态。存 settings 表 kind=-368 的 JSON 字节。
// 与刃影之歌（-2107）分开存储，两套活动共用选角资源但不能同时开启。
public sealed partial class CharStore
{
    public const int GrowthBoosterSettingsKind = -368;

    public sealed class GrowthBoosterState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        // 参加角色：每账号 1 个。CharId=0 表示尚未指定。
        public int CharId { get; set; }
        public int RosterIndex { get; set; } = -1;
        // 指定时的角色等级（选角界面/活动状态显示用）。
        public int InitialLevel { get; set; }
        // 0=升级支援 1=收集支援（活动窗口的两个支援方向）。
        public int SupportMode { get; set; }
        public long RegisteredAt { get; set; }
        public bool InfoFirstPending { get; set; }
        // 已领取里程碑等级（noti1589 字节 1..2 的已领等级奖励）。
        public int ClaimedLevelReward { get; set; }
        // [first login reward] 首登礼盒是否已发。
        public bool FirstLoginRewardSent { get; set; }
        // 活动 851 训练任务（沿用 songofbladespeceventscript.evt 的 57 条任务目录），100 行与 2085 对齐。
        public string Day { get; set; } = "";
        public string Week { get; set; } = "";
        public List<BladeSongMissionRow> Missions { get; set; } = new();

        public BladeSongMissionRow Mission(int id)
        {
            if (Missions == null || Missions.Count != BladeSongMissionRows || id < 0 || id >= Missions.Count || Missions[id]?.Id != id)
                NormalizeGrowthBooster(this);
            return Missions[id];
        }
    }

    private static void NormalizeGrowthBooster(GrowthBoosterState state)
    {
        state.CharId = Math.Max(0, state.CharId);
        state.InitialLevel = Math.Clamp(state.InitialLevel, 0, 100);
        state.SupportMode = state.SupportMode is 0 or 1 ? state.SupportMode : 0;
        state.ClaimedLevelReward = Math.Clamp(state.ClaimedLevelReward, 0, 100);
        state.Day ??= "";
        state.Week ??= "";
        state.Missions ??= new List<BladeSongMissionRow>();
        var byId = new Dictionary<int, BladeSongMissionRow>();
        foreach (var row in state.Missions)
        {
            if (row == null || row.Id < 0 || row.Id >= BladeSongMissionRows) continue;
            row.Progress = Math.Max(0, row.Progress);
            if (!byId.TryGetValue(row.Id, out var old) || row.Progress > old.Progress || row.Claimed)
                byId[row.Id] = row;
        }
        state.Missions = Enumerable.Range(0, BladeSongMissionRows)
            .Select(id => byId.TryGetValue(id, out var row) ? row : new BladeSongMissionRow { Id = id }).ToList();
        if (state.CharId == 0) state.RosterIndex = -1;
    }

    private static GrowthBoosterState CopyGrowthBooster(GrowthBoosterState value)
        => JsonSerializer.Deserialize<GrowthBoosterState>(JsonSerializer.Serialize(value))!;

    public GrowthBoosterState GetGrowthBooster(string account)
    {
        account ??= "";
        GrowthBoosterState state;
        try
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            ((DbConnection)c).Open();
            using var cmd = new NpgsqlCommand(
                "SELECT body FROM settings WHERE account_id=@a AND kind=" + GrowthBoosterSettingsKind, c);
            cmd.Parameters.AddWithValue("a", account);
            var bytes = ((DbCommand)cmd).ExecuteScalar() as byte[];
            state = bytes == null
                ? new GrowthBoosterState { AccountId = account }
                : JsonSerializer.Deserialize<GrowthBoosterState>(bytes)!;
        }
        catch (Exception e)
        {
            _log.Write("postgres get-growth-booster failed: " + e.Message);
            state = new GrowthBoosterState { AccountId = account };
        }
        state.AccountId = account;
        NormalizeGrowthBooster(state);
        return state;
    }

    // Revision 乐观锁保存，语义同 SaveBladeSong。
    public bool SaveGrowthBooster(GrowthBoosterState state)
    {
        if (state == null || string.IsNullOrEmpty(state.AccountId)) return false;
        NormalizeGrowthBooster(state);
        var saved = CopyGrowthBooster(state);
        saved.Revision = checked(saved.Revision + 1);
        try
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            ((DbConnection)c).Open();
            using var tx = ((DbConnection)c).BeginTransaction();
            using (var guard = new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE", c))
            {
                ((DbCommand)guard).Transaction = tx;
                guard.Parameters.AddWithValue("a", state.AccountId);
                if (((DbCommand)guard).ExecuteScalar() == null) { tx.Rollback(); return false; }
            }
            byte[] existing = null;
            using (var read = new NpgsqlCommand(
                "SELECT body FROM settings WHERE account_id=@a AND kind=" + GrowthBoosterSettingsKind, c))
            {
                ((DbCommand)read).Transaction = tx;
                read.Parameters.AddWithValue("a", state.AccountId);
                existing = ((DbCommand)read).ExecuteScalar() as byte[];
            }
            if ((existing == null ? 0 : JsonSerializer.Deserialize<GrowthBoosterState>(existing)!.Revision) != state.Revision)
            { tx.Rollback(); return false; }
            using (var write = new NpgsqlCommand(
                "INSERT INTO settings(account_id,kind,body) VALUES(@a," + GrowthBoosterSettingsKind +
                ",@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", c))
            {
                ((DbCommand)write).Transaction = tx;
                write.Parameters.AddWithValue("a", state.AccountId);
                write.Parameters.AddWithValue("b", JsonSerializer.SerializeToUtf8Bytes(saved));
                ((DbCommand)write).ExecuteNonQuery();
            }
            tx.Commit();
            state.Revision = saved.Revision;
            return true;
        }
        catch (Exception e)
        {
            _log.Write("DIAG growth-booster database commit rejected: " + e.Message);
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

// 刃影之歌账号级状态。仿阿拉德战令（CharStore.BattlePass.cs）：
// Postgres 走 settings 表负 kind，file-fallback 走 FileDb.BladeSong 字典
// （key=账号）随 store.json 保存。kind 取 -2107（与活动编号候选 2107 对应，
// 不撞战令的 -2520；全树 settings kind 只有 -2520 一个在用，已核对）。
// 活动编号若实测不是 2107，kind 不跟着改——它只是存档键，改了会丢已有状态。
// 旧存档缺这个节时 GetBladeSong 返回默认值，不改现有存档内容、无迁移。
public sealed partial class CharStore
{
    public const int BladeSongSettingsKind = -2107;

    // noti2085 固定 100 行，任务进度/已领按 100 行存（PVF 任务 index 1..57，
    // 行号 = 任务 index，0 与 58..99 恒为 0；行号映射待实测，见
    // GameServer.BladeSong.cs 头注释）。
    public const int BladeSongMissionRows = 100;

    public sealed class BladeSongMissionRow
    {
        public int Id { get; set; }
        public int Progress { get; set; }
        public bool Claimed { get; set; }
    }

    // 徽记兑换记录。兑换表数值 PVF 原文没查到（见 BladeSongCatalog 缺口），
    // 这里只留记录结构，Key 由兑换表定版后填。
    public sealed class BladeSongBadgeExchange
    {
        public string Key { get; set; } = "";
        public long Count { get; set; }
        public long LastAt { get; set; }
    }

    public sealed class BladeSongState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        // 参加角色：每账号 1 个。CharId=0 表示未指定；
        // RosterIndex 是指定时在角色列表中的下标（noti1588 用，
        // 下发时按 CharId 在当前名单里重算，下标只作记录）。
        public int CharId { get; set; }
        public int RosterIndex { get; set; } = -1;
        public int InitialLevel { get; set; }
        public long RegisteredAt { get; set; }
        public string Day { get; set; } = "";
        public string Week { get; set; } = "";
        // 首奖是否已发（noti1588 字节 0）。首奖物品 PVF 原文没查到，
        // 当前不发、恒为 false，见 GameServer.BladeSong.cs 缺口注释。
        public bool FirstRewardSent { get; set; }
        // 引导面板偏好（noti1589 字节 10，cmd681 [2107,2,0/1] 设置）。
        public bool GuidePreference { get; set; }
        // 刚指定角色后首次进城下发 noti1589 时字节 4 要填 0，其余填 1
        //（protocol-evidence.md §2）。指定时置 true，首次进城发完清掉。
        public bool InfoFirstPending { get; set; }
        // 已领等级奖励的等级（noti1589 字节 1..2）。等级奖励表原文
        // 没查到，当前恒为 0，见 BladeSongCatalog.LevelRewards 缺口。
        public int ClaimedLevelReward { get; set; }
        public List<BladeSongMissionRow> Missions { get; set; } = new();
        // 修炼等级/经验。修炼表数值原文没查到（成长通行证是 2111 线，
        // 无字节证据），这里只留字段，当前不增减。
        public BladeJournal Journal { get; set; } = new();
        public int TrainLevel { get; set; }
        public long TrainExp { get; set; }
        public List<BladeSongBadgeExchange> BadgeExchanges { get; set; } = new();

        public BladeSongMissionRow Mission(int id)
        {
            if (Missions == null || Missions.Count != BladeSongMissionRows || Missions[id]?.Id != id) NormalizeBladeSong(this);
            return Missions[id];
        }
    }

    // 把 Missions 补齐/校正为 100 行（行号=任务 index），其余字段夹到
    // 合法范围。旧存档缺字段、行数不对都走这里，不抛异常丢状态。
    public static void NormalizeBladeSong(BladeSongState state)
    {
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
            .Select(id => byId.TryGetValue(id, out var row) ? row : new BladeSongMissionRow { Id = id })
            .ToList();
        state.BadgeExchanges ??= new List<BladeSongBadgeExchange>();
        state.CharId = Math.Max(0, state.CharId);
        state.InitialLevel = Math.Clamp(state.InitialLevel, 0, 100);
        state.ClaimedLevelReward = Math.Clamp(state.ClaimedLevelReward, 0, 100);
        state.TrainLevel = Math.Max(0, state.TrainLevel);
        state.TrainExp = Math.Max(0, state.TrainExp);
        if (state.CharId == 0) state.RosterIndex = -1;
    }

    private static BladeSongState CopyBladeSong(BladeSongState value)
        => JsonSerializer.Deserialize<BladeSongState>(JsonSerializer.Serialize(value))!;

    public BladeSongState GetBladeSong(string account)
    {
        account ??= "";
        BladeSongState state;
        if (PostgresUp)
        {
            using var c = new NpgsqlConnection(_cfg.ConnectionString);
            ((DbConnection)c).Open();
            using var cmd = new NpgsqlCommand(
                "SELECT body FROM settings WHERE account_id=@a AND kind=" + BladeSongSettingsKind, c);
            cmd.Parameters.AddWithValue("a", account);
            var bytes = ((DbCommand)cmd).ExecuteScalar() as byte[];
            state = bytes == null
                ? new BladeSongState { AccountId = account }
                : JsonSerializer.Deserialize<BladeSongState>(bytes)!;
        }
        else
        {
            lock (_gate)
                state = _file.BladeSong.TryGetValue(account, out var found)
                    ? CopyBladeSong(found)
                    : new BladeSongState { AccountId = account };
        }
        state.AccountId = account;
        NormalizeBladeSong(state);
        return state;
    }

    // Revision 乐观锁保存（仿 SaveBattlePass 的状态提交部分；领奖物品走
    // 邮件、不进背包，所以这里不带角色行同事务）。返回 false = 并发冲突
    // 或后端拒绝，调用方应重读状态再决定，不能当成功。
    public bool SaveBladeSong(BladeSongState state)
    {
        if (state == null || string.IsNullOrEmpty(state.AccountId)) return false;
        NormalizeBladeSong(state);
        var saved = CopyBladeSong(state);
        saved.Revision = checked(saved.Revision + 1);
        if (PostgresUp)
        {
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
                    "SELECT body FROM settings WHERE account_id=@a AND kind=" + BladeSongSettingsKind, c))
                {
                    ((DbCommand)read).Transaction = tx;
                    read.Parameters.AddWithValue("a", state.AccountId);
                    existing = ((DbCommand)read).ExecuteScalar() as byte[];
                }
                if ((existing == null ? 0 : JsonSerializer.Deserialize<BladeSongState>(existing)!.Revision) != state.Revision)
                { tx.Rollback(); return false; }
                using (var write = new NpgsqlCommand(
                    "INSERT INTO settings(account_id,kind,body) VALUES(@a," + BladeSongSettingsKind +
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
                _log.Write("DIAG blade-song database commit rejected: " + e.Message);
                return false;
            }
        }
        lock (_gate)
        {
            _file.BladeSong.TryGetValue(state.AccountId, out var before);
            if ((before?.Revision ?? 0) != state.Revision) return false;
            string temp = _filePath + ".bladesong-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                _file.BladeSong[state.AccountId] = saved;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(f, _file);
                    f.Flush(true);
                }
                File.Move(temp, _filePath, true);
                state.Revision = saved.Revision;
                return true;
            }
            catch (Exception e)
            {
                if (before == null) _file.BladeSong.Remove(state.AccountId);
                else _file.BladeSong[state.AccountId] = before;
                try { File.Delete(temp); } catch { }
                _log.Write("DIAG blade-song commit rolled back: " + e.Message);
                return false;
            }
        }
    }

    // 给参加角色写 StateJson["blade_song"] 标记（限制/兑换线
    // BladeSongRestrictions 的状态契约：标记存在 = 活动角色）。
    // 账号级状态在本文件，角色级标记跟角色走；已存在不覆盖（保留
    // converted/shop/receipts 等并行线字段）。返回 null = CAS 冲突。
    public CharRow MarkBladeSongChar(CharRow row)
    {
        if (row == null) return null;
        JsonObject root;
        try { root = JsonNode.Parse(row.StateJson)?.AsObject() ?? new JsonObject(); }
        catch { return null; }
        if (root["blade_song"] is JsonObject) return row;
        root["blade_song"] = new JsonObject
        {
            ["v"] = 1,
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["train_level"] = 0,
            ["train_exp"] = 0,
            ["badges"] = 0,
            ["cleared_stages"] = new JsonArray(),
            ["claimed"] = new JsonArray(),
        };
        var saved = CommitCharacterState(row, root.ToJsonString());
        _log.Write($"DIAG blade-song mark-char char={row.Id} account={row.AccountId} ok={saved != null}");
        return saved;
    }
}

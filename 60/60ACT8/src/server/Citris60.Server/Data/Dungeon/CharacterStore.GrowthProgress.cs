using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// s255：活动 30「升级成长有礼活动」每个角色本轮基线进度存储
/// （stamp = dnf_event_log.start_time；GM 每次保存/调整活动 30 刷新 start_time，基线随之重置）。
/// 只在活动生效（含单独时间段放行）期间由会话主循环核对：
///   · 首次看到某角色（无记录或 stamp 变化）只写入当前等级 / 转职 / 觉醒基线，不补发任何既有状态；
///   · 之后仅当本轮活动生效期间等级上升跨过目标、由未转职变为已转职、由未觉醒变为已觉醒时才发奖。
/// </summary>
public sealed partial class CharacterStore
{
    public bool ReadGrowthProgress(long characterId, long stamp,
        out int lastLevel, out int lastJob, out int lastGrow, out int lastAwakening, out bool sameStamp)
    {
        lastLevel = 0;
        lastJob = -1;
        lastGrow = -1;
        lastAwakening = -1;
        sameStamp = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            using var rows = Prepare(
                "SELECT stamp,last_level,last_job,last_grow,last_awakening FROM dnf_event_growth_progress " +
                "WHERE event_type=30 AND character_id=?1 LIMIT 1;");
            if (!rows.IsValid)
                return false;
            rows.BindInt64(1, characterId);
            int status = rows.Step();
            if (status == raw.SQLITE_ROW)
            {
                sameStamp = rows.ColInt64(0) == stamp;
                lastLevel = (int)Math.Clamp(rows.ColInt64(1), 0, EventGrowthRewardRules.MaxLevel);
                lastJob = (int)Math.Clamp(rows.ColInt64(2), -1, byte.MaxValue);
                lastGrow = (int)Math.Clamp(rows.ColInt64(3), -1, byte.MaxValue);
                lastAwakening = (int)Math.Clamp(rows.ColInt64(4), -1, byte.MaxValue);
                return true;
            }
            return status == raw.SQLITE_DONE;
        }
    }

    public bool SaveGrowthProgress(long characterId, long stamp, int level, int job, int grow, int awakening)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var upsert = Prepare(
                "INSERT INTO dnf_event_growth_progress(event_type,character_id,stamp,last_level,last_job,last_grow,last_awakening,updated_at) " +
                "VALUES(30,?1,?2,?3,?4,?5,?6,?7) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,last_level=excluded.last_level," +
                "last_job=excluded.last_job,last_grow=excluded.last_grow,last_awakening=excluded.last_awakening,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, stamp);
            upsert.BindInt64(3, Math.Clamp(level, 0, EventGrowthRewardRules.MaxLevel));
            upsert.BindInt64(4, Math.Clamp(job, -1, byte.MaxValue));
            upsert.BindInt64(5, Math.Clamp(grow, -1, byte.MaxValue));
            upsert.BindInt64(6, Math.Clamp(awakening, -1, byte.MaxValue));
            upsert.BindInt64(7, now);
            return upsert.StepDone();
        }
    }
}
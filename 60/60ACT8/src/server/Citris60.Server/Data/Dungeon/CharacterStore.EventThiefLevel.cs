using SQLitePCL;

namespace Citris60.Server;

/// <summary>s258：活动 43「暗夜使者升级活动 / 越战越勇」配置读取与基线进度存储。</summary>
public sealed partial class CharacterStore
{
    private EventThiefLevelConfig ReadEventThiefLevelConfigLocked()
    {
        var cfg = new EventThiefLevelConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT step,gold,cera,qualities FROM dnf_event_thief_level WHERE event_type=43 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;

        cfg.Step = (int)Math.Clamp(rows.ColInt64(0), 0, EventThiefLevelRules.MaxStep);
        cfg.Gold = (uint)Math.Clamp(rows.ColInt64(1), 0, EventThiefLevelRules.MaxCurrency);
        cfg.Cera = (uint)Math.Clamp(rows.ColInt64(2), 0, EventThiefLevelRules.MaxCurrency);
        string text = rows.ColText(3);
        cfg.RarityMask = EventThiefLevelRules.ParseQualities(text, out string normalized, out _);
        cfg.Qualities = normalized;
        return cfg;
    }

    public bool ReadThiefLevelProgress(long characterId, long stamp, out int lastLevel, out bool sameStamp)
    {
        lastLevel = 0;
        sameStamp = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            using var rows = Prepare(
                "SELECT stamp,last_level FROM dnf_event_thief_progress WHERE event_type=43 AND character_id=?1 LIMIT 1;");
            if (!rows.IsValid)
                return false;
            rows.BindInt64(1, characterId);
            int status = rows.Step();
            if (status == raw.SQLITE_ROW)
            {
                sameStamp = rows.ColInt64(0) == stamp;
                lastLevel = (int)Math.Clamp(rows.ColInt64(1), 0, EventThiefLevelRules.MaxLevel);
                return true;
            }
            return status == raw.SQLITE_DONE;
        }
    }

    public bool SaveThiefLevelProgress(long characterId, long stamp, int level)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var upsert = Prepare(
                "INSERT INTO dnf_event_thief_progress(event_type,character_id,stamp,last_level,updated_at) " +
                "VALUES(43,?1,?2,?3,?4) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,last_level=excluded.last_level,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, stamp);
            upsert.BindInt64(3, Math.Clamp(level, 0, EventThiefLevelRules.MaxLevel));
            upsert.BindInt64(4, now);
            return upsert.StepDone();
        }
    }
}
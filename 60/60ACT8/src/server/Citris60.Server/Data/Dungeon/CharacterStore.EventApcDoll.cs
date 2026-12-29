using SQLitePCL;

namespace Citris60.Server;

/// <summary>s259：活动 70「来自阿拉德的先辈们」配置读取与整点结算进度存储。</summary>
public sealed partial class CharacterStore
{
    internal EventApcDollConfig ReadEventApcDollConfigLocked()
    {
        var cfg = new EventApcDollConfig();
        if (_db is null)
            return cfg;

        using (var rows = Prepare(
                   "SELECT interval_minutes FROM dnf_event_apc_dolls WHERE event_type=70 LIMIT 1;"))
        {
            if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
                return cfg;
            cfg.IntervalMinutes = (int)Math.Clamp(rows.ColInt64(0), 0, EventApcDollRules.MaxIntervalMinutes);
        }

        using (var items = Prepare(
                   "SELECT item_id,item_name,item_count FROM dnf_event_apc_items WHERE event_type=70 ORDER BY slot;"))
        {
            if (!items.IsValid)
                return cfg;
            while (items.Step() == raw.SQLITE_ROW)
            {
                if (cfg.Items.Count >= EventApcDollRules.MaxKinds)
                    break;
                uint itemId = (uint)Math.Clamp(items.ColInt64(0), 0, ushort.MaxValue);
                if (itemId == 0)
                    continue;
                int count = (int)Math.Clamp(items.ColInt64(2), 1, EventApcDollRules.MaxCount);
                cfg.Items.Add(new EventApcDollItem
                {
                    ItemId = itemId,
                    Name = items.ColText(1),
                    Count = count,
                });
            }
        }
        return cfg;
    }

    /// <summary>读取活动 70 当前轮次（stamp=活动开启时间）已经结算到第几个整点周期；sameStamp=false 表示旧轮次残留，应视为 0。</summary>
    public bool ReadApcDollState(long stamp, out long lastPeriod, out bool sameStamp)
    {
        lastPeriod = 0;
        sameStamp = false;
        if (_db is null || stamp <= 0)
            return false;

        lock (_mutex)
        {
            using var rows = Prepare(
                "SELECT stamp,last_period FROM dnf_event_apc_state WHERE event_type=70 LIMIT 1;");
            if (!rows.IsValid)
                return false;
            int status = rows.Step();
            if (status == raw.SQLITE_ROW)
            {
                long savedStamp = rows.ColInt64(0);
                sameStamp = savedStamp == stamp;
                lastPeriod = Math.Max(0, rows.ColInt64(1));
                return true;
            }
            return status == raw.SQLITE_DONE;
        }
    }

    public bool SaveApcDollState(long stamp, long lastPeriod)
    {
        if (_db is null || stamp <= 0 || lastPeriod < 0)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var upsert = Prepare(
                "INSERT INTO dnf_event_apc_state(event_type,stamp,last_period,updated_at) VALUES(70,?1,?2,?3) " +
                "ON CONFLICT(event_type) DO UPDATE SET stamp=excluded.stamp,last_period=excluded.last_period,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, stamp);
            upsert.BindInt64(2, lastPeriod);
            upsert.BindInt64(3, now);
            return upsert.StepDone();
        }
    }
}
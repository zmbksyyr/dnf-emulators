using SQLitePCL;

namespace Citris60.Server;

/// <summary>s257：活动 24「师徒情深与恩断义绝」配置读取（dnf_event_mentor）。</summary>
public sealed partial class CharacterStore
{
    /// <summary>读取活动 24 配置；无记录/表不存在返回不可用的默认配置（Current = null，不奖励也不收解约金币）。</summary>
    private EventMentorConfig ReadEventMentorConfigLocked()
    {
        var cfg = new EventMentorConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT item1,item2,item3,master_gold,master_cera,dissolve_gold,updated_at " +
            "FROM dnf_event_mentor WHERE event_type=24 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;

        cfg.Item1 = (ushort)Math.Clamp(rows.ColInt64(0), 0, ushort.MaxValue);
        cfg.Item2 = (ushort)Math.Clamp(rows.ColInt64(1), 0, ushort.MaxValue);
        cfg.Item3 = (ushort)Math.Clamp(rows.ColInt64(2), 0, ushort.MaxValue);
        cfg.MasterGold = (uint)Math.Clamp(rows.ColInt64(3), 0, EventMentorConfig.MaxGold);
        cfg.MasterCera = (uint)Math.Clamp(rows.ColInt64(4), 0, EventMentorConfig.MaxGold);
        cfg.DissolveGold = (uint)Math.Clamp(rows.ColInt64(5), 0, EventMentorConfig.MaxGold);
        cfg.Stamp = rows.ColInt64(6);
        return cfg;
    }
}
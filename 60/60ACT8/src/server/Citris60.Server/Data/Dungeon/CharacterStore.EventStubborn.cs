using SQLitePCL;

namespace Citris60.Server;

/// <summary>s258：活动 29「层层阻力，寸步难行」配置读取（dnf_event_stubborn）。</summary>
public sealed partial class CharacterStore
{
    private EventStubbornConfig ReadEventStubbornConfigLocked()
    {
        var cfg = new EventStubbornConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT hp_regen,mp_regen,strength,intelligence,vitality,spirit,evasion,mall_cera_fee,trade_fee " +
            "FROM dnf_event_stubborn WHERE event_type=29 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;

        cfg.HpRegen = (int)Math.Clamp(rows.ColInt64(0), 0, EventStubbornRules.MaxStatInput);
        cfg.MpRegen = (int)Math.Clamp(rows.ColInt64(1), 0, EventStubbornRules.MaxStatInput);
        cfg.Strength = (int)Math.Clamp(rows.ColInt64(2), 0, EventStubbornRules.MaxStatInput);
        cfg.Intelligence = (int)Math.Clamp(rows.ColInt64(3), 0, EventStubbornRules.MaxStatInput);
        cfg.Vitality = (int)Math.Clamp(rows.ColInt64(4), 0, EventStubbornRules.MaxStatInput);
        cfg.Spirit = (int)Math.Clamp(rows.ColInt64(5), 0, EventStubbornRules.MaxStatInput);
        cfg.Evasion = (int)Math.Clamp(rows.ColInt64(6), 0, EventStubbornRules.MaxStatInput);
        cfg.MallCeraFeePercent = (int)Math.Clamp(rows.ColInt64(7), 0, EventStubbornRules.MaxFeeInput);
        cfg.TradeFeePercent = (int)Math.Clamp(rows.ColInt64(8), 0, EventStubbornRules.MaxFeeInput);
        return cfg;
    }
}
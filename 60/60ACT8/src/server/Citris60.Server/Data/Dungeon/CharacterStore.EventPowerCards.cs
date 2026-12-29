using SQLitePCL;

namespace Citris60.Server;

/// <summary>s263：活动 56「为了变强」—— 每角色（按角色名）一个活动周期的触发次数（上限 3）。</summary>
public sealed partial class CharacterStore
{
    internal EventPowerCardsConfig ReadEventPowerCardsConfigLocked()
    {
        var cfg = new EventPowerCardsConfig();
        if (_db is null)
            return cfg;
        using var rows = Prepare(
            "SELECT max_triggers,rate_5,rate_7,rate_8,rate_10,rate_12 " +
            "FROM dnf_event_power_cards WHERE event_type=56 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;
        cfg.MaxTriggers = (int)Math.Clamp(rows.ColInt64(0), 0, EventPowerCardsRules.MaxTriggersLimit);
        cfg.RatesPermille = [
            (int)Math.Clamp(rows.ColInt64(1), 0, 1000),
            (int)Math.Clamp(rows.ColInt64(2), 0, 1000),
            (int)Math.Clamp(rows.ColInt64(3), 0, 1000),
            (int)Math.Clamp(rows.ColInt64(4), 0, 1000),
            (int)Math.Clamp(rows.ColInt64(5), 0, 1000),
        ];
        return cfg;
    }

    /// <summary>读取角色名（活动 56 按角色名统计；只读）。</summary>
    public string ReadCharacterName(long characterId)
    {
        if (_db is null || characterId <= 0)
            return string.Empty;
        lock (_mutex)
        {
            using var rows = Prepare("SELECT name FROM characters WHERE character_id=?1 LIMIT 1;");
            if (!rows.IsValid)
                return string.Empty;
            rows.BindInt64(1, characterId);
            return rows.Step() == raw.SQLITE_ROW ? rows.ColText(0) ?? string.Empty : string.Empty;
        }
    }

    /// <summary>
    /// 活动 56：为角色名累计本次获得的神器卡片张数并占用触发次数（每周期最多 MaxTriggers）。
    /// 返回本次实际可触发的次数（0 = 已达上限）；stamp 变化即新活动周期，从 0 重新计数。
    /// </summary>
    public int AdvancePowerCards(long characterId, string characterName, long stamp, int maxTriggers, int cardCount, out int startOrdinal)
    {
        startOrdinal = 0;
        if (_db is null || characterId <= 0 || stamp <= 0 || cardCount <= 0 || maxTriggers <= 0)
            return 0;
        string name = (characterName ?? string.Empty).Trim();
        if (name.Length == 0)
            return 0;
        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long curStamp = -1, curTriggers = 0;
            long rowId = 0;
            using (var rows = Prepare(
                "SELECT character_id,stamp,triggers FROM dnf_event_power_cards_progress " +
                "WHERE event_type=56 AND character_name=?1 AND stamp=?2 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return 0;
                rows.BindText(1, name);
                rows.BindInt64(2, stamp);
                if (rows.Step() == raw.SQLITE_ROW)
                {
                    rowId = rows.ColInt64(0);
                    curStamp = rows.ColInt64(1);
                    curTriggers = Math.Max(0, rows.ColInt64(2));
                }
            }

            // 同一角色旧周期记录先清掉（按 character_id 唯一），保证 stamp 切换后从头计数。
            using (var del = Prepare(
                "DELETE FROM dnf_event_power_cards_progress WHERE event_type=56 AND character_id=?1 AND stamp<>?2;"))
            {
                if (del.IsValid)
                {
                    del.BindInt64(1, characterId);
                    del.BindInt64(2, stamp);
                    del.StepDone();
                }
            }

            if (rowId != 0 && rowId != characterId)
            {
                // 同名不同角色（理论上角色名唯一）：沿用该名字的周期计数，不再新建。
                long remainSame = Math.Max(0, maxTriggers - curTriggers);
                int allowSame = (int)Math.Min(cardCount, remainSame);
                if (allowSame <= 0)
                    return 0;
                startOrdinal = (int)curTriggers + 1;
                using var updSame = Prepare(
                    "UPDATE dnf_event_power_cards_progress SET triggers=triggers+?3,updated_at=?4 " +
                    "WHERE event_type=56 AND character_id=?1 AND stamp=?2;");
                if (!updSame.IsValid)
                    return 0;
                updSame.BindInt64(1, rowId);
                updSame.BindInt64(2, stamp);
                updSame.BindInt64(3, allowSame);
                updSame.BindInt64(4, now);
                return updSame.StepDone() ? allowSame : 0;
            }

            if (curStamp == stamp && curTriggers >= maxTriggers)
                return 0;
            int allow = (int)Math.Min(cardCount, Math.Max(0, maxTriggers - curTriggers));
            startOrdinal = (int)curTriggers + 1;

            using (var upsert = Prepare(
                "INSERT INTO dnf_event_power_cards_progress(event_type,character_id,character_name,stamp,triggers,updated_at) " +
                "VALUES(56,?1,?2,?3,?4,?5) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET character_name=excluded.character_name," +
                "stamp=excluded.stamp,triggers=excluded.triggers,updated_at=excluded.updated_at;"))
            {
                if (!upsert.IsValid)
                    return 0;
                upsert.BindInt64(1, characterId);
                upsert.BindText(2, name);
                upsert.BindInt64(3, stamp);
                upsert.BindInt64(4, curTriggers + allow);
                upsert.BindInt64(5, now);
                if (!upsert.StepDone())
                    return 0;
            }
            return allow;
        }
    }
}
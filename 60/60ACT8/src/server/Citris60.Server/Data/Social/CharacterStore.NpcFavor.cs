using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// NPC 好感度快照读取、赠礼乐观锁提交与 NPC 周期心情状态机持久化（对应 data/npc_favor_store.cpp、data/npc_mood_store.cpp）。
/// 注：data/npc_favor_data.cpp 的目录脚本解析已在 SocialAndGuildRules.ReadNpcFavorCatalog 中完整实现。
/// </summary>
public sealed partial class CharacterStore
{
    public bool LoadNpcFavor(
        long accountId,
        long characterId,
        ushort npc,
        ushort defaultFavor,
        out NpcFavorSnapshot outSnapshot,
        ushort friendlyThreshold = ushort.MaxValue)
    {
        outSnapshot = new NpcFavorSnapshot();
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || npc == 0)
                return false;

            using var read = Prepare(
                "SELECT coalesce(f.favor,?4),coalesce(f.gift_day,-1),coalesce(f.gift_count,0)," +
                "coalesce(f.version,0),(SELECT count(*) FROM character_npc_favor x WHERE x.character_id=c.character_id " +
                "AND x.npc_id<>?3 AND x.favor>?5) FROM characters c LEFT JOIN character_npc_favor f " +
                "ON f.character_id=c.character_id AND f.npc_id=?3 WHERE c.account_id=?1 AND c.character_id=?2;");
            if (!read.IsValid)
                return false;

            read.BindInt64(1, accountId);
            read.BindInt64(2, characterId);
            read.BindInt(3, npc);
            read.BindInt(4, defaultFavor);
            read.BindInt(5, friendlyThreshold);
            if (!read.StepRow())
                return false;

            outSnapshot = new NpcFavorSnapshot
            {
                Favor = read.ColUShort(0),
                Day = read.ColInt64(1),
                Gifts = (uint)read.ColInt(2),
                Version = read.ColInt64(3),
                FriendlyNpcs = (uint)read.ColInt(4),
            };
            return true;
        }
    }

    internal bool CommitNpcGiftLocked(long characterId, NpcGiftTrade gift)
    {
        if (gift is null || gift.Npc == 0 || gift.Day < 0 || gift.Expected.Version == long.MaxValue)
            return false;

        using var insert = Prepare("INSERT OR IGNORE INTO character_npc_favor(character_id,npc_id,favor) VALUES(?1,?2,?3);");
        if (!insert.IsValid)
            return false;

        insert.BindInt64(1, characterId);
        insert.BindInt(2, gift.Npc);
        insert.BindInt(3, gift.DefaultFavor);
        if (!insert.StepDone())
            return false;

        if (gift.MaximumFriendlyNpcs != 0 &&
            gift.Expected.Favor <= gift.FriendlyThreshold &&
            gift.NewFavor > gift.FriendlyThreshold)
        {
            using var count = Prepare("SELECT count(*) FROM character_npc_favor WHERE character_id=?1 AND npc_id<>?2 AND favor>?3;");
            if (!count.IsValid)
                return false;

            count.BindInt64(1, characterId);
            count.BindInt(2, gift.Npc);
            count.BindInt(3, gift.FriendlyThreshold);
            if (!count.StepRow())
                return false;
            if (count.ColInt(0) >= gift.MaximumFriendlyNpcs)
                return false;
        }

        using var update = Prepare(
            "UPDATE character_npc_favor SET favor=?3,gift_count=CASE WHEN gift_day=?4 THEN gift_count+1 ELSE 1 END," +
            "gift_day=?4,version=version+1 WHERE character_id=?1 AND npc_id=?2 AND version=?5 AND favor=?6 " +
            "AND gift_day<=?4 AND (gift_day<?4 OR gift_count<?7) AND gift_count<2147483647;");
        if (!update.IsValid)
            return false;

        update.BindInt64(1, characterId);
        update.BindInt(2, gift.Npc);
        update.BindInt(3, gift.NewFavor);
        update.BindInt64(4, gift.Day);
        update.BindInt64(5, gift.Expected.Version);
        update.BindInt(6, gift.Expected.Favor);
        update.BindInt64(7, gift.DailyLimit);
        if (!update.StepDone() || Changes() != 1)
            return false;

        if (gift.MoodCycle is null || gift.MoodCycle.Count == 0)
            return true;

        if (!UpdateNpcMoodLocked(gift.Npc, gift.MoodCycle, advance: true, out byte updatedMood))
            return false;

        gift.ResultMood = updatedMood;
        return true;
    }

    internal bool EnsureNpcMoodSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;
        return _db is not null &&
               Exec("CREATE TABLE IF NOT EXISTS npc_mood(npc_id INTEGER PRIMARY KEY,cycle_index INTEGER NOT NULL,deadline INTEGER NOT NULL);");
    }

    public bool LoadNpcMood(ushort npc, IReadOnlyList<(byte Mood, uint Seconds)> cycle, out byte mood)
    {
        mood = 1;
        lock (_mutex)
        {
            if (_db is null || !EnsureNpcMoodSchemaLocked())
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            return UpdateNpcMoodLocked(npc, cycle, advance: false, out mood) && tx.Commit();
        }
    }

    internal bool UpdateNpcMoodLocked(
        ushort npc,
        IReadOnlyList<(byte Mood, uint Seconds)> cycle,
        bool advance,
        out byte mood)
    {
        mood = 1;
        if (npc == 0 || cycle is null || cycle.Count == 0 || cycle.Count > 256)
            return false;

        long period = 0;
        for (int i = 0; i < cycle.Count; i++)
        {
            var row = cycle[i];
            if (row.Mood > 2 || row.Seconds == 0)
                return false;
            period += row.Seconds;
        }

        if (!EnsureNpcMoodSchemaLocked())
            return false;

        using var read = Prepare("SELECT cycle_index,deadline FROM npc_mood WHERE npc_id=?1;");
        if (!read.IsValid)
            return false;

        read.BindInt(1, npc);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (now <= 0)
            return false;

        int index = 0;
        long deadline = now + cycle[0].Seconds;
        int status = read.Step();
        if (status == raw.SQLITE_ROW)
        {
            long saved = read.ColInt64(0);
            deadline = read.ColInt64(1);
            if (saved < 0 || saved >= cycle.Count || deadline <= 0)
                return false;
            index = (int)saved;
        }
        else if (status != raw.SQLITE_DONE)
        {
            return false;
        }
        read.Reset();

        if (status == raw.SQLITE_ROW && !advance && now < deadline)
        {
            mood = cycle[index].Mood;
            return true;
        }

        if (now >= deadline)
        {
            deadline += ((now - deadline) / period) * period;
            while (now >= deadline)
            {
                index = (index + 1) % cycle.Count;
                deadline += cycle[index].Seconds;
            }
        }

        if (advance)
        {
            index = (index + 1) % cycle.Count;
            deadline = now + cycle[index].Seconds;
        }

        using var write = Prepare(
            "INSERT INTO npc_mood(npc_id,cycle_index,deadline) VALUES(?1,?2,?3) " +
            "ON CONFLICT(npc_id) DO UPDATE SET cycle_index=excluded.cycle_index,deadline=excluded.deadline;");
        if (!write.IsValid)
            return false;

        write.BindInt(1, npc);
        write.BindInt64(2, index);
        write.BindInt64(3, deadline);
        if (!write.StepDone())
            return false;

        mood = cycle[index].Mood;
        return true;
    }
}

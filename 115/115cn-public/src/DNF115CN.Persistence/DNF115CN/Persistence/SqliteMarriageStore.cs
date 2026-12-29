#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record MarriageRelation(
    long Id, long FirstId, long SecondId, byte State, int RingLevel, long MarriedAt, long LovePoints);

public sealed record MarriageFurnitureItem(int Position, int ItemId);

public sealed record MarriageStorageItem(int Slot, int ItemId, int Count);

public sealed record MarriageTreeInfo(int Tree, long ExpiresAt, int Growth, int Waters);

public sealed class SqliteMarriageStore(SqliteConnectionFactory factory)
{
    private const string Columns =
        "couple_id, first_character, second_character, state, ring_level, COALESCE(married_at,0), love_points";

    // Additive bootstrap for new and upgraded saves. Each server owns its connection factory.
    public void EnsureSchema()
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS wedding_couple(
            couple_id INTEGER PRIMARY KEY AUTOINCREMENT,
            first_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            second_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            state INTEGER NOT NULL CHECK(state IN (1,2,4)),
            love_points INTEGER NOT NULL DEFAULT 0 CHECK(love_points>=0),
            ring_level INTEGER NOT NULL DEFAULT -1 CHECK(ring_level BETWEEN -1 AND 5),
            created_at INTEGER NOT NULL, ceremony_type INTEGER CHECK(ceremony_type IS NULL OR ceremony_type BETWEEN 0 AND 2), ceremony_at INTEGER, ceremony_channel INTEGER, ceremony_payer INTEGER, ceremony_gold INTEGER NOT NULL DEFAULT 0 CHECK(ceremony_gold>=0), booked_day TEXT, married_at INTEGER,
            CHECK(first_character<>second_character));
            CREATE TABLE IF NOT EXISTS wedding_couple_member(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
            couple_id INTEGER NOT NULL REFERENCES wedding_couple(couple_id) ON DELETE CASCADE, love_points INTEGER NOT NULL DEFAULT 0 CHECK(love_points>=0), love_day TEXT);
            CREATE TABLE IF NOT EXISTS wedding_couple_healing(
            character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
            until INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS wedding_room_item(
            couple_id INTEGER NOT NULL REFERENCES wedding_couple(couple_id) ON DELETE CASCADE,
            position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 255),
            item_id INTEGER NOT NULL CHECK(item_id>0),
            PRIMARY KEY(couple_id,position));
            CREATE TABLE IF NOT EXISTS wedding_room_storage(
            couple_id INTEGER NOT NULL REFERENCES wedding_couple(couple_id) ON DELETE CASCADE,
            slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 39),
            item_id INTEGER NOT NULL CHECK(item_id>0),
            count INTEGER NOT NULL CHECK(count>0),
            PRIMARY KEY(couple_id,slot));
            CREATE TABLE IF NOT EXISTS wedding_room_tree(
            couple_id INTEGER PRIMARY KEY REFERENCES wedding_couple(couple_id) ON DELETE CASCADE,
            tree INTEGER NOT NULL CHECK(tree>0),
            expires_at INTEGER NOT NULL,
            growth INTEGER NOT NULL DEFAULT 0 CHECK(growth>=0),
            water_day TEXT,
            waterings INTEGER NOT NULL DEFAULT 0 CHECK(waterings>=0));
            CREATE TABLE IF NOT EXISTS wedding_member_daily_supply(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, supply_day TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS wedding_daily_love (
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                day TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS wedding_capsule (
                couple_id INTEGER NOT NULL REFERENCES wedding_couple(couple_id) ON DELETE CASCADE,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                gauge INTEGER NOT NULL DEFAULT 0 CHECK(gauge BETWEEN 0 AND 10),
                owned INTEGER NOT NULL DEFAULT 0 CHECK(owned BETWEEN 0 AND 10),
                pending INTEGER NOT NULL DEFAULT 0 CHECK(pending>=0),
                PRIMARY KEY(couple_id,character_id));
            CREATE TABLE IF NOT EXISTS wedding_capsule_daily (
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                day TEXT NOT NULL, taken INTEGER NOT NULL CHECK(taken BETWEEN 1 AND 10));
            CREATE INDEX IF NOT EXISTS wedding_members_by_couple ON wedding_couple_member(couple_id);
            """;
        cmd.ExecuteNonQuery();
        // An existing booking may have been paid for. Never rewrite it during bootstrap.
        // Both partners can confirm it again without another fee after a restart.
        tx.Commit();
    }
    public CharacterRecord? FindCharacter(long characterId)
    {
        long? account = null;
        using (SqliteConnection db = factory.Open())
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT account_id FROM character WHERE character_id=$c";
            cmd.Parameters.AddWithValue("$c", characterId);
            object? value = cmd.ExecuteScalar();
            if (value is null || value == DBNull.Value) return null;
            account = Convert.ToInt64(value);
        }
        return new SqliteCharacterStore(factory).Find(account.Value, characterId);
    }

    public IReadOnlyList<CharacterRecord> ListAccountCharacters(long accountId) =>
        new SqliteCharacterStore(factory).List(accountId);

    public MarriageRelation? FindByCharacter(long characterId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT c.couple_id, c.first_character, c.second_character, c.state, c.ring_level, COALESCE(c.married_at,0), c.love_points FROM wedding_couple c " +
            "JOIN wedding_couple_member m ON m.couple_id=c.couple_id WHERE m.character_id=$c AND c.state IN (1,2,4)";
        cmd.Parameters.AddWithValue("$c", characterId);
        using SqliteDataReader r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public MarriageRelation? FindByContext(uint contextId)
    {
        if (contextId == 0) return null;
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM wedding_couple WHERE couple_id=$id AND state IN (1,2,4)";
        cmd.Parameters.AddWithValue("$id", (long)contextId);
        using SqliteDataReader r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public MarriageRelation? CreateLocal(long accountId,long firstId,long secondId,long now) =>
        accountId > 0 ? Create(firstId,secondId,4,now,now,accountId) : null;

    public MarriageRelation? Engage(long firstId,long secondId,long now) =>
        Create(firstId,secondId,1,now,0,null);

    private MarriageRelation? Create(long firstId, long secondId, byte state, long now, long marriedAt, long? accountId)
    {
        if (firstId == secondId || state is not (1 or 4)) return null;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        using (SqliteCommand check = db.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = "SELECT COUNT(*) FROM wedding_couple_member WHERE character_id IN ($a,$b)";
            check.Parameters.AddWithValue("$a", firstId);
            check.Parameters.AddWithValue("$b", secondId);
            if (Convert.ToInt64(check.ExecuteScalar()) != 0) return null;
            if (accountId.HasValue)
            {
                check.CommandText = "SELECT COUNT(*) FROM character WHERE character_id IN ($a,$b) AND account_id=$account";
                check.Parameters.AddWithValue("$account",accountId.Value);
                if (Convert.ToInt64(check.ExecuteScalar()) != 2) return null;
            }
        }
        long id;
        using (SqliteCommand insert = db.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO wedding_couple(first_character,second_character,state,love_points,ring_level,created_at,married_at) " +
                "VALUES($a,$b,$state,0,0,$now,$married)";
            insert.Parameters.AddWithValue("$a", firstId);
            insert.Parameters.AddWithValue("$b", secondId);
            insert.Parameters.AddWithValue("$state", state);
            insert.Parameters.AddWithValue("$now", now);
            insert.Parameters.AddWithValue("$married", marriedAt);
            insert.ExecuteNonQuery();
            insert.CommandText = "SELECT last_insert_rowid()";
            insert.Parameters.Clear();
            id = Convert.ToInt64(insert.ExecuteScalar());
        }
        using (SqliteCommand members = db.CreateCommand())
        {
            members.Transaction = tx;
            members.CommandText = "INSERT INTO wedding_couple_member(character_id,couple_id,love_points) VALUES($a,$id,0),($b,$id,0)";
            members.Parameters.AddWithValue("$a", firstId);
            members.Parameters.AddWithValue("$b", secondId);
            members.Parameters.AddWithValue("$id", id);
            members.ExecuteNonQuery();
        }
        tx.Commit();
        return new MarriageRelation(id, firstId, secondId, state, 0, marriedAt, 0);
    }

    // Renew an interrupted reservation in-place: preserve any old payer, gold and booking date.
    // If the original valid slot is still ahead, keep it; never charge or award on a retry.
    public (long At, byte Type)? BeginCeremony(MarriageRelation pair, byte type, long now, int delay)
    {
        if (pair.State is not (1 or 2) || type > 2) return null;
        using var db=factory.Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            UPDATE wedding_couple SET state=2,
                ceremony_type=coalesce(ceremony_type,$type),
                ceremony_at=CASE WHEN ceremony_at BETWEEN $now+1 AND $now+86400 THEN ceremony_at ELSE $at END
            WHERE couple_id=$id AND state=$state AND first_character=$first AND second_character=$second
            RETURNING ceremony_at,ceremony_type
            """;
        cmd.Parameters.AddWithValue("$id",pair.Id);
        cmd.Parameters.AddWithValue("$first",pair.FirstId);
        cmd.Parameters.AddWithValue("$second",pair.SecondId);
        cmd.Parameters.AddWithValue("$state",pair.State);
        cmd.Parameters.AddWithValue("$now",now);
        cmd.Parameters.AddWithValue("$at",now+delay);
        cmd.Parameters.AddWithValue("$type",type);
        using var r=cmd.ExecuteReader();
        if (!r.Read()) return null;
        var schedule = (r.GetInt64(0),checked((byte)r.GetInt32(1)));
        r.Close();
        tx.Commit();
        return schedule;
    }

    public bool UpdateState(long id, byte expected, byte state, long marriedAt)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE wedding_couple SET state=$state, married_at=$married,
                ceremony_type=CASE WHEN $state=1 THEN NULL ELSE ceremony_type END,
                ceremony_at=CASE WHEN $state=1 THEN NULL ELSE ceremony_at END
            WHERE couple_id=$id AND state=$expected AND ($state=4 OR (ceremony_gold=0 AND coalesce(ceremony_payer,0)=0))
            """;
        cmd.Parameters.AddWithValue("$expected", expected);
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$married", marriedAt);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() == 1;
    }


    public bool UpgradeRing(long id, long characterId, int slot, int level)
    {
        if (level is < 1 or > 5) return false;
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE wedding_couple SET ring_level=$level WHERE couple_id=$id AND state=4
            AND max(0,ring_level)=$level-1 AND $c IN (first_character,second_character)
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$level", level);
        cmd.Parameters.AddWithValue("$c", characterId);
        if (cmd.ExecuteNonQuery() != 1 || !ConsumeBagSlot(db,tx,characterId,slot,(uint)(10002610 + level))) return false;
        tx.Commit();
        return true;
    }

    public bool Delete(long id)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        // 离婚/退婚清理：删除结婚专属任务（20737/20738）及其奖励记录，家具/保管箱/夫妻树由外键级联清理。
        using (SqliteCommand quests = db.CreateCommand())
        {
            quests.Transaction = tx;
            quests.CommandText =
                "DELETE FROM character_quest WHERE quest_id IN (20737,20738) AND character_id IN " +
                "(SELECT character_id FROM wedding_couple_member WHERE couple_id=$id); " +
                "DELETE FROM character_finished_quest WHERE quest_id IN (20737,20738) AND character_id IN " +
                "(SELECT character_id FROM wedding_couple_member WHERE couple_id=$id);";
            quests.Parameters.AddWithValue("$id", id);
            quests.ExecuteNonQuery();
        }
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM wedding_couple WHERE couple_id=$id";
            cmd.Parameters.AddWithValue("$id", id);
            int rows = cmd.ExecuteNonQuery();
            tx.Commit();
            return rows == 1;
        }
    }

    public long LovePoints(long coupleId, long characterId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT love_points FROM wedding_couple WHERE couple_id=$id AND $c IN(first_character,second_character)";
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$c", characterId);
        object? value = cmd.ExecuteScalar();
        return value is null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
    }


    // Shared balance. Keep the daily receipt per character across divorce/remarriage.
    public bool GrantDailyLove(long coupleId, long characterId, string dayKey)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO wedding_daily_love(character_id,day)
            SELECT $c,$d WHERE NOT EXISTS (
                SELECT 1 FROM wedding_couple_member WHERE character_id=$c AND replace(love_day,'-','') >= $d)
            ON CONFLICT(character_id) DO UPDATE SET day=excluded.day WHERE day<excluded.day
            """;
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$d", dayKey);
        if (cmd.ExecuteNonQuery() != 1) return false;
        cmd.CommandText = """
            UPDATE wedding_couple SET love_points=min(999,love_points+1)
            WHERE couple_id=$id AND state=4 AND $c IN(first_character,second_character)
            """;
        cmd.Parameters.AddWithValue("$id", coupleId);
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public static int CouponPoints(uint itemId) => itemId switch
    {
        10002901 => 1,
        490703880 => 52,
        490703877 or 490706238 => 520,
        _ => 0
    };

    public bool UseLoveItem(long coupleId, long characterId, int slot, uint itemId, out long points)
    {
        points = 0;
        int delta = CouponPoints(itemId);
        if (delta == 0) return false;
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE wedding_couple SET love_points=love_points+$delta
            WHERE couple_id=$id AND state=4 AND $c IN(first_character,second_character)
            AND love_points+$delta<=999 RETURNING love_points
            """;
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$delta", delta);
        if (cmd.ExecuteScalar() is not long total || !ConsumeBagSlot(db,tx,characterId,slot,itemId)) return false;
        tx.Commit();
        points = total;
        return true;
    }
    public IReadOnlyList<MarriageFurnitureItem> Furniture(long coupleId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT position,item_id FROM wedding_room_item WHERE couple_id=$id ORDER BY position";
        cmd.Parameters.AddWithValue("$id", coupleId);
        List<MarriageFurnitureItem> list = new();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new(r.GetInt32(0), r.GetInt32(1)));
        return list;
    }

    public IReadOnlyList<MarriageStorageItem> Storage(long coupleId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT slot,item_id,count FROM wedding_room_storage WHERE couple_id=$id ORDER BY slot";
        cmd.Parameters.AddWithValue("$id", coupleId);
        List<MarriageStorageItem> list = new();
        using SqliteDataReader r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)));
        return list;
    }


    // Runs inside the same purchase transaction as the NPC stock check and bag update.
    public static bool BuyFurniture(SqliteConnection db, SqliteTransaction tx, long coupleId,
        long characterId, uint itemId, uint count, int bagSlot, uint cost)
    {
        if (cost == 0 || count == 0 || bagSlot < 3) return false;
        using var payment = db.CreateCommand();
        payment.Transaction = tx;
        payment.CommandText = """
            UPDATE wedding_couple SET love_points=love_points-$cost
            WHERE couple_id=$id AND state=4 AND $c IN(first_character,second_character) AND love_points>=$cost
            """;
        payment.Parameters.AddWithValue("$cost",cost);
        payment.Parameters.AddWithValue("$id",coupleId);
        payment.Parameters.AddWithValue("$c",characterId);
        if (payment.ExecuteNonQuery() != 1) return false;
        const int bagSpace = 0;
        byte[]? state = null;
        using (SqliteCommand sel = db.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT state FROM character_item WHERE character_id=$c AND space=$sp AND slot=$sl AND item_id=$item LIMIT 1";
            sel.Parameters.AddWithValue("$c", characterId);
            sel.Parameters.AddWithValue("$sp", bagSpace);
            sel.Parameters.AddWithValue("$sl", bagSlot);
            sel.Parameters.AddWithValue("$item", itemId);
            object? value = sel.ExecuteScalar();
            if (value is byte[] bytes) state = bytes;
        }
        if (state is null || state.Length < 10) return false;
        uint have = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
        if (have < count) return false;
        if (have == count)
        {
            using SqliteCommand del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM character_item WHERE character_id=$c AND space=$sp AND slot=$sl";
            del.Parameters.AddWithValue("$c", characterId);
            del.Parameters.AddWithValue("$sp", bagSpace);
            del.Parameters.AddWithValue("$sl", bagSlot);
            del.ExecuteNonQuery();
        }
        else
        {
            byte[] next = (byte[])state.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), have - count);
            BinaryPrimitives.WriteInt16LittleEndian(next.AsSpan(0), checked((short)bagSlot));
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND space=$sp AND slot=$sl";
            upd.Parameters.AddWithValue("$st", next);
            upd.Parameters.AddWithValue("$c", characterId);
            upd.Parameters.AddWithValue("$sp", bagSpace);
            upd.Parameters.AddWithValue("$sl", bagSlot);
            upd.ExecuteNonQuery();
        }
        return AddStorage(db, tx, coupleId, checked((int)itemId), checked((int)count));
    }

    private static bool AddStorage(SqliteConnection db, SqliteTransaction tx, long coupleId, int itemId, int count)
    {
        using (SqliteCommand same = db.CreateCommand())
        {
            same.Transaction = tx;
            same.CommandText = "SELECT slot, count FROM wedding_room_storage WHERE couple_id=$id AND item_id=$item ORDER BY slot LIMIT 1";
            same.Parameters.AddWithValue("$id", coupleId);
            same.Parameters.AddWithValue("$item", itemId);
            using SqliteDataReader r = same.ExecuteReader();
            if (r.Read())
            {
                int slot = r.GetInt32(0);
                int qty = r.GetInt32(1);
                r.Close();
                using SqliteCommand upd = db.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE wedding_room_storage SET count=$q WHERE couple_id=$id AND slot=$s";
                upd.Parameters.AddWithValue("$q", checked(qty + count));
                upd.Parameters.AddWithValue("$id", coupleId);
                upd.Parameters.AddWithValue("$s", slot);
                upd.ExecuteNonQuery();
                return true;
            }
        }
        bool[] used = new bool[40];
        using (SqliteCommand slots = db.CreateCommand())
        {
            slots.Transaction = tx;
            slots.CommandText = "SELECT slot FROM wedding_room_storage WHERE couple_id=$id";
            slots.Parameters.AddWithValue("$id", coupleId);
            using SqliteDataReader r = slots.ExecuteReader();
            while (r.Read())
            {
                int s = r.GetInt32(0);
                if (s >= 0 && s < 40) used[s] = true;
            }
        }
        int free = -1;
        for (int i = 0; i < 40; i++) if (!used[i]) { free = i; break; }
        if (free < 0) return false;
        using SqliteCommand ins = db.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO wedding_room_storage(couple_id, slot, item_id, count) VALUES($id,$s,$item,$q)";
        ins.Parameters.AddWithValue("$id", coupleId);
        ins.Parameters.AddWithValue("$s", free);
        ins.Parameters.AddWithValue("$item", itemId);
        ins.Parameters.AddWithValue("$q", count);
        ins.ExecuteNonQuery();
        return true;
    }

    public int MoveFurniture(long coupleId, byte srcContainer, int srcSlot, uint srcItemId, byte dstContainer, int dstSlot, uint dstItemId)
    {
        if (srcContainer > 1 || dstContainer > 1 || srcSlot < 0 || dstSlot < 0) return -1;
        if (srcContainer == 0 && srcSlot > 255) return -1;
        if (dstContainer == 0 && dstSlot > 255) return -22;
        if (dstContainer == 1 && dstSlot >= 40) return -13;
        if (srcContainer == 1 && srcSlot >= 40) return -1;
        if (srcItemId == 0) return -1;
        if (srcContainer == dstContainer && srcSlot == dstSlot) return 0;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        int srcQty = 0;
        int srcItem = 0;
        if (srcContainer == 0)
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id FROM wedding_room_item WHERE couple_id=$id AND position=$p LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$p", srcSlot);
            object? v = sel.ExecuteScalar();
            if (v is null) return -1;
            srcItem = Convert.ToInt32(v);
            srcQty = 1;
        }
        else
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id, count FROM wedding_room_storage WHERE couple_id=$id AND slot=$s LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$s", srcSlot);
            using SqliteDataReader r = sel.ExecuteReader();
            if (r.Read()) { srcItem = r.GetInt32(0); srcQty = r.GetInt32(1); }
        }
        if (srcQty <= 0 || srcItem != checked((int)srcItemId)) return -1;

        int dstItem = 0, dstQty = 0;
        if (dstContainer == 0)
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id FROM wedding_room_item WHERE couple_id=$id AND position=$p LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$p", dstSlot);
            object? v = sel.ExecuteScalar();
            if (v is not null) { dstItem = Convert.ToInt32(v); dstQty = 1; }
        }
        else
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id, count FROM wedding_room_storage WHERE couple_id=$id AND slot=$s LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$s", dstSlot);
            using SqliteDataReader r = sel.ExecuteReader();
            if (r.Read()) { dstItem = r.GetInt32(0); dstQty = r.GetInt32(1); }
        }
        if (srcContainer != dstContainer)
        {
            // 跨容器摆放/收回：客户端在源、目标两端都回显源家具编号（目标即使被占用也不填目标原物品）。
            if (dstItemId != srcItemId) return -1;
        }
        else if (dstItemId != 0 && dstItem != checked((int)dstItemId)) return -1;

        // 保管箱 -> 房间：取 1 件摆放；若目标槽已有家具则替换，旧家具需回到保管箱。
        if (srcContainer == 1 && dstContainer == 0)
        {
            if (dstItem != 0)
            {
                // 目标槽已摆放家具：按 95 原生规则做交换，旧家具回到保管箱源槽；堆叠数量大于 1 时不能直接覆盖。
                if (srcQty != 1) { tx.Rollback(); return -22; }
                DeleteRoomSlot(db, tx, coupleId, dstSlot);
                ConsumeStorageSlot(db, tx, coupleId, srcSlot, 1);
                InsertRoomSlot(db, tx, coupleId, dstSlot, srcItem);
                using SqliteCommand insOld = db.CreateCommand();
                insOld.Transaction = tx;
                insOld.CommandText = "INSERT INTO wedding_room_storage(couple_id, slot, item_id, count) VALUES($id,$s,$i,1)";
                insOld.Parameters.AddWithValue("$id", coupleId);
                insOld.Parameters.AddWithValue("$s", srcSlot);
                insOld.Parameters.AddWithValue("$i", dstItem);
                insOld.ExecuteNonQuery();
                tx.Commit();
                return 0;
            }
            InsertRoomSlot(db, tx, coupleId, dstSlot, srcItem);
            ConsumeStorageSlot(db, tx, coupleId, srcSlot, 1);
            tx.Commit();
            return 0;
        }
        // 房间 -> 保管箱：同物品合并；不同物品则找其他空位，避免丢失堆叠数量。
        if (srcContainer == 0 && dstContainer == 1)
        {
            if (dstItem == srcItem)
            {
                using SqliteCommand upd = db.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE wedding_room_storage SET count=count+1 WHERE couple_id=$id AND slot=$s";
                upd.Parameters.AddWithValue("$id", coupleId);
                upd.Parameters.AddWithValue("$s", dstSlot);
                upd.ExecuteNonQuery();
            }
            else if (dstItem == 0)
            {
                using SqliteCommand ins = db.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO wedding_room_storage(couple_id, slot, item_id, count) VALUES($id,$s,$i,1)";
                ins.Parameters.AddWithValue("$id", coupleId);
                ins.Parameters.AddWithValue("$s", dstSlot);
                ins.Parameters.AddWithValue("$i", srcItem);
                ins.ExecuteNonQuery();
            }
            else
            {
                if (!AddStorage(db, tx, coupleId, srcItem, 1)) { tx.Rollback(); return -13; }
            }
            DeleteRoomSlot(db, tx, coupleId, srcSlot);
            tx.Commit();
            return 0;
        }
        // 房间内部 / 保管箱内部：交换或移动。
        if (srcContainer == 0 && dstContainer == 0)
        {
            DeleteRoomSlot(db, tx, coupleId, srcSlot);
            if (dstItem != 0) DeleteRoomSlot(db, tx, coupleId, dstSlot);
            InsertRoomSlot(db, tx, coupleId, dstSlot, srcItem);
            if (dstItem != 0) InsertRoomSlot(db, tx, coupleId, srcSlot, dstItem);
            tx.Commit();
            return 0;
        }
        if (srcContainer == 1 && dstContainer == 1)
        {
            if (dstItem == srcItem)
            {
                using SqliteCommand upd = db.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE wedding_room_storage SET count=count+$q WHERE couple_id=$id AND slot=$s";
                upd.Parameters.AddWithValue("$q", srcQty);
                upd.Parameters.AddWithValue("$id", coupleId);
                upd.Parameters.AddWithValue("$s", dstSlot);
                upd.ExecuteNonQuery();
                ConsumeStorageSlot(db, tx, coupleId, srcSlot, srcQty);
            }
            else if (dstItem == 0)
            {
                using SqliteCommand del = db.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM wedding_room_storage WHERE couple_id=$id AND slot=$s";
                del.Parameters.AddWithValue("$id", coupleId);
                del.Parameters.AddWithValue("$s", srcSlot);
                del.ExecuteNonQuery();
                using SqliteCommand ins = db.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO wedding_room_storage(couple_id, slot, item_id, count) VALUES($id,$s,$i,$q)";
                ins.Parameters.AddWithValue("$id", coupleId);
                ins.Parameters.AddWithValue("$s", dstSlot);
                ins.Parameters.AddWithValue("$i", srcItem);
                ins.Parameters.AddWithValue("$q", srcQty);
                ins.ExecuteNonQuery();
            }
            else
            {
                using SqliteCommand a = db.CreateCommand();
                a.Transaction = tx;
                a.CommandText = "UPDATE wedding_room_storage SET item_id=$i, count=$q WHERE couple_id=$id AND slot=$s";
                a.Parameters.AddWithValue("$i", srcItem);
                a.Parameters.AddWithValue("$q", srcQty);
                a.Parameters.AddWithValue("$id", coupleId);
                a.Parameters.AddWithValue("$s", dstSlot);
                a.ExecuteNonQuery();
                using SqliteCommand b = db.CreateCommand();
                b.Transaction = tx;
                b.CommandText = "UPDATE wedding_room_storage SET item_id=$i, count=$q WHERE couple_id=$id AND slot=$s";
                b.Parameters.AddWithValue("$i", dstItem);
                b.Parameters.AddWithValue("$q", dstQty);
                b.Parameters.AddWithValue("$id", coupleId);
                b.Parameters.AddWithValue("$s", srcSlot);
                b.ExecuteNonQuery();
            }
            tx.Commit();
            return 0;
        }
        tx.Rollback();
        return -1;
    }

    private static void DeleteRoomSlot(SqliteConnection db, SqliteTransaction tx, long coupleId, int slot)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM wedding_room_item WHERE couple_id=$id AND position=$p";
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$p", slot);
        cmd.ExecuteNonQuery();
    }

    private static void InsertRoomSlot(SqliteConnection db, SqliteTransaction tx, long coupleId, int slot, int itemId)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO wedding_room_item(couple_id, position, item_id) VALUES($id,$p,$i)";
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$p", slot);
        cmd.Parameters.AddWithValue("$i", itemId);
        cmd.ExecuteNonQuery();
    }

    private static void ConsumeStorageSlot(SqliteConnection db, SqliteTransaction tx, long coupleId, int slot, int count)
    {
        // 表上有 CHECK(count>0)：数量正好用完时必须先删除整行，不能先 UPDATE 成 0。
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM wedding_room_storage WHERE couple_id=$id AND slot=$s AND count<=$q; " +
            "UPDATE wedding_room_storage SET count=count-$q WHERE couple_id=$id AND slot=$s";
        cmd.Parameters.AddWithValue("$q", count);
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$s", slot);
        cmd.ExecuteNonQuery();
    }

    public int DeleteFurniture(long coupleId, int slot, uint itemId, int count)
    {
        if (itemId == 0 || slot < 0 || count <= 0) return -3;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        if (slot < 40)
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id, count FROM wedding_room_storage WHERE couple_id=$id AND slot=$s LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$s", slot);
            using SqliteDataReader r = sel.ExecuteReader();
            if (r.Read())
            {
                int haveItem = r.GetInt32(0);
                int have = r.GetInt32(1);
                r.Close();
                if (haveItem != checked((int)itemId) || have < count) { tx.Rollback(); return -3; }
                ConsumeStorageSlot(db, tx, coupleId, slot, count);
                tx.Commit();
                return 0;
            }
        }
        if (slot <= 255)
        {
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_id FROM wedding_room_item WHERE couple_id=$id AND position=$p LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            sel.Parameters.AddWithValue("$p", slot);
            object? v = sel.ExecuteScalar();
            if (v is not null && Convert.ToInt32(v) == checked((int)itemId))
            {
                DeleteRoomSlot(db, tx, coupleId, slot);
                tx.Commit();
                return 0;
            }
        }
        tx.Rollback();
        return -3;
    }

    private static bool ConsumeBagSlot(SqliteConnection db, SqliteTransaction tx, long characterId, int slot, uint itemId)
    {
        long rowId = 0;
        byte[]? state = null;
        int foundSlot = slot;
        using (SqliteCommand exact = db.CreateCommand())
        {
            exact.Transaction = tx;
            exact.CommandText = "SELECT instance_id, state, slot FROM character_item WHERE character_id=$c AND space=0 AND slot=$s AND item_id=$i LIMIT 1";
            exact.Parameters.AddWithValue("$c", characterId);
            exact.Parameters.AddWithValue("$s", slot);
            exact.Parameters.AddWithValue("$i", itemId);
            using SqliteDataReader r = exact.ExecuteReader();
            if (r.Read()) { rowId = r.GetInt64(0); state = (byte[])r["state"]; foundSlot = r.GetInt32(2); }
        }
        if (rowId == 0 || slot < 3 || state is not { Length: 212 } || state[96] != 0 || state[109] != 0) return false;
        uint qty = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
        if (qty == 0) return false;
        if (qty <= 1)
        {
            using SqliteCommand del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM character_item WHERE instance_id=$id";
            del.Parameters.AddWithValue("$id", rowId);
            del.ExecuteNonQuery();
        }
        else
        {
            byte[] next = (byte[])state.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), qty - 1);
            BinaryPrimitives.WriteInt16LittleEndian(next.AsSpan(0), checked((short)foundSlot));
            using SqliteCommand upd = db.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE character_item SET state=$st WHERE instance_id=$id";
            upd.Parameters.AddWithValue("$st", next);
            upd.Parameters.AddWithValue("$id", rowId);
            upd.ExecuteNonQuery();
        }
        return true;
    }

    public MarriageTreeInfo? Tree(long coupleId, string dayKey)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT tree, expires_at, growth, water_day, waterings FROM wedding_room_tree WHERE couple_id=$id LIMIT 1";
        cmd.Parameters.AddWithValue("$id", coupleId);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        string? waterDay = r.IsDBNull(3) ? null : r.GetString(3);
        int waters = waterDay == dayKey ? r.GetInt32(4) : 0;
        return new MarriageTreeInfo(r.GetInt32(0), r.GetInt64(1), Math.Clamp(r.GetInt32(2), 0, 30), Math.Clamp(waters, 0, 2));
    }

    public int PlantTree(long coupleId, long characterId, int bagSlot, uint seedItemId, int treeIndex, long nowUnix, long expireUnix, string dayKey)
    {
        if (treeIndex <= 0) return -1;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        using (SqliteCommand sel = db.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT expires_at, tree FROM wedding_room_tree WHERE couple_id=$id LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            using SqliteDataReader r = sel.ExecuteReader();
            if (r.Read() && r.GetInt32(1) > 0 && r.GetInt64(0) > nowUnix) { tx.Rollback(); return -4; }
        }
        if (!ConsumeBagSlot(db, tx, characterId, bagSlot, seedItemId)) { tx.Rollback(); return -1; }
        using (SqliteCommand del = db.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM wedding_room_tree WHERE couple_id=$id";
            del.Parameters.AddWithValue("$id", coupleId);
            del.ExecuteNonQuery();
        }
        using (SqliteCommand ins = db.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO wedding_room_tree(couple_id, tree, expires_at, growth, water_day, waterings) VALUES($id,$t,$e,0,$d,0)";
            ins.Parameters.AddWithValue("$id", coupleId);
            ins.Parameters.AddWithValue("$t", treeIndex);
            ins.Parameters.AddWithValue("$e", expireUnix);
            ins.Parameters.AddWithValue("$d", dayKey);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        return 0;
    }

    public int WaterTree(long coupleId, long characterId, int bagSlot, uint canItemId, int growthAdd, long nowUnix, string dayKey)
    {
        if (growthAdd <= 0) return -1;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        MarriageTreeInfo? tree = null;
        using (SqliteCommand sel = db.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT tree, expires_at, growth, water_day, waterings FROM wedding_room_tree WHERE couple_id=$id LIMIT 1";
            sel.Parameters.AddWithValue("$id", coupleId);
            using SqliteDataReader r = sel.ExecuteReader();
            if (r.Read())
            {
                string? wd = r.IsDBNull(3) ? null : r.GetString(3);
                tree = new MarriageTreeInfo(r.GetInt32(0), r.GetInt64(1), Math.Clamp(r.GetInt32(2), 0, 30), wd == dayKey ? r.GetInt32(4) : 0);
            }
        }
        if (tree is null) { tx.Rollback(); return -4; }
        if (nowUnix >= tree.ExpiresAt) { tx.Rollback(); return -11; }
        if (tree.Growth >= 30) { tx.Rollback(); return -9; }
        if (tree.Waters >= 2) { tx.Rollback(); return -6; }
        if (!ConsumeBagSlot(db, tx, characterId, bagSlot, canItemId)) { tx.Rollback(); return -1; }
        int growth = Math.Min(30, tree.Growth + growthAdd);
        using (SqliteCommand upd = db.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE wedding_room_tree SET growth=$g, water_day=$d, waterings=$w WHERE couple_id=$id";
            upd.Parameters.AddWithValue("$g", growth);
            upd.Parameters.AddWithValue("$d", dayKey);
            upd.Parameters.AddWithValue("$w", tree.Waters + 1);
            upd.Parameters.AddWithValue("$id", coupleId);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
        return 0;
    }


    public static bool HarvestTree(SqliteConnection db, SqliteTransaction tx, long coupleId, long characterId, long now)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM wedding_room_tree WHERE couple_id=$id AND expires_at>$now AND growth>=30
            AND EXISTS(SELECT 1 FROM wedding_couple WHERE couple_id=$id AND state=4 AND $c IN(first_character,second_character))
            """;
        cmd.Parameters.AddWithValue("$id",coupleId);
        cmd.Parameters.AddWithValue("$c",characterId);
        cmd.Parameters.AddWithValue("$now",now);
        return cmd.ExecuteNonQuery() == 1;
    }

    public int RemoveTree(long coupleId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand del = db.CreateCommand();
        del.CommandText = "DELETE FROM wedding_room_tree WHERE couple_id=$id";
        del.Parameters.AddWithValue("$id", coupleId);
        int rows = del.ExecuteNonQuery();
        return rows > 0 ? 0 : -4;
    }

    public string? DailySupplyDay(long characterId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "SELECT supply_day FROM wedding_member_daily_supply WHERE character_id=$c";
        cmd.Parameters.AddWithValue("$c", characterId);
        object? v = cmd.ExecuteScalar();
        return v is null || v == DBNull.Value ? null : Convert.ToString(v);
    }


    public static bool MarkDailySupplyDay(SqliteConnection db, SqliteTransaction tx, long characterId, string day)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO wedding_member_daily_supply(character_id,supply_day)
            SELECT $c,$d WHERE EXISTS (SELECT 1 FROM wedding_couple WHERE state=4 AND $c IN(first_character,second_character))
            ON CONFLICT(character_id) DO UPDATE SET supply_day=excluded.supply_day WHERE supply_day<excluded.supply_day
            """;
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteNonQuery() == 1;
    }

    public void MarkDailySupplyDay(long characterId,string day)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        if (MarkDailySupplyDay(db, tx, characterId, day)) tx.Commit();
    }

    // 夫妻副本门票：同一事务内核对双方关系与门票，双方各扣 count 张，任何一方不足都不扣。
    public bool ConsumeCoupleTickets(long coupleId, long firstId, long secondId, uint itemId, uint count)
    {
        if (count == 0 || firstId == secondId) return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        using (SqliteCommand rel = db.CreateCommand())
        {
            rel.Transaction = tx;
            rel.CommandText = "SELECT COUNT(*) FROM wedding_couple WHERE couple_id=$id AND state=4 AND ((first_character=$a AND second_character=$b) OR (first_character=$b AND second_character=$a))";
            rel.Parameters.AddWithValue("$id", coupleId);
            rel.Parameters.AddWithValue("$a", firstId);
            rel.Parameters.AddWithValue("$b", secondId);
            if (Convert.ToInt64(rel.ExecuteScalar()) != 1) { tx.Rollback(); return false; }
        }
        long[] members = { firstId, secondId };
        foreach (long member in members)
        {
            uint remaining = count;
            using SqliteCommand sel = db.CreateCommand();
            sel.Transaction = tx;
            sel.Parameters.AddWithValue("$c", member);
            sel.Parameters.AddWithValue("$item", itemId);
            sel.CommandText = "SELECT slot, state FROM character_item WHERE character_id=$c AND item_id=$item AND space=0 AND slot>=3 ORDER BY slot";
            List<(short Slot, byte[] State, uint Count)> stacks = new();
            using (SqliteDataReader r = sel.ExecuteReader())
            {
                while (r.Read())
                {
                    byte[] st = (byte[])r.GetValue(1);
                    uint q = st.Length == 212 && st[96] == 0 && st[109] == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(st.AsSpan(6)) : 0u;
                    if (q > 0) stacks.Add((checked((short)r.GetInt32(0)), st, q));
                }
            }
            foreach ((short slot, byte[] st, uint q) in stacks)
            {
                if (remaining == 0) break;
                uint take = Math.Min(remaining, q);
                uint left = q - take;
                remaining -= take;
                using SqliteCommand cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.Parameters.AddWithValue("$c", member);
                cmd.Parameters.AddWithValue("$sl", slot);
                if (left == 0) cmd.CommandText = "DELETE FROM character_item WHERE character_id=$c AND space=0 AND slot=$sl";
                else
                {
                    byte[] next = (byte[])st.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), left);
                    cmd.Parameters.AddWithValue("$st", next);
                    cmd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND space=0 AND slot=$sl";
                }
                cmd.ExecuteNonQuery();
            }
            if (remaining != 0) { tx.Rollback(); return false; }
        }
        tx.Commit();
        return true;
    }

    private static MarriageRelation Read(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), checked((byte)r.GetInt32(3)),
        Math.Max(0,r.GetInt32(4)), r.GetInt64(5), r.GetInt64(6));

    // No artificial energy source: only gauge already earned by a married character is spendable.
    public readonly record struct Capsule(int Gauge,int Owned,int Pending);

    public Capsule ReadCapsule(long coupleId, long characterId)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT gauge,owned,pending FROM wedding_capsule WHERE couple_id=$id AND character_id=$c";
        cmd.Parameters.AddWithValue("$id", coupleId);
        cmd.Parameters.AddWithValue("$c", characterId);
        using var r=cmd.ExecuteReader();
        return r.Read() ? new Capsule(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2)) : default;
    }

    public int TransferCapsule(long coupleId, long characterId, bool make)
    {
        using var db=factory.Open();
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT CASE WHEN first_character=$c THEN second_character ELSE first_character END
            FROM wedding_couple WHERE state=4 AND couple_id=$id AND $c IN(first_character,second_character)
            """;
        cmd.Parameters.AddWithValue("$c",characterId);
        cmd.Parameters.AddWithValue("$id",coupleId);
        if (cmd.ExecuteScalar() is not long partner) return -2;
        cmd.CommandText=make ? """
            UPDATE wedding_capsule SET gauge=gauge-2,owned=owned+1
            WHERE couple_id=$id AND character_id=$c AND gauge>=2 AND owned<10
            """ : """
            UPDATE wedding_capsule SET owned=owned-1
            WHERE couple_id=$id AND character_id=$c AND owned>0
            """;
        if (cmd.ExecuteNonQuery()!=1) return -4;
        if (!make)
        {
            cmd.CommandText="""
                INSERT INTO wedding_capsule(couple_id,character_id,pending) VALUES($id,$other,1)
                ON CONFLICT(couple_id,character_id) DO UPDATE SET pending=pending+1
                WHERE pending<2147483647
                """;
            cmd.Parameters.AddWithValue("$other",partner);
            if (cmd.ExecuteNonQuery()!=1) return -5;
        }
        tx.Commit();
        return 0;
    }

    public static bool ClaimCapsule(SqliteConnection db, SqliteTransaction tx, long coupleId, long characterId, string day)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$c",characterId);
        cmd.Parameters.AddWithValue("$id",coupleId);
        cmd.CommandText="""
            UPDATE wedding_capsule SET pending=pending-1
            WHERE character_id=$c AND couple_id=$id AND pending>0
            AND EXISTS (SELECT 1 FROM wedding_couple WHERE state=4 AND couple_id=$id AND $c IN(first_character,second_character))
            """;
        if (cmd.ExecuteNonQuery()!=1) return false;
        cmd.CommandText="""
            INSERT INTO wedding_capsule_daily(character_id,day,taken) VALUES($c,$day,1)
            ON CONFLICT(character_id) DO UPDATE SET day=$day,taken=CASE WHEN day=$day THEN taken+1 ELSE 1 END
            WHERE day<$day OR (day=$day AND taken<10)
            """;
        cmd.Parameters.AddWithValue("$day",day);
        return cmd.ExecuteNonQuery()==1;
    }
}

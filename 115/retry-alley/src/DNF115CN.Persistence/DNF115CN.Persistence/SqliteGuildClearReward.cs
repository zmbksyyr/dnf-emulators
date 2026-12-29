#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteWindowActivityStore
{
    internal static void MigrateGuildClearCoins(SqliteConnection db, SqliteTransaction tx, bool create)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        if (create)
        {
            q.CommandText = """
                CREATE TABLE guild_clear_coin_receipt(
                    character_id INTEGER NOT NULL,
                    run_id TEXT NOT NULL,
                    dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0),
                    guild_id INTEGER,
                    guild_experience INTEGER NOT NULL CHECK(guild_experience>=0),
                    level_ordinal INTEGER NOT NULL CHECK(level_ordinal>=0),
                    held_before INTEGER NOT NULL CHECK(held_before>=0),
                    holding_cap INTEGER NOT NULL CHECK(holding_cap>=0),
                    awarded INTEGER NOT NULL CHECK(awarded IN(0,1)),
                    outcome TEXT NOT NULL CHECK(outcome IN('ineligible','no-guild','capped','inventory-full','rewarded')),
                    PRIMARY KEY(character_id,run_id),
                    FOREIGN KEY(character_id,run_id) REFERENCES character_dungeon_run(character_id,run_id) ON DELETE CASCADE,
                    CHECK((outcome='rewarded' AND guild_id>0 AND level_ordinal>0 AND holding_cap>held_before AND awarded=1)
                        OR (outcome<>'rewarded' AND awarded=0)));
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText = "SELECT character_id,run_id,dungeon_id,guild_id,guild_experience,level_ordinal,held_before,holding_cap,awarded,outcome FROM guild_clear_coin_receipt LIMIT 0";
        using var row = q.ExecuteReader();
        if (row.FieldCount != 10) throw new InvalidDataException("Invalid guild clear coin schema");
    }

    public sealed partial class Session
    {
        // The existing character_dungeon_run transaction owns the decision and both awards.
        // This is not a second clear API; require the exact eligible coin decision for that run.
        public bool SettleDaleSupply(long account, string run, uint dungeon, Func<bool,bool?> deliver)
        {
            if (dungeon != 400002079u || account != Account() || !Guid.TryParseExact(run,"N",out _)) return false;
            long? guild;
            using (var q=Query("""
                SELECT r.guild_id FROM guild_clear_coin_receipt r
                JOIN character_dungeon_run d USING(character_id,run_id,dungeon_id)
                WHERE r.character_id=$c AND r.run_id=$p0 AND r.dungeon_id=$p1 AND r.outcome<>'ineligible'
                  AND NOT EXISTS(SELECT 1 FROM guild_dale_supply s WHERE s.character_id=$c AND s.run_id=$p0)
                """,run,dungeon))
            using (var row=q.ExecuteReader())
            {
                if (!row.Read()) return false;
                guild=row.IsDBNull(0)?null:row.GetInt64(0);
            }
            bool? awarded=deliver(guild.HasValue);
            if (awarded==false) return false;
            int tickets=awarded.HasValue?350:0, honor=awarded.HasValue && guild.HasValue?60:0;
            string reason=!awarded.HasValue?"inventory-full":guild.HasValue?"guild-victory":"dale";
            return Change("""
                INSERT INTO guild_dale_supply(character_id,run_id,dungeon_id,guild_id,tickets,honor,outcome)
                VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5)
                """,run,dungeon,(object?)guild??DBNull.Value,tickets,honor,reason)==1;
        }

        // [SERVER_POLICY] A qualifying ordinary clear awards one current-baseline guild
        // coin. The holding cap is 100 times the PVF level-row ordinal. Membership and
        // capacity are checked at settlement. A full bag or cap consumes this run's
        // decision without a deferred award. The run, audit and inventory share one tx.
        public bool SettleGuildClearCoin(long account, string run, uint dungeon, bool eligible,
            Func<long,int> levelForExperience, EndkeeperOmenDelivery deliver)
        {
            if (account != Account() || !Guid.TryParseExact(run,"N",out _) || dungeon == 0)
                throw new ArgumentException("Invalid guild clear identity");
            using (var receipt = Query("SELECT 1 FROM character_dungeon_run WHERE character_id=$c AND run_id=$p0 AND dungeon_id=$p1",run,dungeon))
                if (receipt.ExecuteScalar() == null) return false;
            long? guild = null;
            long experience = 0;
            using (var member = Query("SELECT m.guild_id,h.experience FROM guild_member m JOIN guild_hall h USING(guild_id) JOIN guild g USING(guild_id) WHERE m.character_id=$c"))
            using (var row = member.ExecuteReader())
                if (row.Read()) { guild = row.GetInt64(0); experience = row.GetInt64(1); }
            int level = guild.HasValue ? levelForExperience(experience) : 0;
            if (guild.HasValue && level <= 0) throw new InvalidDataException("Missing current PVF guild level");
            long cap = checked((long)level * 100);
            long held = 0;
            foreach (var item in Inventory().Where(x => x.Item == 490011648u))
            {
                if (item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
                    throw new InvalidDataException("Invalid guild coin inventory state");
                uint quantity = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
                if (quantity == 0 || quantity > int.MaxValue) throw new InvalidDataException("Invalid guild coin quantity");
                held = checked(held + quantity);
            }
            string outcome = !eligible ? "ineligible" : !guild.HasValue ? "no-guild" : held >= cap ? "capped" : "rewarded";
            int awarded = 0;
            if (outcome == "rewarded")
            {
                bool? granted = deliver(this,"guild-clear:" + run,490011648u);
                if (granted == false) return false;
                if (granted == null) outcome = "inventory-full";
                else awarded = 1;
            }
            return Change("""
                INSERT INTO guild_clear_coin_receipt(character_id,run_id,dungeon_id,guild_id,guild_experience,level_ordinal,held_before,holding_cap,awarded,outcome)
                VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8)
                """,run,dungeon,(object?)guild ?? DBNull.Value,experience,level,held,cap,awarded,outcome) == 1;
        }
    }
}

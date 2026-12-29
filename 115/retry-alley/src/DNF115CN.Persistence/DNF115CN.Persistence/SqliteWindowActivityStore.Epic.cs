#nullable enable
using System;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record EpicRouletteReceipt(string RequestKey,int RewardIndex,int Kind,uint Object,uint Quantity,int BuffCharges,string Message);

public sealed partial class SqliteWindowActivityStore
{
    public bool CreditEpicClear(SqliteConnection db,SqliteTransaction tx,long character,string run,uint dungeon,string day,long now)
        =>new Session(db,tx,character).EpicClear(run,dungeon,day,now);

    internal static void MigrateEpic(SqliteConnection db,SqliteTransaction tx,bool create)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        if(create)
        {
            q.CommandText="""
                CREATE TABLE IF NOT EXISTS local_epic_login(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    day_key TEXT NOT NULL CHECK(length(day_key)=10),created_at INTEGER NOT NULL,
                    PRIMARY KEY(character_id,day_key));
                CREATE TABLE IF NOT EXISTS local_epic_clear(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    clear_key TEXT NOT NULL CHECK(length(clear_key) BETWEEN 1 AND 200),
                    dungeon INTEGER NOT NULL CHECK(dungeon>0),day_key TEXT NOT NULL CHECK(length(day_key)=10),
                    created_at INTEGER NOT NULL,PRIMARY KEY(character_id,clear_key));
                CREATE TABLE IF NOT EXISTS local_epic_mission_award(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    mission INTEGER NOT NULL CHECK(mission BETWEEN 0 AND 3),scope TEXT NOT NULL,
                    item INTEGER NOT NULL CHECK(item>0),quantity INTEGER NOT NULL CHECK(quantity>0),
                    created_at INTEGER NOT NULL,PRIMARY KEY(character_id,mission,scope));
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText="""
            SELECT (SELECT COUNT(*) FROM pragma_table_info('local_epic_login'))=3
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_clear'))=5
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_mission_award'))=6;
            """;
        if(Convert.ToInt64(q.ExecuteScalar())!=1)throw new InvalidDataException("Incomplete V115 epic mission schema");
    }
    internal static void MigrateEpicRoulette(SqliteConnection db,SqliteTransaction tx,bool create)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        if(create)
        {
            q.CommandText="""
                CREATE TABLE IF NOT EXISTS local_epic_roulette_receipt(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    request_key TEXT NOT NULL CHECK(length(request_key) BETWEEN 1 AND 128),
                    reward_index INTEGER NOT NULL CHECK(reward_index>=0),kind INTEGER NOT NULL CHECK(kind IN (0,1)),
                    object_id INTEGER NOT NULL CHECK(object_id>0 OR kind=1),quantity INTEGER NOT NULL CHECK(quantity>0),
                    buff_charges INTEGER NOT NULL CHECK(buff_charges>=0),message TEXT NOT NULL,created_at INTEGER NOT NULL,
                    PRIMARY KEY(character_id,request_key));
                CREATE TABLE IF NOT EXISTS local_epic_roulette_buff(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    buff_index INTEGER NOT NULL CHECK(buff_index BETWEEN 0 AND 5),charges INTEGER NOT NULL CHECK(charges>0),
                    PRIMARY KEY(character_id,buff_index));
                CREATE TABLE IF NOT EXISTS local_epic_bonus_clear(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    clear_key TEXT NOT NULL CHECK(length(clear_key) BETWEEN 1 AND 200),day_key TEXT NOT NULL CHECK(length(day_key)=10),
                    created_at INTEGER NOT NULL,PRIMARY KEY(character_id,clear_key));
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText="""
            SELECT (SELECT COUNT(*) FROM pragma_table_info('local_epic_roulette_receipt'))=9
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_roulette_buff'))=3
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_bonus_clear'))=4;
            """;
        if(Convert.ToInt64(q.ExecuteScalar())!=1)throw new InvalidDataException("Incomplete V116 epic roulette schema");
    }
    public sealed partial class Session
    {
        private static void EpicDay(string day)
        {
            if(!DateOnly.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                throw new InvalidDataException("Invalid epic server day");
        }
        public bool EpicLogin(string day,long now)
        {
            EpicDay(day);
            return Change("INSERT OR IGNORE INTO local_epic_login VALUES($c,$p0,$p1)",day,now)==1;
        }
        public bool EpicClear(string key,uint dungeon,string day,long now)
        {
            EpicDay(day);
            if(string.IsNullOrWhiteSpace(key) || key.Length>200 || dungeon==0)throw new InvalidDataException("Invalid epic committed clear");
            if(Count("SELECT COUNT(*) FROM character_dungeon_run WHERE character_id=$c AND run_id=$p0 AND dungeon_id=$p1",key,(long)dungeon)!=1)
                throw new InvalidDataException("Epic progress requires committed matching settlement");
            if(Change("INSERT OR IGNORE INTO local_epic_clear VALUES($c,$p0,$p1,$p2,$p3)",key,(long)dungeon,day,now)!=1)return false;
            int buff=ConsumeRouletteBuff();
            if(buff>=0 && Change("INSERT OR IGNORE INTO local_epic_bonus_clear VALUES($c,$p0,$p1,$p2)",key,day,now)!=1)
                throw new InvalidDataException("Failed to project roulette bonus");
            return true;
        }
        public int EpicLoginDays(string? day)
        {
            return day==null ? Count("SELECT COUNT(*) FROM local_epic_login WHERE character_id=$c")
                : Count("SELECT COUNT(*) FROM local_epic_login WHERE character_id=$c AND day_key=$p0",day);
        }
        public int EpicClears(uint[] dungeons,string? day)
        {
            if(dungeons.Length==0)throw new InvalidDataException("Missing epic dungeons");
            var parameters=new object[dungeons.Length+(day==null?0:1)];
            var names=new string[dungeons.Length];
            for(int i=0;i<dungeons.Length;i++){parameters[i]=(long)dungeons[i];names[i]="$p"+i;}
            string dayClause="";
            if(day!=null){EpicDay(day);parameters[^1]=day;dayClause=" AND day_key=$p"+dungeons.Length;}
            return Count("SELECT COUNT(*) FROM local_epic_clear WHERE character_id=$c AND dungeon IN("+string.Join(",",names)+")"+dayClause,parameters);
        }
        public int EpicCommittedClears(string? day)
        {
            // Facts are projected in the successful SettleDungeon transaction only.
            if(day==null)return Count("SELECT COUNT(*) FROM local_epic_clear WHERE character_id=$c");
            EpicDay(day);
            return Count("SELECT COUNT(*) FROM local_epic_clear WHERE character_id=$c AND day_key=$p0",day);
        }
        public int EpicBonusClears(string? day)
        {
            if(day==null)return Count("SELECT COUNT(*) FROM local_epic_bonus_clear WHERE character_id=$c");
            EpicDay(day);
            return Count("SELECT COUNT(*) FROM local_epic_bonus_clear WHERE character_id=$c AND day_key=$p0",day);
        }
        public EpicRouletteReceipt? RouletteReceipt(string requestKey)
        {
            if(string.IsNullOrWhiteSpace(requestKey) || requestKey.Length>128)throw new InvalidDataException("Invalid roulette request key");
            using var q=Query("SELECT reward_index,kind,object_id,quantity,buff_charges,message FROM local_epic_roulette_receipt WHERE character_id=$c AND request_key=$p0",requestKey);
            using var r=q.ExecuteReader();
            return !r.Read()?null:new EpicRouletteReceipt(requestKey,r.GetInt32(0),r.GetInt32(1),checked((uint)r.GetInt64(2)),checked((uint)r.GetInt64(3)),r.GetInt32(4),r.GetString(5));
        }
        public bool AddRouletteBuff(uint index,uint charges)
        {
            if(index>5 || charges==0 || charges>int.MaxValue)throw new InvalidDataException("Invalid roulette buff");
            return Change("INSERT INTO local_epic_roulette_buff VALUES($c,$p0,$p1) ON CONFLICT(character_id,buff_index) DO UPDATE SET charges=charges+excluded.charges",(long)index,(long)charges)==1;
        }
        private int ConsumeRouletteBuff()
        {
            int index;long charges;
            using(var q=Query("SELECT buff_index,charges FROM local_epic_roulette_buff WHERE character_id=$c AND charges>0 ORDER BY buff_index LIMIT 1"))
            using(var r=q.ExecuteReader())
            {
                if(!r.Read())return -1;
                index=r.GetInt32(0);charges=r.GetInt64(1);
            }
            var changed=charges==1 ? Change("DELETE FROM local_epic_roulette_buff WHERE character_id=$c AND buff_index=$p0",index) : Change("UPDATE local_epic_roulette_buff SET charges=charges-1 WHERE character_id=$c AND buff_index=$p0 AND charges=$p1",index,charges);
            return changed==1?index:-1;
        }
        public bool RecordRoulette(string requestKey,int rewardIndex,int kind,uint obj,uint quantity,int buffCharges,string message,long now)
        {
            if(string.IsNullOrWhiteSpace(requestKey) || requestKey.Length>128 || rewardIndex<0 || kind is not(0 or 1) || quantity==0 || buffCharges<0 || string.IsNullOrWhiteSpace(message))
                throw new InvalidDataException("Invalid roulette receipt");
            return Change("INSERT OR IGNORE INTO local_epic_roulette_receipt VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",requestKey,rewardIndex,kind,(long)obj,(long)quantity,buffCharges,message,now)==1;
        }
        public int RouletteBuffCharges()
            =>Count("SELECT COALESCE(SUM(charges),0) FROM local_epic_roulette_buff WHERE character_id=$c");
        public bool EpicMissionClaimed(int mission,string scope)
        {
            return Count("SELECT COUNT(*) FROM local_epic_mission_award WHERE character_id=$c AND mission=$p0 AND scope=$p1",mission,scope)!=0;
        }
        public bool EpicMissionAward(int mission,string scope,uint item,uint quantity,long now)
        {
            return Change("INSERT OR IGNORE INTO local_epic_mission_award VALUES($c,$p0,$p1,$p2,$p3,$p4)",mission,scope,(long)item,(long)quantity,now)==1;
        }
    }
}


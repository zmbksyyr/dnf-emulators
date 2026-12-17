using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

internal static partial class Program
{
    // Deliberately independent of the store's SQL rewriting and projection helpers.
    private sealed class NativeProbe(string path)
    {
        private readonly string _connection=new SqliteConnectionStringBuilder
        {
            DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true,DefaultTimeout=5
        }.ToString();

        private long Scalar(string sql,params object[] values)
        {
            using var db=new SqliteConnection(_connection);
            db.Open();
            using var command=db.CreateCommand();
            command.CommandText=sql;
            for(int i=0;i<values.Length;i++)command.Parameters.AddWithValue($"@p{i}",values[i]);
            return command.ExecuteScalar() is long value?value:throw new Failure("missing native row");
        }

        private void Exec(string sql,params object[] values)
        {
            using var db=new SqliteConnection(_connection);
            db.Open();
            using var command=db.CreateCommand();
            command.CommandText=sql;
            for(int i=0;i<values.Length;i++)command.Parameters.AddWithValue($"@p{i}",values[i]);
            command.ExecuteNonQuery();
        }

        public void CheckBackup(string output)
        {
            using var writer=new SqliteConnection(_connection);
            writer.Open();
            using var cmd=writer.CreateCommand();
            cmd.CommandText="PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE probe(value INTEGER); INSERT INTO probe VALUES(42);";
            cmd.ExecuteNonQuery();
            Check(new FileInfo(path+"-wal").Length>0,"probe did not leave a WAL");
            using var tx=writer.BeginTransaction();
            cmd.Transaction=tx;
            cmd.CommandText="UPDATE probe SET value=43";
            cmd.ExecuteNonQuery();
            NativeSaveConversion.CopyPlayers(path,output);
            tx.Rollback();
            var target=Path.Combine(output,"players.sqlite3");
            Check(Directory.GetFiles(output).SequenceEqual([target]),"unexpected file beside snapshot");
            Check(new NativeProbe(target).Scalar("SELECT value FROM probe")==42,"backup missed committed WAL or read uncommitted rows");
            bool rejected=false;
            try{NativeSaveConversion.CopyPlayers(path,output);}catch(IOException){rejected=true;}
            Check(rejected,"existing snapshot overwritten");
        }

        public void CheckOfflineBeforeLogin()
        {
            Check(Scalar("""
                SELECT count(*) FROM s9a1_local_entry_accounts WHERE account='local'
                    AND epoch>0 AND owner IS NULL AND selected_id IS NULL AND phase=5
                """)==1,"imported account not eligible for offline GM before first login");
        }

        public void CheckEmpty(string baseline)
        {
            Check(Scalar("PRAGMA user_version")==2,"new save has an unexpected native version");
            Check(Scalar("""
                ATTACH DATABASE @p0 AS original;
                WITH expected AS (
                    SELECT name FROM original.sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*' AND name NOT GLOB 's9a1_*'
                ), actual AS (
                    SELECT name FROM main.sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*' AND name NOT GLOB 's9a1_*'
                )
                SELECT (SELECT count(*) FROM expected)=121 AND (SELECT count(*) FROM actual)=121
                    AND NOT EXISTS(SELECT * FROM expected EXCEPT SELECT * FROM actual)
                """,baseline)==1,"new save does not have all 121 native tables");
            Check(Scalar("""
                SELECT (SELECT count(*) FROM account)=1 AND NOT EXISTS(SELECT 1 FROM character)
                    AND NOT EXISTS(SELECT 1 FROM s9a1_roster) AND NOT EXISTS(SELECT 1 FROM s9a1_pending)
                    AND EXISTS(SELECT 1 FROM s9a1_accounts m JOIN account a ON a.id=m.native_id
                        JOIN s9a1_local_entry_accounts l ON l.account=m.local_key
                        JOIN native_cash_wallet w ON w.account_id=m.native_id WHERE m.local_key='local' AND l.cera=w.cash)
                    AND NOT EXISTS(SELECT 1 FROM pragma_foreign_key_check)
                """)==1,"new local account or extension mappings invalid");
        }

        public void CheckMigrated(LocalAccountSnapshot owner,LocalAssetsSnapshot assets)
        {
            Check(Scalar("""
                SELECT count(*) FROM s9a1_accounts m JOIN account a ON a.id=m.native_id
                    JOIN character c ON c.account_id=a.id JOIN s9a1_roster r ON c.id=r.native_id AND c.creation_id=r.creation_id
                    JOIN native_cash_wallet w ON w.account_id=a.id JOIN native_inventory i ON i.character_id=c.id
                WHERE m.local_key=@p0 AND r.local_id=@p1 AND c.name=@p2 AND i.gold=@p3 AND w.cash=@p4
                    AND (SELECT count(*) FROM account)=2 AND (SELECT count(*) FROM character)=2
                    AND NOT EXISTS(SELECT 1 FROM s9a1_pending)
                """,owner.Account,assets.CharacterId,owner.Selected!.Name,assets.Gold,assets.Cera)==1,
                "legacy account, character or wallet not projected exactly once");
        }

        public (ushort Id,ushort Slot) Seed()
        {
            Check(Scalar("SELECT count(*) FROM account")==1&&Scalar("SELECT count(*) FROM account WHERE name='testing2'")==0,
                "expected an offline single-account sample");
            Exec("""
                INSERT INTO native_item_origin(character_id,list,slot,template,instance,source_box,no_disjoint,no_cargo)
                SELECT i.character_id,i.list,i.slot,i.template,'fixture_origin',1729,0,0
                FROM native_item i JOIN native_inventory w USING(character_id)
                JOIN native_storage s USING(character_id)
                LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id AND d.list=i.list AND d.slot=i.slot
                WHERE i.list=0 AND i.slot BETWEEN 65 AND 362 AND i.data BETWEEN 5 AND 99999
                  AND w.gold BETWEEN 101 AND 1999999999 AND s.capacity>1 AND d.expires_at IS NULL
                  AND NOT EXISTS(SELECT 1 FROM native_item_origin o WHERE o.character_id=i.character_id AND o.list=i.list AND o.slot=i.slot)
                  AND NOT EXISTS(SELECT 1 FROM native_item j WHERE j.character_id=i.character_id AND j.list=2 AND j.template=i.template)
                ORDER BY i.character_id,i.slot LIMIT 1
                """);
            ushort id=checked((ushort)Scalar("SELECT character_id FROM native_item_origin WHERE instance='fixture_origin'"));
            ushort slot=checked((ushort)Scalar("SELECT slot FROM native_item_origin WHERE instance='fixture_origin'"));
            Exec("""
                BEGIN IMMEDIATE;
                INSERT INTO native_character_doc(character_id,domain,payload) VALUES(@p0,'fixture_unknown_v1','{"flag":1729}');
                UPDATE native_cash_points SET event_points=1729;
                UPDATE native_quests SET state_json=json_set(state_json,'$.FixtureExtension',1729) WHERE character_id=@p0;
                COMMIT;
                """,id);
            return (id,slot);
        }

        public void CheckOwner(LocalAccountSnapshot account,LocalAssetsSnapshot assets)
        {
            var hero=account.Selected!;
            Check(account.Cera==assets.Cera&&account.AccountCargoGold==assets.AccountCargoGold,"owner wallets disagree");
            Check(Scalar("""
                SELECT count(*) FROM character c JOIN native_inventory i ON i.character_id=c.id
                JOIN native_position p ON p.character_id=c.id JOIN native_progress v ON v.character_id=c.id
                JOIN native_cash_wallet w ON w.account_id=c.account_id JOIN native_cash_points m ON m.account_id=c.account_id
                JOIN native_account_vault a ON a.account_id=c.account_id JOIN native_storage s ON s.character_id=c.id
                WHERE c.id=@p0 AND c.name=@p1 AND c.job=@p2 AND v.level=@p3 AND p.town_id=@p4 AND p.area_id=@p5
                    AND p.x=@p6 AND p.y=@p7 AND p.direction=@p8 AND i.gold=@p9 AND w.cash=@p10 AND m.points=@p11
                    AND a.money=@p12 AND a.capacity=@p13 AND s.capacity=@p14
                """,hero.Id,hero.Name,hero.Job,hero.Level,hero.Town,hero.Area,hero.X,hero.Y,hero.Direction,
                assets.Gold,assets.Cera,assets.Mileage,assets.AccountCargoGold,assets.AccountCargoCapacity,assets.PersonalCargoCapacity)==1,
                "native position, progression, capacities or balances differ from owner");
        }

        public void CheckStack(ushort id,LocalItemAsset source,ushort cargo,uint carried,uint stored)
        {
            Check(Scalar("SELECT data FROM native_item WHERE character_id=@p0 AND list=0 AND slot=@p1 AND template=@p2",
                id,source.Slot,source.Template.TemplateId)==carried,"native bag quantity differs");
            if(stored==0)
                Check(Scalar("SELECT count(*) FROM native_item WHERE character_id=@p0 AND list=2 AND slot=@p1",id,cargo)==0,
                    "native cargo retained an empty stack");
            else
                Check(Scalar("SELECT data FROM native_item WHERE character_id=@p0 AND list=2 AND slot=@p1 AND template=@p2",
                    id,cargo,source.Template.TemplateId)==stored,"native personal cargo quantity differs");
            CheckOrigin(id,0,source.Slot,carried);
        }

        public void CheckOrigin(ushort id,byte space,ushort slot,uint count)
            =>Check(Scalar("""
                SELECT count(*) FROM native_item_origin o JOIN native_item i USING(character_id,list,slot,template)
                WHERE o.character_id=@p0 AND o.list=@p1 AND o.slot=@p2 AND i.data=@p3
                    AND o.instance='fixture_origin' AND o.source_box=1729
                """,id,space,slot,count)==1,"opaque origin did not follow its stack");

        public void CheckPreserved(ushort id,string baseline)
        {
            Check(Scalar("""
                ATTACH DATABASE @p1 AS original;
                SELECT NOT EXISTS(SELECT * FROM original.account EXCEPT SELECT * FROM main.account)
                    AND EXISTS(SELECT 1 FROM native_character_doc WHERE character_id=@p0 AND domain='fixture_unknown_v1'
                        AND payload='{"flag":1729}')
                    AND EXISTS(SELECT 1 FROM native_cash_points WHERE account_id=(SELECT id FROM original.account) AND event_points=1729)
                    AND EXISTS(SELECT 1 FROM native_quests WHERE character_id=@p0 AND json_extract(state_json,'$.FixtureExtension')=1729)
                    AND NOT EXISTS(SELECT * FROM original.native_item WHERE character_id<>@p0 EXCEPT SELECT * FROM main.native_item);
                """,id,baseline)==1,"credentials, opaque native fields or another character's items changed");
            Check(Scalar("""
                SELECT NOT EXISTS(SELECT 1 FROM pragma_foreign_key_check)
                    AND (SELECT group_concat(integrity_check) FROM pragma_integrity_check)='ok'
                """)==1,"SQLite integrity or foreign key check failed");
        }

        public void FailCashWrites()=>Exec("""
            CREATE TRIGGER fixture_fail_insert BEFORE INSERT ON native_cash_wallet
                BEGIN SELECT RAISE(ABORT,'fixture'); END;
            CREATE TRIGGER fixture_fail_update BEFORE UPDATE OF cash ON native_cash_wallet
                BEGIN SELECT RAISE(ABORT,'fixture'); END;
            """);

        public void AllowCashWrites()=>Exec("DROP TRIGGER fixture_fail_insert; DROP TRIGGER fixture_fail_update;");

        public void CheckPending(bool expected)=>Check((Scalar("SELECT count(*) FROM s9a1_pending")>0)==expected,
            "external change markers inconsistent");

        public void EditCash(long owner,long amount)
            =>Exec("UPDATE native_cash_wallet SET cash=@p1 WHERE account_id=@p0",owner,amount);

        public void NativeEdits(ushort id,LocalItemAsset bag,ushort cargo)=>Exec("""
            BEGIN IMMEDIATE;
            UPDATE native_position SET x=x-1,updated_utc=datetime('now') WHERE character_id=@p0;
            UPDATE native_inventory SET gold=gold-1,revision=revision+1,updated_utc=datetime('now') WHERE character_id=@p0;
            UPDATE native_item SET data=data-1 WHERE character_id=@p0 AND list=0 AND slot=@p1 AND template=@p3;
            UPDATE native_item SET data=data+1 WHERE character_id=@p0 AND list=2 AND slot=@p2 AND template=@p3;
            UPDATE native_cash_wallet SET cash=cash-1 WHERE account_id=(SELECT account_id FROM character WHERE id=@p0);
            UPDATE native_cash_points SET points=points+1 WHERE account_id=(SELECT account_id FROM character WHERE id=@p0);
            UPDATE native_account_vault SET money=money+1,revision=revision+1,updated_utc=datetime('now')
                WHERE account_id=(SELECT account_id FROM character WHERE id=@p0);
            COMMIT;
            """,id,bag.Slot,cargo,bag.Template.TemplateId);

        public long CheckSecondAccount(ushort originalId,ushort newId,long cash)
        {
            Check(Scalar("SELECT count(*) FROM account")==2,"additional native account missing or duplicated");
            return Scalar("""
                SELECT a.id FROM account a JOIN character c ON c.account_id=a.id
                    JOIN native_cash_wallet w ON w.account_id=a.id
                    JOIN s9a1_accounts m ON m.native_id=a.id AND m.local_key='testing2'
                    JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id AND r.local_id=@p2
                WHERE c.name='ProbeTwo' AND w.cash=@p1 AND a.id<>(SELECT account_id FROM character WHERE id=@p0)
                    AND (SELECT count(*) FROM character WHERE account_id=a.id)=1
                """,originalId,cash,newId);
        }
    }
}

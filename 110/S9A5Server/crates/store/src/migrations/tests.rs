use super::*;

#[test]
fn empty_database_uses_registered_scripts_and_reopens_without_seeding() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    let tx = db.transaction()?;
    assert!(apply(&tx)?);
    assert_eq!(
        (application_id(&tx)?, version(&tx)?),
        (APPLICATION_ID, VERSION)
    );
    assert_eq!(
        tx.query_row("SELECT count(*) FROM accounts", [], |r| r.get::<_, i32>(0))?,
        0
    );
    tx.execute_batch("INSERT INTO accounts VALUES(17)")?;
    tx.commit()?;

    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    assert_eq!(
        tx.query_row("SELECT id FROM accounts", [], |r| r.get::<_, i32>(0))?,
        17
    );
    assert!(
        tx.prepare("PRAGMA foreign_key_check")?
            .query([])?
            .next()?
            .is_none()
    );
    tx.commit()?;
    Ok(())
}

#[test]
fn shortcut_stacks_upgrade_preserves_items_and_can_retry() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    db.execute_batch(MIGRATIONS[0])?;
    db.execute_batch(
        "INSERT INTO accounts VALUES(17);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold,next_item_id) VALUES(5,3,100,10);
         INSERT INTO character_items VALUES(5,4,7,1106,1,10,5,'null',NULL,0,NULL),
                                           (5,5,9,1112,3,0,65,'{}',NULL,1,100);",
    )?;
    let stack = "UPDATE character_items SET quantity=2 WHERE container=10";
    assert!(db.execute(stack, []).is_err());
    {
        let tx = db.transaction()?;
        // 复制成功后让最终校验失败，整笔回退到原版。
        tx.execute_batch("DROP TABLE solo_runs")?;
        assert!(apply(&tx).is_err());
        assert_eq!(version(&tx)?, VERSION);
    }
    assert_eq!(version(&db)?, 1);
    assert!(db.execute(stack, []).is_err());
    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    assert_eq!(tx.execute(stack, [])?, 1);
    assert!(
        tx.execute("UPDATE character_items SET slot=6 WHERE container=10", [])
            .is_err()
    );
    tx.commit()?;

    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    let count: i32 = tx.query_row(
        "SELECT count(*) FROM character_items i JOIN character_assets a USING(character_id)
         WHERE a.character_id=5 AND revision=3 AND gold=100 AND next_item_id=10 AND
           ((origin_character=4 AND id=7 AND template=1106 AND quantity=2 AND container=10 AND slot=5)
            OR (id=9 AND template=1112 AND quantity=3 AND container=0 AND slot=65 AND
                metadata='{}' AND sort_locked=1 AND trade_lock_until=100))",
        [],
        |r| r.get(0),
    )?;
    assert_eq!(count, 2);
    assert!(
        tx.prepare("PRAGMA foreign_key_check")?
            .query([])?
            .next()?
            .is_none()
    );
    Ok(())
}

#[test]
fn system_mail_upgrade_from_v2_rolls_back_and_preserves_recipients() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..2] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold) VALUES(5,3,100);",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX system_mail_inbox ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 2);
    assert!(db.prepare("SELECT * FROM system_mail").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        assert_eq!(version(&tx)?, VERSION);
        assert_eq!(
            tx.query_row("SELECT count(*) FROM system_mail", [], |r| r
                .get::<_, i32>(0))?,
            0
        );
        let stored = tx.query_row(
            "SELECT account,slot,a.revision,gold FROM characters c
             JOIN character_assets a ON a.character_id=c.id WHERE c.id=5",
            [],
            |r| {
                Ok((
                    r.get::<_, u16>(0)?,
                    r.get::<_, u16>(1)?,
                    r.get::<_, i64>(2)?,
                    r.get::<_, i64>(3)?,
                ))
            },
        )?;
        assert_eq!(stored, (17, 0, 3, 100));
        assert!(
            tx.execute(
                "INSERT INTO system_mail VALUES(9,'origin',1,1,100,'pending')",
                [],
            )
            .is_err()
        );
        assert!(
            tx.prepare("PRAGMA foreign_key_check")?
                .query([])?
                .next()?
                .is_none()
        );
        tx.commit()?;
    }
    db.execute_batch("ALTER TABLE system_mail DROP COLUMN quantity")?;
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn character_contacts_upgrade_from_v3_preserves_mail_and_cascades_deletion() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..3] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold) VALUES(5,3,100);
         INSERT INTO system_mail VALUES(5,'origin',1,2,100,'pending');",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX character_blocks_target ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 3);
    assert!(db.prepare("SELECT * FROM character_friends").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        assert_eq!(version(&tx)?, VERSION);
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM characters c
             JOIN character_assets a ON a.character_id=c.id JOIN system_mail m ON m.character_id=c.id
             WHERE c.id=5 AND c.account=17 AND c.slot=0 AND a.revision=3 AND a.gold=100
               AND m.source='origin' AND m.quantity=2 AND m.state='pending')
             AND NOT EXISTS(SELECT 1 FROM character_friends)
             AND NOT EXISTS(SELECT 1 FROM character_blocks)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    db.execute_batch(
        "INSERT INTO character_friends(owner,target) VALUES(5,6),(6,5);
         INSERT INTO character_blocks VALUES(5,6),(6,5);
         DELETE FROM characters WHERE id=6;",
    )?;
    let remaining: i64 = db.query_row(
        "SELECT (SELECT count(*) FROM character_friends)+(SELECT count(*) FROM character_blocks)",
        [],
        |row| row.get(0),
    )?;
    assert_eq!(remaining, 0);
    assert!(db.execute("INSERT INTO character_blocks VALUES(5,6)", []).is_err());
    db.execute_batch("ALTER TABLE character_friends RENAME COLUMN target TO missing")?;
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn exchange_upgrade_from_v4_preserves_contacts_items_and_mail() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..4] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold,next_item_id) VALUES(5,3,100,8);
         INSERT INTO character_items VALUES(5,5,7,901,2,0,120,'null',NULL,0,NULL);
         INSERT INTO system_mail VALUES(5,'origin',1,2,100,'pending');
         INSERT INTO character_friends(owner,target) VALUES(5,6);
         INSERT INTO character_blocks VALUES(6,5);",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("DROP TABLE character_blocks")?;
        assert!(apply(&tx).is_err());
        assert_eq!(version(&tx)?, VERSION);
    }
    assert_eq!(version(&db)?, 4);
    assert!(db.prepare("SELECT * FROM player_trade_receipts").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        assert_eq!(version(&tx)?, VERSION);
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM character_assets a JOIN character_items i USING(character_id)
             WHERE a.character_id=5 AND a.revision=3 AND a.gold=100 AND a.next_item_id=8
               AND i.origin_character=5 AND i.id=7 AND i.template=901 AND i.quantity=2 AND i.slot=120)
             AND EXISTS(SELECT 1 FROM system_mail WHERE character_id=5 AND source='origin' AND state='pending')
             AND EXISTS(SELECT 1 FROM character_friends WHERE owner=5 AND target=6 AND id=1)
             AND EXISTS(SELECT 1 FROM character_blocks WHERE owner=6 AND target=5)
             AND NOT EXISTS(SELECT 1 FROM player_trade_receipts)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    db.execute_batch("ALTER TABLE player_trade_receipts RENAME COLUMN offers TO missing")?;
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn guilds_upgrade_from_v5_preserves_receipts_and_recovers_from_failure() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..5] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold) VALUES(5,3,100);
         INSERT INTO character_blocks VALUES(5,6);
         INSERT INTO player_trade_receipts VALUES('done','[[17,{}],[23,{}]]');",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX guild_invitations_target ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 5);
    assert!(db.prepare("SELECT * FROM guilds").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        assert_eq!(version(&tx)?, VERSION);
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM characters c JOIN character_assets a ON c.id=a.character_id
                    WHERE c.id=5 AND c.account=17 AND c.slot=0 AND a.revision=3 AND a.gold=100)
             AND EXISTS(SELECT 1 FROM character_blocks WHERE owner=5 AND target=6)
             AND EXISTS(SELECT 1 FROM player_trade_receipts WHERE event='done' AND offers='[[17,{}],[23,{}]]')
             AND NOT EXISTS(SELECT 1 FROM guilds)
             AND NOT EXISTS(SELECT 1 FROM guild_members)
             AND NOT EXISTS(SELECT 1 FROM guild_invitations)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    db.execute_batch(
        "INSERT INTO guilds(name,master,revision) VALUES('One',5,1),('Two',6,1);
         INSERT INTO guild_members(character_id,guild_id) VALUES(5,1);",
    )?;
    assert!(db.execute("INSERT INTO guild_members VALUES(5,2)", []).is_err());
    assert!(db.execute("INSERT INTO guild_members VALUES(99,2)", []).is_err());
    assert!(db.prepare("PRAGMA foreign_key_check")?.query([])?.next()?.is_none());
    db.execute_batch("ALTER TABLE guild_invitations RENAME COLUMN expires_at TO missing")?;
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn rejects_unknown_and_newer_databases_without_writes() -> Result<()> {
    for (id, start) in [
        (0, 0),
        (77, 0),
        (0, 1),
        (77, VERSION),
        (APPLICATION_ID, VERSION + 1),
    ] {
        let mut db = Connection::open_in_memory()?;
        db.execute_batch("CREATE TABLE existing(value INTEGER); INSERT INTO existing VALUES(42);")?;
        db.pragma_update(None, "application_id", id)?;
        db.pragma_update(None, "user_version", start)?;
        {
            let tx = db.transaction()?;
            assert!(apply(&tx).is_err());
        }
        assert_eq!((application_id(&db)?, version(&db)?), (id, start));
        assert_eq!(
            db.query_row("SELECT value FROM existing", [], |r| r.get::<_, i32>(0))?,
            42
        );
        assert_eq!(
            db.query_row("SELECT count(*) FROM sqlite_schema", [], |r| r
                .get::<_, i32>(0))?,
            1
        );
    }
    Ok(())
}

#[test]
fn same_version_missing_column_is_rejected_without_repair() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    let tx = db.transaction()?;
    apply(&tx)?;
    tx.execute_batch("ALTER TABLE character_assets DROP COLUMN revival_coins;")?;
    tx.commit()?;
    let tx = db.transaction()?;
    assert!(apply(&tx).is_err());
    assert!(
        tx.prepare("SELECT revival_coins FROM character_assets")
            .is_err()
    );
    assert_eq!(version(&tx)?, VERSION);
    Ok(())
}

#[test]
fn baseline_and_version_roll_back_with_failed_initialization() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    {
        let tx = db.transaction()?;
        assert!(apply(&tx)?);
        assert!(
            tx.execute_batch("INSERT INTO accounts VALUES(7),(7)")
                .is_err()
        );
    }
    assert_eq!((application_id(&db)?, version(&db)?), (0, 0));
    let tx = db.transaction()?;
    assert!(apply(&tx)?);
    tx.commit()?;
    Ok(())
}

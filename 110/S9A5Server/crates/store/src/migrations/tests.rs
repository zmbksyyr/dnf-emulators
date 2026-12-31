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
fn roster_layout_upgrade_from_v12_preserves_identity_and_scopes_positions() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..12] {
        db.execute_batch(script)?;
    }
    db.execute_batch("INSERT INTO accounts VALUES(17),(23);
        INSERT INTO account_hotkeys VALUES(17,x'0102');
        INSERT INTO characters(id,account,slot,state,revision) VALUES
            (7,17,4,'{}',42),(8,17,9,'{}',0),(9,23,4,'{}',0);")?;
    db.execute_batch("CREATE INDEX character_roster_order ON characters(slot)")?;
    let tx = db.transaction()?;
    assert!(apply(&tx).is_err());
    tx.rollback()?;
    assert_eq!(version(&db)?, 12);
    assert!(db.prepare("SELECT roster_order, roster_showcase FROM characters").is_err());
    db.execute_batch("DROP INDEX character_roster_order")?;
    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    assert_eq!(version(&tx)?, VERSION);
    assert_eq!(tx.query_row("SELECT count(*) FROM characters WHERE roster_order IS NULL AND roster_showcase=0", [], |r| r.get::<_, i64>(0))?, 3);
    tx.execute("UPDATE characters SET roster_order=0,roster_showcase=3 WHERE id=7", [])?;
    assert!(tx.execute("UPDATE characters SET roster_order=0 WHERE id=8", []).is_err());
    assert!(tx.execute("UPDATE characters SET roster_showcase=3 WHERE id=8", []).is_err());
    tx.execute("UPDATE characters SET roster_order=0,roster_showcase=3 WHERE id=9", [])?;
    assert_eq!(tx.query_row("SELECT slot,state,revision FROM characters WHERE id=7", [], |r| Ok((r.get::<_, u16>(0)?, r.get::<_, String>(1)?, r.get::<_, u32>(2)?)))?, (4, "{}".into(), 42));
    tx.commit()?;
    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    assert_eq!(tx.query_row("SELECT count(*) FROM characters WHERE roster_showcase=3", [], |r| r.get::<_, i64>(0))?, 2);
    assert_eq!(tx.query_row("SELECT hotkeys FROM account_hotkeys WHERE account_id=17", [], |r| r.get::<_, Vec<u8>>(0))?, [1, 2]);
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
fn auction_orders_upgrade_from_v6_preserves_assets_and_rolls_back_on_failure() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..6] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold,next_item_id) VALUES(5,3,100,10);
         INSERT INTO character_items VALUES(5,5,9,901,3,0,120,'null',NULL,0,NULL);
         INSERT INTO system_mail VALUES(5,'mail',901,2,100,'pending');
         INSERT INTO player_trade_receipts VALUES('done','[[17,{}],[23,{}]]');
         INSERT INTO guilds(name,master,revision) VALUES('One',5,1);
         INSERT INTO guild_members VALUES(5,1);",
    )?;
    assert!(require_current(&db).is_err());
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX auction_orders_seller ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 6);
    assert!(db.prepare("SELECT * FROM auction_orders").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM characters WHERE id=5 AND account=17 AND slot=0)
             AND EXISTS(SELECT 1 FROM character_assets WHERE character_id=5 AND gold=100
                        AND revision=3 AND next_item_id=10)
             AND EXISTS(SELECT 1 FROM character_items WHERE character_id=5 AND id=9 AND quantity=3)
             AND EXISTS(SELECT 1 FROM system_mail WHERE character_id=5 AND state='pending')
             AND EXISTS(SELECT 1 FROM player_trade_receipts WHERE event='done' AND offers='[[17,{}],[23,{}]]')
             AND EXISTS(SELECT 1 FROM guild_members WHERE guild_id=1 AND character_id=5)
             AND NOT EXISTS(SELECT 1 FROM auction_orders)
             AND NOT EXISTS(SELECT 1 FROM auction_favorites)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    for invalid in [
        "'sold',NULL,0,0,0",
        "'sold',5,0,0,0",
        "'sold',6,NULL,0,0",
        "'sold',6,-1,0,0",
        "'sold',6,1,0,0",
        "'open',NULL,0,0,0",
        "'open',NULL,NULL,1,0",
        "'expired',NULL,NULL,0,1",
    ] {
        let sql =
            format!("INSERT INTO auction_orders VALUES('order',5,'{{}}','{{}}',1,1,{invalid})");
        assert!(db.execute(&sql, []).is_err());
    }
    db.execute(
        "INSERT INTO auction_orders VALUES('paid',5,'{}','{}',1,1,'sold',6,0,0,0)",
        [],
    )?;
    for change in [
        "ALTER TABLE auction_orders RENAME COLUMN sold_at TO missing",
        "DROP TABLE auction_favorites",
    ] {
        let tx = db.transaction()?;
        tx.execute_batch(change)?;
        assert!(require_current(&tx).is_err());
    }
    db.execute_batch("ALTER TABLE auction_orders RENAME COLUMN item TO missing")?;
    assert!(require_current(&db).is_err());
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn player_mail_upgrade_from_v7_preserves_system_mail_and_open_escrows() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..7] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold) VALUES(5,3,100);
         INSERT INTO character_blocks VALUES(6,5);
         INSERT INTO system_mail VALUES(5,'waiting',901,3,100,'pending'),
                                       (6,'done',901,4,101,'claimed'),
                                       (5,'late',902,1,102,'expired');
         INSERT INTO auction_orders(source,seller,offer,item,total,expires_at,state)
         VALUES('sale',5,'{}','{}',17,100,'open');",
    )?;
    assert!(require_current(&db).is_err());
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX player_mail_sender ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 7);
    assert!(db.prepare("SELECT * FROM player_mail").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM character_assets WHERE character_id=5 AND revision=3 AND gold=100)
             AND EXISTS(SELECT 1 FROM character_blocks WHERE owner=6 AND target=5)
             AND EXISTS(SELECT 1 FROM system_mail WHERE source='waiting' AND quantity=3 AND state='pending')
             AND EXISTS(SELECT 1 FROM system_mail WHERE source='done' AND state='claimed')
             AND EXISTS(SELECT 1 FROM system_mail WHERE source='late' AND state='expired')
             AND EXISTS(SELECT 1 FROM auction_orders WHERE source='sale' AND state='open' AND total=17)
             AND NOT EXISTS(SELECT 1 FROM player_mail)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    let insert = "INSERT INTO player_mail VALUES('mail',5,?,'{}','{}',100,?)";
    assert!(db.execute(insert, (5, "pending")).is_err());
    assert!(db.execute(insert, (6, "expired")).is_err());
    assert_eq!(db.execute(insert, (6, "returning"))?, 1);
    assert!(db.execute(insert, (6, "pending")).is_err());
    db.execute_batch("ALTER TABLE player_mail RENAME COLUMN item TO missing")?;
    assert!(require_current(&db).is_err());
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

#[test]
fn guild_funds_upgrade_from_v8_preserves_unsettled_mail_and_orders() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..8] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold) VALUES(5,3,100);
         INSERT INTO guilds(name,master,revision) VALUES('One',5,2);
         INSERT INTO guild_members VALUES(5,1),(6,1);
         INSERT INTO player_mail VALUES('return',5,6,'{}','{}',100,'returning');
         INSERT INTO auction_orders(source,seller,offer,item,total,expires_at,state)
         VALUES('sale',5,'{}','{}',17,100,'open');",
    )?;
    assert!(require_current(&db).is_err());
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX guild_gold_pending ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 8);
    assert!(db.prepare("SELECT * FROM guild_gold_escrow").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM guilds WHERE id=1 AND master=5 AND revision=2)
             AND (SELECT count(*) FROM guild_members WHERE guild_id=1)=2
             AND EXISTS(SELECT 1 FROM character_assets WHERE character_id=5 AND revision=3 AND gold=100)
             AND EXISTS(SELECT 1 FROM player_mail WHERE source='return' AND state='returning')
             AND EXISTS(SELECT 1 FROM auction_orders WHERE source='sale' AND state='open' AND total=17)
             AND NOT EXISTS(SELECT 1 FROM guild_gold_escrow)",
            [],
            |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    db.execute_batch("ALTER TABLE guild_gold_escrow RENAME COLUMN detached TO missing")?;
    assert!(require_current(&db).is_err());
    assert!(apply(&db.transaction()?).is_err());
    Ok(())
}

#[test]
fn mailbox_upgrade_from_v9_keeps_legacy_receipts_and_rolls_back_as_one_step() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..9] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO system_mail VALUES(5,'live',12,50,100,'pending'),(5,'old',12,50,100,'claimed');
         INSERT INTO player_mail VALUES('return',5,6,'{}','{}',100,'returning');",
    )?;
    assert!(require_current(&db).is_err());
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE INDEX mailbox_by_letter ON characters(slot)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 9);
    assert!(db.prepare("SELECT * FROM mailbox_letters").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM player_mail WHERE source='return' AND state='returning')
             AND EXISTS(SELECT 1 FROM system_mail WHERE source='live' AND quantity=50 AND state='pending')
             AND EXISTS(SELECT 1 FROM system_mail WHERE source='old' AND state='claimed')
             AND NOT EXISTS(SELECT 1 FROM mailbox_letters) AND NOT EXISTS(SELECT 1 FROM mailbox_parts)",
            [], |row| row.get(0),
        )?;
        assert!(preserved);
        tx.commit()?;
    }
    db.execute_batch("ALTER TABLE mailbox_parts RENAME COLUMN letter TO missing")?;
    assert!(require_current(&db).is_err());
    Ok(())
}

#[test]
fn collection_box_upgrade_from_schema10_preserves_legacy_assets_and_rollback() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..10] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}'),(6,23,0,'{}');
         INSERT INTO character_assets(character_id,revision,gold,next_item_id,warehouse_capacity)
         VALUES(5,4,72,2,8);
         INSERT INTO character_items(character_id,origin_character,id,template,quantity,container,slot,metadata)
         VALUES(5,5,1,901,3,0,120,'{}');
         INSERT INTO player_mail VALUES('return',5,6,'{}','{}',100,'returning');",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE TABLE collection_box_items(conflict INTEGER)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 10);
    assert!(db.prepare("SELECT * FROM collection_box_accounts").is_err());
    for _ in 0..2 {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM character_assets WHERE character_id=5 AND revision=4 AND gold=72 AND next_item_id=2)
             AND EXISTS(SELECT 1 FROM character_items WHERE character_id=5 AND id=1 AND quantity=3 AND slot=120)
             AND EXISTS(SELECT 1 FROM player_mail WHERE source='return' AND state='returning')
             AND NOT EXISTS(SELECT 1 FROM collection_box_accounts) AND NOT EXISTS(SELECT 1 FROM collection_box_items)",
            [], |row| row.get(0),
        )?;
        assert!(preserved);
        assert!(!tx.prepare("PRAGMA foreign_key_check")?.exists([])?);
        tx.commit()?;
    }
    db.execute_batch("ALTER TABLE collection_box_items RENAME COLUMN deposited_by TO missing")?;
    assert!(require_current(&db).is_err());
    Ok(())
}

#[test]
fn account_hotkeys_upgrade_from_schema11_preserves_existing_settings() -> Result<()> {
    let mut db = Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON")?;
    for script in &MIGRATIONS[..11] {
        db.execute_batch(script)?;
    }
    db.execute_batch(
        "INSERT INTO accounts VALUES(17),(23);
         INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,'{}');
         INSERT INTO account_options VALUES(17,zeroblob(510));
         INSERT INTO character_options VALUES(5,zeroblob(1024));
         INSERT INTO account_quick_chat VALUES(17,0,zeroblob(300));",
    )?;
    {
        let tx = db.transaction()?;
        tx.execute_batch("CREATE TABLE account_hotkeys(conflict INTEGER)")?;
        assert!(apply(&tx).is_err());
    }
    assert_eq!(version(&db)?, 11);
    assert!(db.prepare("SELECT * FROM account_hotkeys").is_err());
    {
        let tx = db.transaction()?;
        assert!(!apply(&tx)?);
        require_current(&tx)?;
        let preserved: bool = tx.query_row(
            "SELECT EXISTS(SELECT 1 FROM account_options WHERE account_id=17 AND length(options)=510)
             AND EXISTS(SELECT 1 FROM character_options WHERE character_id=5 AND length(options)=1024)
             AND EXISTS(SELECT 1 FROM account_quick_chat WHERE account_id=17 AND slot=0)
             AND NOT EXISTS(SELECT 1 FROM account_hotkeys)",
            [], |row| row.get(0),
        )?;
        assert!(preserved);
        assert!(tx.execute("INSERT INTO account_hotkeys VALUES(17,zeroblob(0))", []).is_err());
        assert!(tx.execute("INSERT INTO account_hotkeys VALUES(17,zeroblob(1400))", []).is_err());
        assert!(tx.execute("INSERT INTO account_hotkeys VALUES(17,'text')", []).is_err());
        assert!(tx.execute("INSERT INTO account_hotkeys VALUES(99,x'01')", []).is_err());
        tx.execute("INSERT INTO account_hotkeys VALUES(17,x'010203')", [])?;
        tx.commit()?;
    }
    let tx = db.transaction()?;
    assert!(!apply(&tx)?);
    require_current(&tx)?;
    let hotkeys: Vec<u8> = tx.query_row(
        "SELECT hotkeys FROM account_hotkeys WHERE account_id=17", [], |row| row.get(0),
    )?;
    assert_eq!(hotkeys, [1, 2, 3]);
    assert!(!tx.prepare("PRAGMA foreign_key_check")?.exists([])?);
    tx.commit()?;
    db.execute_batch("ALTER TABLE account_hotkeys RENAME COLUMN hotkeys TO missing")?;
    assert!(require_current(&db).is_err());
    Ok(())
}

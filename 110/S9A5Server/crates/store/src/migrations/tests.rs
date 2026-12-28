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

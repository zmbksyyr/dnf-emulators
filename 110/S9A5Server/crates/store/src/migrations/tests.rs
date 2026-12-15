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

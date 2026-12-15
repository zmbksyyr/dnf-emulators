use super::*;

#[test]
fn failed_starter_migration_rolls_back_and_retries_without_duplicates() -> Result<()> {
    let mut db = rusqlite::Connection::open_in_memory()?;
    db.execute_batch("PRAGMA foreign_keys=ON;")?;
    db.execute_batch(accounts::MIGRATION)?;
    let account = AccountId(db.query_row("SELECT id FROM accounts", [], |row| row.get(0))?);
    let state = serde_json::json!({
        "id": 11, "name": "Legacy", "job": 16, "grow": 1, "level": 1,
        "stage": 0, "bonus_sp": 0, "bonus_tp": 0, "skills": []
    });
    db.execute(
        "INSERT INTO characters(id,account,slot,state) VALUES(11,?,0,?)",
        params![account.0, state.to_string()],
    )?;

    {
        let tx = db.transaction()?;
        assert!(apply(&tx, account, &[], &BTreeMap::new()).is_err());
    }
    let version = |db: &rusqlite::Connection| {
        db.query_row("PRAGMA user_version", [], |row| row.get::<_, i32>(0))
    };
    assert_eq!(version(&db)?, 1);

    let starter = BTreeMap::from([((16, 1), 42)]);
    for _ in 0..2 {
        let tx = db.transaction()?;
        apply(&tx, account, &[], &starter)?;
        tx.commit()?;
        assert_eq!(version(&db)?, 35);
        let count: u32 = db.query_row(
            "SELECT count(*) FROM character_items WHERE character_id=11 AND template=42 AND slot=0 AND container=1",
            [], |row| row.get(0))?;
        assert_eq!(count, 1);
        assert_eq!(crate::characters::roster(&db, account)?[0].1.name, "Legacy");
    }
    Ok(())
}

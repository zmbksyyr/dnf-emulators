use super::*;
use crate::{database_failure, observe_writes};

fn store() -> Result<Store> {
    Store::open(Path::new(":memory:"), AccountId(1), &[], false)
}

fn accounts(db: &Connection) -> Result<u32> {
    Ok(db.query_row("SELECT count(*) FROM accounts", [], |r| r.get(0))?)
}

#[test]
fn rejected_creation_can_drop_an_uncalled_callback_under_lock() -> Result<()> {
    use std::{cell::Cell, sync::TryLockError};

    struct Probe<'a> {
        db: &'a Database,
        locked_on_drop: &'a Cell<Option<bool>>,
    }
    impl Drop for Probe<'_> {
        fn drop(&mut self) {
            // 只探测锁状态，不能在析构时阻塞等待当前线程持有的锁。
            self.locked_on_drop.set(Some(matches!(
                self.db.connection.try_lock(),
                Err(TryLockError::WouldBlock)
            )));
        }
    }

    let store = store()?;
    let role = Role {
        id: 0,
        name: "Test".into(),
        job: 1,
        grow: 1,
        level: 1,
        experience: None,
        stage: 0,
        bonus_sp: 0,
        bonus_tp: 0,
        skills: Vec::new(),
        skill_commands: Default::default(),
        claimed_milestones: Vec::new(),
        created: true,
        last_town: None,
        story_digest_level: None,
        selected_collection_box: None,
        pending_tutorial: None,
        skipped_cinematics: Default::default(),
        offer_skill_guides: Default::default(),
        read_synopses: Default::default(),
        dungeon_life_opening_seen: false,
        clear_potion: None,
    };
    let observed = Cell::new(None);
    let probe = || Probe {
        db: &store.database,
        locked_on_drop: &observed,
    };

    // 外层持有资源，预检只借用，调用返回后再释放。
    let resource = probe();
    let id = store.create_role(role.clone(), 1, None, |_, role, _| {
        assert_eq!(resource.locked_on_drop.get(), None);
        Ok(role.id)
    })?;
    drop(resource);
    assert_eq!(observed.take(), Some(false));

    // 名册已满，预检不会执行，但按值捕获的资源仍会随闭包释放。
    let captured = probe();
    let (result, writes) = observe_writes(|| {
        store.create_role::<()>(role, 1, None, move |_, _, _| {
            drop(captured);
            unreachable!("名册已满时不应调用预检")
        })
    });
    assert_eq!(
        result.unwrap_err().downcast_ref(),
        Some(&StoreError::RosterFull)
    );
    assert_eq!(observed.get(), Some(true));
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 1, 0)
    );
    assert!(
        store
            .database
            .connection
            .try_lock()
            .unwrap()
            .is_autocommit()
    );
    let roster = store.roster_assets()?;
    assert_eq!(roster.len(), 1);
    assert_eq!(roster[0].1.id, id);
    Ok(())
}

#[test]
fn poisoned_connection_returns_a_typed_error() -> Result<()> {
    let store = store()?;
    let poisoned = std::panic::catch_unwind(|| {
        let _guard = store.conn().unwrap();
        panic!("test lock poisoning");
    });
    assert!(poisoned.is_err());
    let error = store.snapshot(accounts).unwrap_err();
    assert_eq!(
        error.downcast_ref(),
        Some(&StoreError::DatabaseMutexPoisoned)
    );
    Ok(())
}

#[test]
fn asset_config_needs_no_temporary_table() -> Result<()> {
    let store = store()?;
    let exists: bool = store.conn()?.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_temp_master WHERE name='runtime_assets')",
        [],
        |row| row.get(0),
    )?;
    assert!(!exists);
    Ok(())
}

#[test]
fn write_commits_once_and_snapshot_does_not_count_as_a_write() -> Result<()> {
    let store = store()?;
    let mut calls = 0;
    let (result, writes) = observe_writes(|| {
        store.write(|tx| {
            calls += 1;
            tx.execute("INSERT INTO accounts VALUES(2)", [])?;
            tx.execute("INSERT INTO account_warehouse(account_id) VALUES(2)", [])?;
            accounts(tx)
        })
    });
    assert_eq!((result?, calls), (2, 1));
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (1, 0, 0)
    );

    let (result, writes) = observe_writes(|| {
        store.snapshot(|db| {
            assert!(!db.is_autocommit());
            assert_eq!(accounts(db)?, 2);
            crate::accounts::require_account(db, AccountId(2))?;
            assert!(!db.is_autocommit());
            Ok(())
        })
    });
    result?;
    assert!(store.conn()?.is_autocommit());
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    Ok(())
}

#[test]
fn business_and_late_sql_errors_keep_the_original_error_and_rollback() -> Result<()> {
    let store = store()?;
    let mut calls = 0;
    let (result, writes) = observe_writes(|| {
        store.write::<()>(|tx| {
            calls += 1;
            tx.execute("INSERT INTO accounts VALUES(2)", [])?;
            anyhow::bail!("projection rejected")
        })
    });
    assert_eq!(result.unwrap_err().to_string(), "projection rejected");
    assert_eq!(calls, 1);
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 1, 0)
    );
    assert_eq!(store.snapshot(accounts)?, 1);

    let (result, writes) = observe_writes(|| {
        store.write(|tx| {
            tx.execute("INSERT INTO accounts VALUES(2)", [])?;
            tx.execute("INSERT INTO accounts VALUES(1)", [])?;
            Ok(())
        })
    });
    assert!(result.unwrap_err().is::<rusqlite::Error>());
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 1, 0)
    );
    assert_eq!(store.snapshot(accounts)?, 1);
    Ok(())
}

#[test]
fn deferred_constraint_fails_at_commit_and_connection_can_retry() -> Result<()> {
    let store = store()?;
    let mut completed = 0;
    let (result, writes) = observe_writes(|| {
        store.write(|tx| {
            tx.execute_batch("PRAGMA defer_foreign_keys = ON")?;
            tx.execute("INSERT INTO account_warehouse(account_id) VALUES(2)", [])?;
            completed += 1;
            Ok(42)
        })
    });
    assert_eq!(completed, 1);
    let error = result.unwrap_err();
    assert_eq!(
        database_failure(&error),
        Some((
            rusqlite::ffi::SQLITE_CONSTRAINT,
            rusqlite::ffi::SQLITE_CONSTRAINT_FOREIGNKEY
        ))
    );
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 1)
    );
    assert!(store.conn()?.is_autocommit());
    store.write(|tx| {
        tx.execute("INSERT INTO accounts VALUES(2)", [])?;
        tx.execute("INSERT INTO account_warehouse(account_id) VALUES(2)", [])?;
        Ok(())
    })?;
    Ok(())
}

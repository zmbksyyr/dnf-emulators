use super::{observe, reject};
use anyhow::{Context, Result};
use store::StoreError::{self, *};

#[test]
fn compatibility_never_hides_a_commit_scene_change_or_replay() {
    let mut s = crate::ClientSession::new(91, 33104);
    let before = s.log_context();
    let mut facts = super::Facts {
        operation: Some("echo_reply"),
        ..Default::default()
    };
    assert_eq!(s.request_log(before, 2046, facts, false).outcome, "compatibility");
    facts.replayed = true;
    assert_eq!(s.request_log(before, 2046, facts, false).outcome, "replayed");
    facts.replayed = false;
    facts.commits = 1;
    let log = s.request_log(before, 2046, facts, false);
    assert_eq!(log.outcome, "handled");
    assert_eq!(log.facts.operation, Some("island_action"));
    facts.commits = 0;
    s.session.scene = crate::session::Scene::Town;
    let log = s.request_log(before, 143, facts, false);
    assert_eq!(log.outcome, "handled");
    assert_eq!(log.facts.operation, Some("town_enter"));
}

#[test]
fn store_errors_retain_messages_and_diagnostic_codes_with_context() {
    let conflict = ("validate", "revision_conflict");
    let invariant = ("database", "storage_invariant");
    for (error, message, (stage, reason)) in [
        (
            CharacterNameTaken,
            "角色名已使用",
            ("validate", "name_taken"),
        ),
        (RosterFull, "角色名册已满", ("validate", "roster_full")),
        (AssetRevisionConflict, "资产已更新，请重新读取", conflict),
        (
            CharacterAssetsChanged,
            "角色资产已更新，请重新读取",
            conflict,
        ),
        (
            AccountWarehouseChanged,
            "账号金库已更新，请重新读取",
            conflict,
        ),
        (SoloRunChanged, "单人副本存档已变化", conflict),
        (AssetWriteMismatch, "资产写入结果不一致", invariant),
        (DatabaseMutexPoisoned, "database mutex poisoned", invariant),
    ] {
        assert_eq!(error.to_string(), message);
        let (result, facts) = observe(|| Err::<(), _>(error).context("request"));
        assert_eq!(
            result.unwrap_err().downcast_ref::<StoreError>(),
            Some(&error)
        );
        assert_eq!((facts.stage, facts.reason), (Some(stage), Some(reason)));
    }
    let (_, facts) = observe::<()>(|| {
        reject("parse", "invalid_body");
        Err(RosterFull.into())
    });
    assert_eq!(facts.reason, Some("invalid_body"));
}

#[test]
fn database_and_commit_failures_override_rejection() -> Result<()> {
    let path =
        std::env::temp_dir().join(format!("store-diagnostics-{}.sqlite", std::process::id()));
    let db = store::Store::open(&path, game::accounts::AccountId(17), &[], false)?;
    for (deferred, statement) in [
        (false, "SELECT RAISE(ABORT, 'test');"),
        (true, "INSERT INTO deferred_check VALUES(23);"),
    ] {
        rusqlite::Connection::open(&path)?.execute_batch(&format!(
            "CREATE TABLE IF NOT EXISTS deferred_check(id INTEGER REFERENCES accounts(id)
                DEFERRABLE INITIALLY DEFERRED);
             DROP TRIGGER IF EXISTS fail_options;
             CREATE TRIGGER fail_options AFTER INSERT ON account_options BEGIN {statement} END;"
        ))?;
        let (result, facts) = observe(|| {
            reject("validate", "wrong_scene");
            db.save_account_options(&[1; 510]).context(RosterFull)
        });
        assert!(result.unwrap_err().is::<rusqlite::Error>());
        assert!(facts.database.is_some());
        assert_eq!(facts.stage, Some("database"));
        assert_eq!(facts.reason, Some("transaction_failed"));
        assert_eq!(facts.transaction_failures, u32::from(deferred));
        assert_eq!(facts.rollbacks, u32::from(!deferred));
        assert_eq!(db.account_options()?, None);
    }
    drop(db);
    std::fs::remove_file(path)?;
    Ok(())
}

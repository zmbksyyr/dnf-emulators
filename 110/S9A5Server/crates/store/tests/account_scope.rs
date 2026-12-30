use anyhow::Result;
use game::{
    Repository, Role,
    accounts::AccountId,
    inventory::AssetRepository,
    legions::Island,
    quests::ProgressRepository,
    shops::{PurchaseLimit, PurchaseOwner, PurchasePeriod},
};
use rusqlite::Connection;
use s9_store::{Database, Store, StoreError};
use std::{
    path::PathBuf,
    time::{SystemTime, UNIX_EPOCH},
};

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

impl Scratch {
    fn add_account(&self, account: AccountId) -> Result<()> {
        let db = Connection::open(&self.0)?;
        db.execute("INSERT INTO accounts VALUES(?)", [account.0])?;
        db.execute(
            "INSERT INTO account_warehouse(account_id) VALUES(?)",
            [account.0],
        )?;
        Ok(())
    }
}

fn role(id: u16) -> Role {
    Role {
        id,
        name: format!("Role{id}"),
        job: 1,
        grow: 1,
        level: 1,
        stage: 0,
        experience: None,
        bonus_sp: 0,
        bonus_tp: 0,
        skills: Vec::new(),
        skill_commands: Default::default(),
        claimed_milestones: Vec::new(),
        created: false,
        last_town: None,
        story_digest_level: None,
        selected_collection_box: None,
        pending_tutorial: None,
        skipped_cinematics: Default::default(),
        offer_skill_guides: Default::default(),
        read_synopses: Default::default(),
        dungeon_life_opening_seen: false,
        clear_potion: None,
    }
}

#[test]
fn bound_account_rejects_foreign_roles_and_isolates_shared_records() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-account-{nonce}.sqlite")));
    let first = AccountId(10_001);
    let second = AccountId(23);
    let open = |account| Store::open(&file.0, account, &[(role(1), None)], false);
    {
        let store = open(first)?;
        assert_eq!(store.quick_chat(1)?[0], None);
        store.save_quick_chat(Some(1), 0, &[1; 300])?;
    }
    assert!(open(second).is_err());
    file.add_account(second)?;

    let rule = PurchaseLimit {
        owner: PurchaseOwner::Account,
        period: PurchasePeriod::Lifetime,
        limit: 3,
    };
    {
        let store = open(second)?;
        let allocated = store.create_role(role(2), 1, None, |slot, role, _| Ok((slot, role.id)))?;
        assert_eq!(allocated, (0, 2));
        assert_eq!(store.account_id(), second);
        assert_eq!(store.role_at_slot(0)?.id, 2);
        assert!(store.get(1).is_err());
        assert!(store.change(1, |_| Ok(())).is_err());
        assert!(store.import(&[role(1)], |_| Ok(())).is_err());
        assert!(store.delete_role(0, "Role1", |_| Ok(())).is_err());
        assert!(store.assets(1).is_err());
        assert!(store.asset_revision(1).is_err());
        assert!(store.town_snapshot(1, [17]).is_err());
        let (role, assets, states) = store.town_snapshot(2, [17])?;
        assert_eq!(role.id, 2);
        assert_eq!(store.asset_revision(2)?, assets.revision);
        assert_eq!(states.len(), 1);
        assert_eq!(states[&17], store.progress(2, 17)?);
        assert!(store.edit_assets(1, 0, |_, _| Ok(())).is_err());
        assert!(store.progress(1, 1).is_err());
        assert!(store.accept_quest(1, 1, None).is_err());
        assert!(store.solo_run(1, 1).is_err());
        assert!(store.checkpoint_solo(1, None, None).is_err());
        assert!(store.resume(1).is_err());
        assert!(store.checkpoint(1, &Island::default()).is_err());
        assert!(store.character_options(1).is_err());
        assert!(store.save_character_options(1, &[1; 1024]).is_err());
        assert!(store.save_quick_chat(Some(1), 0, &[1; 300]).is_err());
        store.save_account_options(&[7; 510])?;
        store.save_quick_chat(None, 0, &[8; 300])?;
        store.edit_assets(2, 0, |assets, _| {
            assets.record_scoped_purchase(71, 2, rule, 0)
        })?;
    }
    {
        let store = open(first)?;
        assert_eq!(store.role_at_slot(0)?.id, 1);
        assert_eq!(store.account_options()?, None);
        assert_eq!(store.quick_chat(1)?[0], Some([1; 300]));
        assert_eq!(store.assets(1)?.purchase_count(71, rule, 0), 0);
    }
    let store = open(second)?;
    assert_eq!(store.account_options()?, Some([7; 510]));
    assert_eq!(store.quick_chat(2)?[0], Some([8; 300]));
    assert_eq!(store.assets(2)?.purchase_count(71, rule, 0), 2);
    Ok(())
}

#[test]
fn secondary_startup_seeds_only_empty_stores_and_preserves_both_rosters() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-dual-{nonce}.sqlite")));
    let (first, second) = (AccountId(17), AccountId(23));
    let open = |other| Database::open_with_secondary(&file.0, first, &[], true, Some(other), None);
    assert!(open(first).is_err());
    assert!(open(AccountId(0)).is_err());
    assert!(!file.0.exists());
    {
        let db = open(second)?;
        for (account, expected) in [(first, 1), (second, 2)] {
            let store = db.bind(account)?;
            assert!(store.roster()?.is_empty());
            let created = store.create_role(role(expected), 1, None, |slot, r, _| Ok((slot, r.id)))?;
            assert_eq!(created, (0, expected));
            let assets = store.assets(expected)?;
            assert!(assets.shared_materials);
            assert_eq!(assets.account_warehouse.gold, 0);
        }
    }
    assert!(open(AccountId(24)).is_err());
    let db = open(second)?;
    assert!(db.bind(AccountId(24)).is_err());
    assert_eq!(db.bind(first)?.role_at_slot(0)?.id, 1);
    assert_eq!(db.bind(second)?.role_at_slot(0)?.id, 2);
    Ok(())
}

#[test]
fn skill_import_rolls_back_prior_roles_if_later_validation_fails() -> Result<()> {
    let store = Store::open(
        std::path::Path::new(":memory:"),
        AccountId(17),
        &[(role(1), None), (role(2), None)],
        false,
    )?;
    let mut pages = [role(1), role(2)];
    pages[0].bonus_sp = 20;
    pages[1].bonus_sp = 30;
    let result = store.import(&pages, |current| {
        anyhow::ensure!(current.id != 2, "第二个技能页无效");
        Ok(())
    });
    assert!(result.is_err());
    assert_eq!(store.get(1)?.bonus_sp, 0);
    assert_eq!(store.get(2)?.bonus_sp, 0);
    assert_eq!(store.import(&pages, |_| Ok(()))?, 2);
    assert_eq!(store.get(1)?.bonus_sp, 20);
    assert_eq!(store.get(2)?.bonus_sp, 30);
    Ok(())
}

#[test]
fn skill_import_requires_a_current_initialized_save_and_never_migrates_it() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-import-{nonce}.sqlite")));
    let owner = AccountId(17);
    let target = || Database::open_for_skill_import(&file.0, owner, false);
    assert!(target().is_err());
    assert!(!file.0.exists());
    let db = Connection::open(&file.0)?;
    db.execute_batch("CREATE TABLE scratch(value); DROP TABLE scratch;")?;
    assert!(target().is_err());
    db.execute_batch(include_str!("../migrations/001_initial.sql"))?;
    file.add_account(owner)?;
    let mut legacy = role(5);
    db.execute(
        "INSERT INTO characters(id,account,slot,state) VALUES(5,17,0,?)",
        [serde_json::to_string(&legacy)?],
    )?;
    db.execute("INSERT INTO character_assets(character_id) VALUES(5)", [])?;
    let before = std::fs::read(&file.0)?;
    assert!(target().is_err());
    assert_eq!(std::fs::read(&file.0)?, before);
    drop(db);

    // 正常开库负责迁移。升级后才允许导入，仍按原角色修订号防止覆盖。
    drop(Store::open(&file.0, owner, &[], false)?);
    assert!(Database::open_for_skill_import(&file.0, AccountId(23), false).is_err());
    let store = target()?.bind(owner)?;
    legacy.bonus_sp = 20;
    assert_eq!(store.import(std::slice::from_ref(&legacy), |_| Ok(()))?, 1);
    assert_eq!(store.import(&[legacy], |_| Ok(()))?, 0);
    assert_eq!(store.get(5)?.bonus_sp, 20);
    let db = Connection::open(&file.0)?;
    db.execute_batch("DROP TABLE solo_runs;")?;
    assert!(target().is_err());
    assert!(store.import(&[], |_| Ok(())).is_err());
    Ok(())
}

#[test]
fn secondary_startup_rolls_back_migration_if_account_or_warehouse_is_missing() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-dual-v1-{nonce}.sqlite")));
    let db = Connection::open(&file.0)?;
    db.execute_batch(include_str!("../migrations/001_initial.sql"))?;
    file.add_account(AccountId(17))?;
    let open = |first, second| {
        Database::open_with_secondary(&file.0, AccountId(first), &[], false, Some(AccountId(second)), None)
    };
    let check_rejected = || -> Result<()> {
        for (first, second) in [(17, 23), (23, 17)] {
            assert!(open(first, second).is_err());
            assert_eq!(db.query_row("PRAGMA user_version", [], |row| row.get::<_, i32>(0))?, 1);
        }
        Ok(())
    };
    check_rejected()?;
    db.execute("INSERT INTO accounts VALUES(23)", [])?;
    check_rejected()?;
    db.execute("INSERT INTO account_warehouse(account_id) VALUES(23)", [])?;
    drop(open(17, 23)?);
    assert_eq!(db.query_row("PRAGMA user_version", [], |row| row.get::<_, i32>(0))?, Store::SCHEMA_VERSION);
    Ok(())
}

#[test]
fn missing_warehouse_prevents_upgrade_and_later_account_binding() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-no-bank-{nonce}.sqlite")));
    let db = Connection::open(&file.0)?;
    db.execute_batch(include_str!("../migrations/001_initial.sql"))?;
    db.execute("INSERT INTO accounts VALUES(17),(23)", [])?;
    let open = || Database::open(&file.0, AccountId(17), &[], false);
    let error = open().err().expect("缺少账号金库时不能启动");
    assert!(error.to_string().contains("缺少账号金库"));
    assert_eq!(db.query_row("PRAGMA user_version", [], |row| row.get::<_, i32>(0))?, 1);
    db.execute("INSERT INTO account_warehouse(account_id) VALUES(17)", [])?;
    let database = open()?;
    database.bind(AccountId(17))?;
    assert!(database.bind(AccountId(23)).is_err());
    db.execute("INSERT INTO account_warehouse(account_id) VALUES(23)", [])?;
    database.bind(AccountId(23))?;
    Ok(())
}

#[test]
fn secondary_startup_converts_legacy_bags_in_one_transaction() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-dual-bags-{nonce}.sqlite")));
    let (first, second) = (AccountId(17), AccountId(23));
    {
        let db = Database::open_with_secondary(&file.0, first, &[], false, Some(second), None)?;
        for account in [first, second] {
            db.bind(account)?.create_role(role(0), 1, None, |_, _, _| Ok(()))?;
        }
    }
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "INSERT INTO character_items(character_id,origin_character,id,template,quantity,container,slot,metadata)
             VALUES(1,1,1,42,1,0,0,'null'),(2,2,1,42,1,0,0,'null');
         UPDATE character_assets SET next_item_id=2;",
    )?;
    let convert = |fail_second| {
        Database::open_with_secondary(&file.0, first, &[], false, Some(second), Some(&|assets| {
            assets.items[0].position.slot = if fail_second && assets.character == 2 { 999 } else { 120 };
        }))
    };
    assert!(convert(true).is_err());
    let untouched: i32 = db.query_row(
        "SELECT count(*) FROM character_items WHERE slot=0", [], |row| row.get(0),
    )?;
    assert_eq!(untouched, 2);
    let migrated = convert(false)?;
    for (account, character) in [(first, 1), (second, 2)] {
        assert_eq!(migrated.bind(account)?.assets(character)?.items[0].position.slot, 120);
    }
    Ok(())
}

#[test]
fn shared_connection_keeps_bindings_and_asset_commits_isolated() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-bound-{nonce}.sqlite")));
    let (first, second) = (AccountId(17), AccountId(23));
    let db = Database::open(&file.0, first, &[(role(1), None)], true)?;
    let a = db.bind(first)?;
    assert!(db.bind(second).is_err());
    file.add_account(second)?;
    let b = db.bind(second)?;
    b.create_role(role(2), 1, None, |_, _, _| Ok(()))?;
    let same = db.bind(first)?;
    drop(db);

    let start = std::sync::Barrier::new(2);
    let credit = |store: &Store, character: u16, amount: u32| -> Result<()> {
        start.wait();
        store.edit_assets(character, 0, |assets, role| {
            assert_eq!(role.id, character);
            assert!(assets.shared_materials);
            assets.gold = i64::from(amount);
            assets.account_warehouse.capacity = 8;
            assets.account_warehouse.gold = amount;
            Ok(())
        })?;
        Ok(())
    };
    std::thread::scope(|scope| -> Result<()> {
        let other = scope.spawn(|| credit(&b, 2, 37));
        credit(&a, 1, 21)?;
        other.join().unwrap()
    })?;

    assert!(same.edit_assets(1, 0, |_, _| unreachable!()).is_err());
    assert!(same.edit_assets(2, 1, |_, _| unreachable!()).is_err());
    // 角色余额已写，账号版本校验失败时必须回滚整个事务。
    assert!(
        same.edit_assets(1, 1, |assets, _| {
            assets.gold = 0;
            assets.account_warehouse.revision += 1;
            Ok(())
        })
        .is_err()
    );
    assert!(
        same.edit_assets(1, 1, |assets, _| {
            assets.gold = 0;
            assets.revision += 1;
            Ok(())
        })
        .is_err()
    );
    for (store, character, gold) in [(&a, 1, 21u32), (&b, 2, 37)] {
        let assets = store.assets(character)?;
        assert_eq!((assets.revision, assets.gold), (1, i64::from(gold)));
        assert_eq!(
            (
                assets.account_warehouse.revision,
                assets.account_warehouse.gold
            ),
            (1, gold)
        );
    }
    Ok(())
}

#[test]
fn material_config_is_instance_local_and_reopening_preserves_items() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-materials-{nonce}.sqlite")));
    let first = AccountId(17);
    let second = AccountId(23);
    {
        let db = Database::open(&file.0, first, &[(role(1), None)], true)?;
        file.add_account(second)?;
        let a = db.bind(first)?;
        let b = db.bind(second)?;
        b.create_role(role(2), 1, Some(42), |_, _, _| Ok(()))?;
        Connection::open(&file.0)?.execute(
            "INSERT INTO account_material_items VALUES(17,363,1,1,42,7,'null')",
            [],
        )?;
        let off = Store::open(&file.0, first, &[], false)?;
        assert!(a.assets(1)?.shared_materials);
        let bound = b.town_snapshot(2, [])?.1;
        assert!(bound.shared_materials);
        assert_eq!(bound.items.len(), 1);
        let saved = off.edit_assets(1, 0, |assets, _| {
            assert!(!assets.shared_materials);
            assets.gold += 1;
            Ok(())
        })?;
        assert!(!saved.shared_materials);
        assert_eq!(saved.items[0].quantity, 7);
        assert!(a.assets(1)?.shared_materials);
    }
    for enabled in [false, true] {
        let assets = Store::open(&file.0, first, &[], enabled)?.assets(1)?;
        assert_eq!(assets.shared_materials, enabled);
        assert_eq!(assets.gold, 1);
        assert_eq!(assets.items[0].quantity, 7);
        assert_eq!(
            assets.items[0].position,
            game::inventory::Position::shared_material(363)?
        );
    }
    Ok(())
}

#[test]
fn quest_and_pickup_use_the_bound_material_config() -> Result<()> {
    let run: game::dungeons::Run = serde_json::from_value(serde_json::json!({
        "id":9, "room":0, "loaded":true, "dead":false, "started":1, "settled":false,
        "dungeon":3, "map":2, "checkpoint_at":1, "keys":[], "monsters":[], "killed":[],
        "ground":{"42":{"key":42, "template":0, "quantity":1}}
    }))?;
    let mut next = run.clone();
    next.collected(42);
    for enabled in [false, true] {
        let db = Store::open(
            std::path::Path::new(":memory:"),
            AccountId(17),
            &[(role(1), None)],
            enabled,
        )?;
        let (_, saved, _) = db.claim_progress(
            1,
            17,
            0,
            |progress, assets| {
                assert_eq!(assets.shared_materials, enabled);
                progress.claimed = true;
                assets.gold += 1;
                Ok(())
            },
            None::<fn(&mut Role, &game::inventory::Assets) -> Result<()>>,
        )?;
        assert_eq!(saved.shared_materials, enabled);
        db.checkpoint_solo(1, None, Some(&run))?;
        let conflict = db.checkpoint_solo(1, None, Some(&run)).unwrap_err();
        assert_eq!(conflict.downcast_ref(), Some(&StoreError::SoloRunChanged));
        db.collect_solo_drop(1, &run, &next, 42, |before, after, _| {
            assert_eq!(before.shared_materials, enabled);
            assert_eq!(after.shared_materials, enabled);
            after.gold += 1;
            Ok(())
        })?;
        let read = db.assets(1)?;
        assert_eq!((read.gold, read.shared_materials), (2, enabled));
        assert_eq!(db.solo_run(1, 3)?, Some(next.clone()));
    }
    Ok(())
}

#[test]
fn late_asset_conflicts_and_readback_mismatch_roll_back_both_balances() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-balances-{nonce}.sqlite")));
    let store = Store::open(&file.0, AccountId(17), &[(role(1), None)], false)?;
    let db = Connection::open(&file.0)?;
    let before = store.assets(1)?;
    for (trigger, expected) in [
        (
            "BEFORE UPDATE ON character_assets BEGIN SELECT RAISE(IGNORE); END",
            StoreError::CharacterAssetsChanged,
        ),
        (
            "BEFORE UPDATE ON account_warehouse BEGIN SELECT RAISE(IGNORE); END",
            StoreError::AccountWarehouseChanged,
        ),
        (
            "AFTER UPDATE ON account_warehouse BEGIN UPDATE character_assets SET gold=0; END",
            StoreError::AssetWriteMismatch,
        ),
    ] {
        db.execute_batch(&format!("CREATE TRIGGER conflict {trigger};"))?;
        let error = store
            .edit_assets(1, before.revision, |assets, _| {
                assets.gold += 1;
                assets.account_warehouse.capacity = 8;
                assets.account_warehouse.gold += 1;
                Ok(())
            })
            .unwrap_err();
        assert_eq!(error.downcast_ref(), Some(&expected), "{error:#}");
        assert_eq!(store.assets(1)?, before);
        db.execute_batch("DROP TRIGGER conflict;")?;
    }
    Ok(())
}

#[test]
fn role_and_asset_rejections_are_typed() -> Result<()> {
    let store = Store::open(
        std::path::Path::new(":memory:"),
        AccountId(17),
        &[(role(1), None)],
        false,
    )?;
    for (capacity, expected) in [
        (1, StoreError::RosterFull),
        (2, StoreError::CharacterNameTaken),
    ] {
        let error = store
            .create_role(role(1), capacity, None, |_, _, _| Ok(()))
            .unwrap_err();
        assert_eq!(error.downcast_ref(), Some(&expected));
    }
    let error = store.edit_assets(1, 1, |_, _| unreachable!()).unwrap_err();
    assert_eq!(
        error.downcast_ref(),
        Some(&StoreError::AssetRevisionConflict)
    );
    Ok(())
}

#[test]
fn pending_check_neither_creates_nor_migrates_a_save() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-readonly-{nonce}.sqlite")));
    let check = |id| Store::has_pending_tutorial_or_solo(&file.0, AccountId(id));
    assert!(check(17).is_err());
    assert!(!file.0.exists());

    Connection::open(&file.0)?.execute_batch(
        r#"CREATE TABLE characters(id INTEGER, account INTEGER, state TEXT);
           CREATE TABLE solo_runs(character_id INTEGER);
           INSERT INTO characters VALUES(1,17,'{}'),(2,23,'{"pending_tutorial":1}'),(3,24,'{}');
           INSERT INTO solo_runs VALUES(3);"#,
    )?;
    let before = std::fs::read(&file.0)?;
    assert!(!check(17)?);
    assert!(check(23)?);
    assert!(check(24)?);
    assert_eq!(std::fs::read(&file.0)?, before);
    Ok(())
}

#[test]
fn global_ids_survive_deletion_reopen_and_failed_creation() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-sequence-{nonce}.sqlite")));
    let (first, second) = (AccountId(17), AccountId(23));
    let open = |account| Store::open(&file.0, account, &[], false);
    let create = |store: &Store| store.create_role(role(0), 1, None, |slot, r, _| Ok((slot, r.id)));
    let store = open(first)?;
    assert!(store.roster()?.is_empty());
    assert_eq!(create(&store)?, (0, 1));
    file.add_account(second)?;
    let other = open(second)?;
    assert_eq!(create(&other)?, (0, 2));
    other.delete_role(0, "Role0", |_| Ok(()))?;
    drop(other);
    store.delete_role(0, "Role0", |_| Ok(()))?;
    drop(store);

    let store = open(first)?;
    let rejected: Result<()> =
        store.create_role(role(0), 1, None, |_, _, _| anyhow::bail!("projection"));
    assert!(rejected.is_err());
    assert!(store.roster()?.is_empty());
    assert_eq!(create(&store)?, (0, 3));
    assert_eq!(create(&open(second)?)?, (0, 4));
    Ok(())
}

#[test]
fn failed_seed_is_retryable_and_character_ids_do_not_wrap() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-seed-{nonce}.sqlite")));
    let account = AccountId(17);
    let open = |template| Store::open(&file.0, account, &[(role(u16::MAX), Some(template))], false);
    assert!(open(0).is_err());
    drop(open(42)?);
    let store = open(43)?;
    let items = store.assets(u16::MAX)?.items;
    assert_eq!(items.len(), 1);
    assert_eq!(items[0].template, 42);
    store.delete_role(0, &role(u16::MAX).name, |_| Ok(()))?;
    assert!(
        store
            .create_role(role(0), 1, None, |_, _, _| Ok(()))
            .is_err()
    );
    assert!(store.roster()?.is_empty());
    Ok(())
}

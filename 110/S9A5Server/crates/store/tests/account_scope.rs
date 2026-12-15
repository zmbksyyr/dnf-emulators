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
use s9_store::{Database, Store};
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
        created: false,
        last_town: None,
        pending_tutorial: None,
    }
}

#[test]
fn bound_account_rejects_foreign_roles_and_isolates_shared_records() -> Result<()> {
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let file = Scratch(std::env::temp_dir().join(format!("store-account-{nonce}.sqlite")));
    let first = AccountId(10_001);
    let second = AccountId(23);
    let open = |account| Store::open(&file.0, account, &[(role(1), None)], false);
    drop(open(first)?);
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
        assert!(store.import(&[role(1)]).is_err());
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
        assert_eq!(store.quick_chat(1)?[0], None);
        assert_eq!(store.assets(1)?.purchase_count(71, rule, 0), 0);
    }
    let store = open(second)?;
    assert_eq!(store.account_options()?, Some([7; 510]));
    assert_eq!(store.quick_chat(2)?[0], Some([8; 300]));
    assert_eq!(store.assets(2)?.purchase_count(71, rule, 0), 2);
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

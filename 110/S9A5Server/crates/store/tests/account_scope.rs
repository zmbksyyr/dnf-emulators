use anyhow::Result;
use game::{
    Repository, Role,
    accounts::AccountId,
    inventory::AssetRepository,
    legions::Island,
    quests::ProgressRepository,
    shops::{PurchaseLimit, PurchaseOwner, PurchasePeriod},
};
use rusqlite::{Connection, params};
use s9_store::Store;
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
    let open = |account| Store::open(&file.0, account, &[role(1)], &Default::default(), false);
    drop(open(first)?);
    assert!(open(second).is_err());
    {
        let db = Connection::open(&file.0)?;
        db.execute("INSERT INTO accounts VALUES(?)", [second.0])?;
        db.execute(
            "INSERT INTO account_warehouse(account_id) VALUES(?)",
            [second.0],
        )?;
        db.execute(
            "INSERT INTO characters(id,account,slot,state) VALUES(2,?,0,?)",
            params![second.0, serde_json::to_string(&role(2))?],
        )?;
    }

    let rule = PurchaseLimit {
        owner: PurchaseOwner::Account,
        period: PurchasePeriod::Lifetime,
        limit: 3,
    };
    {
        let store = open(second)?;
        assert_eq!(store.account_id(), second);
        assert_eq!(store.role_at_slot(0)?.id, 2);
        assert!(store.get(1).is_err());
        assert!(store.change(1, |_| Ok(())).is_err());
        assert!(store.import(&[role(1)]).is_err());
        assert!(store.delete_role(0, "Role1", |_| Ok(())).is_err());
        assert!(store.assets(1).is_err());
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

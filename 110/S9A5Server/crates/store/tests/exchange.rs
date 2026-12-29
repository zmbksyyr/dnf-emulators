use anyhow::Result;
use game::{
    Repository, Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{Database, Store, StoreError};
use std::{path::PathBuf, sync::Barrier};

const EVENT: &str = "成交 1";

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

fn role(name: &str) -> Result<Role> {
    Ok(serde_json::from_value(serde_json::json!({
        "id":1, "name":name, "job":1, "grow":1, "level":1,
        "stage":0, "bonus_sp":0, "bonus_tp":0, "skills":[]
    }))?)
}

fn open(file: &Scratch) -> Result<(Store, Store)> {
    let db = Database::open_with_secondary(
        &file.0,
        AccountId(17),
        &[(role("A")?, None)],
        false,
        Some(AccountId(23)),
        None,
    )?;
    Ok((db.bind(AccountId(17))?, db.bind(AccountId(23))?))
}

fn put(assets: &mut Assets, template: u32) -> Result<()> {
    assets.items.push(Item {
        id: assets.next_item_id,
        origin_character: assets.character,
        template,
        quantity: 2,
        position: Position::bag(120)?,
        metadata: serde_json::Value::Null,
        durability: None,
        sort_locked: false,
        trade_lock_until: None,
    });
    assets.next_item_id += 1;
    Ok(())
}

fn offer(store: &Store, character: u16, template: u32) -> Result<StackOffer> {
    let saved = store.edit_assets(character, 0, |assets, _| put(assets, template))?;
    Ok(quote(&saved))
}

fn quote(assets: &Assets) -> StackOffer {
    let item = &assets.items[0];
    StackOffer {
        character: assets.character,
        revision: assets.revision,
        slot: item.position.slot,
        origin_character: item.origin_character,
        id: item.id,
        template: item.template,
        stack: item.quantity,
        quantity: item.quantity,
    }
}

fn fixture(name: &str) -> Result<(Scratch, Store, Store, [StackOffer; 2])> {
    let file = Scratch(
        std::env::temp_dir().join(format!("store-exchange-{name}-{}.sqlite", std::process::id())),
    );
    let (a, b) = open(&file)?;
    b.create_role(role("B")?, 1, None, |_, _, _| Ok(()))?;
    let offers = [offer(&a, 1, 901)?, offer(&b, 2, 902)?];
    Ok((file, a, b, offers))
}

// 此处用两堆完整换手验证事务边界。实际物品资格和合堆由领域及应用用例覆盖。
fn swap(sources: [&Assets; 2], offers: [StackOffer; 2], now: u64) -> Result<[Assets; 2]> {
    assert!(now > 0);
    let mut next = sources.map(Clone::clone);
    for (i, side) in next.iter_mut().enumerate() {
        assert_eq!(side.items[0].template, offers[i].template);
        side.take(0, offers[i].quantity)?;
        put(side, offers[1 - i].template)?;
    }
    Ok(next)
}

fn view(roles: [&Role; 2], assets: [&Assets; 2]) -> Result<[(u8, u32, u32); 2]> {
    Ok(std::array::from_fn(|i| {
        assert_eq!(roles[i].id, assets[i].character);
        let item = &assets[i].items[0];
        (roles[i].level, item.template, item.quantity)
    }))
}

#[test]
fn exchange_replay_projects_current_roles_and_assets_after_reopen() -> Result<()> {
    let (file, a, b, offers) = fixture("reopen")?;
    let (fresh, seen) = a.exchange_stacks(&b, EVENT, offers, swap, view)?;
    assert!(fresh);
    assert_eq!(seen, [(1, 902, 2), (1, 901, 2)]);
    let left = a.assets(1)?;
    let right = b.assets(2)?;
    assert_eq!(left.revision, offers[0].revision + 1);
    assert_eq!(right.revision, offers[1].revision + 1);
    a.change(1, |role| {
        role.level = 2;
        Ok(())
    })?;
    let latest = a.edit_assets(1, left.revision, |assets, _| assets.take(0, 1))?;
    drop((a, b));

    let (a, b) = open(&file)?;
    let (fresh, seen) = a.exchange_stacks(&b, EVENT, offers, |_, _, _| unreachable!(), view)?;
    assert!(!fresh);
    assert_eq!(seen, [(2, 902, 1), (1, 901, 2)]);
    assert_eq!(a.assets(1)?, latest);
    assert_eq!(b.assets(2)?, right);
    Ok(())
}

#[test]
fn exchange_rejects_wrong_peers_roles_and_stale_revisions_before_planning() -> Result<()> {
    let (_file, a, b, offers) = fixture("binding")?;
    let (_other_file, _, other, _) = fixture("foreign")?;
    let reject = |peer: &Store, event: &str, pair| {
        a.exchange_stacks(peer, event, pair, |_, _, _| unreachable!(), view)
            .unwrap_err()
    };
    reject(&a, EVENT, offers);
    reject(&other, EVENT, offers);
    reject(&b, "  ", offers);
    reject(&b, EVENT, [offers[1], offers[0]]);
    reject(&b, EVENT, [offers[0]; 2]);
    for i in 0..2 {
        let mut stale = offers;
        stale[i].revision -= 1;
        let error = reject(&b, EVENT, stale);
        assert_eq!(error.downcast_ref(), Some(&StoreError::AssetRevisionConflict));
    }
    assert!(a.exchange_stacks(&b, EVENT, offers, swap, view)?.0);
    let mut changed = offers;
    changed[1].quantity -= 1;
    reject(&b, EVENT, changed);
    assert!(
        b.exchange_stacks(&a, EVENT, [offers[1], offers[0]], |_, _, _| unreachable!(), view)
            .is_err()
    );
    b.delete_role(0, "B", |_| Ok(()))?;
    reject(&b, EVENT, offers);
    let replacement = b.create_role(role("B")?, 1, None, |_, role, _| Ok(role.id))?;
    let updated = [quote(&a.assets(1)?), offer(&b, replacement, 901)?];
    reject(&b, EVENT, updated);
    assert!(a.exchange_stacks(&b, "成交 2", updated, swap, view)?.0);
    Ok(())
}

#[test]
fn exchange_projection_second_save_and_receipt_failure_all_roll_back() -> Result<()> {
    let (file, a, b, offers) = fixture("rollback")?;
    let before = [a.assets(1)?, b.assets(2)?];
    assert!(
        a.exchange_stacks::<()>(&b, EVENT, offers, swap, |_, _| anyhow::bail!("projection"))
            .is_err()
    );
    let db = Connection::open(&file.0)?;
    for failure in [
        "AFTER UPDATE ON character_assets WHEN NEW.character_id=2",
        "AFTER INSERT ON player_trade_receipts",
    ] {
        db.execute_batch(&format!(
            "CREATE TRIGGER fail_trade {failure} BEGIN SELECT RAISE(ABORT,'late'); END;"
        ))?;
        assert!(a.exchange_stacks(&b, EVENT, offers, swap, view).is_err());
        assert_eq!([a.assets(1)?, b.assets(2)?], before);
        let count: i64 = db.query_row("SELECT count(*) FROM player_trade_receipts", [], |r| r.get(0))?;
        assert_eq!(count, 0);
        db.execute_batch("DROP TRIGGER fail_trade")?;
    }
    assert!(a.exchange_stacks(&b, EVENT, offers, swap, view)?.0);
    Ok(())
}

#[test]
fn exchange_concurrent_confirmations_share_one_receipt() -> Result<()> {
    let (file, a, b, offers) = fixture("race")?;
    let (other_a, other_b) = open(&file)?;
    let start = Barrier::new(2);
    let (first, second) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other_a.exchange_stacks(&other_b, EVENT, offers, swap, view)
        });
        start.wait();
        let result = a.exchange_stacks(&b, EVENT, offers, swap, view);
        (worker.join().unwrap(), result)
    });
    let (first, second) = (first?, second?);
    assert_ne!(first.0, second.0);
    assert_eq!(first.1, second.1);
    assert_eq!(a.assets(1)?.revision, offers[0].revision + 1);
    assert_eq!(b.assets(2)?.revision, offers[1].revision + 1);
    Ok(())
}

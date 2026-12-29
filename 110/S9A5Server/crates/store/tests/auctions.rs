use anyhow::{Result, ensure};
use game::{
    Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{AuctionClaim, AuctionSale, AuctionState, Database, Store};
use std::{path::PathBuf, sync::Barrier};

const SOURCE: &str = "整单 1";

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

fn prepare(store: &Store, seller: u16) -> Result<StackOffer> {
    let saved = store.edit_assets(seller, 0, |bag, _| {
        bag.items.push(Item {
            id: bag.next_item_id,
            origin_character: seller,
            template: 901,
            quantity: 4,
            position: Position::bag(120)?,
            metadata: serde_json::Value::Null,
            durability: None,
            sort_locked: false,
            trade_lock_until: None,
        });
        bag.next_item_id += 1;
        Ok(())
    })?;
    Ok(StackOffer {
        character: seller,
        revision: saved.revision,
        slot: 120,
        origin_character: seller,
        id: saved.items[0].id,
        template: 901,
        stack: 4,
        quantity: 4,
    })
}

fn fixture(name: &str) -> Result<(Scratch, Store, Store, StackOffer)> {
    let file = Scratch(std::env::temp_dir().join(format!(
        "store-auction-{name}-{}.sqlite",
        std::process::id()
    )));
    let (seller, buyer) = open(&file)?;
    buyer.create_role(role("B")?, 1, None, |_, _, _| Ok(()))?;
    buyer.edit_assets(2, 0, |bag, _| {
        bag.gold = 100;
        Ok(())
    })?;
    let offer = prepare(&seller, 1)?;
    Ok((file, seller, buyer, offer))
}

// 用完整一堆验证事务，实际选槽、拆分、入包和携带上限由应用用例覆盖。
fn escrow(bag: &mut Assets, _: &Role, _: StackOffer) -> Result<Item> {
    Ok(bag.items.remove(0))
}

fn pay(bag: &mut Assets, _: &Role, _: StackOffer, total: u32) -> Result<()> {
    ensure!(bag.gold >= i64::from(total), "余额不足");
    bag.gold -= i64::from(total);
    Ok(())
}

fn grant(bag: &mut Assets, _: &Role, claim: AuctionClaim) -> Result<()> {
    match claim {
        AuctionClaim::Gold(total) => bag.credit(i64::from(total))?,
        AuctionClaim::Item(item) => bag.items.push(item),
    }
    Ok(())
}

#[test]
fn auction_receipts_survive_reopen_and_settled_role_deletion() -> Result<()> {
    let (file, a, b, offer) = fixture("replay")?;
    let original = a.assets(1)?;
    let sibling = a.create_role(role("C")?, 2, None, |_, role, _| Ok(role.id))?;
    assert!(a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)?);
    assert!(!a.list_auction(1, SOURCE, offer, 17, 20, 10, |_, _, _| unreachable!())?);
    assert!(
        a.list_auction(1, SOURCE, offer, 17, 21, 10, escrow)
            .is_err()
    );
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    assert!(
        a.buy_auction(sibling, SOURCE, 17, 11, |_, _, _, _| unreachable!())
            .is_err()
    );
    assert!(b.buy_auction(1, SOURCE, 17, 11, pay).is_err());
    assert!(a.cancel_auction(sibling, SOURCE, 11).is_err());
    assert!(b.buy_auction(2, SOURCE, 17, 19, pay)?);
    let history = [AuctionSale {
        template: 901,
        quantity: 4,
        total: 17,
        sold_at: 19,
    }];
    assert_eq!(a.auction_history(901)?, history);
    assert!(a.my_auctions(sibling, 19)?.is_empty());
    assert!(a.auction(sibling, SOURCE, 19).is_err());
    assert!(a.claim_auction(sibling, SOURCE, 19, grant).is_err());
    assert!(b.claim_auction(1, SOURCE, 19, grant).is_err());
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    assert!(b.delete_role(0, "B", |_| Ok(())).is_err());
    drop((a, b));

    let (a, b) = open(&file)?;
    assert_eq!(b.auction_history(901)?, history);
    assert!(a.claim_auction(1, SOURCE, 21, grant)?);
    assert!(!a.claim_auction(1, SOURCE, 21, |_, _, _| unreachable!())?);
    assert_eq!(a.assets(1)?.gold, original.gold + 17);
    a.delete_role(0, "A", |_| Ok(()))?;
    assert!(!b.buy_auction(2, SOURCE, 17, 21, |_, _, _, _| unreachable!())?);
    assert_eq!(b.assets(2)?.gold, 83);
    assert!(b.claim_auction(2, SOURCE, 21, grant)?);
    assert!(!b.claim_auction(2, SOURCE, 21, |_, _, _| unreachable!())?);
    assert_eq!(b.assets(2)?.items, original.items);
    b.delete_role(0, "B", |_| Ok(()))?;
    let replacement = a.create_role(role("A")?, 2, None, |_, role, _| Ok(role.id))?;
    let changed = prepare(&a, replacement)?;
    assert!(
        a.list_auction(replacement, SOURCE, changed, 17, 40, 22, escrow)
            .is_err()
    );
    assert!(a.my_auctions(replacement, 22)?.is_empty());
    assert!(a.list_auction(replacement, "new", changed, 17, 40, 22, escrow)?);
    assert_eq!(a.auction_history(901)?, history);
    Ok(())
}

#[test]
fn auction_favorites_follow_only_the_persistent_character() -> Result<()> {
    let (file, a, b, _) = fixture("favorites")?;
    let sibling = a.create_role(role("C")?, 2, None, |_, role, _| Ok(role.id))?;
    assert!(a.set_auction_favorite(1, 902, true)?);
    assert!(a.set_auction_favorite(1, 901, true)?);
    assert!(a.set_auction_favorite(sibling, 901, true)?);
    assert!(b.set_auction_favorite(1, 902, false).is_err());
    assert!(b.auction_favorites(1).is_err());
    assert!(b.auction_favorites(2)?.is_empty());
    drop((a, b));
    let (a, _b) = open(&file)?;
    assert_eq!(a.auction_favorites(1)?, [902, 901]);
    assert_eq!(a.auction_favorites(sibling)?, [901]);
    a.delete_role(0, "A", |_| Ok(()))?;
    let replacement = a.create_role(role("A")?, 2, None, |_, role, _| Ok(role.id))?;
    assert!(a.auction_favorites(replacement)?.is_empty());
    assert_eq!(a.auction_favorites(sibling)?, [901]);
    let db = Connection::open(&file.0)?;
    let count: u32 = db.query_row(
        "SELECT count(*) FROM auction_favorites WHERE character_id=1",
        [],
        |row| row.get(0),
    )?;
    assert_eq!(count, 0);
    Ok(())
}

#[test]
fn auction_failures_restore_the_asset_and_its_receipt_together() -> Result<()> {
    let (file, a, b, offer) = fixture("rollback")?;
    let db = Connection::open(&file.0)?;
    let fail = |when: &str| {
        db.execute_batch(&format!(
        "CREATE TRIGGER fail_auction {when} ON auction_orders BEGIN SELECT RAISE(ABORT,'late'); END;"
    ))
    };
    let original = a.assets(1)?;
    fail("AFTER INSERT")?;
    assert!(
        a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)
            .is_err()
    );
    assert_eq!(a.assets(1)?, original);
    assert!(a.active_auctions(10)?.is_empty());
    db.execute_batch("DROP TRIGGER fail_auction")?;
    assert!(
        a.list_auction(1, SOURCE, offer, 17, 20, 10, |bag, _, _| Ok(
            bag.items[0].clone()
        ))
        .is_err()
    );
    assert!(a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)?);
    let before = b.assets(2)?;
    fail("AFTER UPDATE OF state")?;
    assert!(b.buy_auction(2, SOURCE, 17, 11, pay).is_err());
    assert!(a.auction_history(901)?.is_empty());
    assert_eq!(b.assets(2)?, before);
    assert_eq!(a.auction(1, SOURCE, 11)?.state, AuctionState::Open);
    db.execute_batch("DROP TRIGGER fail_auction")?;
    assert!(
        b.buy_auction(2, SOURCE, 17, 11, |_, _, _, _| Ok(()))
            .is_err()
    );
    assert!(b.buy_auction(2, SOURCE, 17, 11, pay)?);
    let paid = [a.assets(1)?, b.assets(2)?];
    fail("AFTER UPDATE OF item_claimed,gold_claimed")?;
    assert!(b.claim_auction(2, SOURCE, 11, grant).is_err());
    assert!(a.claim_auction(1, SOURCE, 11, grant).is_err());
    assert_eq!([a.assets(1)?, b.assets(2)?], paid);
    let sold = b.auction(2, SOURCE, 11)?;
    assert!(!sold.item_claimed && !sold.gold_claimed);
    db.execute_batch("DROP TRIGGER fail_auction")?;
    assert!(b.claim_auction(2, SOURCE, 11, |_, _, _| Ok(())).is_err());
    assert!(a.claim_auction(1, SOURCE, 11, |_, _, _| Ok(())).is_err());
    assert!(a.claim_auction(1, SOURCE, 11, grant)?);
    assert!(b.claim_auction(2, SOURCE, 11, grant)?);
    Ok(())
}

#[test]
fn auction_concurrent_buyers_and_repeated_claims_commit_once() -> Result<()> {
    let (file, a, b, offer) = fixture("race")?;
    b.create_role(role("C")?, 2, None, |_, _, _| Ok(()))?;
    b.edit_assets(3, 0, |bag, _| {
        bag.gold = 100;
        Ok(())
    })?;
    let (_, other) = open(&file)?;
    assert!(a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)?);
    let start = Barrier::new(2);
    let (first, second) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other.buy_auction(3, SOURCE, 17, 11, pay)
        });
        start.wait();
        let result = b.buy_auction(2, SOURCE, 17, 11, pay);
        (result, worker.join().unwrap())
    });
    let winner = match (first, second) {
        (Ok(true), Err(_)) => 2,
        (Err(_), Ok(true)) => 3,
        results => panic!("成交结果异常 {results:?}"),
    };
    assert_eq!(a.auction(1, SOURCE, 11)?.buyer, Some(winner));
    assert_eq!(b.assets(winner)?.gold, 83);
    assert_eq!(b.assets(5 - winner)?.gold, 100);
    assert!(b.claim_auction(5 - winner, SOURCE, 11, grant).is_err());
    let (first, second) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other.claim_auction(winner, SOURCE, 11, grant)
        });
        start.wait();
        let result = b.claim_auction(winner, SOURCE, 11, grant);
        (result, worker.join().unwrap())
    });
    assert_ne!(first?, second?);
    assert_eq!(b.assets(winner)?.items.len(), 1);
    Ok(())
}

#[test]
fn auction_first_observed_deadline_survives_clock_rollback_and_failed_grant() -> Result<()> {
    for operation in ["list", "public", "own", "detail", "buy", "cancel", "claim"] {
        let (_file, a, b, offer) = fixture(operation)?;
        let original = a.assets(1)?;
        assert!(a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)?);
        match operation {
            "list" => {
                assert!(!a.list_auction(1, SOURCE, offer, 17, 20, 20, |_, _, _| unreachable!())?)
            }
            "public" => assert!(b.active_auctions(20)?.is_empty()),
            "own" => assert_eq!(a.my_auctions(1, 20)?[0].state, AuctionState::Expired),
            "detail" => assert!(b.auction(2, SOURCE, 20).is_err()),
            "buy" => assert!(b.buy_auction(2, SOURCE, 17, 20, pay).is_err()),
            "cancel" => assert!(a.cancel_auction(1, SOURCE, 20).is_err()),
            "claim" => assert!(
                a.claim_auction(1, SOURCE, 20, |bag, role, claim| {
                    grant(bag, role, claim)?;
                    anyhow::bail!("入包预检失败")
                })
                .is_err()
            ),
            _ => unreachable!(),
        }
        assert_eq!(a.auction(1, SOURCE, 19)?.state, AuctionState::Expired);
        assert!(a.active_auctions(19)?.is_empty());
        assert!(b.buy_auction(2, SOURCE, 17, 19, pay).is_err());
        assert_eq!(b.assets(2)?.gold, 100);
        assert!(a.assets(1)?.items.is_empty());
        assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
        assert!(a.claim_auction(1, SOURCE, 19, grant)?);
        assert_eq!(a.assets(1)?.items, original.items);
        assert!(!a.claim_auction(1, SOURCE, 21, grant)?);
        a.delete_role(0, "A", |_| Ok(()))?;
    }
    Ok(())
}

#[test]
fn auction_expiry_retries_only_the_unfinished_batches_of_the_bound_account() -> Result<()> {
    let (file, a, b, offer) = fixture("batch")?;
    assert!(a.list_auction(1, SOURCE, offer, 17, 20, 10, escrow)?);
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "WITH RECURSIVE ids(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM ids WHERE n<130)
         INSERT INTO auction_orders(source,seller,offer,item,total,expires_at,state)
         SELECT printf('more-%03d',n),seller,json_set(offer,'$.id',n),json_set(item,'$.id',n),
                total,expires_at,state FROM auction_orders,ids;
         CREATE TRIGGER fail_batch AFTER UPDATE ON auction_orders WHEN NEW.source='more-130'
         BEGIN SELECT RAISE(ABORT,'batch'); END;",
    )?;
    assert_eq!(b.expire_auctions(20)?, 0);
    assert_eq!(a.expire_auctions(19)?, 0);
    assert!(a.expire_auctions(20).is_err());
    db.execute_batch("DROP TRIGGER fail_batch")?;
    assert_eq!(a.expire_auctions(20)?, 2);
    assert_eq!(a.expire_auctions(20)?, 0);
    assert!(a.active_auctions(19)?.is_empty());
    Ok(())
}

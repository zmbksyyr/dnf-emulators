use anyhow::{Context, Result, ensure};
use game::{
    Role,
    accounts::AccountId,
    collection_box::{Slot, Snapshot},
    inventory::{AssetRepository, Assets, BAG_MATERIAL_SLOTS, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{Database, Store};
use std::path::PathBuf;

const SLOT: Slot = Slot {
    box_id: 1,
    position: 0,
    template: 901,
};
const NOW: u64 = 100;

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
    let database = Database::open_with_secondary(
        &file.0,
        AccountId(17),
        &[(role("A")?, None)],
        false,
        Some(AccountId(23)),
        None,
    )?;
    Ok((database.bind(AccountId(17))?, database.bind(AccountId(23))?))
}

fn fixture(name: &str) -> Result<(Scratch, Store, Store)> {
    let file = Scratch(std::env::temp_dir().join(format!(
        "store-collection-{name}-{}.sqlite",
        std::process::id()
    )));
    let (a, b) = open(&file)?;
    assert_eq!(b.create_role(role("B")?, 1, None, |_, r, _| Ok(r.id))?, 2);
    assert_eq!(a.create_role(role("C")?, 2, None, |_, r, _| Ok(r.id))?, 3);
    a.edit_assets(1, 0, |bag, _| {
        bag.items.push(Item {
            id: bag.next_item_id,
            origin_character: 1,
            template: SLOT.template,
            quantity: 3,
            position: Position::bag(120)?,
            metadata: serde_json::json!({"marker":17}),
            durability: None,
            sort_locked: false,
            trade_lock_until: Some(NOW),
        });
        bag.next_item_id += 1;
        Ok(())
    })?;
    Ok((file, a, b))
}

fn offer(bag: &Assets, slot: u16) -> StackOffer {
    let item = bag
        .items
        .iter()
        .find(|item| item.position == Position::bag(slot).unwrap())
        .unwrap();
    StackOffer {
        character: bag.character,
        revision: bag.revision,
        slot,
        origin_character: item.origin_character,
        id: item.id,
        template: item.template,
        stack: item.quantity,
        quantity: 1,
    }
}

// 仓储无资源依赖；在领域层另测真实目录、原生背包页和锁。这里专测事务的独立候选核验。
fn debit(bag: &mut Assets, _: &Role, _: Slot, offer: StackOffer) -> Result<Item> {
    let index = bag
        .items
        .iter()
        .position(|item| item.position == Position::bag(offer.slot).unwrap())
        .context("来源不存在")?;
    if bag.items[index].quantity == 1 {
        return Ok(bag.items.remove(index));
    }
    let mut item = bag.items[index].clone();
    item.quantity = 1;
    item.origin_character = bag.character;
    item.id = bag.next_item_id;
    bag.next_item_id += 1;
    bag.items[index].quantity -= 1;
    Ok(item)
}

fn receive(bag: &mut Assets, _: &Role, _: Slot, mut item: Item) -> Result<()> {
    item.position = BAG_MATERIAL_SLOTS
        .map(|slot| Position::bag(slot).unwrap())
        .find(|position| !bag.items.iter().any(|item| item.position == *position))
        .context("主包满")?;
    bag.items.push(item);
    bag.items.sort_by_key(|item| item.position);
    Ok(())
}

fn project(_: &Role, _: &Assets, snapshot: &Snapshot) -> Result<Snapshot> {
    Ok(snapshot.clone())
}

#[test]
fn collection_box_equal_numeric_ids_from_two_origins_remain_independent() -> Result<()> {
    let (file, a, b) = fixture("distinct-origins")?;
    let first = a.edit_assets(1, a.assets(1)?.revision, |bag, _| {
        bag.items[0].quantity = 1;
        bag.items[0].sort_locked = true;
        Ok(())
    })?;
    let other_slot = Slot {
        position: 1,
        template: 902,
        ..SLOT
    };
    let second = a.edit_assets(3, 0, |bag, _| {
        bag.items.push(Item {
            id: bag.next_item_id,
            origin_character: 3,
            template: other_slot.template,
            quantity: 1,
            position: Position::bag(120)?,
            metadata: serde_json::json!({"marker":19}),
            durability: None,
            sort_locked: true,
            trade_lock_until: None,
        });
        bag.next_item_id += 1;
        Ok(())
    })?;
    assert_eq!(first.items[0].identity(), (1, 1));
    assert_eq!(second.items[0].identity(), (3, 1));
    a.deposit_collection_item(SLOT, 0, offer(&first, 120), NOW, debit, project)?;
    let both =
        a.deposit_collection_item(other_slot, 1, offer(&second, 120), NOW, debit, project)?;
    assert_eq!(both.revision, 2);
    assert_eq!(both.items.len(), 2);
    assert_eq!(both.items[0].item, first.items[0]);
    assert_eq!(both.items[1].item, second.items[0]);
    drop((a, b));

    let (a, _) = open(&file)?;
    assert_eq!(a.collection_box()?, both);
    let remaining =
        a.withdraw_collection_item(3, a.assets(3)?.revision, 2, SLOT, NOW, receive, project)?;
    assert_eq!(remaining.items, [both.items[1].clone()]);
    a.withdraw_collection_item(
        3,
        a.assets(3)?.revision,
        3,
        other_slot,
        NOW,
        receive,
        project,
    )?;
    let together = a.assets(3)?;
    let mut second_item = second.items[0].clone();
    second_item.position = Position::bag(121)?;
    assert_eq!(
        together.items,
        [first.items[0].clone(), second_item.clone()]
    );
    assert_eq!(together.next_item_id, second.next_item_id);
    assert_eq!(
        a.collection_box()?,
        Snapshot {
            revision: 4,
            items: vec![]
        }
    );

    // 同一领取角色再次托管，不改变实际编号或制造新的实例。
    a.deposit_collection_item(SLOT, 4, offer(&together, 120), NOW, debit, project)?;
    let current = a.assets(3)?;
    let restored =
        a.deposit_collection_item(other_slot, 5, offer(&current, 121), NOW, debit, project)?;
    assert_eq!(restored.items[0].item, first.items[0]);
    assert_eq!(restored.items[1].item, second_item);
    assert!(restored.items.iter().all(|held| held.deposited_by == 3));
    a.withdraw_collection_item(
        1,
        a.assets(1)?.revision,
        6,
        other_slot,
        NOW,
        receive,
        project,
    )?;
    a.withdraw_collection_item(3, a.assets(3)?.revision, 7, SLOT, NOW, receive, project)?;
    assert_eq!(a.assets(1)?.items, second.items);
    assert_eq!(a.assets(3)?.items, first.items);
    assert_eq!(
        a.collection_box()?,
        Snapshot {
            revision: 8,
            items: vec![]
        }
    );
    Ok(())
}

#[test]
fn collection_box_shared_custody_preserves_identity_and_rejects_old_revisions() -> Result<()> {
    let (file, a, b) = fixture("shared")?;
    let before = a.assets(1)?;
    assert_eq!(a.collection_box()?, Snapshot::default());
    let first = a.deposit_collection_item(SLOT, 0, offer(&before, 120), NOW, debit, project)?;
    assert_eq!(first.revision, 1);
    let held = first.items[0].clone();
    assert_eq!(
        (held.deposited_by, held.item.identity(), held.item.quantity),
        (1, (1, 2), 1)
    );
    assert_eq!(held.item.metadata, before.items[0].metadata);
    assert_eq!(held.item.trade_lock_until, before.items[0].trade_lock_until);
    assert_eq!(a.assets(1)?.items[0].quantity, 2);
    assert_eq!(b.collection_box()?, Snapshot::default());
    assert!(
        b.deposit_collection_item(SLOT, 0, offer(&a.assets(1)?, 120), NOW, debit, project)
            .is_err()
    );
    assert!(
        a.withdraw_collection_item(2, b.assets(2)?.revision, 1, SLOT, NOW, receive, project)
            .is_err()
    );
    assert_eq!(a.collection_box()?, first);
    assert!(
        a.deposit_collection_item(SLOT, 1, offer(&a.assets(1)?, 120), NOW, debit, project)
            .is_err()
    );
    drop((a, b));

    let (a, b) = open(&file)?;
    assert_eq!(a.collection_box()?, first);
    a.delete_role(0, "A", |_| Ok(()))?;
    assert_eq!(a.collection_box()?, first);
    let role = a.assets(3)?;
    let empty = a.withdraw_collection_item(3, role.revision, 1, SLOT, NOW, receive, project)?;
    assert_eq!(
        empty,
        Snapshot {
            revision: 2,
            items: vec![]
        }
    );
    let receiver = a.assets(3)?;
    assert_eq!(receiver.items, [held.item.clone()]);
    let redeposit =
        a.deposit_collection_item(SLOT, 2, offer(&receiver, 120), NOW, debit, project)?;
    assert_eq!(redeposit.revision, 3);
    assert_eq!(redeposit.items[0].deposited_by, 3);
    assert_eq!(redeposit.items[0].item, held.item);
    let latest = a.assets(3)?;
    assert!(
        a.withdraw_collection_item(3, role.revision, 3, SLOT, NOW, receive, project)
            .is_err()
    );
    assert!(
        a.withdraw_collection_item(3, latest.revision, 1, SLOT, NOW, receive, project)
            .is_err()
    );
    assert!(
        a.withdraw_collection_item(
            3,
            latest.revision,
            3,
            Slot {
                template: 902,
                ..SLOT
            },
            NOW,
            receive,
            project
        )
        .is_err()
    );
    assert_eq!(a.collection_box()?, redeposit);
    assert_eq!(a.assets(3)?, latest);
    assert_eq!(b.collection_box()?, Snapshot::default());
    a.withdraw_collection_item(3, latest.revision, 3, SLOT, NOW, receive, project)?;
    assert_eq!(a.assets(3)?.items, [held.item]);
    assert_eq!(a.collection_box()?.revision, 4);
    Ok(())
}

#[test]
fn collection_box_full_bag_wrong_candidate_and_late_error_are_atomic() -> Result<()> {
    let (file, a, _b) = fixture("rollback")?;
    let before = a.assets(1)?;
    let request = offer(&before, 120);
    assert!(
        a.deposit_collection_item(
            SLOT,
            0,
            request,
            NOW,
            |bag, role, slot, offer| {
                bag.gold += 1;
                debit(bag, role, slot, offer)
            },
            project
        )
        .is_err()
    );
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "CREATE TRIGGER box_late_failure BEFORE INSERT ON collection_box_items
        BEGIN SELECT RAISE(ABORT,'box insert failed'); END;",
    )?;
    assert!(
        a.deposit_collection_item(SLOT, 0, request, NOW, debit, project)
            .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    assert_eq!(a.collection_box()?, Snapshot::default());
    db.execute_batch("DROP TRIGGER box_late_failure")?;
    let held = a.deposit_collection_item(SLOT, 0, request, NOW, debit, project)?;
    let receiver = a.edit_assets(3, 0, |bag, _| {
        for slot in BAG_MATERIAL_SLOTS {
            bag.items.push(Item {
                position: Position::bag(slot)?,
                origin_character: 3,
                id: bag.next_item_id,
                template: SLOT.template,
                quantity: 1,
                metadata: serde_json::Value::Null,
                durability: None,
                sort_locked: false,
                trade_lock_until: None,
            });
            bag.next_item_id += 1;
        }
        Ok(())
    })?;
    assert!(
        a.withdraw_collection_item(3, receiver.revision, 1, SLOT, NOW, receive, project)
            .is_err()
    );
    assert_eq!(a.assets(3)?, receiver);
    assert_eq!(a.collection_box()?, held);
    let available = a.edit_assets(3, receiver.revision, |bag, _| {
        ensure!(bag.items.pop().is_some(), "测试没有物品");
        Ok(())
    })?;
    assert!(
        a.withdraw_collection_item(
            3,
            available.revision,
            1,
            SLOT,
            NOW,
            |bag, role, slot, mut item| {
                item.metadata = serde_json::Value::Null;
                receive(bag, role, slot, item)
            },
            project
        )
        .is_err()
    );
    assert!(
        a.withdraw_collection_item(
            3,
            available.revision,
            1,
            SLOT,
            NOW,
            receive,
            |_, _, _| -> Result<()> { anyhow::bail!("late projection failed") }
        )
        .is_err()
    );
    assert_eq!(a.assets(3)?, available);
    assert_eq!(a.collection_box()?, held);
    a.withdraw_collection_item(3, available.revision, 1, SLOT, NOW, receive, project)?;
    let current = a.assets(3)?;
    assert_eq!(current.items.len(), receiver.items.len());
    assert_eq!(
        current.items.last().unwrap().identity(),
        held.items[0].item.identity()
    );
    assert_eq!(
        current.items.last().unwrap().metadata,
        held.items[0].item.metadata
    );
    assert!(
        a.withdraw_collection_item(3, current.revision, 1, SLOT, NOW, receive, project)
            .is_err()
    );
    assert_eq!(a.assets(3)?, current);
    Ok(())
}

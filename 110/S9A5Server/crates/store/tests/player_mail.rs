use anyhow::Result;
use game::{
    Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{ContactAction, Database, MailAttachment, MailState, PlayerMailState, Store};
use std::{path::PathBuf, sync::Barrier};

const SOURCE: &str = "寄件 1";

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

fn fixture(name: &str) -> Result<(Scratch, Store, Store, StackOffer)> {
    let file = Scratch(std::env::temp_dir().join(format!(
        "store-player-mail-{name}-{}.sqlite",
        std::process::id()
    )));
    let (a, b) = open(&file)?;
    b.create_role(role("B")?, 1, None, |_, _, _| Ok(()))?;
    a.create_role(role("C")?, 2, None, |_, _, _| Ok(()))?;
    let saved = a.edit_assets(1, 0, |bag, _| {
        bag.items.push(Item {
            id: bag.next_item_id,
            origin_character: 1,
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
    let offer = StackOffer {
        character: 1,
        revision: saved.revision,
        slot: 120,
        origin_character: 1,
        id: saved.items[0].id,
        template: 901,
        stack: 4,
        quantity: 4,
    };
    Ok((file, a, b, offer))
}

// 仓储只验证原物和事务。真实拆分、合堆和容量由应用用例覆盖。
fn debit(bag: &mut Assets, _: &Role, _: StackOffer) -> Result<Item> {
    Ok(bag.items.remove(0))
}

fn grant(bag: &mut Assets, _: &Role, item: Item) -> Result<()> {
    bag.items.push(item);
    Ok(())
}

#[test]
fn player_mail_checks_recipient_and_block_before_debit_but_not_afterwards() -> Result<()> {
    let (file, a, b, offer) = fixture("contacts")?;
    let before = a.assets(1)?;
    for target in [1, 99] {
        assert!(
            a.send_player_mail(1, target, SOURCE, offer, 20, 10, |_, _, _| unreachable!())
                .is_err()
        );
    }
    assert!(
        b.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)
            .is_err()
    );
    assert!(
        a.send_player_mail(1, 2, SOURCE, offer, 20, 20, debit)
            .is_err()
    );
    let stale = StackOffer {
        revision: offer.revision - 1,
        ..offer
    };
    assert!(
        a.send_player_mail(1, 2, SOURCE, stale, 20, 10, |_, _, _| unreachable!())
            .is_err()
    );
    b.change_contact(2, &a, 1, ContactAction::Block)?;
    assert!(
        a.send_player_mail(1, 2, SOURCE, offer, 20, 10, |_, _, _| unreachable!())
            .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    b.change_contact(2, &a, 1, ContactAction::Unblock)?;
    assert!(a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)?);
    b.change_contact(2, &a, 1, ContactAction::Block)?;
    assert!(!a.send_player_mail(1, 2, SOURCE, offer, 20, 11, |_, _, _| unreachable!())?);
    assert!(
        a.send_player_mail(1, 3, SOURCE, offer, 20, 11, debit)
            .is_err()
    );
    assert!(
        a.send_player_mail(1, 2, SOURCE, offer, 21, 11, debit)
            .is_err()
    );
    let changed = StackOffer {
        quantity: 3,
        ..offer
    };
    assert!(
        a.send_player_mail(1, 2, SOURCE, changed, 20, 11, debit)
            .is_err()
    );
    assert!(a.assets(1)?.items.is_empty());
    assert_eq!(a.my_player_mail(1, 11)?, b.my_player_mail(2, 11)?);
    assert!(a.my_player_mail(3, 21)?.is_empty());
    assert!(a.player_mail(3, SOURCE, 21).is_err());
    assert!(a.claim_player_mail(3, SOURCE, 21, grant).is_err());
    assert!(a.claim_player_mail(1, SOURCE, 11, grant).is_err());
    assert!(a.claim_player_mail(2, SOURCE, 11, grant).is_err());
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    assert!(b.delete_role(0, "B", |_| Ok(())).is_err());
    assert!(b.claim_player_mail(2, SOURCE, 19, grant)?);
    assert_eq!(b.assets(2)?.items, before.items);
    drop((a, b));

    let (a, b) = open(&file)?;
    assert!(!b.claim_player_mail(2, SOURCE, 30, |_, _, _| unreachable!())?);
    assert_eq!(
        a.player_mail(1, SOURCE, 30)?.state,
        PlayerMailState::Claimed
    );
    assert!(a.claim_player_mail(1, SOURCE, 30, grant).is_err());
    b.delete_role(0, "B", |_| Ok(()))?;
    let replacement = b.create_role(role("B")?, 1, None, |_, role, _| Ok(role.id))?;
    assert_ne!(replacement, 2);
    assert!(b.my_player_mail(replacement, 10)?.is_empty());
    assert!(b.claim_player_mail(replacement, SOURCE, 10, grant).is_err());
    assert!(!a.send_player_mail(1, 2, SOURCE, offer, 20, 30, |_, _, _| unreachable!())?);
    assert!(
        a.send_player_mail(1, replacement, SOURCE, offer, 20, 10, debit)
            .is_err()
    );
    a.delete_role(0, "A", |_| Ok(()))?;
    Ok(())
}

#[test]
fn player_mail_between_siblings_keeps_system_mail_with_the_same_source() -> Result<()> {
    let (_file, a, b, offer) = fixture("siblings")?;
    // 两类信件共用一个合法的来源键，系统信件不允许空白。
    let source = "寄件-1";
    let system = MailAttachment {
        template: 902,
        quantity: 7,
        expires_at: 100,
    };
    assert!(a.deliver_mail(3, source, system, 10)?);
    assert!(a.send_player_mail(1, 3, source, offer, 20, 10, debit)?);
    assert!(b.player_mail(2, source, 20).is_err());
    assert_eq!(b.expire_player_mail(20)?, 0);
    assert!(a.claim_player_mail(3, source, 19, grant)?);
    assert_eq!(a.assets(3)?.items[0].identity(), (1, offer.id));
    assert_eq!(a.expire_player_mail(100)?, 0);
    assert_eq!(a.mail(3, source)?.state, MailState::Pending);
    assert_eq!(a.pending_mail(3, 19)?, [(source.to_string(), system)]);
    assert_eq!(a.expire_due_mail(100)?, 1);
    assert_eq!(
        a.player_mail(3, source, 100)?.state,
        PlayerMailState::Claimed
    );
    Ok(())
}

#[test]
fn player_mail_expiry_is_durable_even_if_returning_the_item_fails() -> Result<()> {
    for first in ["send", "detail", "inbox", "receive", "return", "sweep"] {
        let (_file, a, b, offer) = fixture(first)?;
        let before = a.assets(1)?;
        assert!(a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)?);
        b.change_contact(2, &a, 1, ContactAction::Block)?;
        assert_eq!(b.expire_player_mail(19)?, 0);
        assert_eq!(a.expire_player_mail(20)?, 0);
        match first {
            "send" => assert!(!a.send_player_mail(
                1,
                2,
                SOURCE,
                offer,
                20,
                20,
                |_, _, _| unreachable!()
            )?),
            "detail" => assert_eq!(
                a.player_mail(1, SOURCE, 20)?.state,
                PlayerMailState::Returning
            ),
            "inbox" => assert_eq!(
                b.my_player_mail(2, 20)?[0].state,
                PlayerMailState::Returning
            ),
            "receive" => assert!(b.claim_player_mail(2, SOURCE, 20, grant).is_err()),
            "return" => assert!(
                a.claim_player_mail(1, SOURCE, 20, |bag, role, item| {
                    grant(bag, role, item)?;
                    anyhow::bail!("入包预检失败")
                })
                .is_err()
            ),
            "sweep" => assert_eq!(b.expire_player_mail(20)?, 1),
            _ => unreachable!(),
        }
        assert_eq!(b.expire_player_mail(20)?, 0);
        assert_eq!(
            b.player_mail(2, SOURCE, 19)?.state,
            PlayerMailState::Returning
        );
        assert!(b.claim_player_mail(2, SOURCE, 19, grant).is_err());
        assert!(b.assets(2)?.items.is_empty());
        assert!(a.assets(1)?.items.is_empty());
        assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
        b.delete_role(0, "B", |_| Ok(()))?;
        let replacement = b.create_role(role("B")?, 1, None, |_, role, _| Ok(role.id))?;
        assert!(b.my_player_mail(replacement, 19)?.is_empty());
        assert!(a.claim_player_mail(1, SOURCE, 19, grant)?);
        assert_eq!(a.assets(1)?.items, before.items);
        assert!(!a.claim_player_mail(1, SOURCE, 30, |_, _, _| unreachable!())?);
        assert_eq!(
            a.player_mail(1, SOURCE, 19)?.state,
            PlayerMailState::Returned
        );
        a.delete_role(0, "A", |_| Ok(()))?;
    }
    Ok(())
}

#[test]
fn player_mail_late_write_failures_leave_the_original_owner_and_receipt_intact() -> Result<()> {
    let (file, a, b, offer) = fixture("rollback")?;
    let db = Connection::open(&file.0)?;
    let before = a.assets(1)?;
    db.execute_batch(
        "CREATE TRIGGER fail_send AFTER INSERT ON player_mail
                      BEGIN SELECT RAISE(ABORT,'send'); END;",
    )?;
    assert!(
        a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)
            .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    assert!(b.my_player_mail(2, 10)?.is_empty());
    db.execute_batch("DROP TRIGGER fail_send;
                      CREATE TRIGGER fail_claim AFTER UPDATE OF state ON player_mail
                      WHEN NEW.state IN ('claimed','returned') BEGIN SELECT RAISE(ABORT,'claim'); END;")?;
    assert!(a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)?);
    let waiting = [a.assets(1)?, b.assets(2)?];
    assert!(b.claim_player_mail(2, SOURCE, 19, grant).is_err());
    assert_eq!(
        b.player_mail(2, SOURCE, 19)?.state,
        PlayerMailState::Pending
    );
    assert!(a.claim_player_mail(1, SOURCE, 20, grant).is_err());
    assert_eq!(
        a.player_mail(1, SOURCE, 19)?.state,
        PlayerMailState::Returning
    );
    assert_eq!([a.assets(1)?, b.assets(2)?], waiting);
    db.execute_batch("DROP TRIGGER fail_claim")?;
    assert!(
        a.claim_player_mail(1, SOURCE, 20, |_, _, _| Ok(()))
            .is_err()
    );
    assert!(a.claim_player_mail(1, SOURCE, 20, grant)?);
    assert_eq!(a.assets(1)?.items, before.items);
    Ok(())
}

#[test]
fn player_mail_expiry_resumes_after_a_late_batch_failure() -> Result<()> {
    let (file, a, b, offer) = fixture("batch")?;
    assert!(a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)?);
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "WITH RECURSIVE ids(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM ids WHERE n<131)
         INSERT INTO player_mail(source,sender,recipient,offer,item,expires_at,state)
         SELECT printf('extra-%03d',n),sender,recipient,json_set(offer,'$.id',n),json_set(item,'$.id',n),
                CASE n WHEN 131 THEN 21 ELSE expires_at END,state FROM player_mail,ids;
         CREATE TRIGGER stop_batch AFTER UPDATE ON player_mail WHEN NEW.source='extra-130'
         BEGIN SELECT RAISE(ABORT,'batch'); END;",
    )?;
    assert_eq!(a.expire_player_mail(20)?, 0);
    assert!(b.expire_player_mail(20).is_err());
    db.execute_batch("DROP TRIGGER stop_batch")?;
    assert_eq!(b.expire_player_mail(20)?, 2);
    assert_eq!(b.expire_player_mail(20)?, 0);
    let mails = b.my_player_mail(2, 19)?;
    assert_eq!(mails.len(), 131);
    assert!(
        mails[..130]
            .iter()
            .all(|m| m.state == PlayerMailState::Returning)
    );
    assert_eq!(mails[130].state, PlayerMailState::Pending);
    assert_eq!(b.expire_player_mail(21)?, 1);
    Ok(())
}

#[test]
fn player_mail_concurrent_send_and_delivery_or_expiry_have_one_winner() -> Result<()> {
    let (file, a, b, offer) = fixture("race")?;
    let (other_a, other_b) = open(&file)?;
    let start = Barrier::new(2);
    let (first, second) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other_a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit)
        });
        start.wait();
        let result = a.send_player_mail(1, 2, SOURCE, offer, 20, 10, debit);
        (result, worker.join().unwrap())
    });
    assert_ne!(first?, second?);
    assert_eq!(a.assets(1)?.revision, offer.revision + 1);
    let (claim, expiry) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other_b.expire_player_mail(20)
        });
        start.wait();
        let result = b.claim_player_mail(2, SOURCE, 19, grant);
        (result, worker.join().unwrap())
    });
    match (claim, expiry?) {
        (Ok(true), 0) => {
            assert_eq!(
                b.player_mail(2, SOURCE, 21)?.state,
                PlayerMailState::Claimed
            );
            assert!(!b.claim_player_mail(2, SOURCE, 21, grant)?);
            assert!(a.claim_player_mail(1, SOURCE, 21, grant).is_err());
        }
        (Err(_), 1) => {
            assert_eq!(
                a.player_mail(1, SOURCE, 19)?.state,
                PlayerMailState::Returning
            );
            assert!(a.claim_player_mail(1, SOURCE, 21, grant)?);
            assert!(b.claim_player_mail(2, SOURCE, 19, grant).is_err());
        }
        outcome => panic!("收件与退件状态异常 {outcome:?}"),
    }
    let mut items = a.assets(1)?.items;
    items.extend(b.assets(2)?.items);
    assert_eq!(items.len(), 1);
    assert_eq!(items[0].identity(), (1, offer.id));
    assert_eq!(items[0].quantity, offer.quantity);
    Ok(())
}

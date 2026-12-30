use anyhow::{Result, ensure};
use game::{
    Repository, Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{
    ContactAction, Database, Store,
    mailbox::{Contents, Draft, Gift},
};
use std::path::PathBuf;

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

#[path = "mailbox_post/capacity.rs"]
mod capacity;
#[path = "mailbox_post/lifecycle.rs"]
mod lifecycle;
#[path = "mailbox_post/quota.rs"]
mod quota;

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

fn fixture(name: &str, count: u16) -> Result<(Scratch, Store, Store, Vec<StackOffer>)> {
    let file = Scratch(std::env::temp_dir().join(format!(
        "store-mailbox-post-{name}-{}.sqlite",
        std::process::id()
    )));
    let (a, b) = open(&file)?;
    b.create_role(role("B")?, 1, None, |_, _, _| Ok(()))?;
    a.create_role(role("C")?, 2, None, |_, _, _| Ok(()))?;
    let saved = a.edit_assets(1, 0, |bag, _| {
        bag.gold = 1000;
        for slot in 120..120 + count {
            bag.items.push(Item {
                id: bag.next_item_id,
                origin_character: 1,
                template: 901,
                quantity: u32::from(slot - 116),
                position: Position::bag(slot)?,
                metadata: serde_json::Value::Null,
                durability: None,
                sort_locked: false,
                trade_lock_until: None,
            });
            bag.next_item_id += 1;
        }
        Ok(())
    })?;
    let offers = saved
        .items
        .iter()
        .map(|item| StackOffer {
            character: 1,
            revision: saved.revision,
            slot: item.position.slot,
            origin_character: item.origin_character,
            id: item.id,
            template: item.template,
            stack: item.quantity,
            quantity: item.quantity,
        })
        .collect();
    Ok((file, a, b, offers))
}

fn draft(source: &str) -> Draft {
    Draft {
        source: source.into(),
        sender: 1,
        recipient: 2,
        sender_code: 1,
        sender_name: b"A".to_vec(),
        recipient_name: b"B".to_vec(),
        message: b"hello".to_vec(),
        display_time: 1,
        expires_at: 100,
        postage: 50,
        gold: 125,
    }
}

// 仓储测试提供无资源依赖的扣物候选。应用层使用 Assets::escrow_stack 校验目录、锁与实际报价。
fn debit(bag: &mut Assets, offer: StackOffer) -> Result<Item> {
    let position = Position::bag(offer.slot)?;
    let index = bag
        .items
        .iter()
        .position(|item| item.position == position)
        .unwrap();
    if offer.quantity == offer.stack {
        return Ok(bag.items.remove(index));
    }
    let mut item = bag.items[index].clone();
    item.origin_character = offer.character;
    item.id = bag.next_item_id;
    item.quantity = offer.quantity;
    bag.next_item_id += 1;
    bag.items[index].quantity -= offer.quantity;
    Ok(item)
}

fn receive(role: &Role, bag: &mut Assets, contents: &Contents) -> Result<()> {
    let mut item = match contents {
        Contents::Gold(value) => {
            bag.gold += i64::from(*value);
            return Ok(());
        }
        Contents::Escrow(item) => item.clone(),
        Contents::Grant(gift) => {
            let id = bag.next_item_id;
            bag.next_item_id += 1;
            Item {
                id,
                origin_character: role.id,
                template: gift.template,
                quantity: gift.quantity,
                position: Position::bag(120)?,
                metadata: serde_json::Value::Null,
                durability: None,
                sort_locked: false,
                trade_lock_until: None,
            }
        }
    };
    ensure!(
        !bag.items
            .iter()
            .any(|other| other.identity() == item.identity()),
        "实物已经存在"
    );
    item.position = (120..176)
        .map(|slot| Position::bag(slot).unwrap())
        .find(|position| !bag.items.iter().any(|other| other.position == *position))
        .ok_or_else(|| anyhow::anyhow!("测试背包满"))?;
    bag.items.push(item);
    Ok(())
}

fn count(db: &Connection, table: &str) -> Result<i64> {
    Ok(
        db.query_row(&format!("SELECT count(*) FROM {table}"), [], |row| {
            row.get(0)
        })?,
    )
}

#[test]
fn mailbox_post_exact_recipient_multi_escrow_and_replay() -> Result<()> {
    let (file, a, b, mut offers) = fixture("escrow", 2)?;
    offers[1].quantity = 2;
    let draft = draft("one-letter");
    let before = a.assets(1)?;
    assert_eq!(a.mail_recipient(1, "B")?.id, 2);
    assert_eq!(a.mail_recipient(1, "C")?.id, 3);
    for name in ["", "b", "B ", "A", "missing"] {
        assert!(a.mail_recipient(1, name).is_err());
    }
    assert!(b.mail_recipient(1, "B").is_err());
    assert!(
        b.post_player_letter(
            &draft,
            before.revision,
            &offers,
            10,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    b.change_contact(2, &a, 1, ContactAction::Block)?;
    assert!(a.mail_recipient(1, "B").is_err());
    assert!(
        a.post_player_letter(
            &draft,
            before.revision,
            &offers,
            10,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    b.change_contact(2, &a, 1, ContactAction::Unblock)?;
    let selected = a.mail_recipient(1, "B")?;
    b.change(2, |role| {
        role.name = "Renamed".into();
        Ok(())
    })?;
    assert!(
        a.post_player_letter(
            &draft,
            before.revision,
            &offers,
            10,
            debit,
            |_, recipient, _, _| {
                assert_eq!(recipient.name, "Renamed");
                ensure!(recipient.name == selected.name, "收件人名字变化");
                Ok(())
            }
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    b.change(2, |role| {
        role.name = "B".into();
        Ok(())
    })?;

    assert!(a.post_player_letter(
        &draft,
        before.revision,
        &offers,
        10,
        debit,
        |sender, recipient, old, candidate| {
            assert_eq!((sender.id, recipient.id), (1, 2));
            assert_eq!(recipient.name, "B");
            assert_eq!(old, &before);
            assert_eq!(candidate.gold, before.gold - 175);
            assert_eq!(candidate.items.len(), 1);
            assert_eq!(
                (candidate.items[0].id, candidate.items[0].quantity),
                (offers[1].id, 3)
            );
            assert_eq!(candidate.next_item_id, before.next_item_id + 1);
            Ok(())
        }
    )?);
    let saved = a.assets(1)?;
    assert_eq!((saved.revision, saved.gold), (before.revision + 1, 825));
    let db = Connection::open(&file.0)?;
    assert_eq!(count(&db, "mailbox_letters")?, 1);
    assert_eq!(count(&db, "mailbox_parts")?, 3);
    let mut query = db.prepare(
        "SELECT m.source,m.offer,m.item FROM mailbox_parts p
        JOIN player_mail m ON m.source=p.player_source ORDER BY p.id",
    )?;
    let rows = query
        .query_map([], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
            ))
        })?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    assert_eq!(rows.len(), 2);
    assert_eq!(rows[0].0, draft.source);
    assert_ne!(rows[0].0, rows[1].0);
    for (index, (_, raw_offer, raw_item)) in rows.iter().enumerate() {
        assert_eq!(
            serde_json::from_str::<StackOffer>(raw_offer)?,
            offers[index]
        );
        let item: Item = serde_json::from_str(raw_item)?;
        assert_eq!(
            (item.template, item.quantity),
            (offers[index].template, offers[index].quantity)
        );
        assert_eq!(
            item.id,
            if index == 0 {
                offers[0].id
            } else {
                before.next_item_id
            }
        );
        assert_eq!(item.origin_character, 1);
    }
    assert_eq!(
        db.query_row("SELECT gold FROM mailbox_parts WHERE gold>0", [], |row| row
            .get::<_, u32>(0))?,
        125
    );
    drop(query);
    drop(db);
    b.change_contact(2, &a, 1, ContactAction::Block)?;
    drop((a, b));
    let (a, b) = open(&file)?;
    assert!(!a.post_player_letter(
        &draft,
        before.revision,
        &offers,
        11,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    let mut changed = draft.clone();
    changed.gold += 1;
    assert!(
        a.post_player_letter(
            &changed,
            before.revision,
            &offers,
            11,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    changed = draft.clone();
    changed.recipient = 3;
    assert!(
        a.post_player_letter(
            &changed,
            before.revision,
            &offers,
            11,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    offers.swap(0, 1);
    assert!(
        a.post_player_letter(
            &draft,
            before.revision,
            &offers,
            11,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    assert!(
        a.post_player_letter(
            &draft,
            before.revision,
            &offers[..1],
            11,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, saved);
    b.change_contact(2, &a, 1, ContactAction::Unblock)?;
    assert_eq!(a.mail_recipient(1, "B")?.id, 2);
    a.create_role(role("B")?, 3, None, |_, _, _| Ok(()))?;
    assert!(a.mail_recipient(1, "B").is_err());
    changed = draft.clone();
    changed.source = "new-ambiguous-recipient".into();
    assert!(
        a.post_player_letter(
            &changed,
            saved.revision,
            &[],
            12,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, saved);
    Ok(())
}

#[test]
fn mailbox_post_rolls_back_late_failures_and_sends_gold_or_text_without_fake_items() -> Result<()> {
    let (file, a, _, offers) = fixture("rollback", 2)?;
    let before = a.assets(1)?;
    let request = draft("rollback-letter");
    let db = Connection::open(&file.0)?;
    let reject = |d: &Draft, revision, offers: &[StackOffer]| {
        a.post_player_letter(
            d,
            revision,
            offers,
            10,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!(),
        )
    };
    assert!(reject(&request, before.revision - 1, &[]).is_err());
    assert!(reject(&request, before.revision, &[offers[0], offers[0]]).is_err());
    let bad = StackOffer {
        quantity: 0,
        ..offers[0]
    };
    assert!(reject(&request, before.revision, &[bad]).is_err());
    let bad = StackOffer {
        id: offers[1].id,
        ..offers[0]
    };
    assert!(reject(&request, before.revision, &[bad]).is_err());
    let mut changed = request.clone();
    changed.gold = 1000;
    assert!(reject(&changed, before.revision, &offers).is_err());
    changed = request.clone();
    changed.recipient = 99;
    assert!(reject(&changed, before.revision, &offers).is_err());
    changed.recipient = 1;
    assert!(reject(&changed, before.revision, &offers).is_err());
    let mut calls = 0;
    assert!(
        a.post_player_letter(
            &request,
            before.revision,
            &offers,
            10,
            |bag, offer| {
                calls += 1;
                ensure!(calls != 2, "晚到的扣物失败");
                debit(bag, offer)
            },
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(calls, 2);
    assert!(
        a.post_player_letter(
            &request,
            before.revision,
            &offers,
            10,
            debit,
            |_, _, _, _| anyhow::bail!("下发预检失败")
        )
        .is_err()
    );
    db.execute_batch(
        "CREATE TRIGGER fail_part BEFORE INSERT ON mailbox_parts WHEN NEW.player_source IS NOT NULL
        BEGIN SELECT RAISE(ABORT,'mail-part failure'); END;",
    )?;
    assert!(
        a.post_player_letter(
            &request,
            before.revision,
            &offers,
            10,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    db.execute_batch("DROP TRIGGER fail_part")?;
    assert_eq!(a.assets(1)?, before);
    for table in ["mailbox_letters", "mailbox_parts", "player_mail"] {
        assert_eq!(count(&db, table)?, 0);
    }

    let mut gold = draft("gold-only");
    gold.message.clear();
    assert!(a.post_player_letter(
        &gold,
        before.revision,
        &[],
        10,
        |_, _| unreachable!(),
        |_, _, _, _| Ok(())
    )?);
    let snapshot = a.assets(1)?;
    assert_eq!(snapshot.gold, 825);
    assert_eq!(snapshot.items, before.items);
    assert!(!a.post_player_letter(
        &gold,
        before.revision,
        &[],
        11,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    let mut text = draft("text-only");
    text.gold = 0;
    text.recipient = 3;
    text.recipient_name = b"C".to_vec();
    assert!(a.post_player_letter(
        &text,
        snapshot.revision,
        &[],
        10,
        |_, _| unreachable!(),
        |_, _, _, _| Ok(())
    )?);
    let after_text = a.assets(1)?;
    assert_eq!(after_text.gold, 775);
    assert_eq!(after_text.items, before.items);
    let mut empty = text.clone();
    empty.source = "empty".into();
    empty.message.clear();
    assert!(reject(&empty, after_text.revision, &[]).is_err());
    assert_eq!(count(&db, "mailbox_letters")?, 2);
    assert_eq!(count(&db, "mailbox_parts")?, 1);
    assert_eq!(count(&db, "player_mail")?, 0);

    let old = StackOffer {
        revision: after_text.revision,
        ..offers[0]
    };
    assert!(
        a.send_player_mail(1, 2, "legacy-source", old, 100, 10, |bag, _, offer| debit(
            bag, offer
        ))?
    );
    let old_snapshot = a.assets(1)?;
    text.source = "legacy-source".into();
    assert!(reject(&text, old_snapshot.revision, &[]).is_err());
    assert_eq!(a.assets(1)?, old_snapshot);
    assert_eq!(count(&db, "mailbox_letters")?, 2);
    assert_eq!(count(&db, "player_mail")?, 1);
    Ok(())
}

#[test]
fn mailbox_post_ten_item_limit_keeps_gold_independent() -> Result<()> {
    let (file, a, _, offers) = fixture("limit", 11)?;
    let before = a.assets(1)?;
    let request = draft("ten-items");
    assert!(
        a.post_player_letter(
            &request,
            before.revision,
            &offers,
            10,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    assert!(a.post_player_letter(
        &request,
        before.revision,
        &offers[..10],
        10,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let after = a.assets(1)?;
    assert_eq!(
        (after.revision, after.gold, after.items.len()),
        (before.revision + 1, 825, 1)
    );
    let db = Connection::open(&file.0)?;
    assert_eq!(count(&db, "mailbox_letters")?, 1);
    assert_eq!(count(&db, "mailbox_parts")?, 11);
    assert_eq!(count(&db, "player_mail")?, 10);
    Ok(())
}

#[test]
fn mailbox_partial_extraction_cross_account_is_durable_and_replay_safe() -> Result<()> {
    let (file, a, b, offers) = fixture("partial-extract", 2)?;
    let request = draft("receive-parts");
    let revision = a.assets(1)?.revision;
    assert!(a.post_player_letter(&request, revision, &offers, 10, debit, |_, _, _, _| Ok(()))?);
    let sent = a.assets(1)?;
    assert!(a.mailbox(1, 11)?.is_empty() && a.mailbox(3, 11)?.is_empty());
    assert!(a.mailbox(2, 11).is_err());
    let inbox = b.mailbox(2, 11)?;
    assert_eq!(inbox.len(), 1);
    let letter = &inbox[0];
    assert_eq!(letter.sender_name, b"A");
    assert_eq!(letter.attachments.len(), 3);
    let gold = letter
        .attachments
        .iter()
        .find(|part| part.contents == Contents::Gold(125))
        .unwrap()
        .key;
    let item_keys: Vec<_> = letter
        .attachments
        .iter()
        .filter_map(|part| matches!(&part.contents, Contents::Escrow(_)).then_some(part.key))
        .collect();
    let initial = b.assets(2)?;
    assert!(
        a.extract_mailbox(1, &[item_keys[0]], 11, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert!(
        b.extract_mailbox(
            2,
            &[item_keys[0], item_keys[0]],
            11,
            receive,
            |_, _, _, _, _| Ok(())
        )
        .is_err()
    );
    assert!(b.remove_mailbox(2, &[letter.key], 11, |_| Ok(())).is_err());
    assert_eq!(b.assets(2)?, initial);
    b.extract_mailbox(
        2,
        &item_keys[..1],
        12,
        receive,
        |role, before, after, pairs, remaining| {
            assert_eq!(role.id, 2);
            assert_eq!(before, &initial);
            assert_eq!(after.gold, initial.gold + 125);
            assert_eq!(after.items.len(), 1);
            assert_eq!(
                after.items[0].identity(),
                (offers[0].origin_character, offers[0].id)
            );
            assert_eq!(pairs, &[(letter.key, item_keys[0])]);
            assert_eq!(remaining[0].key, letter.key);
            assert_eq!(
                remaining[0]
                    .attachments
                    .iter()
                    .map(|part| part.key)
                    .collect::<Vec<_>>(),
                [item_keys[1]]
            );
            Ok(())
        },
    )?;
    let partial = b.assets(2)?;
    let (_, other) = open(&file)?;
    assert_eq!(other.assets(2)?, partial);
    assert!(
        other
            .extract_mailbox(2, &item_keys[..1], 13, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert_eq!(other.assets(2)?, partial);
    other.extract_mailbox(
        2,
        &[item_keys[1]],
        13,
        receive,
        |_, before, after, pairs, remaining| {
            assert_eq!(before, &partial);
            assert_eq!(after.gold, initial.gold + 125);
            assert_eq!(after.items.len(), 2);
            assert_eq!(pairs, &[(letter.key, item_keys[1])]);
            assert_eq!(remaining[0].key, letter.key);
            assert!(remaining[0].attachments.is_empty());
            Ok(())
        },
    )?;
    let complete = other.assets(2)?;
    assert_eq!(
        (complete.gold, complete.revision),
        (125, initial.revision + 2)
    );
    assert_eq!(
        complete
            .items
            .iter()
            .map(|item| (item.id, item.quantity))
            .collect::<Vec<_>>(),
        [(offers[0].id, 4), (offers[1].id, 5)]
    );
    assert_eq!(b.assets(2)?, complete);
    other.remove_mailbox(2, &[letter.key], 14, |remaining| {
        assert!(remaining.is_empty());
        Ok(())
    })?;
    assert!(b.mailbox(2, 14)?.is_empty());
    drop((a, b, other));
    let (a, b) = open(&file)?;
    assert!(
        b.extract_mailbox(
            2,
            &[gold, item_keys[1]],
            15,
            receive,
            |_, _, _, _, _| Ok(())
        )
        .is_err()
    );
    assert!(!a.post_player_letter(
        &request,
        revision,
        &offers,
        15,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    assert_eq!(a.assets(1)?, sent);
    assert_eq!(b.assets(2)?, complete);
    Ok(())
}

#[test]
fn mailbox_mixed_extraction_rolls_back_midway_and_after_projection() -> Result<()> {
    let (file, a, b, offers) = fixture("mixed-extract", 2)?;
    let player = draft("mixed-player");
    assert!(a.post_player_letter(
        &player,
        a.assets(1)?.revision,
        &offers,
        10,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let system = Draft {
        sender: 0,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        postage: 0,
        gold: 0,
        source: "mixed-system".into(),
        ..draft("unused")
    };
    assert!(b.deliver_letter(
        &system,
        &[Gift {
            template: 902,
            quantity: 3
        }],
        10
    )?);
    let before = b.assets(2)?;
    let letters = b.mailbox(2, 11)?;
    let parts: Vec<_> = letters
        .iter()
        .flat_map(|letter| &letter.attachments)
        .collect();
    let item = parts
        .iter()
        .find(|part| matches!(&part.contents, Contents::Escrow(_)))
        .unwrap()
        .key;
    let gold = parts
        .iter()
        .find(|part| matches!(&part.contents, Contents::Gold(_)))
        .unwrap()
        .key;
    let grant = parts
        .iter()
        .find(|part| matches!(&part.contents, Contents::Grant(_)))
        .unwrap()
        .key;
    assert!(
        b.extract_mailbox(2, &[gold], 11, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    let keys = [item, grant];
    let calls = std::cell::Cell::new(0);
    assert!(
        b.extract_mailbox(
            2,
            &keys,
            12,
            |role, bag, value| {
                calls.set(calls.get() + 1);
                ensure!(calls.get() != 2, "中途入包失败");
                receive(role, bag, value)
            },
            |_, _, _, _, _| -> Result<()> { unreachable!() }
        )
        .is_err()
    );
    assert_eq!(calls.get(), 2);
    assert_eq!(b.assets(2)?, before);
    assert_eq!(b.mailbox(2, 12)?, letters);
    assert!(
        b.extract_mailbox(
            2,
            &[item, u64::MAX],
            12,
            receive,
            |_, _, _, _, _| -> Result<()> { unreachable!() }
        )
        .is_err()
    );
    assert!(
        b.extract_mailbox(2, &keys, 12, receive, |_, _, _, _, _| -> Result<()> {
            anyhow::bail!("下发预检失败")
        })
        .is_err()
    );
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "CREATE TRIGGER fail_credit BEFORE UPDATE ON character_assets WHEN NEW.character_id=2
        BEGIN SELECT RAISE(ABORT,'mail-credit failure'); END;",
    )?;
    assert!(
        b.extract_mailbox(2, &keys, 12, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    db.execute_batch("DROP TRIGGER fail_credit")?;
    assert_eq!(b.assets(2)?, before);
    assert_eq!(b.mailbox(2, 12)?, letters);
    for (table, condition) in [
        ("player_mail", "state<>'pending'"),
        ("system_mail", "state<>'pending'"),
        ("mailbox_parts", "gold>0 AND gold_state<>'pending'"),
    ] {
        assert_eq!(
            db.query_row(
                &format!("SELECT count(*) FROM {table} WHERE {condition}"),
                [],
                |row| row.get::<_, i64>(0)
            )?,
            0
        );
    }
    b.extract_mailbox(2, &keys, 13, receive, |_, _, after, pairs, remaining| {
        assert_eq!(after.gold, 125);
        assert_eq!(after.items.len(), 2);
        assert_eq!(pairs.iter().map(|pair| pair.1).collect::<Vec<_>>(), keys);
        assert_eq!(
            remaining
                .iter()
                .map(|letter| letter.attachments.len())
                .sum::<usize>(),
            1
        );
        Ok(())
    })?;
    let saved = b.assets(2)?;
    assert!(
        b.extract_mailbox(2, &keys, 13, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert_eq!(b.assets(2)?, saved);
    Ok(())
}

#[test]
fn mailbox_due_returns_only_unclaimed_value_and_protects_character_deletion() -> Result<()> {
    let (file, a, b, mut offers) = fixture("return-extract", 2)?;
    offers[1].quantity = 2;
    offers.swap(0, 1);
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_secs();
    let mut request = draft("return-parts");
    request.expires_at = now + 1000;
    let revision = a.assets(1)?.revision;
    assert!(a.post_player_letter(&request, revision, &offers, now, debit, |_, _, _, _| Ok(()))?);
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    assert!(b.delete_role(0, "B", |_| Ok(())).is_err());
    let original = b.mailbox(2, now)?;
    let original = &original[0];
    let gold = original
        .attachments
        .iter()
        .find(|part| part.contents == Contents::Gold(125))
        .unwrap()
        .key;
    let items: Vec<_> = original
        .attachments
        .iter()
        .filter(|part| matches!(&part.contents, Contents::Escrow(_)))
        .collect();
    let received = items[1].key;
    let due = items[0].key;
    b.extract_mailbox(2, &[received], now, receive, |_, _, _, _, _| Ok(()))?;
    let receiver = b.assets(2)?;
    assert_eq!(receiver.items.len(), 1);
    assert_eq!(
        receiver.items[0].identity(),
        (offers[1].origin_character, offers[1].id)
    );
    assert_eq!(receiver.gold, 0);
    assert!(b.mailbox(2, request.expires_at)?.is_empty());
    assert!(
        b.extract_mailbox(
            2,
            &[due, gold],
            request.expires_at,
            receive,
            |_, _, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(b.assets(2)?, receiver);
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    let returned = a.mailbox(1, request.expires_at)?;
    assert_eq!(returned.len(), 1);
    let returned = &returned[0];
    assert_eq!(returned.sender_name, b"B");
    assert_ne!(returned.key, original.key);
    assert_eq!(returned.attachments.len(), 2);
    let back_gold = returned
        .attachments
        .iter()
        .find(|part| part.contents == Contents::Gold(125))
        .unwrap()
        .key;
    let back_item = returned
        .attachments
        .iter()
        .find(|part| matches!(&part.contents, Contents::Escrow(_)))
        .unwrap();
    assert_ne!(back_gold, gold);
    assert_ne!(back_item.key, due);
    let Contents::Escrow(returned_item) = &back_item.contents else {
        unreachable!()
    };
    assert_eq!(returned_item.quantity, 2);
    assert_ne!(returned_item.id, offers[0].id);
    assert!(
        a.extract_mailbox(1, &[gold], request.expires_at, receive, |_, _, _, _, _| Ok(
            ()
        ))
        .is_err()
    );
    assert!(
        a.extract_mailbox(
            1,
            &[back_gold],
            request.expires_at,
            receive,
            |_, _, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?.gold, 825);
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    let (other, _) = open(&file)?;
    other.extract_mailbox(
        1,
        &[back_item.key],
        request.expires_at,
        receive,
        |_, _, _, pairs, remaining| {
            assert_eq!(pairs, &[(returned.key, back_item.key)]);
            assert!(remaining[0].attachments.is_empty());
            Ok(())
        },
    )?;
    let recovered = other.assets(1)?;
    assert_eq!((recovered.gold, recovered.items.len()), (950, 2));
    assert!(
        recovered
            .items
            .iter()
            .any(|item| item.identity() == returned_item.identity() && item.quantity == 2)
    );
    other.remove_mailbox(1, &[returned.key], request.expires_at, |remaining| {
        assert!(remaining.is_empty());
        Ok(())
    })?;
    drop((a, b, other));
    let (a, b) = open(&file)?;
    assert!(
        a.extract_mailbox(
            1,
            &[back_gold, back_item.key],
            request.expires_at + 1,
            receive,
            |_, _, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, recovered);
    assert_eq!(b.assets(2)?, receiver);
    let db = Connection::open(&file.0)?;
    let states = db
        .prepare("SELECT state FROM player_mail ORDER BY rowid")?
        .query_map([], |row| row.get::<_, String>(0))?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    assert_eq!(states, ["returned", "claimed"]);
    assert_eq!(
        db.query_row(
            "SELECT gold_state FROM mailbox_parts WHERE gold>0",
            [],
            |row| row.get::<_, String>(0)
        )?,
        "returned"
    );

    // 单独的未领取金币也必须保护两端角色，即使没有任何玩家实物托管行。
    let mut gold_only = draft("deletion-gold");
    gold_only.expires_at = request.expires_at + 1000;
    gold_only.message.clear();
    assert!(a.post_player_letter(
        &gold_only,
        recovered.revision,
        &[],
        request.expires_at + 1,
        |_, _| unreachable!(),
        |_, _, _, _| Ok(())
    )?);
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    assert!(b.delete_role(0, "B", |_| Ok(())).is_err());
    let inbox = b.mailbox(2, request.expires_at + 1)?;
    let part = &inbox[0].attachments[0];
    assert_eq!(part.contents, Contents::Gold(125));
    b.extract_mailbox(
        2,
        &[part.key],
        request.expires_at + 1,
        receive,
        |_, _, _, _, _| Ok(()),
    )?;
    a.delete_role(0, "A", |_| Ok(()))?;
    b.delete_role(0, "B", |_| Ok(()))?;
    Ok(())
}

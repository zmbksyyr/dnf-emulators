use anyhow::Result;
use game::{
    Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position, StackOffer},
};
use rusqlite::Connection;
use s9_store::{
    Database, MailAttachment, MailState, PlayerMailState, Store,
    mailbox::{Contents, Draft, Gift},
};
use std::path::PathBuf;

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

fn fixture(name: &str) -> Result<(Scratch, Store, Store)> {
    let file = Scratch(std::env::temp_dir().join(format!(
        "store-mailbox-expiry-{name}-{}.sqlite",
        std::process::id()
    )));
    let (a, b) = open(&file)?;
    b.create_role(role("B")?, 1, None, |_, _, _| Ok(()))?;
    Ok((file, a, b))
}

fn system(source: &str) -> Draft {
    Draft {
        source: source.into(),
        sender: 0,
        recipient: 2,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        message: b"notice".to_vec(),
        display_time: 10,
        expires_at: 20,
        postage: 0,
        gold: 0,
    }
}

fn player(source: &str) -> Draft {
    Draft {
        source: source.into(),
        sender: 1,
        recipient: 2,
        sender_code: 1,
        sender_name: b"A".to_vec(),
        recipient_name: b"B".to_vec(),
        message: b"attachment".to_vec(),
        display_time: 10,
        expires_at: 20,
        postage: 50,
        gold: 125,
    }
}

fn offer(assets: &Assets, slot: u16) -> Result<StackOffer> {
    let position = Position::bag(slot)?;
    let item = assets
        .items
        .iter()
        .find(|item| item.position == position)
        .unwrap();
    Ok(StackOffer {
        character: 1,
        revision: assets.revision,
        slot,
        origin_character: item.origin_character,
        id: item.id,
        template: item.template,
        stack: item.quantity,
        quantity: item.quantity,
    })
}

fn debit(bag: &mut Assets, offer: StackOffer) -> Result<Item> {
    let position = Position::bag(offer.slot)?;
    let index = bag
        .items
        .iter()
        .position(|item| item.position == position)
        .unwrap();
    Ok(bag.items.remove(index))
}

#[test]
fn mailbox_expiry_keeps_legacy_sources_independent_and_returns_linked_value() -> Result<()> {
    let (file, a, b) = fixture("legacy")?;
    let parcel = MailAttachment {
        template: 905,
        quantity: 2,
        expires_at: 20,
    };
    assert!(b.deliver_mail(2, "legacy-system", parcel, 10)?);
    let gift = Gift {
        template: parcel.template,
        quantity: parcel.quantity,
    };
    assert!(b.deliver_letter(&system("linked-system"), &[gift], 10)?);
    assert!(
        b.deliver_letter(&system("legacy-system"), &[gift], 10)
            .is_err()
    );
    assert!(b.deliver_mail(2, "linked-system", parcel, 10).is_err());
    assert!(!b.deliver_mail(2, "legacy-system", parcel, 10)?);
    assert!(b.mail(2, "linked-system").is_err());
    assert!(
        b.claim_mail(2, "linked-system", 10, |_, _, _| unreachable!())
            .is_err()
    );
    assert!(b.expire_mail(2, "linked-system", 20).is_err());
    assert_eq!(
        b.pending_mail(2, 10)?,
        [("legacy-system".to_string(), parcel)]
    );

    let initial = a.edit_assets(1, 0, |bag, _| {
        bag.gold = 1000;
        for slot in [120, 121] {
            bag.items.push(Item {
                id: bag.next_item_id,
                origin_character: 1,
                template: u32::from(slot) + 800,
                quantity: 3,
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
    let first = offer(&initial, 120)?;
    assert!(
        a.send_player_mail(1, 2, "legacy-player", first, 20, 10, |bag, _, offer| debit(
            bag, offer
        ))?
    );
    let next = offer(&a.assets(1)?, 121)?;
    let request = player("linked-player");
    assert!(a.post_player_letter(
        &request,
        next.revision,
        &[next],
        10,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let posted = a.assets(1)?;
    assert_eq!(posted.gold, 825);
    assert!(posted.items.is_empty());
    assert!(
        a.post_player_letter(
            &player("legacy-player"),
            posted.revision,
            &[],
            10,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert!(
        a.send_player_mail(
            1,
            2,
            "linked-player",
            next,
            20,
            20,
            |_, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(
        a.my_player_mail(1, 10)?
            .iter()
            .map(|mail| mail.source.as_str())
            .collect::<Vec<_>>(),
        ["legacy-player"]
    );
    assert_eq!(
        b.my_player_mail(2, 10)?
            .iter()
            .map(|mail| mail.source.as_str())
            .collect::<Vec<_>>(),
        ["legacy-player"]
    );
    assert!(b.player_mail(2, "linked-player", 20).is_err());
    assert!(
        b.claim_player_mail(2, "linked-player", 10, |_, _, _| unreachable!())
            .is_err()
    );

    let original = b.mailbox(2, 10)?;
    assert_eq!(original.len(), 2);
    let player_letter = original
        .iter()
        .find(|letter| letter.sender_code == 1)
        .unwrap();
    let original_keys: Vec<_> = player_letter
        .attachments
        .iter()
        .map(|part| part.key)
        .collect();
    assert_eq!(original_keys.len(), 2);
    // 旧维护只统计无展示原单，关联信封不受旧接口的未来时钟访问影响。
    assert_eq!(a.expire_player_mail(20)?, 0);
    assert_eq!(b.expire_player_mail(20)?, 1);
    assert_eq!(b.expire_due_mail(20)?, 1);
    assert_eq!(b.expire_player_mail(20)?, 0);
    assert_eq!(b.expire_due_mail(20)?, 0);
    assert_eq!(b.mail(2, "legacy-system")?.state, MailState::Expired);
    assert_eq!(
        a.player_mail(1, "legacy-player", 10)?.state,
        PlayerMailState::Returning
    );
    assert_eq!(b.mailbox(2, 10)?, original);

    // 寄件账号也可维护自己的到期整封；两账号随后各自扫描时不会重复计数。
    assert_eq!(a.expire_mailbox(19)?, 0);
    assert_eq!(a.expire_mailbox(20)?, 1);
    assert_eq!(b.expire_mailbox(20)?, 1);
    assert_eq!(a.expire_mailbox(20)? + b.expire_mailbox(20)?, 0);
    assert!(b.mailbox(2, 10)?.is_empty());
    assert!(
        b.extract_mailbox(
            2,
            &original_keys,
            10,
            |_, _, _| unreachable!(),
            |_, _, _, _, _| -> Result<()> { unreachable!() }
        )
        .is_err()
    );
    let returns = a.mailbox(1, 10)?;
    assert_eq!(returns.len(), 1);
    let returned = &returns[0];
    assert_eq!(returned.attachments.len(), 2);
    assert_ne!(returned.key, player_letter.key);
    let returning_keys: Vec<_> = returned.claims().map(|(part, _)| part.key).collect();
    assert!(
        returning_keys
            .iter()
            .all(|key| !original_keys.contains(key))
    );
    assert!(
        a.claim_player_mail(1, "linked-player", 10, |_, _, _| unreachable!())
            .is_err()
    );
    assert!(a.claim_player_mail(1, "legacy-player", 10, |bag, _, item| {
        bag.items.push(item);
        Ok(())
    })?);
    a.extract_mailbox(
        1,
        &returning_keys,
        10,
        |_, bag, part| {
            match part {
                Contents::Gold(value) => bag.gold += i64::from(*value),
                Contents::Escrow(item) => bag.items.push(item.clone()),
                Contents::Grant(_) => unreachable!(),
            }
            Ok(())
        },
        |_, _, _, _, letters| {
            assert!(letters[0].attachments.is_empty());
            Ok(())
        },
    )?;
    let saved = a.assets(1)?;
    assert_eq!(saved.gold, 950);
    assert_eq!(saved.items, initial.items);
    drop((a, b));
    let (a, b) = open(&file)?;
    assert_eq!(a.assets(1)?, saved);
    assert!(b.mailbox(2, 10)?.is_empty());
    assert!(
        a.extract_mailbox(
            1,
            &returning_keys,
            10,
            |_, _, _| unreachable!(),
            |_, _, _, _, _| -> Result<()> { unreachable!() }
        )
        .is_err()
    );
    assert_eq!(a.expire_mailbox(20)? + b.expire_mailbox(20)?, 0);
    Ok(())
}

#[test]
fn mailbox_expiry_batches_bound_account_letters_without_counting_legacy_items() -> Result<()> {
    let (file, a, b) = fixture("batch")?;
    b.create_role(role("C")?, 2, None, |_, _, _| Ok(()))?;
    for index in 0..130 {
        let mut draft = system(&format!("batch-{index}"));
        if index < 65 {
            draft.recipient = 3;
        }
        if index == 129 {
            draft.gold = 7;
            draft.message.clear();
        }
        assert!(b.deliver_letter(&draft, &[], 10)?);
    }
    assert_eq!(a.expire_mailbox(20)?, 0);
    assert_eq!(b.expire_mailbox(19)?, 0);
    assert_eq!(b.expire_due_mail(20)?, 0);
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "CREATE TRIGGER fail_late_letter BEFORE UPDATE OF hidden ON mailbox_letters
        WHEN OLD.source='batch-128' BEGIN SELECT RAISE(ABORT,'late mailbox expiry'); END;",
    )?;
    assert!(b.expire_mailbox(20).is_err());
    assert_eq!(
        db.query_row(
            "SELECT count(*) FROM mailbox_letters WHERE hidden=1",
            [],
            |row| row.get::<_, i64>(0)
        )?,
        128
    );
    assert!(b.mailbox(10, 10).is_err()); // 不属于当前账号的角色不存在。
    assert_eq!(b.mailbox(2, 10)?.len(), 2);
    db.execute_batch("DROP TRIGGER fail_late_letter")?;
    assert_eq!(b.expire_mailbox(20)?, 2);
    assert_eq!(
        db.query_row(
            "SELECT gold_state FROM mailbox_parts WHERE gold>0",
            [],
            |row| row.get::<_, String>(0)
        )?,
        "expired"
    );
    assert_eq!(b.expire_mailbox(20)?, 0);
    drop((db, a, b));
    let (a, b) = open(&file)?;
    assert!(b.mailbox(2, 10)?.is_empty());
    assert_eq!(a.expire_mailbox(20)? + b.expire_mailbox(20)?, 0);
    Ok(())
}

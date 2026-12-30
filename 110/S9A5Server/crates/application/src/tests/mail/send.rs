use crate::{
    ContactAction, MailPolicy,
    tests::{
        auction::peer,
        exchange::{give, traders},
    },
};
use anyhow::Result;
use game::{
    Repository,
    inventory::{AssetRepository, Item},
};
use store::mailbox::Contents;
use wire::{Packet, inventory, mailbox, n, u16at, u32at};

mod equipment;

const POLICY: MailPolicy = MailPolicy {
    server: 7,
    group: 9,
    lifetime_seconds: 60,
    base_fee: 11,
    fee_per_item: 20,
    gold_percent: 5,
    gold_fee_cap: 9,
};

fn text(body: &mut Vec<u8>, value: &str) -> Result<()> {
    let encoded = mailbox::encode_text(value)?;
    body.extend((encoded.len() as u32).to_le_bytes());
    body.extend(encoded);
    Ok(())
}

fn query(name: &str, server: u8) -> Result<Vec<u8>> {
    let mut body = Vec::new();
    text(&mut body, name)?;
    body.push(server);
    Ok(body)
}

fn attachment(space: u8, slot: u16, template: u32, quantity: u32) -> [u8; 11] {
    let mut row = [0; 11];
    row[0] = space;
    row[1..3].copy_from_slice(&slot.to_le_bytes());
    row[3..7].copy_from_slice(&template.to_le_bytes());
    row[7..].copy_from_slice(&quantity.to_le_bytes());
    row
}

fn send_body(
    op: u16,
    name: &str,
    gold: u32,
    rows: &[[u8; 11]],
    message: &str,
    server: u8,
    special: u32,
) -> Result<Vec<u8>> {
    let mut body = Vec::new();
    text(&mut body, name)?;
    body.extend(gold.to_le_bytes());
    if op == mailbox::MULTI_SEND {
        body.push(rows.len().try_into()?);
    }
    for row in rows {
        body.extend(row);
    }
    text(&mut body, message)?;
    body.extend(special.to_le_bytes());
    body.push(server);
    Ok(body)
}

fn rejected(response: Result<Vec<Packet>>, op: u16) -> bool {
    match response {
        Err(_) => true,
        Ok(packets) => !packets
            .iter()
            .any(|p| p.kind == 1 && p.id == op && p.body.first() == Some(&1)),
    }
}

fn source_item(assets: &game::inventory::Assets, template: u32) -> &Item {
    assets
        .items
        .iter()
        .find(|item| item.template == template)
        .unwrap()
}

#[test]
fn mailbox_compat_postage_uses_configured_base_rows_percent_and_cap() -> Result<()> {
    assert_eq!(POLICY.postage(0, 0)?, 11);
    assert_eq!(POLICY.postage(0, 125)?, 17);
    assert_eq!(POLICY.postage(0, 1000)?, 20);
    assert_eq!(POLICY.postage(1, 0)?, 20);
    assert_eq!(POLICY.postage(2, 125)?, 46);
    assert!(POLICY.postage(11, 0).is_err());
    assert!(
        MailPolicy {
            fee_per_item: u32::MAX,
            ..POLICY
        }
        .postage(2, 0)
        .is_err()
    );
    Ok(())
}

#[test]
fn mailbox_compat_multi_send_cross_account_and_receive_once() -> Result<()> {
    let (mut left, mut right, mut alice, mut bob) = traders()?;
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    // 未提供兼容策略时不会打开参考寄件查询。
    assert!(rejected(
        alice.dispatch(&left, mailbox::QUERY_RECIPIENT, 10, &query("Flame", 7)?, 10),
        mailbox::QUERY_RECIPIENT
    ));
    left.mail_policy = Some(POLICY);
    right.mail_policy = Some(POLICY);
    left.db.change(sender, |role| {
        role.level = 5;
        Ok(())
    })?;
    give(peer(&left, &alice), 901, 6)?;
    give(peer(&left, &alice), 902, 4)?;
    let before = left
        .db
        .edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 1000;
            Ok(())
        })?;
    let recipient_before = right.assets(recipient)?;
    let recipient_role = right.db.get(recipient)?;
    let looked_up = alice.dispatch(&left, mailbox::QUERY_RECIPIENT, 11, &query("Flame", 0)?, 10)?;
    assert_eq!(
        looked_up,
        [mailbox::compat_recipient_ack(
            &recipient_role.name,
            POLICY.group,
            recipient_role.level.into(),
            recipient_role.job,
            recipient_role.grow | (recipient_role.stage << 4),
        )?]
    );
    let a_source = source_item(&before, 901);
    let b_source = source_item(&before, 902);
    let rows = [
        attachment(0, inventory::client_bag_slot(a_source).unwrap(), 810901, 2),
        attachment(0, inventory::client_bag_slot(b_source).unwrap(), 810902, 4),
    ];
    let body = send_body(mailbox::MULTI_SEND, "Flame", 125, &rows, "材料", 0, 0)?;
    let sent = alice.dispatch(&left, mailbox::MULTI_SEND, 12, &body, 11)?;
    let saved = left.assets(sender)?;
    assert_eq!(sent[0], mailbox::compat_send_ack(mailbox::MULTI_SEND)?);
    assert!(sent.contains(&left.main_bag_packet(&left.db.get(sender)?, &saved)?));
    assert_eq!((saved.revision, saved.gold), (before.revision + 1, 829));
    assert_eq!(source_item(&saved, 901).identity(), a_source.identity());
    assert_eq!(source_item(&saved, 901).quantity, 4);
    assert!(saved.items.iter().all(|item| item.template != 902));
    let replayed = alice.dispatch(&left, mailbox::MULTI_SEND, 12, &body, 12)?;
    assert!(replayed.contains(&mailbox::compat_send_ack(mailbox::MULTI_SEND)?));
    assert_eq!(left.assets(sender)?, saved);
    let mut changed = body.clone();
    *changed.last_mut().unwrap() = 7;
    assert_eq!(
        alice.dispatch(&left, mailbox::MULTI_SEND, 12, &changed, 12)?,
        [mailbox::compat_rejected(mailbox::MULTI_SEND, 17)?]
    );
    assert_eq!(left.assets(sender)?, saved);
    assert_eq!(right.assets(recipient)?, recipient_before);
    let letters = right.db.mailbox(recipient, 12)?;
    assert_eq!(letters.len(), 1);
    let letter = &letters[0];
    assert_eq!(letter.sender_code, u32::from(sender));
    assert_eq!(letter.sender_name.as_slice(), b"Cloud");
    assert_eq!(letter.message, mailbox::encode_text("材料")?);
    assert_eq!(letter.display_time, 11);
    assert_eq!(letter.attachments.len(), 3);
    let escrow = letter
        .attachments
        .iter()
        .filter_map(|part| match &part.contents {
            Contents::Escrow(item) => Some(item),
            _ => None,
        })
        .collect::<Vec<_>>();
    assert_eq!(escrow.len(), 2);
    assert_eq!((escrow[0].template, escrow[0].quantity), (901, 2));
    assert_ne!(escrow[0].identity(), a_source.identity());
    assert_eq!(escrow[0].id, before.next_item_id);
    assert_eq!(escrow[1].identity(), b_source.identity());
    assert_eq!(
        letter
            .attachments
            .iter()
            .filter(|part| part.contents == Contents::Gold(125))
            .count(),
        1
    );

    let opened = bob.dispatch(&right, mailbox::OPEN, 13, &[0], 13)?;
    assert!(opened.contains(&mailbox::open_ack()));
    let list = opened
        .iter()
        .find(|p| p.kind == 0 && p.id == mailbox::LIST)
        .unwrap();
    assert_eq!(list.body[0], 2);
    let mut cursor = 2;
    let mut keys = Vec::new();
    for _ in 0..list.body[0] {
        keys.push(u64::from_le_bytes(
            list.body[cursor..cursor + 8].try_into()?,
        ));
        let source_len = u32at(&list.body, cursor + 12)? as usize;
        assert_eq!(
            u32at(&list.body, cursor + 16 + source_len)?,
            if keys.len() == 1 { 125 } else { 0 }
        );
        cursor += 256 + source_len;
    }
    assert_eq!(
        keys,
        letter.claims().map(|(a, _)| a.key).collect::<Vec<_>>()
    );
    assert_eq!(u16at(&list.body, cursor + 2)?, 1);
    let mail_key = u64::from_le_bytes(list.body[cursor + 4..cursor + 12].try_into()?);
    assert_eq!(mail_key, letter.key);
    let mut extract = vec![0];
    extract.extend((keys.len() as u32).to_le_bytes());
    for key in &keys {
        extract.extend(key.to_le_bytes());
    }
    let received = bob.dispatch(&right, mailbox::EXTRACT, 14, &extract, 14)?;
    assert!(received.contains(&mailbox::extract_ack(
        &keys.iter().map(|key| (mail_key, *key)).collect::<Vec<_>>()
    )?));
    let after = right.assets(recipient)?;
    assert_eq!(after.gold, recipient_before.gold + 125);
    assert_eq!(source_item(&after, 901).identity(), escrow[0].identity());
    assert_eq!(source_item(&after, 902).identity(), escrow[1].identity());
    assert_eq!(source_item(&after, 901).quantity, 2);
    assert_eq!(source_item(&after, 902).quantity, 4);
    let _ = bob.dispatch(&right, mailbox::EXTRACT, 14, &extract, 15);
    assert_eq!(right.assets(recipient)?, after);
    let mut remove = 1u32.to_le_bytes().to_vec();
    remove.extend(mail_key.to_le_bytes());
    remove.extend([0, 0]);
    let removed = bob.dispatch(&right, mailbox::REMOVE, 15, &remove, 15)?;
    assert!(removed.contains(&mailbox::remove_ack(&[mail_key])?));
    assert!(removed.contains(&n(mailbox::LIST, [0; 6])));
    assert!(right.db.mailbox(recipient, 15)?.is_empty());
    assert_eq!(right.assets(recipient)?, after);
    Ok(())
}

#[test]
fn mailbox_compat_send_rejects_wrong_sources_names_and_fees_atomically() -> Result<()> {
    let (mut left, right, mut alice, bob) = traders()?;
    left.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    assert!(left.db.get(sender)?.level < 5);
    let low = send_body(mailbox::SEND, "Flame", 0, &[[0; 11]], "note", 0, 0)?;
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 10, &low, 10)?,
        [mailbox::compat_rejected(mailbox::SEND, 227)?]
    );
    assert!(right.db.mailbox(recipient, 10)?.is_empty());
    left.db.change(sender, |role| {
        role.level = 5;
        Ok(())
    })?;
    for (seq, name, server, code) in [
        (11, "Missing", 0, 21),
        (12, "Cloud", 7, 7),
        (13, "Flame", 8, 2),
    ] {
        assert_eq!(
            alice.dispatch(
                &left,
                mailbox::QUERY_RECIPIENT,
                seq,
                &query(name, server)?,
                10
            )?,
            [mailbox::compat_rejected(mailbox::QUERY_RECIPIENT, code)?]
        );
    }
    give(peer(&left, &alice), 901, 6)?;
    give(peer(&left, &alice), 903, 4)?;
    let before = left
        .db
        .edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 100;
            Ok(())
        })?;
    let slot = inventory::client_bag_slot(source_item(&before, 901)).unwrap();
    let bound = inventory::client_bag_slot(source_item(&before, 903)).unwrap();
    let valid = attachment(0, slot, 810901, 2);
    let bad_requests = [
        send_body(mailbox::SEND, "Flame", 0, &[valid], "", 8, 0)?,
        send_body(mailbox::SEND, "Flame", 0, &[valid], "", 7, 1)?,
        send_body(mailbox::SEND, "Cloud", 0, &[valid], "", 7, 0)?,
        send_body(mailbox::SEND, "Missing", 0, &[valid], "", 7, 0)?,
        send_body(mailbox::SEND, "flame", 0, &[valid], "", 7, 0)?,
        send_body(
            mailbox::SEND,
            "Flame",
            0,
            &[attachment(0, slot, 901, 2)],
            "",
            7,
            0,
        )?,
        send_body(
            mailbox::SEND,
            "Flame",
            0,
            &[attachment(0, slot, 810901, 7)],
            "",
            7,
            0,
        )?,
        send_body(
            mailbox::SEND,
            "Flame",
            0,
            &[attachment(3, slot, 810901, 2)],
            "",
            7,
            0,
        )?,
        send_body(
            mailbox::SEND,
            "Flame",
            0,
            &[attachment(0, bound, 810903, 2)],
            "",
            7,
            0,
        )?,
        send_body(mailbox::SEND, "Flame", 0, &[[0; 11]], "", 7, 0)?,
        send_body(mailbox::SEND, "Flame", 90, &[valid], "", 7, 0)?,
    ];
    for (index, (body, code)) in bad_requests
        .into_iter()
        .zip([17, 17, 7, 3, 3, 17, 17, 17, 23, 22, 10])
        .enumerate()
    {
        assert_eq!(
            alice.dispatch(&left, mailbox::SEND, 20 + index as u16, &body, 20)?,
            [mailbox::compat_rejected(mailbox::SEND, code)?]
        );
        assert_eq!(left.assets(sender)?, before);
        assert!(right.db.mailbox(recipient, 20)?.is_empty());
    }
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 38, &[1], 20)?,
        [mailbox::compat_rejected(mailbox::SEND, 17)?]
    );
    let locked = left.db.edit_assets(sender, before.revision, |bag, _| {
        bag.items
            .iter_mut()
            .find(|item| item.template == 901)
            .unwrap()
            .trade_lock_until = Some(0);
        Ok(())
    })?;
    let body = send_body(mailbox::SEND, "Flame", 0, &[valid], "", 7, 0)?;
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 39, &body, 20)?,
        [mailbox::compat_rejected(mailbox::SEND, 214)?]
    );
    assert_eq!(left.assets(sender)?, locked);
    let before = left.db.edit_assets(sender, locked.revision, |bag, _| {
        bag.items
            .iter_mut()
            .find(|item| item.template == 901)
            .unwrap()
            .trade_lock_until = None;
        Ok(())
    })?;
    bob.change_contact(&right, &left, sender, ContactAction::Block)?;
    assert_eq!(
        alice.dispatch(&left, mailbox::QUERY_RECIPIENT, 40, &query("Flame", 7)?, 20)?,
        [mailbox::compat_rejected(mailbox::QUERY_RECIPIENT, 2)?]
    );
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 41, &body, 20)?,
        [mailbox::compat_rejected(mailbox::SEND, 17)?]
    );
    assert_eq!(left.assets(sender)?, before);
    assert!(right.db.mailbox(recipient, 20)?.is_empty());
    bob.change_contact(&right, &left, sender, ContactAction::Unblock)?;
    let sent = alice.dispatch(&left, mailbox::SEND, 42, &body, 21)?;
    assert!(sent.contains(&mailbox::compat_send_ack(mailbox::SEND)?));
    let saved = left.assets(sender)?;
    assert_eq!(saved.gold, 80);
    assert_eq!(source_item(&saved, 901).quantity, 4);
    assert_eq!(right.db.mailbox(recipient, 21)?.len(), 1);
    left.db.edit_assets(sender, saved.revision, |bag, _| {
        bag.gold = 400_000;
        Ok(())
    })?;
    let daily = send_body(mailbox::SEND, "Flame", 250_000, &[[0; 11]], "", 0, 0)?;
    assert!(
        alice
            .dispatch(&left, mailbox::SEND, 43, &daily, 22)?
            .contains(&mailbox::compat_send_ack(mailbox::SEND)?)
    );
    let saved = left.assets(sender)?;
    let over = send_body(mailbox::SEND, "Flame", 1, &[[0; 11]], "", 0, 0)?;
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 44, &over, 23)?,
        [mailbox::compat_rejected(mailbox::SEND, 95)?]
    );
    assert_eq!(left.assets(sender)?, saved);
    assert_eq!(right.db.mailbox(recipient, 23)?.len(), 2);
    Ok(())
}

#[test]
fn mailbox_compat_single_text_and_gold_use_base_postage() -> Result<()> {
    let (mut left, mut right, mut alice, mut bob) = traders()?;
    left.mail_policy = Some(POLICY);
    right.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    left.db.change(sender, |role| {
        role.level = 5;
        Ok(())
    })?;
    left.db
        .edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 100;
            Ok(())
        })?;
    let before = right.assets(recipient)?;
    let body = send_body(mailbox::SEND, "Flame", 0, &[[0; 11]], "文字信件", 7, 0)?;
    let sent = alice.dispatch(&left, mailbox::SEND, 20, &body, 20)?;
    assert!(sent.contains(&mailbox::compat_send_ack(mailbox::SEND)?));
    assert_eq!(left.assets(sender)?.gold, 89);
    let body = send_body(mailbox::SEND, "Flame", 30, &[[0; 11]], "", 7, 0)?;
    let sent = alice.dispatch(&left, mailbox::SEND, 21, &body, 21)?;
    assert!(sent.contains(&mailbox::compat_send_ack(mailbox::SEND)?));
    assert_eq!(left.assets(sender)?.gold, 47);
    let letters = right.db.mailbox(recipient, 21)?;
    assert_eq!(letters.len(), 2);
    let text_letter = letters.iter().find(|letter| letter.text_only).unwrap();
    assert_eq!(text_letter.message, mailbox::encode_text("文字信件")?);
    let gold_letter = letters.iter().find(|letter| !letter.text_only).unwrap();
    assert_eq!(gold_letter.attachments.len(), 1);
    assert_eq!(gold_letter.attachments[0].contents, Contents::Gold(30));
    let opened = bob.dispatch(&right, mailbox::OPEN, 22, &[0], 22)?;
    assert!(opened.contains(&mailbox::open_ack()));
    let mut extract = vec![0];
    extract.extend(1u32.to_le_bytes());
    extract.extend(gold_letter.attachments[0].key.to_le_bytes());
    let received = bob.dispatch(&right, mailbox::EXTRACT, 23, &extract, 23)?;
    assert!(received.contains(&mailbox::extract_ack(&[(
        gold_letter.key,
        gold_letter.attachments[0].key
    )])?));
    assert_eq!(right.assets(recipient)?.gold, before.gold + 30);
    let mut remove = 2u32.to_le_bytes().to_vec();
    remove.extend(text_letter.key.to_le_bytes());
    remove.extend(gold_letter.key.to_le_bytes());
    remove.extend([0, 0]);
    let removed = bob.dispatch(&right, mailbox::REMOVE, 24, &remove, 24)?;
    assert!(removed.contains(&mailbox::remove_ack(&[text_letter.key, gold_letter.key])?));
    assert!(right.db.mailbox(recipient, 24)?.is_empty());
    Ok(())
}

#[test]
fn mailbox_compat_single_gold_checks_recipient_carry_limit() -> Result<()> {
    let mut app = crate::tests::app();
    app.mail_policy = Some(POLICY);
    app.resources.account_warehouse_rules =
        Some(resources::items::account_warehouse::Catalog::parse(
            "[required level]\n1\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n1 20",
        )?);
    let mut client = crate::ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
    client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), 2)?;
    client.dispatch(&app, 666, 3, &[], 3)?;
    let sender = client.session.selected.unwrap();
    let receiver = app.db.get(3)?;
    let before = app
        .db
        .edit_assets(sender, app.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 100;
            Ok(())
        })?;
    let too_much = send_body(mailbox::SEND, &receiver.name, 21, &[[0; 11]], "", 0, 0)?;
    assert_eq!(
        client.dispatch(&app, mailbox::SEND, 4, &too_much, 4)?,
        [mailbox::compat_rejected(mailbox::SEND, 14)?]
    );
    assert_eq!(app.assets(sender)?, before);
    assert!(app.db.mailbox(receiver.id, 4)?.is_empty());
    let fits = send_body(mailbox::SEND, &receiver.name, 20, &[[0; 11]], "", 0, 0)?;
    assert!(
        client
            .dispatch(&app, mailbox::SEND, 5, &fits, 5)?
            .contains(&mailbox::compat_send_ack(mailbox::SEND)?)
    );
    assert_eq!(app.assets(sender)?.gold, 68);
    let letters = app.db.mailbox(receiver.id, 5)?;
    assert_eq!(letters[0].attachments[0].contents, Contents::Gold(20));
    Ok(())
}

#[test]
fn mailbox_online_expiry_notifies_both_roles_and_returns_gold_only_once() -> Result<()> {
    let (mut left, mut right, mut alice, mut bob) = traders()?;
    left.mail_policy = Some(POLICY);
    right.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    left.db.change(sender, |role| {
        role.level = 5;
        Ok(())
    })?;
    let before = left
        .db
        .edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 100;
            Ok(())
        })?;
    let other = right.assets(recipient)?;
    let body = send_body(mailbox::SEND, "Flame", 30, &[[0; 11]], "", 7, 0)?;
    let sent = alice.dispatch(&left, mailbox::SEND, 11, &body, 10)?;
    assert_eq!(sent[0], mailbox::compat_send_ack(mailbox::SEND)?);
    assert_eq!(left.assets(sender)?.gold, 58);
    assert_eq!(alice.deadline(), Some(70));
    let alert = bob.expire(&right, 10)?.unwrap();
    assert_eq!(alert[1], mailbox::alarm(1)?);
    let original = u64::from_le_bytes(alert[0].body[2..10].try_into()?);
    assert_eq!(bob.deadline(), Some(70));
    assert!(alice.expire(&left, 69)?.is_none());
    assert!(bob.expire(&right, 69)?.is_none());
    let returned = alice.expire(&left, 70)?.unwrap();
    assert_eq!(returned[1], mailbox::alarm(1)?);
    let key = u64::from_le_bytes(returned[0].body[2..10].try_into()?);
    assert_ne!(key, original);
    assert_eq!(alice.deadline(), None);
    let closed = bob.expire(&right, 70)?.unwrap();
    assert_eq!(closed[0].body, [0; 6]);
    assert_eq!(closed[1], mailbox::alarm(0)?);
    assert_eq!(bob.deadline(), None);
    let extract = |key: u64| {
        let mut body = vec![0, 1, 0, 0, 0];
        body.extend(key.to_le_bytes());
        body
    };
    assert!(rejected(
        bob.dispatch(&right, mailbox::EXTRACT, 20, &extract(original), 69),
        mailbox::EXTRACT
    ));
    let received = alice.dispatch(&left, mailbox::EXTRACT, 22, &extract(key), 71)?;
    assert_eq!(received[0], mailbox::extract_ack(&[(key, key)])?);
    assert_eq!(received.last(), Some(&mailbox::alarm(0)?));
    assert!(rejected(
        alice.dispatch(&left, mailbox::EXTRACT, 23, &extract(key), 72),
        mailbox::EXTRACT
    ));
    assert_eq!(right.assets(recipient)?, other);
    let after = left.assets(sender)?;
    assert_eq!((after.gold, after.revision), (88, before.revision + 2));
    Ok(())
}

#[test]
fn mailbox_policy_must_be_complete_and_postage_must_fit_before_loading() -> Result<()> {
    use crate::{App, Config};
    use serde_json::json;
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };
    let path = std::env::temp_dir().join(format!(
        "mail-policy-{}.json",
        SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos()
    ));
    let mut data = json!({"directory":33101,"ordinary":33102,"island":33104,"gm":33103,
        "database":"unused.sqlite","run_directory":"run"});
    let check = |value: &serde_json::Value| -> Result<App> {
        fs::write(&path, serde_json::to_vec(value)?)?;
        let mut cfg = Config::load(&path)?;
        cfg.database = ":memory:".into();
        App::fixture_from_config(&cfg)
    };
    assert!(check(&data)?.mail_policy.is_none());
    data["mail_policy"] = json!(null);
    assert!(check(&data)?.mail_policy.is_none());
    data["mail_policy"] = json!({"server":7});
    assert!(check(&data).is_err());
    data["mail_policy"] = json!({"server":7,"group":9,"lifetime_seconds":60,"base_fee":11,"fee_per_item":20,"gold_percent":5,"gold_fee_cap":9});
    assert_eq!(check(&data)?.mail_policy.unwrap().postage(1, 125)?, 26);
    for (field, value) in [
        ("lifetime_seconds", 0),
        ("gold_percent", 101),
        ("fee_per_item", u32::MAX),
        ("typo", 0),
    ] {
        let mut bad = data.clone();
        bad["mail_policy"][field] = json!(value);
        assert!(check(&bad).is_err());
    }
    Ok(())
}

#[test]
fn mailbox_policy_switch_keeps_sibling_claim_and_return() -> Result<()> {
    use crate::{App, ClientSession, Config};
    use std::time::{SystemTime, UNIX_EPOCH};

    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let mut config = Config {
        database: std::env::temp_dir().join(format!("s9a5-mail-policy-switch-{nonce}.sqlite")),
        mail_policy: Some(POLICY),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config)?;
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
    client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), 2)?;
    client.dispatch(&app, 666, 3, &[], 3)?;
    let sender = client.session.selected.unwrap();
    let receiver = app.db.role_at_slot(2)?;
    let recipient = receiver.id;
    app.db
        .edit_assets(sender, app.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 200;
            Ok(())
        })?;
    let recipient_before = app.assets(recipient)?;
    for (seq, gold, at) in [(4, 30, 10), (5, 25, 11)] {
        let body = send_body(mailbox::SEND, &receiver.name, gold, &[[0; 11]], "", 7, 0)?;
        assert_eq!(
            client.dispatch(&app, mailbox::SEND, seq, &body, at)?[0],
            mailbox::compat_send_ack(mailbox::SEND)?
        );
    }
    let sent = app.assets(sender)?;
    assert_eq!(
        sent.gold,
        200 - 55 - i64::from(POLICY.postage(0, 30)? + POLICY.postage(0, 25)?)
    );
    let incoming = app.db.mailbox(recipient, 11)?;
    assert_eq!(incoming.len(), 2);
    let first = incoming
        .iter()
        .find(|l| l.attachments[0].contents == Contents::Gold(30))
        .unwrap();
    let claim = |key: u64| {
        let mut body = vec![0, 1, 0, 0, 0];
        body.extend(key.to_le_bytes());
        body
    };
    let first_request = claim(first.attachments[0].key);
    drop((app, client));

    config.mail_policy = None;
    let app = App::fixture_from_config(&config)?;
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 12)?;
    client.dispatch(&app, 4, 2, &2u16.to_le_bytes(), 12)?;
    let entered = client.dispatch(&app, 666, 3, &[], 12)?;
    assert!(entered.contains(&mailbox::alarm(2)?));
    assert_eq!(app.db.mailbox(recipient, 12)?, incoming);
    let reply_name = app.db.get(sender)?.name;
    let disabled = send_body(mailbox::SEND, &reply_name, 0, &[[0; 11]], "text", 7, 0)?;
    assert!(rejected(
        client.dispatch(&app, mailbox::SEND, 4, &disabled, 12),
        mailbox::SEND
    ));
    assert_eq!(app.assets(recipient)?, recipient_before);
    assert_eq!(app.assets(sender)?, sent);
    assert!(app.db.mailbox(sender, 12)?.is_empty());

    assert!(
        client
            .dispatch(&app, mailbox::OPEN, 5, &[0], 12)?
            .contains(&mailbox::open_ack())
    );
    client.dispatch(&app, mailbox::EXTRACT, 6, &first_request, 12)?;
    let received = app.assets(recipient)?;
    assert_eq!(received.gold, recipient_before.gold + 30);
    assert!(rejected(
        client.dispatch(&app, mailbox::EXTRACT, 7, &first_request, 12),
        mailbox::EXTRACT
    ));
    client.dispatch(&app, 7, 8, &[], 72)?;
    client.dispatch(&app, 4, 9, &1u16.to_le_bytes(), 72)?;
    let entered = client.dispatch(&app, 666, 10, &[], 72)?;
    assert!(entered.contains(&mailbox::alarm(1)?));
    assert!(app.db.mailbox(recipient, 72)?.is_empty());
    let returned = app.db.mailbox(sender, 72)?;
    assert_eq!(returned[0].attachments[0].contents, Contents::Gold(25));
    let return_request = claim(returned[0].attachments[0].key);
    client.dispatch(&app, mailbox::EXTRACT, 11, &return_request, 72)?;
    let final_sender = app.assets(sender)?;
    assert_eq!(final_sender.gold, sent.gold + 25);
    assert!(rejected(
        client.dispatch(&app, mailbox::EXTRACT, 12, &return_request, 72),
        mailbox::EXTRACT
    ));
    assert_eq!(app.assets(recipient)?, received);
    drop((app, client));

    config.mail_policy = Some(POLICY);
    let app = App::fixture_from_config(&config)?;
    assert_eq!(app.assets(sender)?, final_sender);
    assert_eq!(app.assets(recipient)?, received);
    assert!(app.db.mailbox(sender, 73)?[0].attachments.is_empty());
    drop(app);
    std::fs::remove_file(config.database)?;
    Ok(())
}

#[test]
fn mailbox_send_reselection_keeps_receipt_bound_to_original_sender() -> Result<()> {
    let (mut left, right, mut alice, bob) = traders()?;
    left.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    let fund = |id| {
        left.db.change(id, |role| {
            role.level = 5;
            Ok(())
        })?;
        left.db
            .edit_assets(id, left.db.asset_revision(id)?, |bag, _| {
                bag.gold = 150;
                Ok(())
            })
    };
    fund(sender)?;
    let body = send_body(mailbox::SEND, "Flame", 30, &[[0; 11]], "", 7, 0)?;
    let ack = mailbox::compat_send_ack(mailbox::SEND)?;
    assert!(
        alice
            .dispatch(&left, mailbox::SEND, 10, &body, 10)?
            .contains(&ack)
    );
    let saved = left.assets(sender)?;
    assert_eq!(saved.gold, 108);
    // 同一账号已在城镇时，未生效的重复登录不能抹掉刚提交的寄件回执。
    let account = left.db.account_id().0.to_string();
    let mut login = (account.len() as u32).to_le_bytes().to_vec();
    login.extend(account.as_bytes());
    assert!(alice.dispatch(&left, 1, 1, &login, 10)?.is_empty());
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 10, &body, 10)?,
        [ack.clone()]
    );
    assert_eq!(left.assets(sender)?, saved);
    assert_eq!(right.db.mailbox(recipient, 10)?.len(), 1);
    alice.dispatch(&left, 7, 11, &[], 11)?;
    alice.dispatch(&left, 4, 12, &0u16.to_le_bytes(), 11)?;
    alice.dispatch(&left, 666, 13, &[], 11)?;
    assert_eq!(alice.session.selected, Some(sender));
    let repeated = alice.dispatch(&left, mailbox::SEND, 10, &body, 12)?;
    assert_eq!(left.assets(sender)?, saved);
    assert_eq!(repeated, [ack]);

    alice.dispatch(&left, 7, 14, &[], 13)?;
    let mut create = vec![16];
    create.extend(7u32.to_le_bytes());
    create.extend(b"Sibling");
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    alice.dispatch(&left, wire::character::CREATE, 15, &create, 13)?;
    alice.dispatch(&left, 4, 16, &1u16.to_le_bytes(), 13)?;
    alice.dispatch(&left, 666, 17, &[], 13)?;
    let other = alice.session.selected.unwrap();
    assert_ne!(other, sender);
    let untouched = fund(other)?;
    assert_eq!(
        alice.dispatch(&left, mailbox::SEND, 10, &body, 14)?,
        [mailbox::compat_rejected(mailbox::SEND, 17)?]
    );
    assert_eq!(left.assets(other)?, untouched);
    assert_eq!(right.db.mailbox(recipient, 14)?.len(), 1);
    Ok(())
}

#[test]
fn mailbox_post_checks_receiver_projection_before_debit_and_can_retry() -> Result<()> {
    let (mut left, right, mut alice, bob) = traders()?;
    left.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    left.db.change(sender, |r| {
        r.level = 5;
        Ok(())
    })?;
    give(peer(&left, &alice), 901, 5)?;
    let before = left
        .db
        .edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
            bag.gold = 100;
            Ok(())
        })?;
    // 模拟存档中还有一封依赖已撤下资源的旧奖励。此时收件人无法打开列表。
    let old = crate::MailDraft {
        source: "retired-reward".into(),
        sender: 0,
        recipient,
        sender_name: b"System".to_vec(),
        sender_code: 0,
        recipient_name: vec![],
        message: vec![],
        display_time: 1,
        expires_at: 15,
        postage: 0,
        gold: 0,
    };
    let gift = crate::MailGift {
        template: 999999,
        quantity: 1,
    };
    assert!(right.db.deliver_letter(&old, &[gift], 9)?);
    let slot = inventory::client_bag_slot(source_item(&before, 901)).unwrap();
    let body = send_body(
        mailbox::SEND,
        "Flame",
        7,
        &[attachment(0, slot, 810901, 2)],
        "",
        7,
        0,
    )?;
    assert!(alice.dispatch(&left, mailbox::SEND, 11, &body, 10).is_err());
    assert_eq!(left.assets(sender)?, before);
    assert_eq!(right.db.mailbox(recipient, 10)?.len(), 1);
    assert!(!bob.has_mailbox_notice(10));
    let sent = alice.dispatch(&left, mailbox::SEND, 11, &body, 15)?;
    assert_eq!(sent[0], mailbox::compat_send_ack(mailbox::SEND)?);
    assert_eq!(source_item(&left.assets(sender)?, 901).quantity, 3);
    assert_eq!(left.assets(sender)?.gold, 73);
    assert_eq!(right.db.mailbox(recipient, 15)?.len(), 1);
    assert!(bob.has_mailbox_notice(15));
    Ok(())
}

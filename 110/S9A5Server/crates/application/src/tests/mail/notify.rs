use crate::{App, ClientSession, MailDraft, MailGift, MailPolicy, tests::exchange::traders};
use anyhow::Result;
use game::{Repository, inventory::AssetRepository};
use wire::{mailbox, n};

fn draft(recipient: u16, source: &str, message: &[u8]) -> MailDraft {
    MailDraft {
        source: source.into(),
        sender: 0,
        recipient,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        message: message.to_vec(),
        display_time: 10,
        expires_at: 100,
        postage: 0,
        gold: 0,
    }
}

fn login_select(app: &App, port: u16, slot: u16) -> Result<ClientSession> {
    let mut client = ClientSession::new(11, port);
    let account = app.db.account_id().0.to_string();
    let mut login = (account.len() as u32).to_le_bytes().to_vec();
    login.extend(account.as_bytes());
    client.dispatch(app, 1, 1, &login, 1)?;
    client.dispatch(app, 4, 2, &slot.to_le_bytes(), 2)?;
    Ok(client)
}

#[test]
fn mailbox_notice_committed_cross_account_replay_offline_and_reselect() -> Result<()> {
    let (mut left, right, mut alice, mut bob) = traders()?;
    left.mail_policy = Some(MailPolicy {
        server: 7,
        group: 9,
        lifetime_seconds: 60,
        base_fee: 1,
        fee_per_item: 2,
        gold_percent: 0,
        gold_fee_cap: 0,
    });
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    left.db.change(sender, |role| {
        role.level = 5;
        Ok(())
    })?;
    let recipient_port = bob.session.port;
    left.db
        .edit_assets(sender, left.db.asset_revision(sender)?, |assets, _| {
            assets.gold = 10;
            Ok(())
        })?;
    assert!(!alice.has_mailbox_notice(10) && !bob.has_mailbox_notice(10));
    let mut body = 5u32.to_le_bytes().to_vec();
    body.extend(b"Flame");
    body.extend([0; 4 + 11]); // 无附带金币及物品
    body.extend(4u32.to_le_bytes());
    body.extend(b"note");
    body.extend(0u32.to_le_bytes());
    body.push(7);
    alice.dispatch(&left, mailbox::SEND, 20, &body, 10)?;
    assert!(!alice.has_mailbox_notice(10));
    assert!(bob.has_mailbox_notice(10));
    assert!(bob.deadline().is_some_and(|due| due <= 10));
    let pushed = bob.expire(&right, 10)?.unwrap();
    assert!(pushed.iter().any(|p| p.id == mailbox::LIST));
    assert!(pushed.contains(&mailbox::alarm(1)?));
    assert!(bob.take_mailbox_notice(&right, 10)?.is_none());
    alice.dispatch(&left, mailbox::SEND, 20, &body, 11)?;
    assert!(!bob.has_mailbox_notice(11));

    // 先到信件，后收到成功 C96。同一绑定的旧标记已由此次读回消费。
    let second = draft(recipient, "notice-second", b"second");
    assert!(right.deliver_system_letter(&second, &[], 12)?);
    assert!(bob.has_mailbox_notice(12));
    let opened = bob.dispatch(&right, mailbox::OPEN, 21, &[0], 12)?;
    assert!(opened.iter().any(|p| p.id == mailbox::LIST));
    assert!(!bob.has_mailbox_notice(12));
    assert!(!right.deliver_system_letter(&second, &[], 13)?);
    assert!(!bob.has_mailbox_notice(13));

    // 读回已经开始时，再提交一封。读前消费旧标记不能覆盖期间的新提醒。
    assert!(right.deliver_system_letter(&draft(recipient, "during-read-a", b"a"), &[], 13)?);
    right.with_mailbox_notice_read(&bob.session, 13, || {
        assert!(right.deliver_system_letter(&draft(recipient, "during-read-b", b"b"), &[], 13)?);
        Ok(())
    })?;
    assert!(bob.has_mailbox_notice(13));
    bob.dispatch(&right, mailbox::OPEN, 22, &[0], 13)?;
    assert!(!bob.has_mailbox_notice(13));

    // 原角色挂起提醒时换角，后者不能从旧角色读出信件。
    assert!(right.deliver_system_letter(&draft(recipient, "before-switch", b"third"), &[], 14)?);
    assert!(bob.has_mailbox_notice(14));
    bob.dispatch(&right, 7, 23, &[], 14)?;
    let mut create = vec![16];
    create.extend(7u32.to_le_bytes());
    create.extend(b"Sibling");
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    bob.dispatch(&right, wire::character::CREATE, 24, &create, 14)?;
    bob.dispatch(&right, 4, 25, &1u16.to_le_bytes(), 14)?;
    bob.dispatch(&right, 666, 26, &[], 14)?;
    assert_ne!(bob.session.selected, Some(recipient));
    assert!(!bob.has_mailbox_notice(14));
    assert!(right.deliver_system_letter(
        &draft(recipient, "offline-recipient", b"fourth"),
        &[],
        15
    )?);
    assert!(bob.take_mailbox_notice(&right, 15)?.is_none());
    drop(bob);

    // 登录选角之后、入城之前又来一封。C666 提醒读回包含离线来信与该封，旧标记清除。
    let mut bob = login_select(&right, recipient_port, 0)?;
    assert_eq!(bob.session.selected, Some(recipient));
    assert!(right.deliver_system_letter(
        &draft(recipient, "late-before-town", b"fifth"),
        &[],
        16
    )?);
    assert!(!bob.has_mailbox_notice(16));
    let entered = bob.dispatch(&right, 666, 3, &[], 16)?;
    assert!(entered.contains(&mailbox::alarm(3)?));
    assert!(!bob.has_mailbox_notice(16));
    drop(bob);
    assert!(right.deliver_system_letter(
        &draft(recipient, "after-disconnect", b"sixth"),
        &[],
        17
    )?);
    let mut bob = login_select(&right, recipient_port, 0)?;
    let entered = bob.dispatch(&right, 666, 3, &[], 17)?;
    assert!(entered.contains(&mailbox::alarm(4)?));
    assert!(!bob.has_mailbox_notice(17));
    Ok(())
}

#[test]
fn mailbox_notice_projection_failure_retries_later_without_losing_mail() -> Result<()> {
    let mut app = crate::tests::app();
    let definitions = br#"[{"template":201,"name":"Ink","max_stack":10,"client_material":810201,"bag_page":"materials"}]"#;
    app.resources.items = resources::items::ItemCatalog::parse(definitions)?;
    let mut client = login_select(&app, 33102, 1)?;
    client.dispatch(&app, 666, 3, &[], 3)?;
    let recipient = client.session.selected.unwrap();
    let before = app.assets(recipient)?;
    assert!(app.deliver_system_letter(
        &draft(recipient, "retry-preview", b"gift"),
        &[MailGift {
            template: 201,
            quantity: 2
        },],
        10
    )?);
    assert!(client.has_mailbox_notice(10));
    app.resources.items = resources::items::ItemCatalog::parse(b"[]")?;
    assert!(client.deadline().is_some_and(|due| due <= 10));
    assert!(client.expire(&app, 10).is_err());
    assert!(!client.has_mailbox_notice(10));
    assert!(!client.has_mailbox_notice(14));
    assert_eq!(client.deadline(), Some(15));
    assert!(client.expire(&app, 14)?.is_none());
    assert_eq!(app.assets(recipient)?, before);
    assert_eq!(app.db.mailbox(recipient, 14)?.len(), 1);
    app.resources.items = resources::items::ItemCatalog::parse(definitions)?;
    assert!(client.has_mailbox_notice(15));
    let pushed = client.expire(&app, 15)?.unwrap();
    assert!(pushed.contains(&n(mailbox::ALARM, 1u16.to_le_bytes())));
    assert!(pushed.iter().any(|p| p.id == mailbox::LIST));
    assert!(!client.has_mailbox_notice(15));
    assert_eq!(app.assets(recipient)?, before);
    Ok(())
}

#[test]
fn mailbox_first_text_open_refreshes_read_status_and_alarm_together() -> Result<()> {
    let app = crate::tests::app();
    let mut client = login_select(&app, 33102, 1)?;
    let recipient = client.session.selected.unwrap();
    assert!(app.deliver_system_letter(&draft(recipient, "new-text", b"text"), &[], 10)?);
    let entered = client.dispatch(&app, 666, 3, &[], 11)?;
    assert!(entered.contains(&mailbox::alarm(1)?));
    let opened = client.dispatch(&app, mailbox::OPEN, 4, &[0], 12)?;
    assert_eq!(opened.len(), 3);
    assert_eq!(opened[0], mailbox::open_ack());
    assert_eq!(opened[1].id, mailbox::LIST);
    assert!(opened[1].body.ends_with(&[2, 0, 0]));
    assert_eq!(opened[2], mailbox::alarm(0)?);
    assert_eq!(app.db.mailbox_count(recipient, 12, false)?, 0);
    assert!(!client.has_mailbox_notice(12));
    let repeated = client.dispatch(&app, mailbox::OPEN, 5, &[0], 13)?;
    assert_eq!(repeated, opened[..2]);
    Ok(())
}

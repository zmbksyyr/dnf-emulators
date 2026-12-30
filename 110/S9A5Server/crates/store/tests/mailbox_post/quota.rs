use super::*;
use game::shops::PurchasePeriod;
use s9_store::mailbox::{DailyLimit, InsufficientGold, RecipientError};

// 06:00 UTC+8，即业务日 20 的边界；前一秒仍属于第 19 日。
const BOUNDARY: u64 = 20 * 86_400 - 7200;

fn money(source: &str, now: u64, gold: u32) -> Draft {
    Draft {
        gold,
        display_time: now as u32,
        expires_at: now + 100,
        ..draft(source)
    }
}

fn fund(store: &Store, level: u8, gold: i64) -> Result<()> {
    store.change(1, |role| {
        role.level = level;
        Ok(())
    })?;
    store.edit_assets(1, store.asset_revision(1)?, |assets, _| {
        assets.gold = gold;
        Ok(())
    })?;
    Ok(())
}

fn send(store: &Store, request: &Draft, now: u64) -> Result<bool> {
    store.post_player_letter(
        request,
        store.asset_revision(1)?,
        &[],
        now,
        |_, _| unreachable!(),
        |_, _, _, _| Ok(()),
    )
}

fn gold_limit(store: &Store, request: &Draft, now: u64) -> Result<()> {
    let before = store.assets(1)?;
    let error = send(store, request, now).unwrap_err();
    assert!(error.is::<DailyLimit>(), "{error:#}");
    assert_eq!(store.assets(1)?, before);
    Ok(())
}

#[test]
fn mailbox_post_daily_quota_exact_limit_counts_claimed_returned_and_hidden_receipts() -> Result<()>
{
    let (file, a, b, _) = fixture("quota-durable", 0)?;
    fund(&a, 3, 200_000)?; // Store 不替应用层设置最低寄件等级。
    let first = money("quota-first", BOUNDARY, 89_999);
    let revision = a.asset_revision(1)?;
    let system = Draft {
        sender: 0,
        recipient: 1,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        postage: 0,
        gold: 90_000,
        expires_at: BOUNDARY + 1000,
        ..money("quota-system", BOUNDARY, 0)
    };
    assert!(a.deliver_letter(&system, &[], BOUNDARY)?);
    // 金额和邮费可使实际扣款超过限额；限额只计算附件金币。
    assert!(send(&a, &first, BOUNDARY)?);
    let letters = b.mailbox(2, BOUNDARY)?;
    let letter = &letters[0];
    let key = letter.attachments[0].key;
    b.extract_mailbox(2, &[key], BOUNDARY, receive, |_, _, _, _, _| Ok(()))?;
    b.remove_mailbox(2, &[letter.key], BOUNDARY, |_| Ok(()))?;
    let once = a.assets(1)?;
    assert!(!a.post_player_letter(
        &first,
        revision,
        &[],
        BOUNDARY + 1,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    assert_eq!(a.assets(1)?, once);
    let last = money("quota-last", BOUNDARY + 1, 1);
    assert!(send(&a, &last, BOUNDARY + 1)?);
    gold_limit(&a, &money("quota-excess", BOUNDARY + 2, 1), BOUNDARY + 2)?;

    // 最后一金币退回，原寄出金额仍占用当天额度，邮费不退。
    assert_eq!(b.expire_mailbox(last.expires_at)?, 1);
    let letters = a.mailbox(1, last.expires_at)?;
    let returned = letters.iter().find(|l| l.sender_name == b"B").unwrap();
    let part = &returned.attachments[0];
    assert_eq!(part.contents, Contents::Gold(1));
    a.extract_mailbox(1, &[part.key], last.expires_at, receive, |_, _, _, _, _| {
        Ok(())
    })?;
    a.remove_mailbox(1, &[returned.key], last.expires_at, |_| Ok(()))?;
    let saved = a.assets(1)?;
    assert_eq!(saved.gold, 110_000 - 100 + 1);
    drop((a, b));
    let (a, _) = open(&file)?;
    assert_eq!(a.assets(1)?, saved);
    assert!(!a.post_player_letter(
        &first,
        revision,
        &[],
        last.expires_at,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    gold_limit(
        &a,
        &money("quota-after-reopen", last.expires_at, 1),
        last.expires_at,
    )?;
    let db = Connection::open(&file.0)?;
    let states = db.prepare("SELECT p.gold_state FROM mailbox_parts p JOIN mailbox_letters l ON l.id=p.letter WHERE l.sender=1 ORDER BY l.id")?
        .query_map([], |row| row.get::<_, String>(0))?.collect::<rusqlite::Result<Vec<_>>>()?;
    assert_eq!(states, ["claimed", "returned"]);
    Ok(())
}

#[test]
fn mailbox_post_daily_quota_business_day_forward_and_backward() -> Result<()> {
    let (file, a, _, _) = fixture("quota-days", 0)?;
    fund(&a, 2, 200_000)?;
    assert_eq!(PurchasePeriod::Daily.starts_at(BOUNDARY - 1), 19);
    assert_eq!(PurchasePeriod::Daily.starts_at(BOUNDARY), 20);
    let yesterday = money("quota-yesterday", BOUNDARY - 1, 39_999);
    assert!(send(&a, &yesterday, BOUNDARY - 1)?);
    assert!(send(&a, &money("quota-today", BOUNDARY, 39_999), BOUNDARY)?);
    // 前一日实际尚可寄 1 金币，但业务日回拨也必须拒绝有金额的新信。
    gold_limit(&a, &money("quota-backwards", BOUNDARY - 1, 1), BOUNDARY - 1)?;
    assert!(send(
        &a,
        &money("quota-backwards-text", BOUNDARY - 1, 0),
        BOUNDARY - 1
    )?);
    assert!(send(
        &a,
        &money("quota-today-last", BOUNDARY + 1, 1),
        BOUNDARY + 1
    )?);
    gold_limit(
        &a,
        &money("quota-today-excess", BOUNDARY + 2, 1),
        BOUNDARY + 2,
    )?;

    // 新业务日的纯文本也推进最近日；再回拨到有富余额的上一日仍拒绝金币。
    let later = BOUNDARY + 2 * 86_400;
    assert!(send(&a, &money("quota-later-text", later, 0), later)?);
    gold_limit(&a, &money("quota-unused-previous", later - 1, 1), later - 1)?;
    assert!(send(&a, &money("quota-later", later, 40_000), later)?);
    gold_limit(&a, &money("quota-later-excess", later + 1, 1), later + 1)?;
    let db = Connection::open(&file.0)?;
    assert_eq!(
        db.query_row(
            "SELECT business_day FROM mailbox_letters WHERE source='quota-backwards-text'",
            [],
            |row| row.get::<_, i64>(0)
        )?,
        19
    );
    assert_eq!(
        db.query_row(
            "SELECT max(business_day) FROM mailbox_letters WHERE sender=1",
            [],
            |row| row.get::<_, i64>(0)
        )?,
        22
    );
    Ok(())
}

#[test]
fn mailbox_post_daily_quota_failed_reserve_and_typed_business_errors_roll_back() -> Result<()> {
    let (file, a, b, _) = fixture("quota-failed", 0)?;
    fund(&a, 1, 100_000)?;
    let before = a.assets(1)?;
    let future = money("quota-future-failed", BOUNDARY + 86_400, 10_000);
    assert!(
        a.post_player_letter(
            &future,
            before.revision,
            &[],
            BOUNDARY + 86_400,
            |_, _| unreachable!(),
            |_, _, _, _| anyhow::bail!("迟到的投影预检失败")
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    let db = Connection::open(&file.0)?;
    assert_eq!(count(&db, "mailbox_letters")?, 0);
    assert_eq!(count(&db, "mailbox_parts")?, 0);

    let mut insufficient = money("quota-insufficient", BOUNDARY, 1);
    insufficient.postage = 100_000;
    assert!(
        send(&a, &insufficient, BOUNDARY)
            .unwrap_err()
            .is::<InsufficientGold>()
    );
    assert!(matches!(
        a.mail_recipient(1, "missing")
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::Missing)
    ));
    assert!(matches!(
        a.mail_recipient(1, "A")
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::SelfSend)
    ));
    assert!(matches!(
        a.mail_recipient(1, "")
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::Invalid)
    ));
    let mut missing = money("quota-missing", BOUNDARY, 1);
    missing.recipient = 99;
    assert!(matches!(
        send(&a, &missing, BOUNDARY)
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::Missing)
    ));
    missing.recipient = 1;
    assert!(matches!(
        send(&a, &missing, BOUNDARY)
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::SelfSend)
    ));
    missing.recipient = 0;
    assert!(matches!(
        send(&a, &missing, BOUNDARY)
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::Invalid)
    ));
    b.change_contact(2, &a, 1, ContactAction::Block)?;
    assert!(matches!(
        send(&a, &money("quota-blocked", BOUNDARY, 1), BOUNDARY)
            .unwrap_err()
            .downcast_ref::<RecipientError>(),
        Some(RecipientError::Blocked)
    ));
    b.change_contact(2, &a, 1, ContactAction::Unblock)?;
    assert_eq!(a.assets(1)?, before);
    assert_eq!(count(&db, "mailbox_letters")?, 0);
    // 失败的未来日没有留下业务日，今日仍可寄，此后同来源可重新提交未来日全额。
    assert!(send(
        &a,
        &money("quota-after-failure", BOUNDARY, 5000),
        BOUNDARY
    )?);
    assert!(send(&a, &future, BOUNDARY + 86_400)?);
    gold_limit(
        &a,
        &money("quota-future-extra", BOUNDARY + 86_400, 1),
        BOUNDARY + 86_400,
    )?;
    let saved = a.assets(1)?;
    // 同账号的另一角色拥有独立额度，不能被角色 1 的当天记录限制。
    a.change(3, |role| {
        role.level = 1;
        Ok(())
    })?;
    a.edit_assets(3, a.asset_revision(3)?, |assets, _| {
        assets.gold = 20_000;
        Ok(())
    })?;
    let sibling = Draft {
        sender: 3,
        sender_name: b"C".to_vec(),
        ..money("quota-sibling", BOUNDARY + 86_400, 10_000)
    };
    assert!(a.post_player_letter(
        &sibling,
        a.asset_revision(3)?,
        &[],
        BOUNDARY + 86_400,
        |_, _| unreachable!(),
        |_, _, _, _| Ok(())
    )?);
    a.create_role(role("B")?, 3, None, |_, _, _| Ok(()))?;
    assert!(matches!(
        send(
            &a,
            &money("quota-ambiguity", BOUNDARY + 2 * 86_400, 1),
            BOUNDARY + 2 * 86_400
        )
        .unwrap_err()
        .downcast_ref::<RecipientError>(),
        Some(RecipientError::Ambiguous)
    ));
    assert_eq!(a.assets(1)?, saved);
    Ok(())
}

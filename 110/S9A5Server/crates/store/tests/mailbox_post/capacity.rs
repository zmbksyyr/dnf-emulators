use super::*;
use rusqlite::types::Value;

fn system(source: &str, recipient: u16) -> Draft {
    Draft {
        source: source.into(),
        sender: 0,
        recipient,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        message: b"notice".to_vec(),
        display_time: 1,
        expires_at: 10_000,
        postage: 0,
        gold: 0,
    }
}

fn fill_text(store: &Store, recipient: u16, n: usize, prefix: &str) -> Result<()> {
    for i in 0..n {
        assert!(store.deliver_letter(&system(&format!("{prefix}-{i}"), recipient), &[], 10)?);
    }
    Ok(())
}

fn ledger(file: &Scratch) -> Result<Vec<Vec<Vec<Value>>>> {
    let db = Connection::open(&file.0)?;
    let mut tables = Vec::new();
    for table in [
        "mailbox_letters",
        "mailbox_parts",
        "player_mail",
        "system_mail",
    ] {
        let mut query = db.prepare(&format!("SELECT * FROM {table} ORDER BY rowid"))?;
        let columns = query.column_count();
        let rows = query
            .query_map([], |row| {
                (0..columns)
                    .map(|column| row.get::<_, Value>(column))
                    .collect::<rusqlite::Result<Vec<_>>>()
            })?
            .collect::<rusqlite::Result<Vec<_>>>()?;
        tables.push(rows);
    }
    Ok(tables)
}

#[test]
fn mailbox_capacity_recipient_full_keeps_all_ledgers_until_same_source_retry() -> Result<()> {
    let (file, a, b, offers) = fixture("capacity-recipient", 1)?;
    fill_text(&b, 2, 100, "recipient")?;
    let before = a.assets(1)?;
    let recipient_before = b.assets(2)?;
    let records = ledger(&file)?;
    let request = draft("recipient-capacity-retry");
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
    assert_eq!(a.assets(1)?, before);
    assert_eq!(b.assets(2)?, recipient_before);
    assert_eq!(ledger(&file)?, records);
    let letters = b.mailbox(2, 10)?;
    assert_eq!(letters.len(), 100);
    b.remove_mailbox(2, &[letters.last().unwrap().key], 11, |_| Ok(()))?;
    assert!(a.post_player_letter(
        &request,
        before.revision,
        &offers,
        11,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let saved = a.assets(1)?;
    assert_eq!(
        saved.gold,
        before.gold - i64::from(request.gold + request.postage)
    );
    assert!(saved.items.is_empty());
    assert_eq!(b.mailbox(2, 11)?.len(), 100);
    let records = ledger(&file)?;
    assert!(!a.post_player_letter(
        &request,
        before.revision,
        &offers,
        12,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    assert_eq!(a.assets(1)?, saved);
    assert_eq!(ledger(&file)?, records);
    Ok(())
}

#[test]
fn mailbox_capacity_sender_reserves_returns_and_claiming_releases_the_budget() -> Result<()> {
    let (file, a, b, offers) = fixture("capacity-sender", 2)?;
    fill_text(&a, 1, 100, "sender")?;
    let before = a.assets(1)?;
    let recipient_before = b.assets(2)?;
    let records = ledger(&file)?;
    let mut first = draft("reserved-first");
    first.expires_at = 100;
    assert!(
        a.post_player_letter(
            &first,
            before.revision,
            &offers[..1],
            10,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before);
    assert_eq!(b.assets(2)?, recipient_before);
    assert_eq!(ledger(&file)?, records);
    assert!(b.mailbox(2, 10)?.is_empty());

    let text = a.mailbox(1, 10)?;
    a.remove_mailbox(1, &[text.last().unwrap().key], 10, |_| Ok(()))?;
    assert!(a.post_player_letter(
        &first,
        before.revision,
        &offers[..1],
        10,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let after_first = a.assets(1)?;
    let extra = system("sender-spare-slot", 1);
    let records = ledger(&file)?;
    // 当前虽仅见99封，未领取的寄件已预留第100封的退件空间。
    assert_eq!(a.mailbox(1, 10)?.len(), 99);
    assert!(a.deliver_letter(&extra, &[], 10).is_err());
    let second_offer = StackOffer {
        revision: after_first.revision,
        ..offers[1]
    };
    let mut second = draft("reserved-second");
    second.expires_at = 100;
    assert!(
        a.post_player_letter(
            &second,
            after_first.revision,
            &[second_offer],
            10,
            debit,
            |_, _, _, _| Ok(())
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, after_first);
    assert_eq!(b.assets(2)?, recipient_before);
    assert_eq!(ledger(&file)?, records);

    let recipient_letters = b.mailbox(2, 10)?;
    let keys = recipient_letters[0]
        .claims()
        .map(|(part, _)| part.key)
        .collect::<Vec<_>>();
    b.extract_mailbox(2, &keys, 11, receive, |_, _, _, _, _| Ok(()))?;
    assert!(a.deliver_letter(&extra, &[], 11)?);
    let text = a.mailbox(1, 11)?;
    assert_eq!(text.len(), 100);
    a.remove_mailbox(1, &[text.last().unwrap().key], 11, |_| Ok(()))?;
    assert!(a.post_player_letter(
        &second,
        after_first.revision,
        &[second_offer],
        11,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let after_second = a.assets(1)?;
    let blocked = system("before-return", 1);
    assert!(a.deliver_letter(&blocked, &[], 99).is_err());
    let returned = a.mailbox(1, 100)?;
    assert_eq!(returned.len(), 100);
    let letter = returned.iter().find(|l| !l.attachments.is_empty()).unwrap();
    assert_eq!(letter.attachments.len(), 2);
    assert!(
        letter
            .attachments
            .iter()
            .any(|v| v.contents == Contents::Gold(second.gold))
    );
    let keys = letter
        .claims()
        .map(|(part, _)| part.key)
        .collect::<Vec<_>>();
    assert!(a.deliver_letter(&blocked, &[], 100).is_err());
    assert!(
        a.extract_mailbox(1, &keys, 100, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert_eq!(a.assets(1)?, after_second);
    // 退件已保存在容量内；只有删去足够的最早文本后，才能在当前展示页领取。
    for _ in 0..4 {
        let current = a.mailbox(1, 100)?;
        let page = s9_store::mailbox::page(&current);
        assert!(!page.iter().any(|item| item.key == letter.key));
        assert_eq!(page.len(), 20);
        let remove = page
            .iter()
            .map(|item| {
                assert!(item.text_only);
                item.key
            })
            .collect::<Vec<_>>();
        a.remove_mailbox(1, &remove, 100, |_| Ok(()))?;
    }
    assert_eq!(a.mailbox(1, 100)?.len(), 20);
    a.extract_mailbox(1, &keys, 100, receive, |_, _, _, _, _| Ok(()))?;
    let after_return = a.assets(1)?;
    assert_eq!(
        after_return.gold,
        after_second.gold + i64::from(second.gold)
    );
    assert_eq!(
        after_return.items[0].identity(),
        (second_offer.origin_character, second_offer.id)
    );
    assert_eq!(after_return.items[0].quantity, second_offer.quantity);
    // 已退回实物的信件仍是可见详情，删除它再投递前次被拒的信件。
    assert_eq!(a.mailbox(1, 100)?.len(), 20);
    a.remove_mailbox(1, &[letter.key], 100, |_| Ok(()))?;
    assert!(a.deliver_letter(&blocked, &[], 100)?);
    assert_eq!(a.mailbox(1, 100)?.len(), 20);
    Ok(())
}

#[test]
fn mailbox_capacity_projection_rows_fold_gold_but_reserve_all_unclaimed_items() -> Result<()> {
    let (file, a, b, offers) = fixture("capacity-rows", 2)?;
    let gifts = vec![
        Gift {
            template: 800,
            quantity: 1
        };
        254
    ];
    assert!(a.deliver_letter(&system("sender-254-items", 1), &gifts, 10)?);
    let before = a.assets(1)?;
    let records = ledger(&file)?;
    let request = draft("two-items-plus-gold");
    // 两件原物需要预留两行，金币与首件同行，不能用一封信只计一行绕过退件预算。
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
    assert_eq!(a.assets(1)?, before);
    assert_eq!(ledger(&file)?, records);
    let sender_key = a.mailbox(1, 10)?[0].attachments[0].key;
    a.extract_mailbox(1, &[sender_key], 10, receive, |_, _, _, _, _| Ok(()))?;
    let before = a.assets(1)?;
    let offers = offers
        .iter()
        .map(|offer| StackOffer {
            revision: before.revision,
            ..*offer
        })
        .collect::<Vec<_>>();
    // 收件角色同样占253行，两件和金币必须恰好达到255行。
    assert!(b.deliver_letter(&system("recipient-253-items", 2), &gifts[..253], 10)?);
    assert!(a.post_player_letter(
        &request,
        before.revision,
        &offers,
        10,
        debit,
        |_, _, _, _| Ok(())
    )?);
    let receiver = b.mailbox(2, 10)?;
    let mixed = receiver
        .iter()
        .find(|letter| letter.sender_code == 1)
        .unwrap();
    assert_eq!(mixed.attachments.len(), 3);
    assert_eq!(mixed.claims().count(), 2);
    assert!(
        a.deliver_letter(&system("sender-row-overflow", 1), &[], 10)
            .is_err()
    );
    let extra = system("recipient-row-overflow", 2);
    assert!(b.deliver_letter(&extra, &[], 10).is_err());
    let receiver_key = receiver
        .iter()
        .find(|letter| letter.sender_code == 0)
        .unwrap()
        .attachments[0]
        .key;
    b.extract_mailbox(2, &[receiver_key], 10, receive, |_, _, _, _, _| Ok(()))?;
    assert!(b.deliver_letter(&extra, &[], 10)?);
    assert!(
        b.deliver_letter(&system("recipient-row-full-again", 2), &[], 10)
            .is_err()
    );
    Ok(())
}

#[test]
fn mailbox_capacity_total_body_rejects_before_inserting_and_retries_after_removal() -> Result<()> {
    let (file, a, _, _) = fixture("capacity-body", 0)?;
    // 16个65535B正文加信件编码头与名称会超过1MiB，尚未达到100封或255行。
    let mut long = system("large", 1);
    long.message = vec![b'x'; usize::from(u16::MAX)];
    for i in 0..15 {
        long.source = format!("large-{i}");
        assert!(a.deliver_letter(&long, &[], 10)?);
    }
    let before = a.assets(1)?;
    let records = ledger(&file)?;
    long.source = "large-overflow".into();
    assert!(a.deliver_letter(&long, &[], 10).is_err());
    assert_eq!(a.assets(1)?, before);
    assert_eq!(ledger(&file)?, records);
    let letters = a.mailbox(1, 10)?;
    assert_eq!(letters.len(), 15);
    a.remove_mailbox(1, &[letters.last().unwrap().key], 11, |_| Ok(()))?;
    assert!(a.deliver_letter(&long, &[], 11)?);
    assert_eq!(a.mailbox(1, 11)?.len(), 15);
    let mut invalid = long.clone();
    invalid.source = "oversized-message".into();
    invalid.message.push(b'x');
    assert!(a.deliver_letter(&invalid, &[], 11).is_err());
    Ok(())
}

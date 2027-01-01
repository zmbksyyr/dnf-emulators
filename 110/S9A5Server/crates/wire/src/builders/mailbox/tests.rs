use super::*;
use crate::{u16at, u32at};
use game::inventory::{Container, Position};

fn u64at(body: &[u8], offset: usize) -> u64 {
    u64::from_le_bytes(body[offset..offset + 8].try_into().unwrap())
}

fn catalog() -> Result<ItemCatalog> {
    ItemCatalog::parse(br#"[
        {"template":11,"name":"Material","max_stack":99,"client_material":91,"bag_page":"materials"},
        {"template":12,"name":"Weapon","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":92,"durability":20}},
        {"template":13,"name":"Quest","max_stack":99,"client_material":93,"bag_page":"quest"}
    ]"#)
}

fn item(template: u32, quantity: u32) -> Item {
    Item {
        id: 1,
        origin_character: 1,
        template,
        quantity,
        position: Position {
            container: Container::Bag,
            slot: 120,
        },
        durability: None,
        metadata: serde_json::Value::Null,
        sort_locked: false,
        trade_lock_until: None,
    }
}

#[test]
fn mailbox_historical_single_gift_preview_requires_system_placeholder_and_known_shape() -> Result<()> {
    let catalog = ItemCatalog::parse(br#"[
        {"template":10326646,"name":"Gift","max_stack":1,"client_material":10326646,"bag_page":"consumables"},
        {"template":10326647,"name":"Other","max_stack":1,"client_material":10326647,"bag_page":"consumables"}
    ]"#)?;
    let raw = item(10326646, 1);
    assert!(item_core(&raw, &catalog).is_err());
    let mut preview = Item { id: 0, origin_character: 0, ..raw };
    let core = item_core(&preview, &catalog)?;
    assert_eq!(u32at(&core, 2)?, 10326646);
    assert_eq!(u32at(&core, 6)?, 1);
    assert!(core[10..].iter().all(|&byte| byte == 0));
    preview.quantity = 2;
    assert!(item_core(&preview, &catalog).is_err());
    preview.quantity = 1;
    preview.template = 10326647;
    assert!(item_core(&preview, &catalog).is_err());
    Ok(())
}

#[test]
fn mailbox_acknowledgments_keep_independent_keys_order_and_reserved_fields() -> Result<()> {
    assert_eq!(open_ack(), a(96, [1, 0, 0, 0]));
    assert_eq!(extract_full_bag(), a(95, [0, 4, 0]));
    let pairs = [
        (0x1000_0000_2222, 0x2000_0000_3333),
        (0x1000_0000_2222, 0x2000_0000_4444),
        (0x1000_0000_5555, 0x2000_0000_6666),
    ];
    let ack = extract_ack(&pairs)?;
    assert_eq!(
        (ack.kind, ack.id, ack.body.len()),
        (1, 95, 6 + 20 * pairs.len())
    );
    assert_eq!(&ack.body[..2], &[1, 0]);
    assert_eq!(u32at(&ack.body, 2)?, 3);
    for (row, &(mail, attachment)) in ack.body[6..].chunks_exact(20).zip(&pairs) {
        assert_eq!(
            (u64at(row, 0), u64at(row, 8), u32at(row, 16)?),
            (mail, attachment, 0)
        );
    }
    let keys = [pairs[2].0, pairs[0].0];
    let ack = remove_ack(&keys)?;
    assert_eq!(
        (ack.kind, ack.id, ack.body.len()),
        (1, 134, 5 + 10 * keys.len())
    );
    assert_eq!(ack.body[0], 1);
    assert_eq!(u32at(&ack.body, 1)?, 2);
    for (row, &key) in ack.body[5..].chunks_exact(10).zip(&keys) {
        assert_eq!((u64at(row, 0), u16at(row, 8)?), (key, 0));
    }
    assert!(extract_ack(&[]).is_err());
    assert!(extract_ack(&[(0, 1)]).is_err());
    assert!(extract_ack(&[(1, 0)]).is_err());
    assert!(extract_ack(&[(1, 10), (2, 10)]).is_err());
    assert!(extract_ack(&vec![(1, 10); MAX_ATTACHMENTS + 1]).is_err());
    assert!(remove_ack(&[]).is_err());
    assert!(remove_ack(&[0]).is_err());
    assert!(remove_ack(&[1, 1]).is_err());
    assert!(remove_ack(&vec![1; MAX_LETTERS + 1]).is_err());
    assert_eq!(alarm(2)?, n(99, [2, 0]));
    assert_eq!(alarm(0)?, n(99, [0, 0]));
    assert!(alarm(MAX_LETTERS + 1).is_err());
    Ok(())
}

#[test]
fn mailbox_list_projects_stack_and_equipment_cores_with_grouped_details() -> Result<()> {
    let catalog = catalog()?;
    let stack = item(11, 4);
    let mut gear = item(12, 1);
    gear.durability = Some(13);
    gear.metadata = serde_json::json!({"reinforcement": 7, "enchant_card": 123, "dimensional": 2});
    let letters = [
        Letter {
            mail_key: 0x1000_0000_0001,
            source: 123,
            source_text: b"one",
            message: b"hello",
            time: 765,
            state: LetterState::Pending,
        },
        Letter {
            mail_key: 0x1000_0000_0002,
            source: 124,
            source_text: b"two",
            message: b"world",
            time: 766,
            state: LetterState::Pending,
        },
        Letter {
            mail_key: 0x1000_0000_0003,
            source: 125,
            source_text: b"three",
            message: b"read",
            time: 767,
            state: LetterState::Extracted,
        },
    ];
    let attachments = [
        Attachment {
            mail_key: letters[0].mail_key,
            attachment_key: 0x2000_0000_0001,
            source: 123,
            source_text: b"one",
            item: Some(&stack),
            gold: 0,
        },
        Attachment {
            mail_key: letters[0].mail_key,
            attachment_key: 0x2000_0000_0002,
            source: 123,
            source_text: b"one",
            item: Some(&gear),
            gold: 0,
        },
        Attachment {
            mail_key: letters[1].mail_key,
            attachment_key: 0x2000_0000_0003,
            source: 124,
            source_text: b"two",
            item: Some(&stack),
            gold: 0,
        },
    ];
    let packet = list(0, &attachments, &letters, &catalog)?;
    assert_eq!((packet.kind, packet.id), (0, 97));
    assert_eq!(&packet.body[..2], &[3, 0]);
    let repeat = list(1, &attachments, &letters, &catalog)?;
    assert_eq!(repeat.body[1], 1);
    assert_eq!(&repeat.body[2..], &packet.body[2..]);
    let mut offset = 2;
    for attachment in &attachments {
        let row = &packet.body[offset..];
        assert_eq!(u64at(row, 0), attachment.attachment_key);
        assert_eq!(u32at(row, 8)?, attachment.source);
        let text_len = u32at(row, 12)? as usize;
        assert_eq!(&row[16..16 + text_len], attachment.source_text);
        let fields = &row[16 + text_len..];
        assert_eq!(u32at(fields, 0)?, 0);
        let client = u32at(fields, 4)?;
        assert_eq!(fields[8], 1);
        let quantity = u32at(fields, 9)?;
        let core = &fields[24..24 + CORE_BYTES];
        let item = attachment.item.unwrap();
        let mut expected = Vec::new();
        append_stack_or_gear(&mut expected, 0, client, item, &catalog);
        assert_eq!(core, expected);
        assert_eq!(u16at(core, 0)?, 0);
        assert_eq!(u32at(core, 2)?, client);
        assert_eq!(u32at(core, 6)?, quantity);
        assert_eq!(client, if item.template == 11 { 91 } else { 92 });
        assert_eq!(quantity, item.quantity);
        let mut outer = 13;
        for source in [11..13, 10..11, 14..18, 18..19, 19..20, 20..22] {
            assert_eq!(&fields[outer..outer + source.len()], &core[source.clone()]);
            outer += source.len();
        }
        assert_eq!(outer, 24);
        if item.template == 11 {
            assert!(core[10..].iter().all(|&byte| byte == 0));
        } else {
            assert_eq!(
                (core[10], u16at(core, 11)?, u32at(core, 14)?, core[19]),
                (7, 13, 123, 2)
            );
        }
        assert_eq!(u32at(fields, 24 + CORE_BYTES)?, 0);
        assert_eq!(u64at(fields, 28 + CORE_BYTES), attachment.mail_key);
        assert_eq!(fields[36 + CORE_BYTES], 0);
        offset += ATTACHMENT_BYTES + text_len;
    }
    assert_eq!(u16at(&packet.body, offset)?, 0);
    assert_eq!(u16at(&packet.body, offset + 2)?, 3);
    offset += 4;
    for letter in &letters {
        let row = &packet.body[offset..];
        assert_eq!(u64at(row, 0), letter.mail_key);
        assert_eq!(u32at(row, 8)?, letter.source);
        let sender_len = u32at(row, 12)? as usize;
        assert_eq!(&row[16..16 + sender_len], letter.source_text);
        let message_len = u32at(row, 16 + sender_len)? as usize;
        assert_eq!(
            &row[20 + sender_len..20 + sender_len + message_len],
            letter.message
        );
        let end = 20 + sender_len + message_len;
        assert_eq!(u32at(row, end)?, letter.time);
        assert_eq!(u16at(row, end + 4)?, letter.state.wire_status());
        assert_eq!(row[end + 6], 0);
        offset += LETTER_BYTES + sender_len + message_len;
    }
    assert_eq!(offset, packet.body.len());

    let after = letters.map(|letter| Letter {
        state: LetterState::Extracted,
        ..letter
    });
    let packet = list(0, &[], &after, &catalog)?;
    assert_eq!(&packet.body[..6], &[0, 0, 0, 0, 3, 0]);
    assert_eq!(alarm(2)?.body, [2, 0]); // 两封待提取邮件，三个附件。
    assert_eq!(alarm(0)?.body, [0, 0]);
    assert_eq!(list(0, &[], &[], &catalog)?.body, [0; 6]);
    Ok(())
}

#[test]
fn mailbox_list_rejects_unrepresentable_fields_and_inconsistent_keys() -> Result<()> {
    let catalog = catalog()?;
    let stack = item(11, 4);
    let letter = Letter {
        mail_key: 1,
        source: 7,
        source_text: b"x",
        message: b"y",
        time: 2,
        state: LetterState::Pending,
    };
    let attachment = Attachment {
        mail_key: 1,
        attachment_key: 10,
        source: 7,
        source_text: b"x",
        item: Some(&stack),
        gold: 0,
    };
    assert!(list(0, &[attachment], &[letter], &catalog).is_ok());
    assert!(
        list(
            0,
            &[Attachment {
                source: 8,
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &[Attachment {
                source_text: b"z",
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    for flag in [2, 255] {
        assert!(list(flag, &[attachment], &[letter], &catalog).is_err());
    }
    assert!(list(1, &[], &[], &catalog).is_err());
    assert!(list(0, &[], &[letter], &catalog).is_err());
    assert!(list(0, &[attachment], &[], &catalog).is_err());
    assert!(list(0, &[attachment], &[letter, letter], &catalog).is_err());
    assert!(list(0, &[attachment, attachment], &[letter], &catalog).is_err());
    assert!(
        list(
            0,
            &[Attachment {
                mail_key: 2,
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &[Attachment {
                attachment_key: 0,
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &[attachment],
            &[Letter {
                state: LetterState::Extracted,
                ..letter
            }],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &vec![attachment; MAX_ATTACHMENTS + 1],
            &[letter],
            &catalog
        )
        .is_err()
    );
    assert!(list(0, &[], &vec![letter; MAX_LETTERS + 1], &catalog).is_err());
    let oversized = vec![b'x'; MAX_LIST_BODY];
    assert!(
        list(
            0,
            &[attachment],
            &[Letter {
                message: &oversized,
                ..letter
            }],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &[Attachment {
                source_text: &oversized,
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    let exact = vec![b'x'; MAX_LIST_BODY - 6 - ATTACHMENT_BYTES - LETTER_BYTES - 2];
    let boundary = Letter {
        message: &exact,
        ..letter
    };
    assert_eq!(
        list(0, &[attachment], &[boundary], &catalog)?.body.len(),
        MAX_LIST_BODY
    );

    for invalid in [item(11, 0), item(12, 2), item(13, 1), item(99, 1)] {
        assert!(
            list(
                0,
                &[Attachment {
                    item: Some(&invalid),
                    ..attachment
                }],
                &[letter],
                &catalog
            )
            .is_err()
        );
    }
    let mut invalid = stack.clone();
    invalid.metadata = serde_json::json!({"unknown": true});
    assert!(
        list(
            0,
            &[Attachment {
                item: Some(&invalid),
                ..attachment
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    Ok(())
}

#[test]
fn mailbox_compat_gold_has_independent_core_and_text_only_details() -> Result<()> {
    let catalog = catalog()?;
    let stack = item(11, 4);
    let letter = Letter {
        mail_key: 1,
        source: 9,
        source_text: b"x",
        message: b"y",
        time: 3,
        state: LetterState::Pending,
    };
    let gold = Attachment {
        mail_key: 1,
        attachment_key: 12,
        source: 9,
        source_text: b"x",
        item: None,
        gold: 234,
    };
    let item = Attachment {
        attachment_key: 13,
        item: Some(&stack),
        gold: 0,
        ..gold
    };
    let details = [
        letter,
        Letter {
            mail_key: 2,
            state: LetterState::TextUnread,
            ..letter
        },
        Letter {
            mail_key: 3,
            state: LetterState::TextRead,
            ..letter
        },
        Letter {
            mail_key: 4,
            state: LetterState::Extracted,
            ..letter
        },
    ];
    let packet = list(0, &[gold, item], &details, &catalog)?;
    assert_eq!(&packet.body[..2], &[2, 0]);
    let fields = &packet.body[2 + 16 + gold.source_text.len()..];
    assert_eq!(u32at(fields, 0)?, 234);
    assert!(fields[4..24].iter().all(|&byte| byte == 0));
    let core = &fields[24..24 + CORE_BYTES];
    assert_eq!(core[93], 255);
    assert_eq!(core.iter().filter(|&&byte| byte != 0).count(), 1);
    assert_eq!(u64at(fields, 28 + CORE_BYTES), gold.mail_key);
    let item_fields = &packet.body[2 + ATTACHMENT_BYTES + 1 + 16 + 1..];
    assert_eq!(
        (
            u32at(item_fields, 0)?,
            u32at(item_fields, 4)?,
            item_fields[8]
        ),
        (0, 91, 1)
    );
    let mut offset = 2 + 2 * (ATTACHMENT_BYTES + 1);
    assert_eq!(&packet.body[offset..offset + 4], &[0, 0, 4, 0]);
    offset += 4;
    for (letter, expected) in details.iter().zip([1, 1, 2, 2]) {
        assert_eq!(u64at(&packet.body, offset), letter.mail_key);
        assert_eq!(
            u16at(&packet.body, offset + LETTER_BYTES - 3 + 2)?,
            expected
        );
        offset += LETTER_BYTES + 2;
    }
    assert_eq!(offset, packet.body.len());
    assert!(list(0, &[Attachment { gold: 1, ..item }], &[letter], &catalog).is_err());
    assert!(list(0, &[Attachment { gold: 0, ..gold }], &[letter], &catalog).is_err());
    assert!(
        list(
            0,
            &[Attachment {
                gold: i32::MAX as u32 + 1,
                ..gold
            }],
            &[letter],
            &catalog
        )
        .is_err()
    );
    assert!(
        list(
            0,
            &[Attachment {
                mail_key: 2,
                ..gold
            }],
            &details[1..],
            &catalog
        )
        .is_err()
    );
    for malformed in [&[0][..], &[0x81][..]] {
        assert!(
            list(
                0,
                &[gold],
                &[Letter {
                    message: malformed,
                    ..letter
                }],
                &catalog
            )
            .is_err()
        );
        assert!(
            list(
                0,
                &[Attachment {
                    source_text: malformed,
                    ..gold
                }],
                &[letter],
                &catalog
            )
            .is_err()
        );
    }
    Ok(())
}

#[test]
fn mailbox_compat_send_and_recipient_acknowledgments_use_reference_shapes() -> Result<()> {
    use crate::mailbox::{MULTI_SEND, QUERY_RECIPIENT, SEND, encode_text};
    assert_eq!(compat_send_ack(SEND)?, a(94, [1]));
    assert_eq!(compat_send_ack(MULTI_SEND)?, a(315, [1]));
    assert!(compat_send_ack(EXTRACT).is_err());
    let name = encode_text("青松")?;
    let ack = compat_recipient_ack("青松", 4, 110, 8, 2)?;
    assert_eq!((ack.kind, ack.id), (1, QUERY_RECIPIENT));
    assert_eq!(ack.body[0], 1);
    assert_eq!(u32at(&ack.body, 1)? as usize, name.len());
    assert_eq!(&ack.body[5..5 + name.len()], &name);
    assert_eq!(&ack.body[5 + name.len()..], &[4, 110, 0, 8, 2, 0, 0, 0, 0]);
    assert!(compat_recipient_ack("", 4, 110, 8, 2).is_err());
    assert!(compat_recipient_ack(&"甲".repeat(10), 4, 110, 8, 2).is_err());
    for (op, code) in [(SEND, 235), (MULTI_SEND, 17), (QUERY_RECIPIENT, 21)] {
        let ack = compat_rejected(op, code)?;
        assert_eq!(
            (ack.kind, ack.id, ack.body),
            (1, op, vec![0, code as u8, 0])
        );
    }
    assert!(compat_rejected(SEND, 21).is_err());
    assert!(compat_rejected(QUERY_RECIPIENT, 235).is_err());
    assert!(compat_rejected(EXTRACT, 4).is_err());
    Ok(())
}

#[test]
fn mailbox_compat_change_ack_and_open_preserve_default_shape() -> Result<()> {
    let keys = [0x1000_0000_0001, 0x1000_0000_0002];
    assert_eq!(open_ack(), compat_open_ack(0));
    assert_eq!(compat_open_ack(258), a(96, [1, 0, 2, 1]));
    for state in [LetterChange::Remove, LetterChange::Read, LetterChange::Save] {
        let ack = compat_change_ack(&keys, state)?;
        assert_eq!((ack.kind, ack.id, ack.body.len()), (1, 134, 25));
        assert_eq!(ack.body[0], 1);
        assert_eq!(u32at(&ack.body, 1)?, 2);
        for (row, key) in ack.body[5..].chunks_exact(10).zip(keys) {
            assert_eq!((u64at(row, 0), u16at(row, 8)?), (key, state as u16));
        }
    }
    assert_eq!(
        remove_ack(&keys)?,
        compat_change_ack(&keys, LetterChange::Remove)?
    );
    assert!(compat_change_ack(&keys[..0], LetterChange::Read).is_err());
    assert!(compat_change_ack(&[0], LetterChange::Save).is_err());
    assert!(compat_change_ack(&[keys[0], keys[0]], LetterChange::Save).is_err());
    Ok(())
}

#[test]
fn mailbox_compat_mixed_gold_only_on_each_first_item() -> Result<()> {
    let catalog = catalog()?;
    let stack = item(11, 5);
    let letter = Letter {
        mail_key: 1,
        source: 7,
        source_text: b"x",
        message: b"y",
        time: 2,
        state: LetterState::Pending,
    };
    let second_letter = Letter {
        mail_key: 2,
        ..letter
    };
    let details = [
        CompatLetter {
            letter,
            read: false,
            saved: false,
        },
        CompatLetter {
            letter: second_letter,
            read: false,
            saved: false,
        },
    ];
    let first = Attachment {
        mail_key: 1,
        attachment_key: 11,
        source: 7,
        source_text: b"x",
        item: Some(&stack),
        gold: 300,
    };
    let second = Attachment {
        attachment_key: 12,
        gold: 0,
        ..first
    };
    let other = Attachment {
        mail_key: 2,
        attachment_key: 21,
        gold: 200,
        ..first
    };
    assert!(list(0, &[first, second], &[letter], &catalog).is_err());
    let packet = compat_list(0, 0, &[first, second, other], &details, &catalog)?;
    assert_eq!(&packet.body[..2], &[3, 0]);
    let mut offset = 2;
    for attachment in [first, second, other] {
        let row = &packet.body[offset..];
        assert_eq!(u64at(row, 0), attachment.attachment_key);
        let fields = &row[16 + attachment.source_text.len()..];
        assert_eq!(
            (u32at(fields, 0)?, u32at(fields, 4)?, fields[8]),
            (attachment.gold, 91, 1)
        );
        let mut core = Vec::new();
        append_stack_or_gear(&mut core, 0, 91, &stack, &catalog);
        assert_eq!(&fields[24..24 + CORE_BYTES], &core);
        assert_eq!(u64at(fields, 28 + CORE_BYTES), attachment.mail_key);
        offset += ATTACHMENT_BYTES + attachment.source_text.len();
    }
    assert_eq!(&packet.body[offset..offset + 4], &[0, 0, 2, 0]);

    let single = [details[0]];
    assert!(compat_list(0, 0, &[first], &single, &catalog).is_ok());
    assert!(compat_list(0, 0, &[second, first], &single, &catalog).is_err());
    assert!(
        compat_list(
            0,
            0,
            &[first, Attachment { gold: 3, ..second }],
            &single,
            &catalog
        )
        .is_err()
    );
    assert!(
        compat_list(
            0,
            0,
            &[Attachment {
                gold: i32::MAX as u32 + 1,
                ..first
            }],
            &single,
            &catalog
        )
        .is_err()
    );

    let pure_gold = Attachment {
        item: None,
        ..first
    };
    let packet = compat_list(0, 0, &[pure_gold], &single, &catalog)?;
    let fields = &packet.body[2 + 16 + 1..];
    assert_eq!(
        (u32at(fields, 0)?, fields[8], fields[24 + 93]),
        (300, 0, 255)
    );
    assert!(compat_list(0, 0, &[pure_gold, second], &single, &catalog).is_err());
    assert!(compat_list(0, 0, &[second, pure_gold], &single, &catalog).is_err());
    assert!(
        compat_list(
            0,
            0,
            &[Attachment {
                gold: 0,
                ..pure_gold
            }],
            &single,
            &catalog
        )
        .is_err()
    );
    Ok(())
}

#[test]
fn mailbox_compat_pages_keep_read_saved_and_pending_assets_independent() -> Result<()> {
    let catalog = catalog()?;
    let stack = item(11, 5);
    let pending = Letter {
        mail_key: 1,
        source: 7,
        source_text: b"x",
        message: b"y",
        time: 2,
        state: LetterState::Pending,
    };
    let attachment = Attachment {
        mail_key: 1,
        attachment_key: 11,
        source: 7,
        source_text: b"x",
        item: Some(&stack),
        gold: 0,
    };
    let details = [
        CompatLetter {
            letter: pending,
            read: true,
            saved: false,
        },
        CompatLetter {
            letter: Letter {
                mail_key: 2,
                ..pending
            },
            read: true,
            saved: true,
        },
        CompatLetter {
            letter: Letter {
                mail_key: 3,
                state: LetterState::Extracted,
                ..pending
            },
            read: true,
            saved: true,
        },
        CompatLetter {
            letter: Letter {
                mail_key: 4,
                state: LetterState::TextUnread,
                ..pending
            },
            read: false,
            saved: false,
        },
    ];
    let second = Attachment {
        mail_key: 2,
        attachment_key: 12,
        ..attachment
    };
    let packet = compat_list(0, 19, &[attachment, second], &details, &catalog)?;
    let mut offset = 2 + 2 * (ATTACHMENT_BYTES + 1);
    assert_eq!(&packet.body[offset..offset + 4], &[19, 0, 4, 0]);
    offset += 4;
    for (detail, status) in details.iter().zip([2, 3, 3, 1]) {
        assert_eq!(u64at(&packet.body, offset), detail.letter.mail_key);
        assert_eq!(u16at(&packet.body, offset + LETTER_BYTES - 3 + 2)?, status);
        offset += LETTER_BYTES + 2;
    }
    assert_eq!(offset, packet.body.len());
    assert!(compat_list(0, 0, &[], &details, &catalog).is_err());
    assert!(compat_list(0, 0, &[attachment], &details[2..], &catalog).is_err());
    assert!(
        compat_list(
            0,
            0,
            &[attachment, second],
            &[details[0], details[0]],
            &catalog
        )
        .is_err()
    );

    let continuation = compat_list(1, 2, &[], &details[2..], &catalog)?;
    assert_eq!(&continuation.body[..6], &[0, 1, 2, 0, 2, 0]);
    assert!(list(1, &[], &[details[2].letter], &catalog).is_err());
    assert!(compat_list(1, 1, &[], &[], &catalog).is_err());
    assert!(compat_list(2, 2, &[], &details[2..], &catalog).is_err());
    let default_letters = [pending, details[2].letter, details[3].letter];
    let equivalent = [
        CompatLetter {
            letter: pending,
            read: false,
            saved: false,
        },
        CompatLetter {
            saved: false,
            ..details[2]
        },
        details[3],
    ];
    assert_eq!(
        list(0, &[attachment], &default_letters, &catalog)?,
        compat_list(0, 0, &[attachment], &equivalent, &catalog)?
    );
    Ok(())
}

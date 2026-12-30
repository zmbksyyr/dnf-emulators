use super::*;

#[test]
fn mailbox_request_requires_exact_shape_distinct_nonzero_keys_and_counts() -> Result<()> {
    open_request(&[0])?;
    for body in [&[][..], &[1], &[0, 0], &[0, 0, 0, 0, 0]] {
        assert!(open_request(body).is_err());
    }

    let keys = [0x1000_0000_1234_u64, 0x2000_0000_5678_u64];
    let mut extract = vec![0];
    extract.extend(2u32.to_le_bytes());
    for key in keys {
        extract.extend(key.to_le_bytes());
    }
    assert_eq!(extract_request(&extract)?, keys);
    let mut remove = 2u32.to_le_bytes().to_vec();
    for key in keys {
        remove.extend(key.to_le_bytes());
    }
    remove.extend([0, 0]);
    assert_eq!(remove_request(&remove)?, keys);
    for end in 0..extract.len() {
        assert!(extract_request(&extract[..end]).is_err());
    }
    for end in 0..remove.len() {
        assert!(remove_request(&remove[..end]).is_err());
    }
    for (body, parse, key_start, count_start) in [
        (
            &extract,
            extract_request as fn(&[u8]) -> Result<Vec<u64>>,
            5,
            1,
        ),
        (&remove, remove_request, 4, 0),
    ] {
        let mut invalid = body.clone();
        invalid.push(0);
        assert!(parse(&invalid).is_err());
        invalid = body.clone();
        invalid[key_start..key_start + 8].fill(0);
        assert!(parse(&invalid).is_err());
        invalid = body.clone();
        invalid[key_start + 8..key_start + 16].copy_from_slice(&keys[0].to_le_bytes());
        assert!(parse(&invalid).is_err());
        invalid = body.clone();
        invalid[count_start..count_start + 4].copy_from_slice(&0u32.to_le_bytes());
        assert!(parse(&invalid).is_err());
        invalid[count_start..count_start + 4].copy_from_slice(&u32::MAX.to_le_bytes());
        assert!(parse(&invalid).is_err());
    }
    extract[0] = 1;
    assert!(extract_request(&extract).is_err());
    for byte in [remove.len() - 2, remove.len() - 1] {
        let mut invalid = remove.clone();
        invalid[byte] = 1;
        assert!(remove_request(&invalid).is_err());
    }
    Ok(())
}

#[test]
fn mailbox_request_accepts_only_counts_representable_by_list() -> Result<()> {
    let mut extract = vec![0];
    extract.extend((MAX_ATTACHMENTS as u32).to_le_bytes());
    for value in 1..=MAX_ATTACHMENTS {
        extract.extend((value as u64).to_le_bytes());
    }
    assert_eq!(extract_request(&extract)?.len(), MAX_ATTACHMENTS);
    extract[1..5].copy_from_slice(&((MAX_ATTACHMENTS + 1) as u32).to_le_bytes());
    extract.extend(((MAX_ATTACHMENTS + 1) as u64).to_le_bytes());
    assert!(extract_request(&extract).is_err());

    let mut remove = (MAX_LETTERS as u32).to_le_bytes().to_vec();
    for value in 1..=MAX_LETTERS {
        remove.extend((value as u64).to_le_bytes());
    }
    remove.extend([0, 0]);
    assert_eq!(remove_request(&remove)?.len(), MAX_LETTERS);
    remove.truncate(remove.len() - 2);
    remove[..4].copy_from_slice(&((MAX_LETTERS + 1) as u32).to_le_bytes());
    remove.extend(((MAX_LETTERS + 1) as u64).to_le_bytes());
    remove.extend([0, 0]);
    assert!(remove_request(&remove).is_err());
    Ok(())
}

fn append_block(body: &mut Vec<u8>, text: &[u8]) {
    body.extend((text.len() as u32).to_le_bytes());
    body.extend(text);
}

fn attachment_row(space: u8, slot: u16, template: u32, quantity: u32) -> [u8; 11] {
    let mut row = [0; 11];
    row[0] = space;
    row[1..3].copy_from_slice(&slot.to_le_bytes());
    row[3..7].copy_from_slice(&template.to_le_bytes());
    row[7..11].copy_from_slice(&quantity.to_le_bytes());
    row
}

#[test]
fn mailbox_compat_recipient_and_text_require_lossless_gbk() -> Result<()> {
    let name = encode_text("青松")?;
    assert_eq!(decode_text(&name)?, "青松");
    assert_eq!(decode_text(b"mail")?, "mail");
    assert!(encode_text("甲\0乙").is_err());
    assert!(encode_text("😀").is_err());
    assert!(decode_text(&[0x81]).is_err());
    assert!(decode_text(&[0]).is_err());

    let mut body = Vec::new();
    append_block(&mut body, &name);
    body.push(7);
    assert_eq!(
        compat_recipient_request(&body)?,
        RecipientRequest {
            name: "青松".into(),
            recipient_server: 7
        }
    );
    for end in 0..body.len() {
        assert!(compat_recipient_request(&body[..end]).is_err());
    }
    body.push(0);
    assert!(compat_recipient_request(&body).is_err());
    for invalid in [
        encode_text(&"甲".repeat(10))?,
        b"bad-name".to_vec(),
        vec![0x81],
        vec![0],
        Vec::new(),
    ] {
        let mut body = Vec::new();
        append_block(&mut body, &invalid);
        body.push(0);
        assert!(compat_recipient_request(&body).is_err());
    }
    Ok(())
}

#[test]
fn mailbox_compat_send_requests_keep_raw_fields_and_reject_bad_attachments() -> Result<()> {
    use crate::mailbox::{MULTI_SEND, SEND};
    let name = encode_text("青松")?;
    let message = encode_text("邮寄测试")?;
    let build = |op, gold: u32, rows: &[[u8; 11]], text: &[u8]| {
        let mut body = Vec::new();
        append_block(&mut body, &name);
        body.extend(gold.to_le_bytes());
        if op == MULTI_SEND {
            body.push(rows.len() as u8);
        }
        for row in rows {
            body.extend(row);
        }
        append_block(&mut body, text);
        body.extend(11u32.to_le_bytes());
        body.push(7);
        body
    };
    let row1 = attachment_row(0, 65, 77, 2);
    let row2 = attachment_row(0, 66, 78, 1);
    let single = build(SEND, 123, &[row1], &message);
    let multi = build(MULTI_SEND, 123, &[row1, row2], &message);
    let parsed = compat_send_request(SEND, &single)?;
    assert_eq!(
        (
            parsed.recipient.as_str(),
            parsed.gold,
            parsed.message.as_str(),
            parsed.special_recipient,
            parsed.recipient_server
        ),
        ("青松", 123, "邮寄测试", 11, 7)
    );
    assert_eq!(
        parsed.attachments,
        [SendAttachment {
            space: 0,
            slot: 65,
            template: 77,
            quantity: 2
        }]
    );
    let parsed = compat_send_request(MULTI_SEND, &multi)?;
    assert_eq!(
        parsed.attachments,
        [
            SendAttachment {
                space: 0,
                slot: 65,
                template: 77,
                quantity: 2
            },
            SendAttachment {
                space: 0,
                slot: 66,
                template: 78,
                quantity: 1
            },
        ]
    );
    assert!(
        compat_send_request(SEND, &build(SEND, 0, &[[0; 11]], &message))?
            .attachments
            .is_empty()
    );
    for (op, valid) in [(SEND, &single), (MULTI_SEND, &multi)] {
        for end in 0..valid.len() {
            assert!(compat_send_request(op, &valid[..end]).is_err());
        }
        let mut trailing = valid.clone();
        trailing.push(0);
        assert!(compat_send_request(op, &trailing).is_err());
        assert!(
            compat_send_request(op, &build(op, i32::MAX as u32 + 1, &[row1], &message)).is_err()
        );
        assert!(
            compat_send_request(op, &build(op, 1, &[row1], &[b'x'; COMPAT_MAX_MESSAGE + 1]))
                .is_err()
        );
        assert!(compat_send_request(op, &build(op, 1, &[row1], &[0x81])).is_err());
    }
    for invalid in [
        vec![],
        vec![[0; 11]],
        vec![row1, row1],
        vec![attachment_row(0, 0, 0, 1)],
        vec![attachment_row(0, 0, 1, 0)],
        vec![attachment_row(0, 0, i32::MAX as u32 + 1, 1)],
        vec![attachment_row(0, 0, 1, i32::MAX as u32 + 1)],
        vec![row1; COMPAT_MAX_SEND_ATTACHMENTS + 1],
    ] {
        assert!(
            compat_send_request(MULTI_SEND, &build(MULTI_SEND, 1, &invalid, &message)).is_err()
        );
    }
    let rows = (0..COMPAT_MAX_SEND_ATTACHMENTS)
        .map(|index| attachment_row(0, index as u16, 7, 1))
        .collect::<Vec<_>>();
    assert_eq!(
        compat_send_request(MULTI_SEND, &build(MULTI_SEND, 0, &rows, &message))?
            .attachments
            .len(),
        COMPAT_MAX_SEND_ATTACHMENTS
    );
    Ok(())
}

#[test]
fn mailbox_compat_letter_change_rejects_unknown_states_and_keeps_remove_strict() -> Result<()> {
    let keys = [0x1000_0000_1234u64, 0x2000_0000_4321u64];
    let mut body = 2u32.to_le_bytes().to_vec();
    for key in keys {
        body.extend(key.to_le_bytes());
    }
    body.extend([0, 0]);
    for state in [LetterChange::Remove, LetterChange::Read, LetterChange::Save] {
        let mut request = body.clone();
        request[20..22].copy_from_slice(&(state as u16).to_le_bytes());
        assert_eq!(
            compat_change_request(&request)?,
            ChangeRequest {
                mail_keys: keys.to_vec(),
                state
            }
        );
        assert_eq!(
            remove_request(&request).is_ok(),
            state == LetterChange::Remove
        );
    }
    for state in [1u16, 4, 256, u16::MAX] {
        let mut request = body.clone();
        request[20..22].copy_from_slice(&state.to_le_bytes());
        assert!(compat_change_request(&request).is_err());
    }
    let mut duplicate = body.clone();
    duplicate[12..20].copy_from_slice(&keys[0].to_le_bytes());
    assert!(compat_change_request(&duplicate).is_err());
    duplicate[4..12].fill(0);
    assert!(compat_change_request(&duplicate).is_err());
    body.push(0);
    assert!(compat_change_request(&body).is_err());
    Ok(())
}

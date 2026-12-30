use super::*;
use game::inventory::{BAG_EQUIPMENT_PAGE, Container};
use resources::{items::ItemCatalog, pvf::Archive};

fn extract(keys: &[u64]) -> Vec<u8> {
    let mut body = vec![0];
    body.extend((keys.len() as u32).to_le_bytes());
    for key in keys {
        body.extend(key.to_le_bytes());
    }
    body
}

fn previews(packets: &[Packet]) -> Result<Vec<(u64, &[u8])>> {
    let list = packets.iter().find(|p| p.kind == 0 && p.id == mailbox::LIST).unwrap();
    let mut cursor = 2;
    let mut rows = Vec::new();
    for _ in 0..list.body[0] {
        let key = u64::from_le_bytes(list.body[cursor..cursor + 8].try_into()?);
        let source_len = u32at(&list.body, cursor + 12)? as usize;
        let core = cursor + 40 + source_len;
        rows.push((key, &list.body[core..core + 203]));
        cursor += 256 + source_len;
    }
    Ok(rows)
}

#[test]
#[ignore = "需要本版原生装备目录"]
fn v50_mailbox_equipment_mixed_send_preserves_original_preview_and_retry() -> Result<()> {
    const GEAR: u32 = 31062;
    const COAT: u32 = 400070176;
    const DENIED: u32 = 100390990;
    let (mut left, mut right, mut alice, mut bob) = traders()?;
    // 双账号夹具原先共享资源。独立取得右侧同型资源，角色、会话及仓储仍使用原双账号实例。
    right.resources = traders()?.0.resources;
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    left.resources.items.merge_from_pvf(&mut archive)?;
    let mut snapshot = Vec::new();
    left.resources.items.write_snapshot(&mut snapshot)?;
    right.resources.items = ItemCatalog::read_snapshot(&mut archive, snapshot.as_slice())?;
    drop(snapshot);
    for app in [&left, &right] {
        assert!(app.resources.items.get(GEAR)?.mailable_equipment());
        assert!(app.resources.items.get(COAT)?.mailable_equipment());
        assert!(!app.resources.items.get(DENIED)?.mailable_equipment());
    }
    left.mail_policy = Some(POLICY);
    right.mail_policy = Some(POLICY);
    let sender = alice.session.selected.unwrap();
    let recipient = bob.session.selected.unwrap();
    left.db.change(sender, |role| { role.level = 5; Ok(()) })?;
    let system = crate::MailDraft {
        source: "equipment-gift".into(), sender: 0, recipient: sender, sender_code: 0,
        sender_name: b"System".to_vec(), recipient_name: vec![], message: vec![],
        display_time: 10, expires_at: 100, postage: 0, gold: 0,
    };
    assert!(left.deliver_system_letter(&system, &[crate::MailGift { template: GEAR, quantity: 1 }], 10)?);
    let opened = alice.dispatch(&left, mailbox::OPEN, 10, &[0], 10)?;
    let key = previews(&opened)?[0].0;
    let mail_key = left.db.mailbox(sender, 10)?[0].key;
    assert!(alice.dispatch(&left, mailbox::EXTRACT, 11, &extract(&[key]), 11)?
        .contains(&mailbox::extract_ack(&[(mail_key, key)])?));
    give(peer(&left, &alice), 901, 6)?;
    give(peer(&left, &alice), COAT, 1)?;
    give(peer(&left, &alice), DENIED, 1)?;
    let before = left.db.edit_assets(sender, left.db.asset_revision(sender)?, |bag, _| {
        bag.gold = 1000;
        bag.items.iter_mut().find(|i| i.template == GEAR).unwrap().durability = Some(17);
        Ok(())
    })?;
    let original = source_item(&before, GEAR).clone();
    let gear_slot = inventory::client_bag_slot(&original).unwrap();
    let denied_slot = inventory::client_bag_slot(source_item(&before, DENIED)).unwrap();
    for (seq, row, code) in [
        (12, attachment(0, gear_slot, COAT, 1), 17),
        (13, attachment(0, gear_slot, GEAR, 2), 17),
        (14, attachment(0, denied_slot, DENIED, 1), 23),
    ] {
        let body = send_body(mailbox::SEND, "Flame", 0, &[row], "", 7, 0)?;
        assert_eq!(alice.dispatch(&left, mailbox::SEND, seq, &body, 12)?,
            [mailbox::compat_rejected(mailbox::SEND, code)?]);
        assert_eq!(left.assets(sender)?, before);
        assert!(right.db.mailbox(recipient, 12)?.is_empty());
    }
    let rows = [attachment(0, gear_slot, GEAR, 1),
        attachment(0, inventory::client_bag_slot(source_item(&before, 901)).unwrap(), 810901, 2)];
    let body = send_body(mailbox::MULTI_SEND, "Flame", 125, &rows, "装备和材料", 7, 0)?;
    let received = alice.dispatch(&left, mailbox::MULTI_SEND, 15, &body, 13)?;
    assert_eq!(received[0], mailbox::compat_send_ack(mailbox::MULTI_SEND)?);
    let paid = left.assets(sender)?;
    assert_eq!(paid.gold, before.gold - 171);
    assert!(paid.items.iter().all(|item| item.identity() != original.identity()));
    assert_eq!(source_item(&paid, 901).quantity, 4);
    assert!(alice.dispatch(&left, mailbox::MULTI_SEND, 15, &body, 14)?
        .contains(&mailbox::compat_send_ack(mailbox::MULTI_SEND)?));
    assert_eq!(alice.dispatch(&left, mailbox::MULTI_SEND, 16, &body, 14)?,
        [mailbox::compat_rejected(mailbox::MULTI_SEND, 17)?]);
    assert_eq!(left.assets(sender)?, paid);
    let letters = right.db.mailbox(recipient, 14)?;
    assert_eq!(letters.len(), 1);
    let letter = &letters[0];
    let keys: Vec<_> = letter.claims().map(|(part, _)| part.key).collect();
    assert_eq!(keys.len(), 2);
    assert_eq!(letter.claims().next().unwrap().0.contents, Contents::Escrow(original.clone()));
    let request = extract(&keys);
    let recipient_before = right.assets(recipient)?;

    // 已寄出的原物即使资源权限被撤下，仍可见其待领预览，领取保持原单和资产。
    let revoked = ItemCatalog::parse(br#"[
        {"template":31062,"name":"Revolver","max_stack":1,"equipment_slot":0,"client_equipment":{"template":31062,"durability":45}},
        {"template":901,"name":"Ore","max_stack":10,"bag_page":"materials","client_material":810901}
    ]"#)?;
    let native = std::mem::replace(&mut right.resources.items, revoked);
    let opened = bob.dispatch(&right, mailbox::OPEN, 17, &[0], 14)?;
    let preview = previews(&opened)?;
    assert_eq!(preview[0].0, keys[0]);
    assert_eq!(u16at(preview[0].1, 11)?, 17);
    assert!(rejected(bob.dispatch(&right, mailbox::EXTRACT, 18, &request, 14), mailbox::EXTRACT));
    assert_eq!(right.assets(recipient)?, recipient_before);
    assert_eq!(right.db.mailbox(recipient, 14)?, letters);
    right.resources.items = native;

    let free = (0..BAG_EQUIPMENT_PAGE).filter(|&slot| !recipient_before.items.iter()
        .any(|i| i.position.container == Container::Bag && i.position.slot == slot)).count();
    assert!(free > 0);
    let full = give(peer(&right, &bob), COAT, free as u32)?;
    let opened = bob.dispatch(&right, mailbox::OPEN, 19, &[0], 15)?;
    let rows = previews(&opened)?;
    assert_eq!(rows.iter().map(|(key, _)| *key).collect::<Vec<_>>(), keys);
    assert_eq!(u32at(rows[0].1, 2)?, GEAR);
    assert_eq!(u16at(rows[0].1, 11)?, 17);
    assert_eq!(u32at(rows[1].1, 2)?, 810901);
    assert_eq!(bob.dispatch(&right, mailbox::EXTRACT, 20, &request, 15)?, [mailbox::extract_full_bag()]);
    assert_eq!(right.assets(recipient)?, full);
    assert_eq!(right.db.mailbox(recipient, 15)?, letters);
    let position = source_item(&full, COAT).position;
    let freed = right.db.edit_assets(recipient, full.revision, |bag, _| {
        let index = bag.items.iter().position(|item| item.position == position).unwrap();
        bag.take(index, 1)
    })?;
    let accepted = bob.dispatch(&right, mailbox::EXTRACT, 21, &request, 16)?;
    assert_eq!(accepted[0], mailbox::extract_ack(&keys.iter().map(|key| (letter.key, *key)).collect::<Vec<_>>())?);
    let update = accepted.iter().find(|p| p.kind == 0 && p.id == 14).unwrap();
    assert_eq!(u16at(&update.body, 1)?, 2);
    let (projected, tail) = update.body[3..].as_chunks::<203>();
    assert!(tail.is_empty());
    for (_, core) in rows {
        let template = u32at(core, 2)?;
        let row = projected.iter().find(|row| u32at(*row, 2).unwrap() == template).unwrap();
        assert_eq!(&row[2..], &core[2..]);
    }
    let saved = right.assets(recipient)?;
    let expected = Item { position, ..original };
    assert_eq!(source_item(&saved, GEAR), &expected);
    let row = projected.iter().find(|row| u32at(*row, 2).unwrap() == GEAR).unwrap();
    assert_eq!(u16at(row, 0)?, inventory::client_bag_slot(&expected).unwrap());
    assert_eq!(saved.revision, freed.revision + 1);
    assert_eq!(saved.gold, freed.gold + 125);
    assert_eq!(source_item(&saved, 901).quantity, 2);
    assert!(rejected(bob.dispatch(&right, mailbox::EXTRACT, 22, &request, 16), mailbox::EXTRACT));
    assert_eq!(right.assets(recipient)?, saved);

    // 单件 C94 的缺省耐久原件在无人领取时返还原寄件角色。
    let coat = source_item(&paid, COAT).clone();
    assert!(coat.durability.is_none());
    let single = send_body(mailbox::SEND, "Flame", 0,
        &[attachment(0, inventory::client_bag_slot(&coat).unwrap(), COAT, 1)], "", 7, 0)?;
    assert_eq!(alice.dispatch(&left, mailbox::SEND, 23, &single, 17)?[0], mailbox::compat_send_ack(mailbox::SEND)?);
    let expiry = 17 + u64::from(POLICY.lifetime_seconds);
    bob.dispatch(&right, mailbox::OPEN, 24, &[0], expiry)?;
    let returned = alice.dispatch(&left, mailbox::OPEN, 25, &[0], expiry)?;
    let rows = previews(&returned)?;
    let key = rows.iter().find(|(_, core)| u32at(core, 2).unwrap() == COAT).unwrap().0;
    alice.dispatch(&left, mailbox::EXTRACT, 26, &extract(&[key]), expiry)?;
    let after = left.assets(sender)?;
    let original = source_item(&after, COAT);
    assert_eq!(original, &Item { position: original.position, ..coat });
    assert_eq!(after.gold, paid.gold - 20);
    Ok(())
}

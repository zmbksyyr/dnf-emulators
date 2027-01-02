use super::*;
use crate::ClientSession;
use anyhow::Context;
use game::{Repository, inventory::Container};
use std::collections::{BTreeMap, BTreeSet};

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原生资源"]
fn mailbox_native_mixed_letters_preserve_details_and_retry() -> Result<()> {
    let mut config = scratch()?;
    config.pvf = Some(crate::PvfConfig {
        path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
    });
    let app = App::fixture_from_config(&config)?;
    let catalog = &app.resources.items;
    let gifts = [10326646, 10325827, 10325826, 31062].map(|template| MailGift {
        template,
        quantity: 1,
    });
    let consumable = MailGift { template: 10151463, quantity: 50 };
    let stack = catalog.get(consumable.template)?;
    assert!(stack.system_mail_stack(consumable.quantity) && stack.max_stack >= consumable.quantity);
    let equipment = catalog.get(gifts[3].template)?;
    assert!(equipment.ordinary_shop_equipment());
    assert!(equipment.custom_options.is_none());
    let mut groups = [
        (draft("native-mixed-first")?, vec![gifts[0], consumable]),
        (draft("native-mixed-second")?, vec![gifts[1], gifts[2]]),
        (draft("native-mixed-third")?, vec![gifts[3]]),
    ];
    for (index, (letter, _)) in groups.iter_mut().enumerate() {
        letter.sender_name = mailbox::encode_text(&format!("测试来源{}", index + 1))?;
        letter.message = mailbox::encode_text(&format!("测试附件，第{}封", index + 1))?;
        letter.display_time += index as u32;
    }
    let who = 2;
    let full = app.db.edit_assets(who, app.db.asset_revision(who)?, |assets, _| {
        let used = assets.items.iter().filter(|item| {
            item.position.container == Container::Bag && item.position.slot < BAG_EQUIPMENT_PAGE
        }).count();
        assets.grant(equipment, u32::from(BAG_EQUIPMENT_PAGE) - used as u32, Value::Null)
    })?;
    assert_eq!(full.items.iter().filter(|item| item.position.container == Container::Bag
        && item.position.slot < BAG_EQUIPMENT_PAGE).count(), usize::from(BAG_EQUIPMENT_PAGE));
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", NOW)?;
    client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), NOW)?;
    client.dispatch(&app, 666, 3, &[], NOW)?;
    assert_eq!(client.session.selected, Some(who));
    for (letter, parts) in &groups {
        assert!(app.deliver_system_letter(letter, parts, NOW)?);
    }
    let pushed = client.expire(&app, NOW)?.context("在线来信未通知")?;
    assert_eq!(pushed.iter().map(|packet| packet.id).collect::<Vec<_>>(), [97, 99]);
    assert_eq!(pushed[1], mailbox::alarm(3)?);
    let opened = client.dispatch(&app, OPEN, 4, &[0], NOW)?;
    assert_eq!(opened, [mailbox::open_ack(), pushed[0].clone()]);
    let initial = app.db.mailbox(who, NOW)?;
    assert_eq!(initial.len(), 3);
    assert_eq!(initial.iter().map(|letter| letter.attachments.len()).sum::<usize>(), 5);
    assert!(initial.iter().all(|letter| letter.key == letter.attachments[0].key));

    let body = &opened[1].body;
    assert_eq!(body[..2], [5, 0]);
    let mut offset = 2;
    let mut previews = BTreeMap::new();
    let mut pairs = Vec::new();
    let mut gear_pair = None;
    for _ in 0..5 {
        let attachment = u64::from_le_bytes(body[offset..offset + 8].try_into()?);
        let name_len = u32at(body, offset + 12)? as usize;
        let core_start = offset + 16 + name_len + 24;
        let core = &body[core_start..core_start + 203];
        let mail_key = u64::from_le_bytes(body[core_start + 207..core_start + 215].try_into()?);
        let letter = initial.iter().find(|letter| letter.key == mail_key).unwrap();
        assert_eq!(u32at(body, offset + 8)?, letter.sender_code);
        assert_eq!(&body[offset + 16..offset + 16 + name_len], letter.sender_name.as_slice());
        let part = letter.attachments.iter().find(|p| p.key == attachment).unwrap();
        let store::mailbox::Contents::Grant(gift) = &part.contents else {
            anyhow::bail!("系统附件应为确定的发放模板");
        };
        assert_eq!(u16at(core, 0)?, 0);
        assert_eq!((u32at(core, 2)?, u32at(core, 6)?), (gift.template, gift.quantity));
        assert!(previews.insert(gift.template, core[2..].to_vec()).is_none());
        if gift.template == equipment.template {
            assert!(gear_pair.replace((mail_key, attachment)).is_none());
        } else {
            pairs.push((mail_key, attachment));
        }
        offset += 256 + name_len;
    }
    // 将装备放在实际请求末尾，证明前四件已预演入包也会整批回滚。
    pairs.push(gear_pair.context("缺少装备附件")?);
    let keys: Vec<_> = pairs.iter().map(|&(_, attachment)| attachment).collect();
    assert_eq!(keys.iter().copied().collect::<BTreeSet<_>>().len(), 5);

    // 保留真实列表尾部，仅将各详情的实际状态由待领1改为已领2，用作后续读回的精确对照。
    let mut details = body[offset..].to_vec();
    assert_eq!(details[..4], [0, 0, 3, 0]);
    let mut at = 4;
    let mut detail_keys = Vec::new();
    for _ in 0..3 {
        let key = u64::from_le_bytes(details[at..at + 8].try_into()?);
        let letter = initial.iter().find(|letter| letter.key == key).unwrap();
        assert_eq!(u32at(&details, at + 8)?, letter.sender_code);
        let name_len = u32at(&details, at + 12)? as usize;
        let name_start = at + 16;
        let message_offset = name_start + name_len;
        assert_eq!(&details[name_start..message_offset], letter.sender_name.as_slice());
        let message_len = u32at(&details, message_offset)? as usize;
        let time_offset = message_offset + 4 + message_len;
        assert_eq!(&details[message_offset + 4..time_offset], letter.message.as_slice());
        assert_eq!(u32at(&details, time_offset)?, letter.display_time);
        assert_eq!(&details[time_offset + 4..time_offset + 7], &[1, 0, 0]);
        details[time_offset + 4..time_offset + 6].copy_from_slice(&2u16.to_le_bytes());
        at = time_offset + 7;
        detail_keys.push(key);
    }
    assert_eq!(at, details.len());
    assert_eq!(detail_keys.iter().copied().collect::<BTreeSet<_>>().len(), 3);
    let expected_details = [vec![0, 0], details].concat();
    let extract = request(EXTRACT, &keys);
    let (mut other, _) = login(&app, 11, 2);
    let other_id = other.selected.context("缺少另一角色")?;
    assert_ne!(other_id, who);
    let other_before = app.assets(other_id)?;
    assert!(app.dispatch(&mut other, EXTRACT, &extract, NOW).is_err());
    assert_eq!(app.assets(other_id)?, other_before);
    assert_eq!(app.db.mailbox(who, NOW)?, initial);
    assert_eq!(client.dispatch(&app, EXTRACT, 5, &extract, NOW)?, [mailbox::extract_full_bag()]);
    assert_eq!(app.assets(who)?, full);
    assert_eq!(app.db.mailbox(who, NOW)?, initial);
    assert_eq!(client.dispatch(&app, OPEN, 6, &[0], NOW)?, opened);

    let freed = app.db.edit_assets(who, full.revision, |assets, _| {
        let index = assets.items.iter().position(|item| {
            item.template == equipment.template && item.position.container == Container::Bag
        }).unwrap();
        assets.take(index, 1)
    })?;
    let result = client.dispatch(&app, EXTRACT, 7, &extract, NOW + 1)?;
    assert_eq!(result.iter().map(|packet| packet.id).collect::<Vec<_>>(), [95, 14, 97, 99]);
    assert_eq!(result[0], mailbox::extract_ack(&pairs)?);
    assert_eq!(result[1].body[..3], [0, 5, 0]);
    assert_eq!(result[1].body.len(), 3 + 5 * 203);
    assert_eq!(result[2].body, expected_details);
    assert_eq!(result[3], mailbox::alarm(0)?);

    let after = app.assets(who)?;
    assert_eq!(after.revision, freed.revision + 1);
    assert_eq!(after.gold, freed.gold);
    let acquired: Vec<_> = after.items.iter().filter(|item| {
        !freed.items.iter().any(|old| old.identity() == item.identity())
    }).collect();
    assert_eq!(acquired.len(), 5);
    let bag = app.main_bag_packet(&app.db.get(who)?, &after)?;
    let mut slots = BTreeSet::new();
    for row in result[1].body[3..].chunks_exact(203) {
        let slot = u16at(row, 0)?;
        let template = u32at(row, 2)?;
        let item = acquired.iter().find(|item| item.template == template).unwrap();
        assert_eq!(wire::inventory::client_bag_slot(item), Some(slot));
        assert_eq!(u32at(row, 6)?, item.quantity);
        assert!(slots.insert(slot));
        assert_eq!(previews.remove(&template).unwrap().as_slice(), &row[2..]);
        assert!(bag.body[5..].chunks_exact(203).any(|real| real == row));
    }
    assert!(previews.is_empty());
    let claimed = app.db.mailbox(who, NOW + 1)?;
    assert_eq!(claimed.len(), 3);
    assert!(claimed.iter().all(|letter| letter.opened && letter.attachments.is_empty()));
    assert!(client.dispatch(&app, EXTRACT, 8, &extract, NOW + 2).is_err());
    assert_eq!(app.assets(who)?, after);

    // 用独立打开的仓储核对实物和已领详情，新的连接再次打开仍为同一份详情。
    let reopened = store::Store::open(&config.database, app.db.account_id(), &[], app.shared_materials)?;
    assert_eq!(reopened.assets(who)?, after);
    assert_eq!(reopened.mailbox(who, NOW + 2)?, claimed);
    drop((client, reopened));
    let (mut session, _) = login(&app, 11, 1);
    let reopened_list = app.dispatch(&mut session, OPEN, &[0], NOW + 2)?;
    assert_eq!(reopened_list[1], result[2]);
    let removed = app.dispatch(&mut session, REMOVE, &request(REMOVE, &detail_keys), NOW + 2)?;
    assert_eq!(removed, [mailbox::remove_ack(&detail_keys)?, wire::n(97, [0; 6]), mailbox::alarm(0)?]);
    for (letter, parts) in &groups {
        assert!(!app.deliver_system_letter(letter, parts, NOW + 3)?);
    }
    assert!(app.db.mailbox(who, NOW + 3)?.is_empty());
    assert_eq!(app.assets(who)?, after);

    // 到达原截止秒后，单件系统附件也不能借重新查询或同一来源投递获得奖励。
    let mut expiring = draft("native-mixed-expiry")?;
    expiring.expires_at = NOW + 5;
    assert!(app.deliver_system_letter(&expiring, &[gifts[0]], NOW + 3)?);
    let pending = app.db.mailbox(who, NOW + 4)?;
    let expired_key = pending[0].attachments[0].key;
    let visible = app.dispatch(&mut session, OPEN, &[0], NOW + 4)?;
    assert_eq!(visible[1].body[..2], [1, 0]);
    assert_eq!(u64::from_le_bytes(visible[1].body[2..10].try_into()?), expired_key);
    assert!(app.dispatch(&mut session, EXTRACT, &request(EXTRACT, &[expired_key]), NOW + 5).is_err());
    assert!(app.db.mailbox(who, NOW + 5)?.is_empty());
    assert!(!app.deliver_system_letter(&expiring, &[gifts[0]], NOW + 6)?);
    assert_eq!(app.assets(who)?, after);
    drop(app);
    std::fs::remove_file(config.database)?;
    Ok(())
}

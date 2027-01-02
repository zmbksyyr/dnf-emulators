use super::*;
use anyhow::Context;
use game::inventory::{Container, Position};
use wire::Packet;

const TEMPLATE: u32 = 100240096;

fn main_row(packet: &Packet, slot: u16) -> Option<&[u8]> {
    packet.body[5..].chunks_exact(203)
        .find(|row| wire::u16at(row, 0).ok() == Some(slot))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原生资源"]
fn v50_magic_seal_saved_bag_rows_and_unseal_candidate_are_read_only() -> anyhow::Result<()> {
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Default::default()
    })?;
    let catalog = &app.resources.items;
    let definition = catalog.get(TEMPLATE)?;
    assert!(definition.supports_magic_seal());
    assert!(catalog.get(117000085)?.supports_magic_seal());
    assert!(!definition.mailable_equipment());
    let role = app.db.role_at_slot(1)?;
    let states = [
        json!({"reinforcement": 3, "magic_seal": [{"id": 7, "values": [10, 20]}]}),
        json!({"reinforcement": 2, "magic_seal": [
            {"id": 7, "values": [10, 20]}, {"id": 9, "values": [30, 40]}
        ]}),
    ];
    let expected: [[u8; 16]; 2] = [
        [1, 7, 0, 0, 10, 0, 0, 20, 0, 0, 0, 255, 0, 0, 0, 0],
        [2, 7, 9, 0, 10, 30, 0, 20, 40, 0, 0, 255, 0, 0, 0, 0],
    ];
    app.db.edit_assets(role.id, app.db.asset_revision(role.id)?, |assets, _| {
        assets.grant(definition, 1, Value::Null)?;
        for state in &states {
            assets.grant(definition, 1, state.clone())?;
        }
        Ok(())
    })?;
    let saved = app.db.assets(role.id)?;
    let revision = app.db.asset_revision(role.id)?;
    let plain = saved.items.iter().find(|item| item.template == TEMPLATE && item.metadata.is_null()).unwrap();
    assert_eq!(saved.unseal_candidate(catalog, plain.position, plain.identity())?, plain);
    assert!(saved.unseal_candidate(catalog, plain.position, (plain.origin_character, plain.id + 1)).is_err());
    let mut denied = saved.clone();
    let locked = denied.items.iter_mut().find(|item| item.identity() == plain.identity()).unwrap();
    locked.sort_locked = true;
    assert!(denied.unseal_candidate(catalog, plain.position, plain.identity()).is_err());
    let locked = denied.items.iter_mut().find(|item| item.identity() == plain.identity()).unwrap();
    locked.sort_locked = false;
    locked.trade_lock_until = Some(1);
    assert!(denied.unseal_candidate(catalog, plain.position, plain.identity()).is_err());
    let locked = denied.items.iter_mut().find(|item| item.identity() == plain.identity()).unwrap();
    locked.trade_lock_until = None;
    locked.metadata = json!({"bound": true});
    assert!(denied.unseal_candidate(catalog, plain.position, plain.identity()).is_err());
    let locked = denied.items.iter_mut().find(|item| item.identity() == plain.identity()).unwrap();
    locked.metadata = Value::Null;
    locked.quantity = 2;
    assert!(denied.unseal_candidate(catalog, plain.position, plain.identity()).is_err());
    let locked = denied.items.iter_mut().find(|item| item.identity() == plain.identity()).unwrap();
    locked.quantity = 1;
    locked.template = 31062;
    assert!(denied.unseal_candidate(catalog, plain.position, plain.identity()).is_err());

    for _ in 0..2 {
        let (mut session, entered) = crate::tests::login(&app, 11, 1);
        let main = entered.iter().find(|p| (p.kind, p.id, p.body.first()) == (0, 13, Some(&0))).unwrap();
        let slot = wire::inventory::client_bag_slot(plain).unwrap();
        let plain_row = main_row(main, slot).unwrap();
        assert_eq!(&plain_row[0x47..0x57], &[0; 16]);
        let plain_update = wire::inventory::bag_slot_update(slot, plain.position, &saved, catalog)?;
        assert_eq!(&plain_update.body[3..], plain_row);
        for (state, block) in states.iter().zip(expected) {
            let item = saved.items.iter().find(|item| item.template == TEMPLATE && &item.metadata == state).unwrap();
            assert!(saved.unseal_candidate(catalog, item.position, item.identity()).is_err());
            assert!(!item.plain_equipment_metadata());
            let slot = wire::inventory::client_bag_slot(item).unwrap();
            let row = main_row(main, slot).unwrap();
            let update = wire::inventory::bag_slot_update(slot, item.position, &saved, catalog)?;
            assert_eq!(&update.body[3..], row);
            assert_eq!(&row[0x47..0x57], &block);

            // 仅去掉解封字段，再比较其余所有装备字节。
            let mut without = saved.clone();
            let other = without.items.iter_mut().find(|row| row.identity() == item.identity()).unwrap();
            other.metadata.as_object_mut().unwrap().remove("magic_seal");
            let previous = wire::inventory::bag_slot_update(slot, item.position, &without, catalog)?;
            assert_eq!(&row[..0x47], &previous.body[3..3 + 0x47]);
            assert_eq!(&row[0x57..], &previous.body[3 + 0x57..]);

            let mut body = slot.to_le_bytes().to_vec();
            body.extend(u16::MAX.to_le_bytes());
            assert!(app.dispatch(&mut session, 393, &body, 1)?.is_empty());
        }
    }
    assert_eq!(app.db.assets(role.id)?, saved);
    assert_eq!(app.db.asset_revision(role.id)?, revision);

    let mut invalid = saved.clone();
    let item = invalid.items.iter_mut().find(|item| item.template == TEMPLATE && item.metadata == states[0]).unwrap();
    let (position, identity) = (item.position, item.identity());
    let slot = wire::inventory::client_bag_slot(item).unwrap();
    item.metadata["magic_seal"] = json!([{"id": 0, "values": [10, 20]}]);
    assert!(invalid.unseal_candidate(catalog, position, identity).is_err());
    assert!(wire::inventory::bag_slot_update(slot, position, &invalid, catalog).is_err());
    let main = wire::inventory::main_inventory(app.main_bag_template_for(&role)?, &invalid, catalog)?;
    assert!(main_row(&main, slot).is_none());
    assert!(saved.unseal_candidate(catalog, Position::warehouse(0)?, identity).is_err());

    // 邮寄许可仍取决于真实原件且不接受额外属性；即使人为改用可邮寄模板也不放行。
    let mail_definition = catalog.get(31062)?;
    assert!(mail_definition.mailable_equipment());
    let mut mail = plain.clone();
    mail.template = mail_definition.template;
    assert!(mail.validate_mail_equipment(mail_definition, 1).is_ok());
    mail.metadata = json!({"magic_seal": [{"id": 1, "values": [0, 0]}]});
    assert!(mail.validate_mail_equipment(mail_definition, 1).is_err());
    assert_eq!(mail.position.container, Container::Bag);

    // 能显示已解封的原件，不意味着旧的移动和出售入口已有该状态的业务依据。
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let original = saved.items.iter().find(|item| item.template == TEMPLATE && item.metadata == states[0]).unwrap();
    let from = wire::inventory::client_bag_slot(original).unwrap() as u8;
    let client_template = definition.client_equipment.unwrap().template;
    let movement = |list, to, target| {
        let mut body = charm_move(from, client_template, list, to, target);
        body[7..11].copy_from_slice(&1u32.to_le_bytes());
        body
    };
    let warehouse = app.dispatch(&mut session, 19, &movement(2, 0, 0), 2).unwrap_err();
    assert!(warehouse.to_string().contains("带解封状态"));
    assert_eq!(app.db.assets(role.id)?, saved);
    let worn = definition.worn_slot().unwrap();
    let worn_position = Position::worn(u16::from(worn))?;
    let target = saved.items.iter().find(|item| item.position == worn_position)
        .and_then(|item| wire::inventory::client_id(catalog, item)).unwrap_or(0);
    let wear = app.dispatch(&mut session, 19, &movement(3, worn + 12, target), 2).unwrap_err();
    assert!(wear.to_string().contains("带解封状态"));
    assert_eq!(app.db.assets(role.id)?, saved);
    let mut candidate = saved.clone();
    let error = candidate.sell_bag_item(catalog, original.position.slot, 1).unwrap_err();
    assert!(error.to_string().contains("带解封状态"));
    assert_eq!(candidate, saved);

    let empty = (0..game::inventory::BAG_EQUIPMENT_PAGE)
        .map(Position::bag).collect::<anyhow::Result<Vec<_>>>()?.into_iter()
        .find(|&position| saved.items.iter().all(|item| item.position != position)).unwrap();
    let expected_item = game::inventory::Item { position: empty, ..original.clone() };
    let to = wire::inventory::client_bag_slot(&expected_item).unwrap() as u8;
    let moved = app.dispatch(&mut session, 19, &movement(0, to, 0), 3)?;
    let main = moved.iter().find(|packet| (packet.kind, packet.id, packet.body.first()) == (0, 13, Some(&0))).unwrap();
    assert_eq!(&main_row(main, u16::from(to)).unwrap()[0x47..0x57], &expected[0]);
    let current = app.db.assets(role.id)?;
    assert_eq!(current.items.iter().find(|item| item.identity() == original.identity()),
        Some(&expected_item));
    assert_eq!(current.revision, revision + 1);

    // C20 只调整同页位置，随后同序重传以及重选均从实际保存的实例恢复属性。
    let mut sorting = vec![0, 1, 65, 0];
    for slot in 0..65u16 {
        let destination = if slot == u16::from(from) {
            u16::from(to)
        } else if slot == u16::from(to) {
            u16::from(from)
        } else {
            slot
        };
        sorting.extend(destination.to_le_bytes());
    }
    let mut recent = crate::replay::RecentRequests::default();
    let sorted = recent.dispatch(&app, &mut session, 20, 1, &sorting, 4)?;
    let main = sorted.iter().find(|packet| (packet.kind, packet.id, packet.body.first()) == (0, 13, Some(&0))).unwrap();
    assert_eq!(&main_row(main, u16::from(from)).unwrap()[0x47..0x57], &expected[0]);
    let after_sort = app.db.assets(role.id)?;
    assert_eq!(after_sort.items, saved.items);
    assert_eq!(after_sort.revision, revision + 2);
    let retry = recent.dispatch(&app, &mut session, 20, 1, &sorting, 5)?;
    assert_eq!(retry[1..], sorted[1..]);
    assert_eq!(app.db.assets(role.id)?, after_sort);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    let main = entered.iter().find(|packet| (packet.kind, packet.id, packet.body.first()) == (0, 13, Some(&0))).unwrap();
    assert_eq!(&main_row(main, u16::from(from)).unwrap()[0x47..0x57], &expected[0]);
    Ok(())
}

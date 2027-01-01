use crate::{App, ClientSession, Config, PvfConfig};
use anyhow::{Context, Result};
use game::{
    Repository,
    inventory::{AssetRepository, BAG_CONSUMABLE_SLOTS, BAG_EQUIPMENT_PAGE, Container},
};
use serde_json::Value;
use wire::{Packet, gift_boxes, inventory, u16at, u32at};

fn request(slot: u16, choice: Option<(u8, u8, u32)>) -> Vec<u8> {
    let mut body = slot.to_le_bytes().to_vec();
    body.extend(1u32.to_le_bytes());
    if let Some((category, sub, id)) = choice {
        body.extend([category, sub]);
        body.extend(id.to_le_bytes());
    }
    body.extend([0; 2]);
    body
}

fn slot(app: &App, role: u16, template: u32) -> Result<u16> {
    let assets = app.db.assets(role)?;
    assets
        .items
        .iter()
        .find(|item| item.template == template)
        .and_then(inventory::client_bag_slot)
        .context("缺少测试礼盒")
}

fn check_reply(packets: &[Packet], source: u32, slot: u16, rewards: &[u32]) -> Result<()> {
    assert_eq!(
        packets.iter().map(|p| (p.kind, p.id)).collect::<Vec<_>>(),
        [(1, gift_boxes::OPEN), (0, 13)]
    );
    let ack = &packets[0].body;
    assert_eq!(ack.len(), 19 + 11 * rewards.len());
    assert_eq!(ack[..3], [1, 0, 0]);
    assert_eq!(u32at(ack, 3)?, source);
    assert_eq!(u16at(ack, 7)?, slot);
    assert_eq!(u32at(ack, 9)?, 1);
    assert_eq!(u32at(ack, 13)?, 0);
    assert_eq!(u16at(ack, 17)?, rewards.len() as u16);
    let bag = &packets[1].body;
    assert_eq!(bag[0], 0);
    assert_eq!(bag.len(), 5 + 203 * u16at(bag, 3)? as usize);
    for (row, &id) in ack[19..].chunks_exact(11).zip(rewards) {
        assert_eq!(u32at(row, 0)?, id);
        assert_eq!(u32at(row, 4)?, 1);
        assert_eq!(row[8..], [0, 1, 0]);
        assert!(bag[5..].chunks_exact(203).any(|entry| {
            u32at(entry, 2).ok() == Some(id)
                && u32at(entry, 6).ok() == Some(1)
                && entry[10..].iter().all(|&value| value == 0)
        }));
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原生资源"]
fn native_gift_boxes_select_fixed_nesting_capacity_retry_and_role_isolation() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let select = app.resources.items.get(10359606)?;
    let outer = app.resources.items.get(10362226)?;
    let stone = app.resources.items.get(100051262)?;
    assert!(stone.is_fusion_stone() && select.buy_price.is_none() && outer.buy_price.is_none());
    assert!(app.resources.gift_boxes.rewards(10361463, None).is_err());
    assert!(app.resources.gift_boxes.rewards(10362222, None).is_err());
    let id = app.db.role_at_slot(1)?.id;
    let other = app.db.role_at_slot(2)?.id;
    let assets = app.db.assets(id)?;
    app.db.edit_assets(id, assets.revision, |assets, _| {
        assets.items.retain(|item| {
            item.position.container != Container::Bag || item.position.slot >= BAG_EQUIPMENT_PAGE
        });
        assets.grant(select, 5, Value::Null)?;
        assets.grant(outer, 1, Value::Null)?;
        assets.grant(stone, u32::from(BAG_EQUIPMENT_PAGE), Value::Null)
    })?;
    let later = app.db.assets(other)?;
    app.db.edit_assets(other, later.revision, |assets, _| {
        assets.grant(select, 1, Value::Null)
    })?;
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
    client.dispatch(&app, 8, 2, &[], 1)?;
    client.dispatch(&app, 4, 3, &[1, 0], 1)?;
    client.dispatch(&app, 666, 4, &[], 1)?;
    let source_slot = slot(&app, id, select.template)?;
    let fixed_slot = slot(&app, id, outer.template)?;
    let choice = request(source_slot, Some((0, 0, stone.template)));
    let source_position = inventory::position(0, source_slot)?;
    // 已过期的物品在存档读回时会被滤掉，此处用仍可见的限时实例验证开盒拒绝。
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_secs();
    for metadata in [
        serde_json::json!({"quest_expires_at": now + 86_400}),
        serde_json::json!({"bound": true}),
    ] {
        let assets = app.db.assets(id)?;
        app.db.edit_assets(id, assets.revision, |assets, _| {
            assets
                .items
                .iter_mut()
                .find(|item| item.position == source_position)
                .unwrap()
                .metadata = metadata;
            Ok(())
        })?;
        let invalid = app.db.assets(id)?;
        assert!(
            client
                .dispatch(&app, gift_boxes::OPEN, 10, &choice, 2)
                .is_err()
        );
        assert_eq!(app.db.assets(id)?, invalid);
    }
    let invalid = app.db.assets(id)?;
    app.db.edit_assets(id, invalid.revision, |assets, _| {
        assets
            .items
            .iter_mut()
            .find(|item| item.position == source_position)
            .unwrap()
            .metadata = Value::Null;
        Ok(())
    })?;
    let before = app.db.assets(id)?;
    assert_eq!(
        client.dispatch(&app, gift_boxes::OPEN, 10, &choice, 2)?,
        [gift_boxes::rejected(true)]
    );
    assert_eq!(app.db.assets(id)?, before);
    for bad in [
        request(source_slot, Some((1, 0, stone.template))),
        request(source_slot, None),
        request(source_slot, Some((0, 1, stone.template))),
    ] {
        assert!(
            client
                .dispatch(&app, gift_boxes::OPEN, 10, &bad, 2)
                .is_err()
        );
        assert_eq!(app.db.assets(id)?, before);
    }
    app.db.edit_assets(id, before.revision, |assets, _| {
        let i = assets
            .items
            .iter()
            .position(|item| item.template == stone.template)
            .unwrap();
        assets.take(i, 1)
    })?;
    let packets = client.dispatch(&app, gift_boxes::OPEN, 10, &choice, 3)?;
    check_reply(&packets, select.template, source_slot, &[stone.template])?;
    let saved = app.db.assets(id)?;
    assert_eq!(
        saved
            .items
            .iter()
            .find(|item| item.template == select.template)
            .unwrap()
            .quantity,
        4
    );
    let retry = client.dispatch(&app, gift_boxes::OPEN, 10, &choice, 3)?;
    assert_eq!(retry[0], gift_boxes::rejected(false));
    assert_eq!(retry[1], packets[1]);
    assert_eq!(app.db.assets(id)?, saved);
    client.dispatch(&app, 7, 11, &[], 3)?;
    client.dispatch(&app, 4, 12, &[2, 0], 3)?;
    client.dispatch(&app, 666, 13, &[], 3)?;
    let foreign = app.db.assets(other)?;
    assert_eq!(
        client.dispatch(&app, gift_boxes::OPEN, 10, &choice, 3)?[0],
        gift_boxes::rejected(false)
    );
    assert_eq!(app.db.assets(other)?, foreign);
    client.dispatch(&app, 7, 14, &[], 4)?;
    client.dispatch(&app, 4, 15, &[1, 0], 4)?;
    client.dispatch(&app, 666, 16, &[], 4)?;
    let unrelated = App::fixture(std::path::Path::new(":memory:"), None)?;
    assert!(
        client
            .dispatch(&unrelated, gift_boxes::OPEN, 17, &choice, 4)
            .is_err()
    );
    let fixed = request(fixed_slot, None);
    let assets = app.db.assets(id)?;
    app.db.edit_assets(id, assets.revision, |assets, _| {
        let occupied = assets
            .items
            .iter()
            .filter(|item| {
                item.position.container == Container::Bag
                    && BAG_CONSUMABLE_SLOTS.contains(&item.position.slot)
            })
            .count();
        assets.grant(
            outer,
            u32::try_from(BAG_CONSUMABLE_SLOTS.len() - occupied)?,
            Value::Null,
        )
    })?;
    let full = app.db.assets(id)?;
    assert_eq!(
        client.dispatch(&app, gift_boxes::OPEN, 17, &fixed, 4)?,
        [gift_boxes::rejected(true)]
    );
    assert_eq!(app.db.assets(id)?, full);
    let fixed_position = inventory::position(0, fixed_slot)?;
    app.db.edit_assets(id, full.revision, |assets, _| {
        let i = assets
            .items
            .iter()
            .position(|item| item.template == outer.template && item.position != fixed_position)
            .unwrap();
        assets.take(i, 1)
    })?;
    let count = app
        .db
        .assets(id)?
        .items
        .iter()
        .filter(|item| item.template == outer.template)
        .count();
    let packets = client.dispatch(&app, gift_boxes::OPEN, 17, &fixed, 4)?;
    check_reply(&packets, outer.template, fixed_slot, &[10362222, 10361463])?;
    let saved = app.db.assets(id)?;
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.template == outer.template)
            .count(),
        count - 1
    );
    for template in [10362222, 10361463] {
        assert!(
            saved
                .items
                .iter()
                .any(|item| item.template == template && item.quantity == 1)
        );
        let nested = request(slot(&app, id, template)?, None);
        assert!(
            client
                .dispatch(&app, gift_boxes::OPEN, 18, &nested, 5)
                .is_err()
        );
        assert_eq!(app.db.assets(id)?, saved);
    }
    Ok(())
}

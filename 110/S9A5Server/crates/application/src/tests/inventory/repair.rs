use super::*;

fn assert_repair_gold(packet: &wire::Packet, gold: u32) {
    assert_eq!((packet.kind, packet.id, packet.body.len()), (0, 14, 206));
    assert_eq!(&packet.body[..9], &[0, 1, 0, 0, 0, 0, 0, 0, 0]);
    assert_eq!(wire::u32at(&packet.body, 9).unwrap(), gold);
}

#[test]
fn starter_weapon_uses_mapped_binding_durability_and_repair_price() -> anyhow::Result<()> {
    use crate::session::Scene;

    let client = crate::tests::app().resources.catalog.jobs[&16].weapons[1];
    assert_ne!(client, 71);
    let items =
        std::env::temp_dir().join(format!("s9a5-starter-repair-{}.json", std::process::id()));
    std::fs::write(
        &items,
        serde_json::to_vec(&json!([{
            "template":71,"name":"Weapon","max_stack":1,"equipment_slot":0,"bind_on_equip":true,
            "client_equipment":{"template":client,"durability":3},
            "repair":{"grade":1,"price":60,"rate":0.5}
        }]))?,
    )?;
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        ..Default::default()
    });
    std::fs::remove_file(items)?;
    let app = app?;
    let before = app.db.edit_assets(2, 0, |assets, _| assets.credit(10))?;
    assert_eq!(
        before.items[0].template,
        app.resources.starter_weapons[&(16, 1)]
    );
    assert!(!before.items[0].bound());
    let (mut session, _) = crate::tests::login(&app, 91, 1);
    let remove = charm_move(9, 0, 3, 12, client);
    app.dispatch(&mut session, 19, &remove, 0)?;
    app.dispatch(&mut session, 19, &charm_move(9, client, 3, 12, 0), 0)?;
    let worn = app.db.assets(2)?;
    assert!(worn.items[0].bound());
    assert_eq!(worn.items[0].identity(), before.items[0].identity());

    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    let wear = app.dispatch(&mut session, 48, &[12], 0)?;
    assert_eq!(wear[0].id, 14);
    assert_eq!(&wear[0].body[..5], &[3, 1, 0, 12, 0]);
    assert_eq!(wear[0].body[3 + 0x59], 1);
    assert_eq!(wire::u32at(&wear[0].body, 5)?, client);
    assert_eq!(wire::u16at(&wear[0].body, 14)?, 2);
    assert_eq!(app.db.assets(2)?.items[0].durability, Some(2));
    session.scene = Scene::Town;
    let repair = app.dispatch(&mut session, 23, &[3, 12, 0, 255, 255, 0, 0, 0], 0)?;
    assert_eq!(repair.len(), 3);
    assert_eq!(repair[0], wire::a(23, [1, 4, 0, 0, 0, 3, 12, 0, 0, 0]));
    assert_eq!(repair[1].id, 14);
    assert_eq!(&repair[1].body[..5], &[3, 1, 0, 12, 0]);
    assert_eq!(wire::u16at(&repair[1].body, 14)?, 3);
    assert_repair_gold(&repair[2], 4);
    let saved = app.db.assets(2)?;
    assert_eq!(saved.gold, 4);
    assert_eq!(saved.items, worn.items);
    let removed = app.dispatch(&mut session, 19, &remove, 0)?;
    let row = removed[1].body[5..]
        .chunks_exact(203)
        .find(|row| row[..2] == [9, 0])
        .unwrap();
    assert_eq!(wire::u16at(row, 11)?, 3);
    assert_eq!(row[0x59], 1);
    Ok(())
}

#[test]
fn growth_reward_keeps_force_trade_attach_through_wear_and_repair() -> anyhow::Result<()> {
    use crate::session::Scene;

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(br#"[
        {"template":121,"name":"Coat","max_stack":1,"equipment_slot":2,"bind_on_equip":true,
         "client_equipment":{"template":811121,"durability":3,"fixed_growth":[1,2,3,4],"initial_growth_exp":100},
         "repair":{"grade":1,"price":60,"rate":0.5}}
    ]"#)?;
    let coat = app.resources.items.get(121)?;
    let before = app.db.assets(2)?;
    for invalid in [
        json!({"force_trade_attach":false}),
        json!({"force_trade_attach":1,"fixed_growth":[1,2,3,4]}),
        json!({"force_trade_attach":true,"unknown":1}),
        json!({"force_trade_attach":true,"fixed_growth":[1,0,3,4]}),
    ] {
        assert!(
            app.db
                .edit_assets(2, before.revision, |assets, _| {
                    assets.grant(coat, 1, invalid)
                })
                .is_err()
        );
        assert_eq!(app.db.assets(2)?, before);
    }

    let flag = json!({"force_trade_attach":true});
    let mut expected = app.db.edit_assets(2, before.revision, |assets, _| {
        assets.gold = 6;
        assets.grant(coat, 1, flag.clone())
    })?;
    let item = expected
        .items
        .iter_mut()
        .find(|item| item.template == 121)
        .unwrap();
    assert_eq!(item.fixed_growth(), Some([1, 2, 3, 4]));
    assert_eq!(item.growth_exp(), 100);
    assert_eq!(item.metadata["force_trade_attach"], true);
    assert!(!item.bound());
    item.metadata["bound"] = true.into();

    let (mut session, _) = crate::tests::login(&app, 91, 1);
    app.dispatch(&mut session, 19, &charm_move(9, 811121, 3, 14, 0), 0)?;
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    let wear = app.dispatch(&mut session, 48, &[14], 0)?;
    let check = |row: &[u8]| {
        assert_eq!((row[0x59], row[0x5e]), (1, 1));
        assert_eq!(&row[0x9a..0xa2], &[1, 0, 2, 0, 3, 0, 4, 0]);
        assert_eq!(&row[0xa7..0xaf], &100u64.to_le_bytes());
    };
    assert_eq!(wire::u16at(&wear[0].body, 14)?, 2);
    check(&wear[0].body[3..]);
    session.scene = Scene::Town;
    let repaired = app.dispatch(&mut session, 23, &[3, 14, 0, 255, 255, 0, 0, 0], 0)?;
    assert_eq!(repaired.len(), 3);
    check(&repaired[1].body[3..]);
    assert_eq!(wire::u16at(&repaired[1].body, 14)?, 3);
    assert_repair_gold(&repaired[2], 0);
    let removed = app.dispatch(&mut session, 19, &charm_move(9, 0, 3, 14, 811121), 0)?;
    let row = removed[1].body[5..]
        .chunks_exact(203)
        .find(|row| row[..2] == [9, 0])
        .unwrap();
    check(row);
    assert_eq!(wire::u16at(row, 11)?, 3);
    let saved = app.db.assets(2)?;
    assert_eq!(saved.gold, 0);
    assert_eq!(saved.items, expected.items);

    // 自定义候选池不通过调试物品配置加载，直接在独立资产快照验证抽样。
    let mut custom = coat.clone();
    custom.client_equipment.as_mut().unwrap().fixed_growth = None;
    custom.custom_options = Some(serde_json::from_value(json!([
        {"Fixed":11}, {"Random":[[12,1]]}, {"Fixed":13}, {"Random":[[14,1]]}
    ]))?);
    let mut preview = before;
    preview.grant(&custom, 1, flag)?;
    let item = preview
        .items
        .iter()
        .find(|item| item.template == 121)
        .unwrap();
    assert_eq!(item.fixed_growth(), Some([11, 12, 13, 14]));
    assert_eq!(item.growth_exp(), 100);
    assert_eq!(item.metadata["force_trade_attach"], true);
    Ok(())
}

#[test]
fn combat_wear_and_town_repair_preserve_equipment_and_gold() {
    use crate::session::Scene;

    let database =
        std::env::temp_dir().join(format!("s9a5-durability-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
            {"template":121,"name":"Coat","max_stack":1,"equipment_slot":2,
             "client_equipment":{"template":10000,"durability":3},
             "repair":{"grade":1,"price":60,"rate":0.5}},
            {"template":122,"name":"Charm","max_stack":1,"charm":true,
             "client_equipment":{"template":400360003,"durability":4},
             "repair":{"grade":1,"price":80,"rate":0.5}}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, template) in [121, 122].into_iter().enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, _) = crate::tests::login(&app, 91, 1);
    for request in [
        charm_move(9, 10000, 3, 14, 0),
        charm_move(10, 400360003, 0, 3, 0),
    ] {
        app.dispatch(&mut session, 19, &request, 0).unwrap();
    }
    assert!(app.dispatch(&mut session, 48, &[14], 0).is_err());
    session.scene = Scene::Training;
    assert!(app.dispatch(&mut session, 48, &[14], 0).unwrap().is_empty());
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Loading;
    assert!(app.dispatch(&mut session, 48, &[14], 0).is_err());
    session.island.stage = game::legions::Stage::Fighting;
    session.island.room_changed = true;
    assert!(app.dispatch(&mut session, 48, &[14], 0).is_err());
    session.island.room_changed = false;
    let mut recent = crate::replay::RecentRequests::default();
    let wear = recent
        .dispatch(&app, &mut session, 48, 21, &[14], 0)
        .unwrap();
    assert_eq!((wear[0].kind, wear[0].id, wear[0].body.len()), (0, 14, 206));
    assert_eq!(&wear[0].body[..5], &[3, 1, 0, 14, 0]);
    assert_eq!(wire::u16at(&wear[0].body, 14).unwrap(), 2);
    assert!(
        recent
            .dispatch(&app, &mut session, 48, 21, &[14], 0)
            .unwrap()
            .is_empty()
    );
    let charm = recent
        .dispatch(&app, &mut session, 48, 22, &[31], 0)
        .unwrap();
    assert_eq!(&charm[0].body[..5], &[0, 1, 0, 3, 0]);
    assert_eq!(wire::u16at(&charm[0].body, 14).unwrap(), 3);
    assert!(app.dispatch(&mut session, 48, &[19], 0).is_err());
    let repair = [0, 255, 255, 255, 255, 0, 0, 0];
    assert!(app.dispatch(&mut session, 23, &repair, 0).is_err());
    let worn = app.db.assets(2).unwrap();
    assert_eq!(
        worn.items
            .iter()
            .find(|item| item.template == 121)
            .unwrap()
            .durability,
        Some(2)
    );
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = crate::tests::login(&app, 91, 1);
    assert_eq!(app.db.assets(2).unwrap(), worn);
    let main = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let row = main[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == 3)
        .unwrap();
    assert_eq!(wire::u16at(row, 11).unwrap(), 3);
    assert!(app.dispatch(&mut session, 23, &repair, 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), worn);
    trade(&app, worn.revision, json!({"action":"deposit","amount":30})).unwrap();
    let funded = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER repair_failed AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT, 'repair rollback'); END;",
    )
    .unwrap();
    assert!(
        recent
            .dispatch(&app, &mut session, 23, 23, &repair, 0)
            .is_err()
    );
    assert_eq!(app.db.assets(2).unwrap(), funded);
    sql.execute_batch("DROP TRIGGER repair_failed;").unwrap();
    let repaired = recent
        .dispatch(&app, &mut session, 23, 23, &repair, 0)
        .unwrap();
    let ack = wire::a(23, [1, 18, 0, 0, 0, 0, 255, 255, 0, 0]);
    assert_eq!(repaired[0], ack);
    assert_eq!(repaired.len(), 4);
    assert_repair_gold(&repaired[3], 18);
    let mut updates: Vec<_> = repaired[1..3]
        .iter()
        .map(|packet| {
            assert_eq!((packet.kind, packet.id, packet.body.len()), (0, 14, 206));
            (
                packet.body[0],
                wire::u16at(&packet.body, 3).unwrap(),
                wire::u16at(&packet.body, 14).unwrap(),
            )
        })
        .collect();
    updates.sort_unstable();
    assert_eq!(updates, [(0, 3, 4), (3, 14, 3)]);
    let saved = app.db.assets(2).unwrap();
    assert!(saved.items.iter().all(|item| item.durability.is_none()));
    assert_eq!(saved.next_item_id, funded.next_item_id);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 23, &repair, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), saved);
    // 已满耐久时没有需要同步的格子。
    assert_eq!(app.dispatch(&mut session, 23, &repair, 0).unwrap(), [ack]);
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    app.dispatch(&mut session, 48, &[14], 0).unwrap();
    let worn_again = app.db.assets(2).unwrap();
    assert_eq!(
        worn_again
            .items
            .iter()
            .find(|item| item.template == 121)
            .unwrap()
            .durability,
        Some(2)
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 23, &repair, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), worn_again);
    session.scene = Scene::Town;
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 23, &repair, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), worn_again);
    let mut take_off = charm_move(14, 10000, 0, 9, 0);
    take_off[0] = 3;
    app.dispatch(&mut session, 19, &take_off, 0).unwrap();
    let single_request = [0, 9, 0, 255, 255, 0, 0, 0];
    let single = recent
        .dispatch(&app, &mut session, 23, 24, &single_request, 0)
        .unwrap();
    assert_eq!(single.len(), 3);
    assert_eq!(single[0], wire::a(23, [1, 12, 0, 0, 0, 0, 9, 0, 0, 0]));
    assert_eq!((single[1].kind, single[1].id), (0, 14));
    assert_eq!(&single[1].body[..5], &[0, 1, 0, 9, 0]);
    assert_eq!(wire::u16at(&single[1].body, 14).unwrap(), 3);
    assert_repair_gold(&single[2], 12);
    let mut expected = saved.items.clone();
    expected
        .iter_mut()
        .find(|item| item.template == 121)
        .unwrap()
        .position = game::inventory::Position::bag(0).unwrap();
    expected.sort_by_key(|item| item.position);
    let single_saved = app.db.assets(2).unwrap();
    assert_eq!(single_saved.items, expected);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 24, &single_request, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), single_saved);

    // 原请求的背包槽换入另一件已损坏的同款装备，旧序也不能修复它。
    app.dispatch(&mut session, 19, &charm_move(9, 10000, 3, 14, 0), 0)
        .unwrap();
    let moved = app.db.assets(2).unwrap();
    let bag = game::inventory::Position::bag(0).unwrap();
    let replaced = app
        .db
        .edit_assets(2, moved.revision, |assets, _| {
            assets.grant(app.resources.items.get(121)?, 1, Value::Null)?;
            let replacement = assets.items.iter_mut().find(|item| item.position == bag).unwrap();
            replacement.durability = Some(2);
            Ok(())
        })
        .unwrap();
    let replacement = replaced
        .items
        .iter()
        .find(|item| item.position == bag)
        .unwrap();
    assert_eq!((replacement.template, replacement.durability), (121, Some(2)));
    assert!(
        moved
            .items
            .iter()
            .all(|item| item.identity() != replacement.identity())
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 24, &single_request, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), replaced);
    let refilled = app
        .db
        .edit_assets(2, replaced.revision, |assets, _| assets.credit(7))
        .unwrap();
    assert_eq!(refilled.gold, replaced.gold + 7);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 23, 24, &single_request, 0)
            .unwrap(),
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2).unwrap(), refilled);
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn zero_cost_repair_restores_damaged_equipment_without_gold_notification() -> anyhow::Result<()> {
    use crate::{replay::RecentRequests, session::Scene};
    use game::inventory::{BAG_EQUIPMENT_PAGE, Position};

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(br#"[
        {"template":121,"name":"Coat","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":811121,"durability":3},
         "repair":{"grade":1,"price":4,"rate":0.5}}
    ]"#)?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(121)?, 1, Value::Null)?;
        assets.gold = 10;
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 91, 1);
    app.dispatch(&mut session, 19, &charm_move(9, 811121, 3, 14, 0), 0)?;
    // 修理不发新实物，装备包已满也应按原实例恢复耐久。
    let full = app.db.edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
        let free = (0..BAG_EQUIPMENT_PAGE)
            .filter(|&slot| assets.items.iter().all(|item| item.position != Position::bag(slot).unwrap()))
            .count() as u32;
        if free > 0 {
            assets.grant(app.resources.items.get(121)?, free, Value::Null)?;
        }
        Ok(())
    })?;
    assert!((0..BAG_EQUIPMENT_PAGE).all(|slot| full.items.iter().any(|item| item.position == Position::bag(slot).unwrap())));
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    let wear = app.dispatch(&mut session, 48, &[14], 0)?;
    assert_eq!(wire::u16at(&wear[0].body, 14)?, 2);
    let mut expected = app.db.assets(2)?;
    let coat = expected
        .items
        .iter_mut()
        .find(|item| item.position == Position::worn(2).unwrap())
        .unwrap();
    assert_eq!(coat.durability, Some(2));
    coat.durability = None;
    expected.revision += 1;

    session.scene = Scene::Town;
    // 基价为 2，一点耐久的费用 2 × 0.5 / 3 舍入为 0。
    let repair = [3, 14, 0, 255, 255, 0, 0, 0];
    let mut recent = RecentRequests::default();
    let repaired = recent.dispatch(&app, &mut session, 23, 1, &repair, 0)?;
    assert_eq!(repaired.len(), 2);
    assert_eq!(repaired[0], wire::a(23, [1, 10, 0, 0, 0, 3, 14, 0, 0, 0]));
    assert_eq!((repaired[1].kind, repaired[1].id), (0, 14));
    assert_eq!(&repaired[1].body[..5], &[3, 1, 0, 14, 0]);
    assert_eq!(wire::u16at(&repaired[1].body, 14)?, 3);
    assert_eq!(app.db.assets(2)?, expected);
    assert_eq!(
        recent.dispatch(&app, &mut session, 23, 1, &repair, 0)?,
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2)?, expected);
    Ok(())
}

#[test]
fn repair_accepts_wide_intermediate_cost_and_rejects_out_of_range_quote() -> anyhow::Result<()> {
    use crate::{replay::RecentRequests, session::Scene};

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[
        {"template":121,"name":"Coat","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":811121,"durability":128},
         "repair":{"grade":75,"price":33554432,"rate":0.5}},
        {"template":122,"name":"Shoulder","max_stack":1,"equipment_slot":3,
         "client_equipment":{"template":811122,"durability":1},
         "repair":{"grade":75,"price":536870912,"rate":0.5}}
    ]"#,
    )?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(121)?, 1, Value::Null)?;
        assets.grant(app.resources.items.get(122)?, 1, Value::Null)?;
        assets.gold = 1_048_575;
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 91, 1);
    for (from, template, slot) in [(9, 811121, 14), (10, 811122, 15)] {
        app.dispatch(&mut session, 19, &charm_move(from, template, 3, slot, 0), 0)?;
    }
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    for (slot, remaining) in [(14, 127), (15, 0)] {
        let wear = app.dispatch(&mut session, 48, &[slot], 0)?;
        assert_eq!(wire::u16at(&wear[0].body, 14)?, remaining);
    }
    session.scene = Scene::Town;
    let worn = app.db.assets(2)?;
    let repair = |slot| [3, slot, 0, 255, 255, 0, 0, 0];
    // 护肩整件修理费为 2^31，超出最终报价上限。
    let error = app.dispatch(&mut session, 23, &repair(15), 0).unwrap_err();
    assert!(error.to_string().contains("修理价格超出范围"), "{error:#}");
    assert_eq!(app.db.assets(2)?, worn);

    // 上衣的价格与品级系数相乘超出 i32，修复一点耐久只需 1_048_576。
    let mut recent = RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 23, 1, &repair(14), 0)
        .unwrap_err();
    assert!(error.to_string().contains("修理金币不足"), "{error:#}");
    assert_eq!(app.db.assets(2)?, worn);
    let mut expected = app
        .db
        .edit_assets(2, worn.revision, |assets, _| assets.credit(1))?;
    let repaired = recent.dispatch(&app, &mut session, 23, 1, &repair(14), 0)?;
    assert_eq!(repaired.len(), 3);
    assert_eq!(repaired[0], wire::a(23, [1, 0, 0, 0, 0, 3, 14, 0, 0, 0]));
    assert_eq!(&repaired[1].body[..5], &[3, 1, 0, 14, 0]);
    assert_eq!(wire::u16at(&repaired[1].body, 14)?, 128);
    assert_repair_gold(&repaired[2], 0);
    expected.revision += 1;
    expected.gold = 0;
    expected
        .items
        .iter_mut()
        .find(|item| item.template == 121)
        .unwrap()
        .durability = None;
    assert_eq!(app.db.assets(2)?, expected);
    assert_eq!(
        recent.dispatch(&app, &mut session, 23, 1, &repair(14), 0)?,
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2)?, expected);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_ACCEPTANCE_CONFIG 指定雾神版本原始资源"]
fn native_low_level_coat_preserves_identity_through_wear_and_repair() -> anyhow::Result<()> {
    const COAT: u32 = 400070176;
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("PVF 配置");
    let mut config = crate::Config::load(Path::new(&path))?;
    config.database = ":memory:".into();
    config.solo_dungeon = None;
    let app = App::fixture_from_config(&config)?;
    app.db.change(2, |role| {
        role.level = 5;
        Ok(())
    })?;
    let definition = app.resources.items.get(COAT)?;
    let maximum = definition.client_equipment.unwrap().durability;
    assert!(maximum > 0);
    let price = definition.repair.expect("上衣应有修理报价");
    let base = i64::from(price.price) * (i64::from(price.grade) + 5) / 10;
    let cost = (base as f32 * price.rate / f32::from(maximum)).round() as i64;
    eprintln!("上衣 {COAT} 耐久 {maximum}，单点修理费 {cost}");
    let initial = app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(definition, 1, Value::Null)?;
        // 和地面装备入包一致，显式存储领取时的耐久。
        assets
            .items
            .iter_mut()
            .find(|item| item.template == COAT)
            .unwrap()
            .durability = Some(maximum);
        assets.credit(cost + 10)
    })?;
    let mut coat = initial
        .items
        .into_iter()
        .find(|i| i.template == COAT)
        .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let slot = u8::try_from(coat.position.slot + 9)?;
    app.dispatch(&mut session, 19, &charm_move(slot, COAT, 3, 14, 0), 0)?;
    coat.position = game::inventory::Position::worn(2)?;
    assert!(app.db.assets(2)?.items.contains(&coat));

    let mut travel = [0; 13];
    travel[..4].copy_from_slice(&38u32.to_le_bytes());
    travel[4..8].copy_from_slice(&2u32.to_le_bytes());
    app.dispatch(&mut session, 36, &travel, 1)?;
    app.dispatch(&mut session, 15, &2u32.to_le_bytes(), 2)?;
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5u32.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 3)?;
    app.dispatch(&mut session, 37, &[], 4)?;
    let mut recent = crate::replay::RecentRequests::default();
    let wear = recent.dispatch(&app, &mut session, 48, 1, &[14], 5)?;
    assert_eq!(wear[0].id, 14);
    assert_eq!(wire::u32at(&wear[0].body, 5)?, COAT);
    assert_eq!(wire::u16at(&wear[0].body, 14)?, maximum - 1);
    coat.durability = Some(maximum - 1);
    assert!(
        recent
            .dispatch(&app, &mut session, 48, 1, &[14], 5)?
            .is_empty()
    );
    assert!(app.db.assets(2)?.items.contains(&coat));
    app.dispatch(&mut session, 42, &[], 6)?;

    let repair = [3, 14, 0, 255, 255, 0, 0, 0];
    let repaired = recent.dispatch(&app, &mut session, 23, 2, &repair, 7)?;
    assert_eq!(repaired.len(), 2 + usize::from(cost > 0));
    assert_eq!(repaired[0], wire::a(23, [1, 10, 0, 0, 0, 3, 14, 0, 0, 0]));
    assert_eq!(repaired[1].id, 14);
    assert_eq!(&repaired[1].body[..5], &[3, 1, 0, 14, 0]);
    assert_eq!(wire::u16at(&repaired[1].body, 14)?, maximum);
    if cost > 0 {
        assert_repair_gold(&repaired[2], 10);
    }
    let saved = app.db.assets(2)?;
    coat.durability = None;
    assert_eq!(saved.gold, 10);
    assert!(saved.items.contains(&coat));
    assert_eq!(
        recent.dispatch(&app, &mut session, 23, 2, &repair, 8)?,
        [wire::a(23, [0, 17, 0])]
    );
    assert_eq!(app.db.assets(2)?, saved);
    let (_, town) = crate::tests::login(&app, 11, 1);
    assert_eq!(app.db.assets(2)?, saved);
    let actor = town.iter().find(|p| p.id == 2 && p.body[0] == 1).unwrap();
    let row = actor.body[347..]
        .windows(12)
        .find(|row| row[0] == 14 && row[1..5] == COAT.to_le_bytes())
        .unwrap();
    assert_eq!(wire::u16at(row, 10)?, maximum);
    Ok(())
}

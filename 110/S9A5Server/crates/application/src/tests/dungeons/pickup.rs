use super::*;
use crate::session::Session;
use game::Repository;
use game::inventory::{Assets, BAG_MATERIAL_SLOTS, Item, Position};
use serde_json::{Value, json};

fn with_drop(template: u32, quantity: u32, test: impl FnOnce(&mut Config)) {
    let base = std::env::temp_dir().join(format!(
        "pickup-{template}-{quantity}-{}",
        std::process::id()
    ));
    let items = base.with_extension("items.json");
    let dungeon = base.with_extension("dungeon.json");
    std::fs::write(
        &items,
        br#"[
            {"template":101,"name":"Packet","max_stack":10,"client_material":810101,
             "bag_page":"consumables","consumable":true,
             "use_recipe":{"reward":{"template":3033,"quantity":1},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
            {"template":3033,"name":"Crystal","max_stack":10,"client_material":3033,"bag_page":"materials"},
            {"template":202,"name":"Coat","max_stack":1,"equipment_slot":2,"minimum_level":1,"fame":345,
             "client_equipment":{"template":810202,"durability":48,"fixed_growth":[1,2,3,4],"initial_growth_exp":100}}
        ]"#,
    )
    .unwrap();
    let route = json!({"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":12,
            "boss":true,"drops":[{"template":template,"quantity":quantity}]}]}
    ]});
    std::fs::write(&dungeon, route.to_string()).unwrap();
    let mut config = Config {
        database: base.with_extension("sqlite"),
        items: Some(items.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        shared_materials: true,
        ..Config::default()
    };
    test(&mut config);
    for path in [config.database, items, dungeon] {
        std::fs::remove_file(path).unwrap();
    }
}

fn shortcut_move(slot: u16, template: u32, quantity: u32) -> [u8; 28] {
    let mut body = [0; 28];
    body[1..3].copy_from_slice(&slot.to_le_bytes());
    body[3..7].copy_from_slice(&template.to_le_bytes());
    body[7..11].copy_from_slice(&quantity.to_le_bytes());
    body[12] = 3;
    body[22..26].fill(255);
    body
}

fn enter(app: &App, session: &mut Session) -> Vec<Packet> {
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(session, 15, &[0; 4], 1).unwrap();
    app.dispatch(session, 16, &entry, 2).unwrap();
    app.dispatch(session, 37, &[], 3).unwrap()
}

fn drop_request(app: &App, session: &mut Session, quantity: u32) -> ([u8; 20], Packet) {
    enter(app, session);
    let key = session.solo.as_ref().unwrap().keys()[0];
    let mut death = u32::from(key).to_le_bytes().to_vec();
    death.extend(2u16.to_le_bytes());
    let killed = app.dispatch(session, 39, &death, 4).unwrap();
    let drops = &killed[1];
    assert_eq!((drops.kind, drops.id), (0, 38));
    assert_eq!(u16at(&drops.body, 2).unwrap(), 1);
    assert_eq!(u32at(&drops.body, 14).unwrap(), quantity);
    let mut request = [0; 20];
    request[..4].copy_from_slice(&drops.body[4..8]);
    (request, drops.clone())
}

fn inventory_rows(body: &[u8], header: usize) -> Vec<(u16, u32, u32)> {
    assert_eq!(body[0], 0);
    let count = usize::from(u16at(body, header - 2).unwrap());
    assert_eq!(body.len(), header + count * 203);
    body[header..]
        .chunks_exact(203)
        .map(|row| {
            (
                u16at(row, 0).unwrap(),
                u32at(row, 2).unwrap(),
                u32at(row, 6).unwrap(),
            )
        })
        .collect()
}

fn assert_pickup(
    packets: &[Packet],
    request: &[u8; 20],
    destination: (u16, u16),
    expected: &[(u16, u32, u32)],
) {
    let [ack, picked, update] = packets else {
        panic!("拾取包序错误")
    };
    assert_eq!(ack, &a(43, [1]));
    assert_eq!(
        (picked.kind, picked.id, update.kind, update.id),
        (0, 39, 0, 14)
    );
    assert_eq!(&picked.body[..4], &request[..4]);
    assert_eq!(u16at(&picked.body, 4).unwrap(), 2);
    assert_eq!(
        (
            u16at(&picked.body, 14).unwrap(),
            u16at(&picked.body, 16).unwrap()
        ),
        destination
    );
    assert_eq!(inventory_rows(&update.body, 3), expected);
}

fn at(assets: &Assets, position: Position) -> &Item {
    assets
        .items
        .iter()
        .find(|item| item.position == position)
        .unwrap()
}

#[test]
fn matching_consumable_keeps_the_shortcut_and_only_updates_the_bag_stack() {
    with_drop(101, 3, |config| {
        let app = App::fixture_from_config(config).unwrap();
        app.db
            .edit_assets(2, 0, |assets, _| {
                assets.grant(app.resources.items.get(101)?, 8, Value::Null)
            })
            .unwrap();
        let (mut session, _) = login(&app, 11, 1);
        app.dispatch(&mut session, 19, &shortcut_move(65, 810101, 6), 0)
            .unwrap();
        let before = app.db.assets(2).unwrap();
        let shortcut = Position::shortcut(0).unwrap();
        let bag = Position::bag(64).unwrap();
        assert_eq!(at(&before, shortcut).quantity, 6);
        assert_eq!(at(&before, bag).quantity, 2);
        let (request, _) = drop_request(&app, &mut session, 3);
        let packets = app.dispatch(&mut session, 43, &request, 5).unwrap();
        assert_pickup(&packets, &request, (2, 65), &[(65, 810101, 5)]);
        let after = app.db.assets(2).unwrap();
        assert_eq!(at(&after, shortcut), at(&before, shortcut));
        assert_eq!(at(&after, bag).identity(), at(&before, bag).identity());
        assert_eq!(at(&after, bag).quantity, 5);
        assert_eq!(after.items.len(), before.items.len());
    });
}

#[test]
fn solo_selection_charm_discard_refreshes_fame_without_changing_run() {
    with_drop(101, 4, |config| {
        let mut app = App::fixture_from_config(config).unwrap();
        app.resources.items.append_debug_items(br#"[{"template":91,"name":"Charm","max_stack":1,
            "charm":true,"fame":325,"client_equipment":{"template":51,"durability":100}}]"#).unwrap();
        // 测试名望变化时使用无满级名望保底的角色，仍通过实际穿戴和丢弃计算。
        app.db.change(2, |role| {
            role.level = 109;
            Ok(())
        }).unwrap();
        app.db.edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(91)?, 1, Value::Null)
        }).unwrap();
        let (mut session, _) = login(&app, 11, 1);
        app.dispatch(&mut session, 19, &shortcut_move(9, 51, 1), 1).unwrap();
        let before = app.db.assets(2).unwrap();
        let role = app.db.get(2).unwrap();
        assert_eq!(at(&before, Position::shortcut(0).unwrap()).template, 91);
        assert_eq!(role.fame_floor(&app.resources.catalog), 0);
        let previous = role.fame(&app.resources.catalog, &app.resources.items, before.fame_equipment());
        app.dispatch(&mut session, 15, &[0; 4], 2).unwrap();
        assert_eq!(session.scene, Scene::SoloSelection);
        let mut recent = crate::replay::RecentRequests::default();
        let body = [10, 0, 0, 0, 26, 8, 8, 1, 16, 3, 24, 51, 32, 1, 0];
        let applied = recent.dispatch(&app, &mut session, 18, 1, &body, 3).unwrap();
        let after = app.db.assets(2).unwrap();
        let fame = role.fame(&app.resources.catalog, &app.resources.items, after.fame_equipment());
        assert_eq!(previous - fame, 325);
        assert!(applied.contains(&wire::character::fame(2, fame.max(session.epic_fame_floor))));
        assert!(!applied.iter().any(|p| p.kind == 0 && p.id == 2));
        assert!(after.items.iter().all(|item| item.template != 91));
        assert_eq!(session.scene, Scene::SoloSelection);
        assert!(session.solo.is_none());
        let retry = recent.dispatch(&app, &mut session, 18, 1, &body, 4).unwrap();
        assert_eq!(retry[1..], applied[1..]);
        assert_eq!(app.db.assets(2).unwrap(), after);
    });
}

#[test]
fn solo_growth_drop_keeps_one_instance_through_reopen_retry_and_equip() {
    with_drop(202, 1, |config| {
        let app = App::fixture_from_config(config).unwrap();
        // 回归角色满级时有名望保底，调低一级以观察这件装备本身的名望。
        app.db
            .change(2, |role| {
                role.level = 109;
                Ok(())
            })
            .unwrap();
        let (mut session, _) = login(&app, 11, 1);
        let (request, ground) = drop_request(&app, &mut session, 1);
        let row = &ground.body[8..8 + 203];
        assert_eq!(u32at(row, 2).unwrap(), 810202);
        assert_eq!(u16at(row, 11).unwrap(), 48);
        assert_eq!(&row[0x9a..0xa2], &[1, 0, 2, 0, 3, 0, 4, 0]);
        assert_eq!(&row[0xa7..0xaf], &100u64.to_le_bytes());
        drop((session, app));

        // 重新打开存档时模板初值已变，地面实物仍按原来的耐久、词条和经验领取。
        let path = config.items.as_ref().unwrap();
        let mut items: Vec<Value> = serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap();
        let gear =
            &mut items.iter_mut().find(|v| v["template"] == 202).unwrap()["client_equipment"];
        gear["durability"] = json!(52);
        gear["fixed_growth"] = json!([5, 6, 7, 8]);
        gear["initial_growth_exp"] = json!(999);
        std::fs::write(path, serde_json::to_vec(&items).unwrap()).unwrap();
        let app = App::fixture_from_config(config).unwrap();
        let catalog = &app.resources.items;
        let (mut session, _) = login(&app, 11, 1);
        assert!(enter(&app, &mut session).contains(&ground));
        let saved = session.solo.clone();
        let full = app
            .db
            .edit_assets(2, app.db.assets(2).unwrap().revision, |assets, _| {
                assets.grant(
                    catalog.get(202)?,
                    u32::from(game::inventory::BAG_EQUIPMENT_PAGE),
                    Value::Null,
                )
            })
            .unwrap();
        let failed = app.dispatch(&mut session, 43, &request, 5).unwrap_err();
        assert!(format!("{failed:#}").contains("背包空间不足"));
        assert_eq!(app.db.assets(2).unwrap(), full);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), saved);
        assert_eq!(session.solo, saved);

        let bag = Position::bag(0).unwrap();
        let worn = Position::worn(2).unwrap();
        let mut wear = shortcut_move(9, 810202, 1);
        wear[11] = 3;
        wear[12] = 14;
        // 玩家可在原房间穿上背包里的装备腾出一格，再拾取原来的掉落。
        let mut recent = crate::replay::RecentRequests::default();
        let result = recent.dispatch(&app, &mut session, 19, 1, &wear, 5).unwrap();
        assert_eq!(result[0], wire::inventory::BagMove::parse(&wear).unwrap().ack(1));
        let before = app.db.assets(2).unwrap();
        assert_eq!(at(&before, worn).identity(), at(&full, bag).identity());
        assert!(before.items.iter().all(|item| item.position != bag));
        assert_eq!(app.db.solo_run(2, 990).unwrap(), saved);
        let picked = app.dispatch(&mut session, 43, &request, 6).unwrap();
        assert_pickup(&picked, &request, (2, 9), &[(9, 810202, 1)]);
        assert_eq!(&picked[2].body[5..], &row[2..]);
        let after = app.db.assets(2).unwrap();
        let item = at(&after, bag);
        assert_eq!(item.identity(), (2, before.next_item_id));
        assert_eq!(item.durability, Some(48));
        assert_eq!(item.fixed_growth(), Some([1, 2, 3, 4]));
        assert_eq!(item.growth_exp(), 100);
        // 相同模板的新实例已经占用原槽，重发旧穿戴请求只能读回当前状态。
        recent.dispatch(&app, &mut session, 19, 1, &wear, 7).unwrap();
        assert_eq!(app.db.assets(2).unwrap(), after);
        assert!(app.dispatch(&mut session, 43, &request, 7).is_err());
        assert_eq!(app.db.assets(2).unwrap(), after);
        app.dispatch(&mut session, 46, &[], 8).unwrap();
        app.dispatch(&mut session, 72, &[1, 2, 1], 8).unwrap();

        wear[14..18].copy_from_slice(&810202u32.to_le_bytes());
        let check = |app: &App, packets: &[Packet]| {
            assert!(packets.contains(&wire::character::fame(2, 345)));
            let actor = packets
                .iter()
                .find(|p| p.kind == 0 && p.id == 2 && p.body[0] == 1)
                .unwrap();
            let start = actor.body[347..]
                .windows(5)
                .position(|w| w[0] == 14 && w[1..] == 810202u32.to_le_bytes())
                .unwrap()
                + 347;
            assert_eq!(&actor.body[start + 112..start + 133], &row[0x9a..0xaf]);
            let mut expected = item.clone();
            expected.position = worn;
            assert_eq!(at(&app.db.assets(2).unwrap(), worn), &expected);
        };
        check(&app, &app.dispatch(&mut session, 19, &wear, 9).unwrap());
        drop((session, app));
        let app = App::fixture_from_config(config).unwrap();
        check(&app, &login(&app, 11, 1).1);
        assert!(app.db.solo_run(2, 990).unwrap().is_none());
    });
}

#[test]
fn ordinary_solo_inventory_preserves_run_and_replays_current_assets() {
    with_drop(101, 2, |config| {
        let app = App::fixture_from_config(config).unwrap();
        app.db.edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(202)?, 1, Value::Null)?;
            assets.grant(app.resources.items.get(101)?, 12, Value::Null)
        }).unwrap();
        let (mut s, _) = login(&app, 11, 1);
        let mut recent = crate::replay::RecentRequests::default();
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&990u32.to_le_bytes());
        app.dispatch(&mut s, 15, &[0; 4], 1).unwrap();
        app.dispatch(&mut s, 16, &entry, 2).unwrap();
        let run = s.solo.clone();
        assert!(run.as_ref().is_some_and(|r| !r.loaded));
        let initial = app.db.assets(2).unwrap();
        let bag = Position::bag(0).unwrap();
        let worn = Position::worn(2).unwrap();
        let mut wear = shortcut_move(9, 810202, 1);
        wear[11] = 3;
        wear[12] = 14;
        let reply = recent.dispatch(&app, &mut s, 19, 1, &wear, 3).unwrap();
        assert_eq!(reply[0], wire::inventory::BagMove::parse(&wear).unwrap().ack(1));
        let equipped = app.db.assets(2).unwrap();
        assert_eq!(at(&equipped, worn).identity(), at(&initial, bag).identity());
        let fame = app.db.get(2).unwrap().fame(&app.resources.catalog,
            &app.resources.items, equipped.fame_equipment());
        assert!(reply.contains(&wire::character::fame(2, fame)));
        assert_eq!(s.solo, run);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), run);
        app.dispatch(&mut s, 37, &[], 4).unwrap();
        let active = s.solo.clone();
        let mut move_stack = shortcut_move(66, 810101, 2);
        move_stack[12] = 67;
        let reply = recent.dispatch(&app, &mut s, 19, 2, &move_stack, 5).unwrap();
        let moved = app.db.assets(2).unwrap();
        assert_eq!(at(&moved, Position::bag(66).unwrap()).quantity, 2);
        assert!(reply.iter().any(|p| p.kind == 0 && p.id == 13));
        let retry = recent.dispatch(&app, &mut s, 19, 2, &move_stack, 5).unwrap();
        assert_eq!(reply[1..], retry[1..]);
        assert_eq!(app.db.assets(2).unwrap(), moved);
        assert_eq!(s.solo, active);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), active);

        let lock = [0, 67, 0];
        recent.dispatch(&app, &mut s, wire::sorting::LOCK, 3, &lock, 6).unwrap();
        let locked = app.db.assets(2).unwrap();
        assert!(at(&locked, Position::bag(66).unwrap()).sort_locked);
        recent.dispatch(&app, &mut s, wire::sorting::LOCK, 3, &lock, 6).unwrap();
        assert_eq!(app.db.assets(2).unwrap(), locked);
        let mut sort = vec![0, 2, 121, 0];
        for slot in 0..121u16 {
            let target = match slot {65 => 66u16, 66 => 65, _ => slot};
            sort.extend(target.to_le_bytes());
        }
        let sorted = recent.dispatch(&app, &mut s, 20, 4, &sort, 7).unwrap();
        let assets = app.db.assets(2).unwrap();
        assert_eq!(at(&assets, Position::bag(65).unwrap()).quantity, 10);
        assert!(at(&assets, Position::bag(66).unwrap()).sort_locked);
        let retry = recent.dispatch(&app, &mut s, 20, 4, &sort, 7).unwrap();
        assert_eq!(sorted[1..], retry[1..]);
        assert_eq!(app.db.assets(2).unwrap(), assets);

        app.dispatch(&mut s, 40, &[], 8).unwrap();
        let dead = s.solo.clone();
        assert!(dead.as_ref().is_some_and(|r| r.dead));
        let lock = [3, 14, 0];
        recent.dispatch(&app, &mut s, wire::trade_locks::LOCK, 5, &lock, 9).unwrap();
        let protected = app.db.assets(2).unwrap();
        assert_eq!(at(&protected, worn).trade_lock_until, Some(0));
        recent.dispatch(&app, &mut s, wire::trade_locks::LOCK, 5, &lock, 9).unwrap();
        assert_eq!(app.db.assets(2).unwrap(), protected);
        let mut remove = shortcut_move(14, 810202, 1);
        remove[0] = 3;
        remove[12] = 9;
        recent.dispatch(&app, &mut s, 19, 6, &remove, 10).unwrap();
        let returned = app.db.assets(2).unwrap();
        assert_eq!(at(&returned, bag).identity(), at(&initial, bag).identity());
        assert_eq!(at(&returned, bag).trade_lock_until, Some(0));
        assert_eq!(s.solo, dead);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), dead);
        let mut warehouse = wear;
        warehouse[11] = 2;
        warehouse[12] = 0;
        assert!(recent.dispatch(&app, &mut s, 19, 7, &warehouse, 10).unwrap().is_empty());
        assert_eq!(app.db.assets(2).unwrap(), returned);
        app.dispatch(&mut s, 42, &[], 11).unwrap();
        let (_, packets) = login(&app, 11, 1);
        assert_eq!(app.db.assets(2).unwrap(), returned);
        assert!(packets.iter().any(|p| p.kind == 0 && p.id == 13));
    });
}

#[test]
fn special_solo_inventory_moves_preserve_typed_slots_and_run() {
    with_drop(101, 5, |config| {
        let mut app = App::fixture_from_config(config).unwrap();
        app.resources.items.append_debug_items(br#"[
            {"template":81,"name":"Avatar","max_stack":1,"equipment_slot":3,"wear_job":16,
             "client_equipment":{"template":812081,"avatar_ability":24}},
            {"template":601,"name":"Pet","max_stack":1,"equipment_slot":26,
             "client_equipment":{"template":812601,"creature":true}},
            {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,
             "client_equipment":{"template":100400000}},
            {"template":571,"name":"Rune","max_stack":1,"rune_color":3,"client_material":10355244},
            {"template":680,"name":"Medal","max_stack":1,"equipment_slot":32,
             "client_equipment":{"template":100380000}}
        ]"#).unwrap();
        app.db.edit_assets(2, 0, |assets, _| {
            for template in [81, 601, 561, 571, 680] {
                assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
            }
            assets.items.iter_mut().find(|item| item.template == 81).unwrap().trade_lock_until = Some(0);
            Ok(())
        }).unwrap();
        let (mut s, _) = login(&app, 11, 1);
        app.dispatch(&mut s, 15, &[0; 4], 1).unwrap();
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&990u32.to_le_bytes());
        app.dispatch(&mut s, 16, &entry, 2).unwrap();
        assert!(s.solo.as_ref().is_some_and(|run| !run.loaded));
        let request = |from_list, from, template, to_list, to: u16| {
            let mut body = shortcut_move(from, template, 1);
            body[0] = from_list;
            body[11] = to_list;
            body[12..14].copy_from_slice(&to.to_le_bytes());
            body
        };
        let initial = app.db.assets(2).unwrap();
        let mut recent = crate::replay::RecentRequests::default();
        assert!(recent.dispatch(&app, &mut s, 19, 1, &request(1, 0, 812081, 3, 4), 2).is_err());
        assert_eq!(app.db.assets(2).unwrap(), initial);
        for (index, (from_list, from, template, to_list, to)) in [
            (1, 0, 812081, 3, 3), (7, 0, 812601, 3, 26),
            (38, 0, 100380000, 3, 32), (46, 0, 100400000, 3, 34),
            (46, 80, 10355244, 46, 81),
        ].into_iter().enumerate() {
            if index == 2 {
                app.dispatch(&mut s, 37, &[], 3).unwrap();
                app.dispatch(&mut s, 40, &[], 3).unwrap();
                assert!(s.solo.as_ref().is_some_and(|run| run.dead));
            }
            let run = s.solo.clone();
            let before = app.db.assets(2).unwrap();
            let source = wire::inventory::position(from_list, from).unwrap();
            let target = wire::inventory::position(to_list, to).unwrap();
            assert_eq!(wire::inventory::client_id(&app.resources.items, at(&before, source)), Some(template));
            let body = request(from_list, from, template, to_list, to);
            let seq = 2 + index as u16;
            let packets = recent.dispatch(&app, &mut s, 19, seq, &body, 3).unwrap();
            assert_eq!(packets[0], wire::inventory::BagMove::parse(&body).unwrap().ack(1));
            let saved = app.db.assets(2).unwrap();
            assert_eq!(at(&saved, target), &Item {position: target, ..at(&before, source).clone()});
            let retry = recent.dispatch(&app, &mut s, 19, seq, &body, 3).unwrap();
            assert_eq!(retry[0], wire::rejected(19, &body)[0]);
            if from_list == 1 || from_list == 7 {
                assert!(packets.iter().any(|p| p.kind == 0 && p.id == 2));
                assert!(retry.iter().any(|p| p.kind == 0 && p.id == 2));
            } else {
                assert!(packets.iter().any(|p| p.kind == 0 && p.id == 14));
                assert!(retry.iter().any(|p| p.kind == 0 && p.id == 14));
            }
            assert_eq!(app.db.assets(2).unwrap(), saved);
            assert_eq!(s.solo, run);
            assert_eq!(app.db.solo_run(2, 990).unwrap(), run);
        }
        let saved = app.db.assets(2).unwrap();
        assert!(recent.dispatch(&app, &mut s, 19, 8, &request(3, 3, 812081, 2, 0), 4).unwrap().is_empty());
        assert_eq!(app.db.assets(2).unwrap(), saved);
        app.dispatch(&mut s, 42, &[], 5).unwrap();
        let (_, entered) = login(&app, 11, 1);
        assert!(entered.iter().any(|p| p.kind == 0 && p.id == 2));
        assert_eq!(app.db.assets(2).unwrap(), saved);
    });
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，使用原生辟邪玉验证副本内专用分页"]
fn v50_solo_jade_movement_preserves_native_options_and_run() {
    // 辟邪玉词条定义依赖原生资源，普通调试物品目录不加载该字段。
    with_drop(3033, 5, |config| {
        config.pvf = Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        });
        config.items = None;
        let app = App::fixture_from_config(config).unwrap();
        let template = 400410171u32;
        let catalog = &app.resources.items;
        let definition = catalog.get(template).unwrap();
        let jade = definition.jade.as_ref().unwrap();
        assert!(jade.accepts_slot(200) && !jade.accepts_slot(201));
        let character = 4;
        app.db.edit_assets(character, 0, |assets, _| {
            assets.grant(definition, 1, Value::Null)
        }).unwrap();
        let source = Position::jade(0).unwrap();
        let target = Position::jade(200).unwrap();
        let initial = app.db.assets(character).unwrap();
        let item = at(&initial, source).clone();
        assert_eq!(item.template, template);
        let options = item.jade_options(catalog).unwrap();
        let (mut s, _) = login(&app, 11, 3);
        enter(&app, &mut s);
        app.dispatch(&mut s, 40, &[], 4).unwrap();
        let run = s.solo.clone();
        assert!(run.as_ref().is_some_and(|run| run.dead));
        let request = |from: u16, to: u16| {
            let mut body = shortcut_move(from, template, 1);
            body[0] = 47;
            body[11] = 47;
            body[12..14].copy_from_slice(&to.to_le_bytes());
            body
        };
        let mut recent = crate::replay::RecentRequests::default();
        let body = request(0, 200);
        let applied = recent.dispatch(&app, &mut s, 19, 1, &body, 5).unwrap();
        assert_eq!(applied[0], wire::inventory::BagMove::parse(&body).unwrap().ack(1));
        let update = applied.iter().find(|p| p.kind == 0 && p.id == 14).unwrap();
        assert_eq!(&update.body[..3], &[47, 2, 0]);
        assert_eq!(u16at(&update.body, 3).unwrap(), 0);
        assert_eq!(u32at(&update.body, 5).unwrap(), u32::MAX);
        assert_eq!(u16at(&update.body, 206).unwrap(), 200);
        assert_eq!(u32at(&update.body, 208).unwrap(), template);
        assert_eq!(&update.body[206 + 0x80..206 + 0x90], &options);
        let saved = app.db.assets(character).unwrap();
        assert_eq!(at(&saved, target), &Item { position: target, ..item });
        assert_eq!(at(&saved, target).jade_options(catalog).unwrap(), options);
        assert!(!saved.items.iter().any(|item| item.position == source));
        let retry = recent.dispatch(&app, &mut s, 19, 1, &body, 5).unwrap();
        assert_eq!(retry[0], wire::rejected(19, &body)[0]);
        assert!(retry.contains(update));
        assert!(recent.dispatch(&app, &mut s, 19, 2, &request(200, 201), 6).is_err());
        assert_eq!(app.db.assets(character).unwrap(), saved);
        assert_eq!(s.solo, run);
        assert_eq!(app.db.solo_run(character, 990).unwrap(), run);
        app.dispatch(&mut s, 42, &[], 7).unwrap();
        let (_, entered) = login(&app, 11, 3);
        assert!(entered.iter().any(|p| p.kind == 0 && p.id == 13 && p.body[0] == 47));
        assert_eq!(app.db.assets(character).unwrap(), saved);
    });
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对剧情末房结算前后的换装与重发"]
fn v50_story_result_wear_and_retry_restore_only_the_current_slots() -> anyhow::Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    app.resources.items.append_debug_items(
        br#"[{"template":2000000202,"name":"Coat","max_stack":1,"equipment_slot":2,"fame":345,
             "client_equipment":{"template":2000000202,"durability":48}}]"#,
    )?;
    app.db.change(2, |role| {
        role.level = 94;
        role.experience = None;
        role.skills.clear();
        Ok(())
    })?;
    let (mut s, _) = login(&app, 11, 1);
    // 按原生 13583 迷宫逐房清场，把结算前的同一战局放入会话与存档。
    let route = app.resources.solo_dungeons[&291100422]
        .iter()
        .find(|d| d.story_quest() == Some(13583))
        .unwrap();
    let mut run = game::dungeons::Run::new(1, 1, route);
    for i in crate::tests::mainline::path(route)? {
        let room = &route.rooms[i];
        if i != 0 {
            run.walk(route, room.cell)?;
        }
        assert!(run.confirm_loaded());
        for (key, actor) in run
            .keys()
            .to_vec()
            .into_iter()
            .zip(run.current_monsters(room))
        {
            if !actor.nonblocking {
                let retire = actor.cinematic_retirement;
                run.kill(route, key, 2, !retire, retire)?;
            }
        }
    }
    assert_eq!(run.current_map(), 292106642);
    assert!(run.cleared.is_some());
    app.db.checkpoint_solo(2, None, Some(&run))?;
    s.scene = Scene::Solo;
    s.solo = Some(run);
    let before = app
        .db
        .edit_assets(2, app.db.asset_revision(2)?, |assets, _| {
            assets.grant(app.resources.items.get(2000000202)?, 1, Value::Null)
        })?;
    let bag = Position::bag(0)?;
    let worn = Position::worn(2)?;
    let mut wear = shortcut_move(9, 2000000202, 1);
    wear[11] = 3;
    wear[12] = 14;
    let mut recent = crate::replay::RecentRequests::default();
    let base_fame = app.db.get(2)?.fame(
        &app.resources.catalog,
        &app.resources.items,
        before.fame_equipment(),
    );
    let mut stale = s.clone();
    stale.solo.as_mut().unwrap().id += 1;
    assert!(recent.dispatch(&app, &mut stale, 19, 3, &wear, 4).is_err());
    assert_eq!(app.db.assets(2)?, before);

    let moved = recent.dispatch(&app, &mut s, 19, 1, &wear, 4)?;
    assert_eq!(moved[0], wire::inventory::BagMove::parse(&wear)?.ack(1));
    let saved = app.db.assets(2)?;
    assert_eq!(at(&saved, worn).identity(), at(&before, bag).identity());
    assert!(saved.items.iter().all(|item| item.position != bag));
    let updates = |assets: &Assets, fame| -> anyhow::Result<_> {
        Ok([
            wire::inventory::slot_update(0, 9, bag, assets, &app.resources.items)?,
            wire::inventory::slot_update(3, 14, worn, assets, &app.resources.items)?,
            wire::character::fame(2, fame),
        ])
    };
    assert_eq!(moved[1..], updates(&saved, base_fame + 345)?);
    app.dispatch(&mut s, 46, &[], 4)?;
    let settled = s.solo.clone();
    assert!(recent.dispatch(&app, &mut stale, 19, 1, &wear, 5).is_err());
    let retry = recent.dispatch(&app, &mut s, 19, 1, &wear, 5)?;
    assert_eq!(retry[0], wire::rejected(19, &wear)[0]);
    assert_eq!(retry[1..], moved[1..]);
    assert_eq!(app.db.assets(2)?, saved);

    let mut remove = shortcut_move(14, 2000000202, 1);
    remove[0] = 3;
    remove[12] = 9;
    recent.dispatch(&app, &mut s, 19, 2, &remove, 6)?;
    let removed = app.db.assets(2)?;
    assert_eq!(removed.items, before.items);
    let old = recent.dispatch(&app, &mut s, 19, 1, &wear, 7)?;
    assert_eq!(old[0], retry[0]);
    assert_eq!(old[1..], updates(&removed, base_fame)?);
    // 仓库和时装穿戴位仍然不参与剧情结算换装。
    for (seq, list) in [(4, 2), (5, 3)] {
        let mut other = wear;
        other[11] = list;
        other[12] = 0;
        assert!(
            recent
                .dispatch(&app, &mut s, 19, seq, &other, 7)?
                .is_empty()
        );
    }
    assert_eq!(app.db.assets(2)?, removed);
    assert_eq!(s.solo, settled);
    assert_eq!(app.db.solo_run(2, route.id)?, settled);
    recent.dispatch(&app, &mut s, 72, 6, &[1, 2, 1], 8)?;
    assert_eq!(s.scene, Scene::Town);
    assert!(app.db.solo_run(2, route.id)?.is_none());
    let town = recent.dispatch(&app, &mut s, 19, 1, &wear, 9)?;
    assert_eq!(town[0], retry[0]);
    assert_eq!(
        town[1],
        wire::inventory::main_inventory(
            app.main_bag_template_for(&app.db.get(2)?)?,
            &removed,
            &app.resources.items,
        )?
    );
    assert_eq!(town[2..4], old[1..3]);
    assert_eq!(town.last(), old.last());
    assert_eq!(app.db.assets(2)?, removed);
    Ok(())
}

#[test]
fn solo_multistack_consumable_is_one_drop_and_only_uses_its_page() {
    with_drop(101, 21, |config| {
        let app = App::fixture_from_config(config).unwrap();
        let (mut session, _) = login(&app, 11, 1);
        let (request, _) = drop_request(&app, &mut session, 21);
        let packets = app.dispatch(&mut session, 43, &request, 5).unwrap();
        assert_pickup(
            &packets,
            &request,
            (u16::MAX, u16::MAX),
            &[(65, 810101, 10), (66, 810101, 10), (67, 810101, 1)],
        );
        assert!(app.dispatch(&mut session, 43, &request, 6).is_err());
        let saved = app.db.assets(2).unwrap();
        assert_eq!(
            wire::inventory::visible_bag_quantity(&saved, &app.resources.items, 101),
            21
        );
    });
}

#[test]
fn settled_ground_pickup_retries_without_reopening_card_settlement() {
    with_drop(3033, 4, |config| {
        config.shared_materials = false;
        let app = App::fixture_from_config(config).unwrap();
        let catalog = &app.resources.items;
        let crystal = catalog.get(3033).unwrap();
        let (mut session, _) = login(&app, 11, 1);
        let (request, ground) = drop_request(&app, &mut session, 4);
        app.dispatch(&mut session, 46, &[], 5).unwrap();
        let checkpoint = session.solo.clone();
        assert!(checkpoint.as_ref().unwrap().can_confirm_result());
        let experience = app.db.get(2).unwrap().experience;
        let full = app
            .db
            .edit_assets(2, app.db.assets(2).unwrap().revision, |assets, _| {
                assets.grant(
                    crystal,
                    BAG_MATERIAL_SLOTS.len() as u32 * crystal.max_stack,
                    Value::Null,
                )
            })
            .unwrap();
        let db = rusqlite::Connection::open(&config.database).unwrap();
        let receipts = || {
            db.query_row("SELECT count(*) FROM solo_drop_receipts", [], |row| {
                row.get::<_, u32>(0)
            })
            .unwrap()
        };
        for now in [6, 8] {
            let error = app.dispatch(&mut session, 43, &request, now).unwrap_err();
            assert!(format!("{error:#}").contains("背包空间不足"));
            assert_eq!(app.db.assets(2).unwrap(), full);
            assert_eq!(app.db.solo_run(2, 990).unwrap(), checkpoint);
            assert_eq!(session.solo, checkpoint);
            assert_eq!(receipts(), 0);
            assert_eq!(
                app.dispatch(&mut session, 71, &[0, 0], now + 1).unwrap(),
                [wire::solo_result::card_ack(71, true)]
            );
        }

        let (mut resumed, _) = login(&app, 11, 1);
        assert!(enter(&app, &mut resumed).contains(&ground));
        assert_eq!(resumed.solo.as_ref().unwrap().id, checkpoint.as_ref().unwrap().id);
        assert_eq!(app.db.assets(2).unwrap(), full);
        let free = Position::bag(BAG_MATERIAL_SLOTS.start).unwrap();
        let before = app
            .db
            .edit_assets(2, full.revision, |assets, _| {
                assets.transfer(catalog, free, Position::warehouse(0)?, 0)
            })
            .unwrap();
        let packets = app.dispatch(&mut resumed, 43, &request, 10).unwrap();
        let slot = BAG_MATERIAL_SLOTS.start + 1;
        assert_pickup(&packets, &request, (2, slot), &[(slot, 3033, 4)]);
        let saved = app.db.assets(2).unwrap();
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(receipts(), 1);
        let settled = app.db.solo_run(2, 990).unwrap();
        assert!(settled.as_ref().unwrap().can_confirm_result());
        assert!(app.dispatch(&mut resumed, 43, &request, 11).is_err());
        assert_eq!(
            app.dispatch(&mut resumed, 71, &[0, 0], 12).unwrap(),
            [wire::solo_result::card_ack(71, true)]
        );
        assert_eq!(app.db.solo_run(2, 990).unwrap(), settled);
        assert_eq!(app.db.get(2).unwrap().experience, experience);
        assert_eq!(app.db.assets(2).unwrap(), saved);
        assert_eq!(receipts(), 1);
    });
}

#[test]
fn shared_overflow_rolls_back_then_retries_once_and_reopens_across_characters() {
    with_drop(3033, 3, |config| {
        config.directory = 33101;
        config.ordinary = 33102;
        config.gm = 33103;
        config.island = 33104;
        config.secondary = Some(crate::SecondaryAccount {
            account_id: 10002,
            directory: 33201,
            ordinary: 33202,
            island: 33204,
        });
        // 按原样初始化主账号的回归角色，再从同一实例取得两份绑定。
        drop(App::fixture_from_config(config).unwrap());
        let open = || {
            let (app, other) = App::local_accounts(config, &mut |_| {}).unwrap();
            (app, other.unwrap())
        };
        let (app, second) = open();
        let catalog = &app.resources.items;
        let crystal = catalog.get(3033).unwrap();
        let shared = Position::shared_material(363).unwrap();
        let private = Position::bag(120).unwrap();
        for slot in 0..2 {
            let mut role = app.db.role_at_slot(slot).unwrap();
            role.name = format!("Other{slot}");
            second
                .db
                .create_role(role, 2, None, |_, _, _| Ok(()))
                .unwrap();
        }
        let second_id = second.db.role_at_slot(1).unwrap().id;
        assert_ne!(second_id, 2);
        let isolated = second
            .db
            .edit_assets(second_id, 0, |assets, _| {
                assets.grant(crystal, 4, Value::Null)
            })
            .unwrap();
        assert_eq!(at(&isolated, shared).quantity, 4);
        app.db
            .edit_assets(3, 0, |assets, _| assets.grant(crystal, 9, Value::Null))
            .unwrap();
        // 先填满两侧，再从共享槽移走一件，保留不同来源的同号堆。
        let full = app
            .db
            .edit_assets(2, 0, |assets, _| {
                assets.grant(
                    crystal,
                    1 + BAG_MATERIAL_SLOTS.len() as u32 * crystal.max_stack,
                    Value::Null,
                )?;
                assets.transfer(catalog, shared, Position::warehouse(0)?, 1)
            })
            .unwrap();
        assert_eq!(at(&full, shared).identity(), (3, at(&full, private).id));
        assert_eq!(at(&full, shared).quantity, 9);
        let (mut session, _) = login(&app, 11, 1);
        assert!(
            app.dispatch(&mut session, 19, &shortcut_move(121, 3033, 0), 0)
                .is_err()
        );
        let (request, _) = drop_request(&app, &mut session, 3);
        let checkpoint = session.solo.clone();
        let db = rusqlite::Connection::open(&config.database).unwrap();
        let receipts = || {
            db.query_row("SELECT count(*) FROM solo_drop_receipts", [], |row| {
                row.get::<_, u32>(0)
            })
            .unwrap()
        };
        let error = app.dispatch(&mut session, 43, &request, 5).unwrap_err();
        assert!(format!("{error:#}").contains("背包空间不足"));
        assert_eq!(receipts(), 0);
        assert_eq!(session.solo, checkpoint);
        assert_eq!(app.db.solo_run(2, 990).unwrap(), checkpoint);
        assert_eq!(app.db.assets(2).unwrap(), full);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);

        let free = Position::bag(121).unwrap();
        let before = app
            .db
            .edit_assets(2, full.revision, |assets, _| {
                assets.transfer(catalog, free, Position::warehouse(1)?, 0)
            })
            .unwrap();
        let packets = app.dispatch(&mut session, 43, &request, 6).unwrap();
        assert_pickup(
            &packets,
            &request,
            (u16::MAX, u16::MAX),
            &[(122, 3033, 2), (363, 3033, 10)],
        );
        let saved = app.db.assets(2).unwrap();
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(
            saved.account_warehouse.revision,
            before.account_warehouse.revision + 1
        );
        assert_eq!(at(&saved, private), at(&full, private));
        assert_eq!(at(&saved, shared).identity(), at(&full, shared).identity());
        assert_eq!(at(&saved, shared).quantity, 10);
        assert_eq!(at(&saved, free).identity(), (2, before.next_item_id));
        assert_eq!(at(&saved, free).quantity, 2);
        assert!(app.dispatch(&mut session, 43, &request, 7).is_err());
        assert_eq!(receipts(), 1);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
        drop(db);
        drop((app, second));

        let (app, second) = open();
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
        let other = app.db.assets(3).unwrap();
        assert_eq!(
            other
                .items
                .iter()
                .filter(|item| item.template == 3033)
                .collect::<Vec<_>>(),
            [at(&saved, shared)]
        );
        let crystals_in_town = |packets: &[Packet]| {
            let main = packets
                .iter()
                .find(|p| p.kind == 0 && p.id == 13 && p.body[0] == 0)
                .unwrap();
            let mut rows = inventory_rows(&main.body, 5);
            rows.retain(|&(_, template, _)| template == 3033);
            rows
        };
        let (_, other_town) = login(&app, 11, 2);
        assert_eq!(crystals_in_town(&other_town), [(363, 3033, 10)]);
        let (mut session, town) = login(&app, 11, 1);
        let rows = crystals_in_town(&town);
        assert!(rows.contains(&(122, 3033, 2)));
        assert!(rows.contains(&(363, 3033, 10)));
        enter(&app, &mut session);
        assert!(app.dispatch(&mut session, 43, &request, 8).is_err());
        assert_eq!(app.db.assets(2).unwrap(), saved);
        assert_eq!(second.db.assets(second_id).unwrap(), isolated);
    });
}

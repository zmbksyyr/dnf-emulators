use crate::{App, Config, replay::RecentRequests, tests::login};
use game::inventory::{AssetRepository, Container};
use serde_json::Value;
use wire::{u16at, u32at};

#[test]
fn legacy_private_crystals_reopen_in_material_page_with_original_identity() {
    use game::inventory::Position;

    let base = std::env::temp_dir().join(format!("s9a5-legacy-material-{}", std::process::id()));
    let database = base.with_extension("sqlite");
    let items = base.with_extension("json");
    std::fs::write(
        &items,
        br#"[
        {"template":3037,"name":"Crystal","client_material":3037,"max_stack":1000},
        {"template":3036,"name":"Blue crystal","client_material":3036,"max_stack":1000}
    ]"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let seeded = app
        .db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(3036)?, 12, Value::Null)?;
            assets.grant(app.resources.items.get(3037)?, 30, Value::Null)?;
            let legacy = assets
                .items
                .iter_mut()
                .find(|item| item.template == 3037)
                .unwrap();
            assert_eq!(legacy.position, Position::bag(121)?);
            legacy.position = Position::bag(16)?;
            legacy.sort_locked = true;
            Ok(())
        })
        .unwrap();
    drop(app);

    // 旧技能导入不承担启动时的背包整理。坏页不能先落库，正常导入也保留原槽。
    let source = base.with_extension("legacy");
    std::fs::create_dir(&source).unwrap();
    let page = source.join("character-4-skills.json");
    let import = || {
        App::import_legacy(
            Config {
                database: database.clone(),
                items: Some(items.clone()),
                ..Config::default()
            },
            &source,
        )
    };
    let original = std::fs::read(&database).unwrap();
    std::fs::write(&page, b"{").unwrap();
    assert!(import().is_err());
    assert_eq!(std::fs::read(&database).unwrap(), original);
    std::fs::write(
        &page,
        br#"{"Stage":3,"BonusSP":0,"BonusTP":0,"Pages":[{"Context":0,"Skills":[]}]}"#,
    )
    .unwrap();
    assert_eq!(import().unwrap(), 1);
    assert_eq!(import().unwrap(), 0);
    let db = store::Store::open(&database, crate::handlers::accounts::LOCAL_ACCOUNT, &[], false)
        .unwrap();
    assert_eq!(db.assets(2).unwrap(), seeded);
    drop(db);
    std::fs::remove_file(page).unwrap();
    std::fs::remove_dir(source).unwrap();

    let app = App::fixture_from_config(&config).unwrap();
    let moved = app.db.assets(2).unwrap();
    assert_eq!(moved.revision, seeded.revision + 1);
    let old = seeded
        .items
        .iter()
        .find(|item| item.template == 3037)
        .unwrap();
    let current = moved
        .items
        .iter()
        .find(|item| item.identity() == old.identity())
        .unwrap();
    assert_eq!(
        (current.position, current.quantity, current.sort_locked),
        (Position::bag(121).unwrap(), 30, true)
    );
    let (_, packets) = login(&app, 11, 1);
    let main = &packets
        .iter()
        .find(|packet| packet.id == 13 && packet.body[0] == 0)
        .unwrap()
        .body;
    let slot = |index| {
        main[5..]
            .chunks_exact(203)
            .find(|row| u16at(row, 0).unwrap() == index)
    };
    assert!(slot(25).is_none());
    assert_eq!(u32at(slot(122).unwrap(), 2).unwrap(), 3037);
    drop(app);

    let reopened = App::fixture_from_config(&config).unwrap();
    assert_eq!(reopened.db.assets(2).unwrap(), moved);
    drop(reopened);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn training_crystals_preserve_assets_and_solo_deducts_once() {
    let items = std::env::temp_dir().join(format!("training-crystals-{}.json", std::process::id()));
    let dungeon = items.with_extension("dungeon.json");
    std::fs::write(&items, br#"[{"template":3033,"name":"Crystal","client_material":3033,"max_stack":10,"bag_page":"materials"}]"#).unwrap();
    std::fs::write(
        &dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
        "monsters":[{"ordinal":1,"template":993,"level":12,"boss":true}]}]}"#,
    )
    .unwrap();
    let apps = [false, true].map(|shared_materials| {
        App::fixture_from_config(&Config {
            database: ":memory:".into(),
            items: Some(items.clone()),
            solo_dungeon: Some(crate::SoloConfig::File(dungeon.clone())),
            shared_materials,
            ..Config::default()
        })
        .unwrap()
    });
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(dungeon).unwrap();
    // 槽 363，晶块 3033，每次请求消耗 2 件。
    let request = |action| {
        [
            12, 0, 0, 0, 26, 10, 8, action, 16, 235, 2, 24, 217, 23, 32, 2,
        ]
    };
    let ack = |action, spent| {
        wire::a(
            18,
            [
                1, 13, 0, 0, 0, 8, 0, 18, 7, 8, 235, 2, 16, spent, 24, action, 24, 0,
            ],
        )
    };
    for app in apps {
        let before = app
            .db
            .edit_assets(2, 0, |assets, _| {
                assets.grant(app.resources.items.get(3033)?, 8, Value::Null)
            })
            .unwrap();
        let (mut session, _) = login(&app, 11, 1);
        let enter = |session: &mut _, gate: u32, id: u32, now| {
            let mut entry = [0; 25];
            entry[..4].copy_from_slice(&id.to_le_bytes());
            for (op, body) in [(15, &gate.to_le_bytes()[..]), (16, &entry[..]), (37, &[])] {
                app.dispatch(session, op, body, now).unwrap();
            }
        };
        enter(&mut session, 5000, 5000, 1);
        let mut recent = RecentRequests::default();
        for action in [2, 5] {
            for now in [2, 3] {
                let (reply, facts) = crate::diagnostics::observe(|| {
                    recent.dispatch(&app, &mut session, 18, action.into(), &request(action), now)
                });
                assert_eq!(reply.unwrap(), [ack(action, 0)]);
                assert_eq!((facts.commits, facts.rollbacks), (0, 0));
                if app.shared_materials && action == 2 {
                    assert_eq!(facts.operation, Some("training_crystals"));
                    assert_eq!(facts.replayed, now == 3);
                }
                assert_eq!(app.db.assets(2).unwrap(), before);
            }
        }
        let mut mismatched = request(2);
        mismatched[9] = 236; // 槽 364 与晶块 3033 不匹配。
        assert!(app.dispatch(&mut session, 18, &mismatched, 4).is_err());
        assert_eq!(app.db.assets(2).unwrap(), before);
        if !app.shared_materials {
            continue;
        }
        let mut insufficient = request(2);
        insufficient[15] = 9;
        assert!(app.dispatch(&mut session, 18, &insufficient, 4).is_err());
        assert_eq!(app.db.assets(2).unwrap(), before);
        app.dispatch(&mut session, 42, &[], 5).unwrap();
        enter(&mut session, 0, 990, 6);
        let spend = request(2);
        // 练习期间的旧请求不能在切换场景后变成正式扣料。
        let replay = recent
            .dispatch(&app, &mut session, 18, 2, &spend, 7)
            .unwrap();
        assert_eq!(replay[0].body[0], 0);
        assert_eq!(app.db.assets(2).unwrap(), before);
        let paid = recent
            .dispatch(&app, &mut session, 18, 6, &spend, 8)
            .unwrap();
        assert_eq!(paid[0], ack(2, 2));
        assert_eq!(paid.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 14]);
        assert_eq!(u16at(&paid[1].body, 3).unwrap(), 363);
        assert_eq!(u32at(&paid[1].body, 5).unwrap(), 3033);
        assert_eq!(u32at(&paid[1].body, 9).unwrap(), 6);
        let saved = app.db.assets(2).unwrap();
        assert_eq!(saved.revision, before.revision);
        assert_eq!(
            saved.account_warehouse.revision,
            before.account_warehouse.revision + 1
        );
        assert_eq!(
            saved
                .items
                .iter()
                .find(|item| item.template == 3033)
                .unwrap()
                .quantity,
            6
        );
        let retry = recent
            .dispatch(&app, &mut session, 18, 6, &spend, 9)
            .unwrap();
        assert_eq!(retry.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 13, 14]);
        assert_eq!(retry[0].body[0], 0);
        assert_eq!(retry[2], paid[1]);
        assert_eq!(app.db.assets(2).unwrap(), saved);
        app.dispatch(&mut session, 42, &[], 10).unwrap();
        enter(&mut session, 5000, 5000, 11);
        recent
            .dispatch(&app, &mut session, 18, 6, &spend, 12)
            .unwrap();
        assert_eq!(app.db.assets(2).unwrap(), saved);

        app.dispatch(&mut session, 42, &[], 13).unwrap();
        enter(&mut session, 0, 990, 14);
        // 同一战斗中的普通丢弃和扣空仍发背包快照及共享余额。
        let mut empty = spend;
        empty[15] = 4;
        for (body, remaining) in [(request(1), 4), (empty, 0)] {
            let reply = app.dispatch(&mut session, 18, &body, 15).unwrap();
            assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 13, 14]);
            assert_eq!(u32at(&reply[2].body, 9).unwrap(), remaining);
        }
    }
}

#[test]
fn native_solo_crystal_deducts_private_stack_once() {
    use crate::SoloConfig;
    use game::inventory::Position;

    let base = std::env::temp_dir().join(format!("s9a5-private-crystal-{}", std::process::id()));
    let database = base.with_extension("sqlite");
    let items = base.with_extension("json");
    let dungeon = base.with_extension("dungeon.json");
    std::fs::write(&items, br#"[{"template":3037,"name":"Test crystal","client_material":3037,"max_stack":1000,"bag_page":"materials"}]"#).unwrap();
    std::fs::write(
        &dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":0,"template":993,"level":12,"boss":true}]}
    ]}"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&Config {
        database: database.clone(),
        items: Some(items.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        shared_materials: true,
        ..Config::default()
    })
    .unwrap();
    let shared = Position::shared_material(367).unwrap();
    let material = Position::bag(120).unwrap();
    let private = Position::bag(16).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(3037)?, 350, Value::Null)?;
            assets.transfer(&app.resources.items, shared, material, 300)?;
            // Reproduce the native capture's legacy placement at wire slot 25.
            assets
                .items
                .iter_mut()
                .find(|item| item.position == material)
                .unwrap()
                .position = private;
            Ok(())
        })
        .unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let request = b"\x0f\0\0\0\x10\0\x1a\x09\x08\x02\x10\x19\x18\xdd\x17\x20\x02\x20\0\x01";
    let mut recent = RecentRequests::default();
    assert!(
        recent
            .dispatch(&app, &mut session, 18, 1, request, 1)
            .is_err()
    );
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990_u32.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 1).unwrap();
    assert!(
        recent
            .dispatch(&app, &mut session, 18, 1, request, 1)
            .is_err()
    );
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let packets = recent
        .dispatch(&app, &mut session, 18, 1, request, 1)
        .unwrap();
    assert_eq!(packets.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 14]);
    assert_eq!(u16at(&packets[1].body, 3).unwrap(), 25);
    assert_eq!(u32at(&packets[1].body, 5).unwrap(), 3037);
    assert_eq!(u32at(&packets[1].body, 9).unwrap(), 298);
    assert_eq!(
        packets[0],
        wire::a(
            18,
            [1, 12, 0, 0, 0, 8, 0, 18, 6, 8, 25, 16, 2, 24, 2, 24, 0]
        )
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 18, 1, request, 2)
            .unwrap()[0]
            .body[0],
        0
    );
    let assets = app.db.assets(2).unwrap();
    let balance = |position| {
        assets
            .items
            .iter()
            .find(|item| item.position == position)
            .unwrap()
            .quantity
    };
    assert_eq!((balance(private), balance(shared)), (298, 50));
    // 同一次从私有格 25 和共享格 367 各扣两件，两个来源均有余量。
    let mut batch = 23_u32.to_le_bytes().to_vec();
    batch.extend(&request[6..17]);
    batch.extend([26, 10, 8, 2, 16, 239, 2, 24, 221, 23, 32, 2]);
    let reply = app.dispatch(&mut session, 18, &batch, 3).unwrap();
    assert_eq!(reply.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 13, 14]);
    assert_eq!(u32at(&reply[2].body, 9).unwrap(), 48);
    let paid = app.db.assets(2).unwrap();
    let quantity = |pos| paid.items.iter().find(|i| i.position == pos).unwrap().quantity;
    assert_eq!((quantity(private), quantity(shared)), (296, 48));
    drop(app);
    for path in [database, items, dungeon] {
        std::fs::remove_file(path).unwrap();
    }
}

#[test]
fn shared_materials_grant_store_and_deduct_across_characters() {
    let base = std::env::temp_dir().join(format!("s9a5-shared-material-{}", std::process::id()));
    let database = base.with_extension("sqlite");
    let items = base.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":3033,"name":"Workshop crystal","client_material":3033,"max_stack":10,"bag_page":"materials"},
        {"template":10100115,"name":"Workshop soul","client_material":10100115,"max_stack":10,"bag_page":"materials"}
    ]"#).unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        shared_materials: true,
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(3033)?, 12, Value::Null)?;
            assets.grant(app.resources.items.get(10100115)?, 3, Value::Null)
        })
        .unwrap();
    let (mut other, entered) = login(&app, 11, 2);
    let main = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let quantity = |slot| {
        main[5..]
            .chunks_exact(203)
            .find(|row| u16at(row, 0).unwrap() == slot)
            .map(|row| (u32at(row, 2).unwrap(), u32at(row, 6).unwrap()))
    };
    assert_eq!(quantity(363), Some((3033, 10)));
    assert_eq!(quantity(369), Some((10100115, 3)));
    assert_eq!(quantity(364), None);
    assert_eq!(quantity(121), None);

    let request = {
        let p = [16, 0, 26, 10, 8, 2, 16, 235, 2, 24, 217, 23, 32, 4, 32, 0];
        let mut request = (p.len() as u32).to_le_bytes().to_vec();
        request.extend(p);
        request
    };
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_material AFTER INSERT ON account_material_items
        BEGIN SELECT RAISE(ABORT,'material rollback'); END;",
    )
    .unwrap();
    let before = app.db.assets(3).unwrap();
    let mut recent = RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut other, 18, 1, &request, 1)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("material rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(3).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_material").unwrap();
    let reply = recent
        .dispatch(&app, &mut other, 18, 1, &request, 1)
        .unwrap();
    assert_eq!(u32at(&reply[2].body, 9).unwrap(), 6);
    assert_eq!(
        recent
            .dispatch(&app, &mut other, 18, 1, &request, 1)
            .unwrap()[0]
            .body[0],
        0
    );
    let mut movement = [0; 28];
    movement[1..3].copy_from_slice(&363u16.to_le_bytes());
    movement[3..7].copy_from_slice(&3033u32.to_le_bytes());
    movement[12..14].copy_from_slice(&121u16.to_le_bytes());
    movement[22..26].fill(255);
    let pulled = app.dispatch(&mut other, 19, &movement, 2).unwrap();
    assert_eq!(u32at(&pulled[1].body, 5).unwrap(), 3033);
    assert_eq!(u32at(&pulled[1].body, 9).unwrap(), 0);
    assert_eq!(u32at(&pulled[2].body, 9).unwrap(), 6);
    let private = |id: u16, app: &App| {
        app.db
            .assets(id)
            .unwrap()
            .items
            .into_iter()
            .find(|item| item.template == 3033 && item.position.container == Container::Bag)
            .unwrap()
            .quantity
    };
    assert_eq!(private(2, &app), 2);
    assert_eq!(private(3, &app), 6);
    let mut restore = [0; 28];
    restore[1..3].copy_from_slice(&363u16.to_le_bytes());
    restore[3..7].copy_from_slice(&3033u32.to_le_bytes());
    restore[7..11].copy_from_slice(&2u32.to_le_bytes());
    restore[12..14].copy_from_slice(&121u16.to_le_bytes());
    restore[14..18].copy_from_slice(&3033u32.to_le_bytes());
    restore[22..26].fill(255);
    let deposited = app.dispatch(&mut other, 19, &restore, 3).unwrap();
    assert_eq!(u32at(&deposited[1].body, 9).unwrap(), 2);
    assert_eq!(u32at(&deposited[2].body, 9).unwrap(), 4);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(private(3, &app), 4);
    assert_eq!(
        app.db
            .assets(2)
            .unwrap()
            .items
            .iter()
            .filter(|item| item.position.container == Container::SharedMaterial)
            .count(),
        2
    );
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn shared_material_bag_moves_and_retries_preserve_solo_run() -> anyhow::Result<()> {
    use crate::session::Scene;
    use game::inventory::{Assets, Position};

    let items = std::env::temp_dir().join(format!(
        "s9a5-shared-solo-move-{}.json",
        std::process::id()
    ));
    let dungeon = items.with_extension("dungeon.json");
    std::fs::write(&items, br#"[{"template":3033,"name":"Crystal","client_material":3033,"max_stack":10,"bag_page":"materials"}]"#)?;
    std::fs::write(
        &dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
        "monsters":[{"ordinal":1,"template":993,"level":12,"boss":true}]}]}"#,
    )?;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        solo_dungeon: Some(crate::SoloConfig::File(dungeon.clone())),
        shared_materials: true,
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    std::fs::remove_file(dungeon)?;
    let crystal = app.resources.items.get(3033)?;
    app.db.edit_assets(2, 0, |assets, _| assets.grant(crystal, 10, Value::Null))?;
    let shared = Position::shared_material(363)?;
    let private = Position::bag(120)?;
    let quantity = |assets: &Assets, position| {
        assets.items.iter()
            .find(|item| item.position == position)
            .map_or(0, |item| item.quantity)
    };
    let request = |from: u16, to: u16, count: u32, target: u32| {
        let mut body = [0; 28];
        body[1..3].copy_from_slice(&from.to_le_bytes());
        body[3..7].copy_from_slice(&3033u32.to_le_bytes());
        body[7..11].copy_from_slice(&count.to_le_bytes());
        body[12..14].copy_from_slice(&to.to_le_bytes());
        body[14..18].copy_from_slice(&target.to_le_bytes());
        body[22..26].fill(255);
        body
    };
    let (mut session, _) = login(&app, 11, 1);
    let (mut other, _) = login(&app, 11, 2);
    let mut recent = RecentRequests::default();
    app.dispatch(&mut session, 15, &[0; 4], 1)?;
    assert_eq!(session.scene, Scene::SoloSelection);
    let withdraw = request(363, 121, 3, 0);
    let moved = recent.dispatch(&app, &mut session, 19, 1, &withdraw, 2)?;
    assert_eq!(moved[0], wire::inventory::BagMove::parse(&withdraw)?.ack(3));
    assert_eq!((moved[1].id, moved[2].id), (14, 14));
    assert_eq!((u32at(&moved[1].body, 9)?, u32at(&moved[2].body, 9)?), (7, 3));
    assert_eq!(session.scene, Scene::SoloSelection);
    assert!(session.solo.is_none());
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 3)?;
    app.dispatch(&mut session, 37, &[], 3)?;
    let run = session.solo.clone();
    let before = app.db.assets(2)?;
    for invalid in [request(363, 121, 8, 3033), request(363, 9, 1, 0)] {
        assert!(recent.dispatch(&app, &mut session, 19, 2, &invalid, 4).is_err());
        assert_eq!(app.db.assets(2)?, before);
    }
    let deposit = request(121, 363, 2, 3033);
    let moved = recent.dispatch(&app, &mut session, 19, 2, &deposit, 4)?;
    assert_eq!(moved[0], wire::inventory::BagMove::parse(&deposit)?.ack(2));
    assert_eq!((u32at(&moved[1].body, 9)?, u32at(&moved[2].body, 9)?), (1, 9));
    assert_eq!(session.solo, run);
    assert_eq!(app.db.solo_run(2, 990)?, run);
    app.dispatch(&mut session, 40, &[], 5)?;
    let dead = session.solo.clone();
    assert!(dead.as_ref().is_some_and(|run| run.dead));
    app.dispatch(&mut other, 19, &request(363, 121, 2, 0), 5)?;
    let current = app.db.assets(2)?;
    let other_current = app.db.assets(3)?;
    assert_eq!((quantity(&current, shared), quantity(&current, private)), (7, 1));
    assert_eq!((quantity(&other_current, shared), quantity(&other_current, private)), (7, 2));
    let retry = recent.dispatch(&app, &mut session, 19, 1, &withdraw, 6)?;
    assert_eq!(retry[0], wire::rejected(19, &withdraw)[0]);
    assert_eq!((u32at(&retry[1].body, 9)?, u32at(&retry[2].body, 9)?), (7, 1));
    assert_eq!(app.db.assets(2)?, current);
    assert_eq!(app.db.assets(3)?, other_current);
    let mut warehouse = withdraw;
    warehouse[11] = 2;
    warehouse[12..14].fill(0);
    assert!(recent.dispatch(&app, &mut session, 19, 3, &warehouse, 6)?.is_empty());
    let mut account_warehouse = warehouse;
    account_warehouse[11] = 12;
    assert!(recent.dispatch(&app, &mut session, 19, 4, &account_warehouse, 6)?.is_empty());
    assert_eq!(app.db.assets(2)?, current);
    assert_eq!(session.solo, dead);
    assert_eq!(app.db.solo_run(2, 990)?, dead);
    app.dispatch(&mut session, 42, &[], 7)?;
    let stored = recent.dispatch(&app, &mut session, 19, 3, &warehouse, 8)?;
    assert_eq!(stored[0].body[0], 1);
    let saved = app.db.assets(2)?;
    assert_eq!(quantity(&saved, shared), 4);
    assert_eq!(quantity(&saved, Position::warehouse(0)?), 3);
    let (_, entered) = login(&app, 11, 1);
    assert!(entered.iter().any(|p| p.kind == 0 && p.id == 13 && p.body[0] == 0));
    assert_eq!(app.db.assets(2)?, saved);
    Ok(())
}

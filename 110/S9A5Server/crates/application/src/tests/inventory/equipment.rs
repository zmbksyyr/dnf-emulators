use super::*;
#[test]
fn equipped_fame_is_shared_by_roster_town_and_channel_handoff() {
    use crate::session::Session;
    use crate::{Config, tests::login};
    use wire::{character::CREATE, u16at, u32at};

    let database = std::env::temp_dir().join(format!("s9a5-fame-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":200,"name":"Trail blade","max_stack":1,"minimum_level":1,
         "equipment_slot":0,"fame":325,"enhancement_fame_rarity":4,"client_equipment":{"template":811200,"durability":45}},
        {"template":201,"name":"Trail ticket","max_stack":1,"client_material":811201,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":12}},
        {"template":202,"name":"Plate","max_stack":1,"minimum_level":100,"equipment_slot":2,
         "fame":400,"enhancement_fame_rarity":4,"socket_colors":[4,4],"client_equipment":{"template":811202,"durability":45}},
        {"template":203,"name":"Static book","max_stack":1,"client_material":811203,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":3}},
        {"template":204,"name":"Amplification ticket","max_stack":1,"client_material":811204,
         "bag_page":"consumables","amplification_ticket":{"target_level":12}},
        {"template":811205,"name":"Green emblem","max_stack":10,"client_material":811205,
         "bag_page":"emblems","socket_material":{"mask":4},"fame":46}
    ]"#)
        .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 0)
        .unwrap();
    let mut create = b"\0\x06\0\0\0Saddle".to_vec();
    create.extend([0, 0, 0, 0, 0, 255, 0, 0, 0]);
    let created = app.dispatch(&mut session, CREATE, &create, 0).unwrap();
    let slot = u16at(&created[0].body, 1).unwrap();
    let id = app.db.role_at_slot(slot).unwrap().id;
    request(
        &app,
        id,
        0,
        json!({"action":"grant","template":200,"quantity":1}),
    )
    .unwrap();
    request(
        &app,
        id,
        1,
        json!({"action":"grant","template":201,"quantity":1}),
    )
    .unwrap();
    let login_created = |app: &App, channel| {
        let mut session = Session::new(channel, if channel == 91 { 33104 } else { 33102 });
        app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 0)
            .unwrap();
        app.dispatch(&mut session, 4, &slot.to_le_bytes(), 0)
            .unwrap();
        let packets = app.dispatch(&mut session, 666, &[], 0).unwrap();
        (session, packets)
    };
    let (mut session, entered) = login_created(&app, 11);
    let check = |packets: &[wire::Packet], expected| {
        assert!(packets.contains(&wire::character::fame(id, expected)));
        for (mode, offset) in [(0, 151), (1, 26)] {
            let packet = packets
                .iter()
                .find(|p| p.kind == 0 && p.id == 2 && p.body[0] == mode)
                .unwrap();
            assert_eq!(u32at(&packet.body, offset).unwrap(), expected);
        }
    };
    check(&entered, 0);
    let mut wear = charm_move(9, 811200, 3, 12, 0);
    wear[7] = 1;
    check(&app.dispatch(&mut session, 19, &wear, 1).unwrap(), 325);
    let mut reinforce = [0; 21];
    reinforce[1] = 3;
    reinforce[2..4].copy_from_slice(&12u16.to_le_bytes());
    reinforce[4..8].copy_from_slice(&811200u32.to_le_bytes());
    reinforce[8..10].copy_from_slice(&65u16.to_le_bytes());
    reinforce[10..12].fill(255);
    reinforce[16..20].fill(255);
    check(&app.dispatch(&mut session, 80, &reinforce, 1).unwrap(), 326);
    let prepared = app.db.assets(id).unwrap();
    app.db
        .edit_assets(id, prepared.revision, |assets, _| {
            assets.grant(app.resources.items.get(202)?, 1, serde_json::Value::Null)?;
            assets.grant(app.resources.items.get(203)?, 1, serde_json::Value::Null)?;
            assets.grant(app.resources.items.get(204)?, 1, serde_json::Value::Null)?;
            Ok(())
        })
        .unwrap();
    let mut book = [0; 18];
    book[5..7].copy_from_slice(&9u16.to_le_bytes());
    book[7..11].copy_from_slice(&811202u32.to_le_bytes());
    book[11..13].copy_from_slice(&65u16.to_le_bytes());
    book[13..17].copy_from_slice(&811203u32.to_le_bytes());
    app.dispatch(&mut session, 205, &book, 1).unwrap();
    let mut amplify = reinforce;
    amplify[0] = 1;
    amplify[1] = 0;
    amplify[2..4].copy_from_slice(&9u16.to_le_bytes());
    amplify[4..8].copy_from_slice(&811202u32.to_le_bytes());
    amplify[8..10].copy_from_slice(&66u16.to_le_bytes());
    app.dispatch(&mut session, 80, &amplify, 1).unwrap();
    let prepared = app.db.assets(id).unwrap();
    app.db
        .edit_assets(id, prepared.revision, |assets, _| {
            let item = assets
                .items
                .iter_mut()
                .find(|item| item.template == 202)
                .unwrap();
            item.position = game::inventory::Position::worn(2)?;
            item.metadata["sockets"] = json!([811205, -1]);
            Ok(())
        })
        .unwrap();
    let (mut session, entered) = login_created(&app, 11);
    check(&entered, 930);
    let roster = app.dispatch(&mut session, 8, &[], 1).unwrap();
    let mut at = 15;
    let mut read = None;
    for _ in 0..u16at(&roster[0].body, 13).unwrap() {
        let detail = at + 6 + u32at(&roster[0].body, at + 2).unwrap() as usize;
        if u16at(&roster[0].body, at).unwrap() == slot {
            read = Some(u32at(&roster[0].body, detail + 86).unwrap());
        }
        at = detail + 99;
    }
    assert_eq!(read, Some(930));
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (_, transferred) = login_created(&app, 91);
    check(&transferred, 930);
    let (mut session, _) = login_created(&app, 11);
    wear[3..7].fill(0);
    wear[14..18].copy_from_slice(&811200u32.to_le_bytes());
    check(&app.dispatch(&mut session, 19, &wear, 2).unwrap(), 604);
    let (_, legacy) = login(&app, 91, 1);
    assert!(legacy.contains(&wire::character::fame(2, app.resources.catalog.fame)));
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn charm_shortcut_move_is_atomic_and_reads_back_through_main_inventory() {
    use game::inventory::Position;

    let database = std::env::temp_dir().join(format!("s9a5-charm-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
            {"template":101,"name":"Charm A","max_stack":1,"charm":true,
             "client_equipment":{"template":400360003,"durability":100}},
            {"template":102,"name":"Charm B","max_stack":1,"charm":true,
             "client_equipment":{"template":400360004,"durability":50}},
            {"template":103,"name":"Material","max_stack":20,"client_material":810103}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, template) in [101, 102, 103].into_iter().enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let before = app.db.assets(2).unwrap();
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "ALTER TABLE character_items DROP COLUMN trade_lock_until;
         ALTER TABLE character_items DROP COLUMN durability;
         ALTER TABLE character_items DROP COLUMN sort_locked;",
    )
    .unwrap();
    let ddl: String = sql
        .query_row(
            "SELECT sql FROM sqlite_master WHERE name='character_items'",
            [],
            |row| row.get(0),
        )
        .unwrap();
    let v17 = ddl
        .replace(
            "(container = 0 AND slot < 232)",
            "(container = 0 AND slot < 64)",
        )
        .replace(
            " OR\n        (container = 10 AND slot < 6 AND quantity = 1)",
            "",
        );
    assert_ne!(v17, ddl);
    sql.execute_batch(&format!(
        "ALTER TABLE character_items RENAME TO items_v18;
         {v17};
         INSERT INTO character_items SELECT * FROM items_v18;
         DROP TABLE items_v18;
         ALTER TABLE character_assets DROP COLUMN warehouse_capacity;
         ALTER TABLE character_assets DROP COLUMN item_cooldowns;
         ALTER TABLE character_assets DROP COLUMN revival_coins;
         DROP TABLE account_warehouse_items; DROP TABLE account_warehouse; DROP TABLE solo_runs;
         PRAGMA user_version=17;"
    ))
    .unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), before);
    assert_eq!(
        sql.query_row("PRAGMA user_version", [], |row| row.get::<_, u8>(0))
            .unwrap(),
        35
    );
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    for invalid in [
        charm_move(11, 810103, 0, 3, 0),
        charm_move(9, 400360003, 2, 0, 0),
        charm_move(9, 400360003, 3, 12, 0),
    ] {
        assert!(app.dispatch(&mut session, 19, &invalid, 0).is_err());
    }
    sql.execute_batch(
        "CREATE TRIGGER fail_shortcut AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'shortcut rollback'); END;",
    )
    .unwrap();
    let request = charm_move(9, 400360003, 0, 3, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap_err();
    assert!(error.to_string().contains("shortcut rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_shortcut;").unwrap();
    let sent = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap();
    assert_eq!(sent[0].body[0], 1);
    assert_eq!(sent.len(), 2);
    let update = &sent[1];
    assert_eq!(update.id, 14);
    assert_eq!(&update.body[..3], &[0, 2, 0]);
    assert_eq!(wire::u16at(&update.body, 3).unwrap(), 9);
    assert_eq!(wire::u32at(&update.body, 5).unwrap(), u32::MAX);
    assert_eq!(wire::u16at(&update.body, 206).unwrap(), 3);
    assert_eq!(wire::u32at(&update.body, 208).unwrap(), 400360003);
    assert_eq!(wire::u16at(&update.body, 217).unwrap(), 100);
    let replay = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap();
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1], *update);

    for movement in [
        charm_move(10, 400360004, 0, 3, 400360003),
        charm_move(8, 0, 0, 3, 400360004),
    ] {
        app.dispatch(&mut session, 19, &movement, 0).unwrap();
    }
    let saved = app.db.assets(2).unwrap();
    let original = before
        .items
        .iter()
        .find(|item| item.template == 102)
        .unwrap();
    let relocated = saved
        .items
        .iter()
        .find(|item| item.id == original.id)
        .unwrap();
    assert_eq!(relocated.position, Position::shortcut(5).unwrap());
    assert_eq!(saved.next_item_id, before.next_item_id);
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, town) = crate::tests::login(&app, 11, 1);
    let main = town.iter().find(|p| p.id == 13 && p.body[0] == 0).unwrap();
    let shortcut = main.body[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == 8)
        .unwrap();
    assert_eq!(wire::u32at(shortcut, 2).unwrap(), 400360004);
    assert_eq!(wire::u16at(shortcut, 11).unwrap(), 50);
    app.dispatch(&mut session, 19, &charm_move(8, 400360004, 0, 64, 0), 0)
        .unwrap();
    let after = app.db.assets(2).unwrap();
    assert_eq!(
        after
            .items
            .iter()
            .find(|item| item.id == original.id)
            .unwrap()
            .position,
        Position::bag(55).unwrap()
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

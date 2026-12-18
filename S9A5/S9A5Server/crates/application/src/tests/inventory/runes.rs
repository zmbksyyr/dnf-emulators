use super::*;
#[test]
fn talismans_use_three_worn_slots_with_atomic_exchange_and_reopen() {
    let base = std::env::temp_dir().join(format!("s9a5-talismans-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
        {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400000}},
        {"template":562,"name":"Talisman B","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400002}},
        {"template":563,"name":"Talisman C","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400003}}
    ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, id) in (561..=563).enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":id,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, initial) = crate::tests::login(&app, 11, 1);
    let inv = initial
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 46)
        .unwrap();
    assert_eq!(inv.body.len(), 3 + 3 * 203);
    assert_eq!(&inv.body[..3], &[46, 3, 0]);
    assert_eq!(wire::u32at(&inv.body, 9).unwrap(), 0);
    assert_eq!(&inv.body[3 + 0x72..3 + 0x75], &[1, 2, 3]);
    let mut move_item = [0; 28];
    move_item[0] = 46;
    move_item[7] = 1;
    move_item[11] = 3;
    move_item[22..26].fill(255);
    for (i, template) in [100400000u32, 100400002, 100400003].into_iter().enumerate() {
        move_item[1] = i as u8;
        move_item[3..7].copy_from_slice(&template.to_le_bytes());
        move_item[12] = 34 + i as u8;
        let packets = app.dispatch(&mut session, 19, &move_item, 0).unwrap();
        assert_eq!(packets[0].body[0], 1);
        assert_eq!(&packets[1].body[..3], &[46, 1, 0]);
        assert_eq!(wire::u32at(&packets[1].body, 5).unwrap(), u32::MAX);
        assert_eq!(wire::u32at(&packets[2].body, 5).unwrap(), template);
        let actor = &packets
            .iter()
            .find(|p| p.id == 2 && p.body[0] == 1)
            .unwrap()
            .body;
        let start = 347 + (i + 1) * 131;
        assert_eq!(actor[start], move_item[12]);
        assert_eq!(wire::u32at(actor, start + 5).unwrap(), 0);
        assert_eq!(&actor[start + 72..start + 77], &[1, 2, 3, 0, 0]);
    }
    let saved = app.db.assets(2).unwrap();
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.iter().any(|p| p.id == 13 && p.body == [46, 0, 0]));
    assert_eq!(
        entered
            .iter()
            .find(|p| p.id == 2 && p.body[0] == 1)
            .unwrap()
            .body[346],
        4
    );

    // Native unequip may put the empty receiving slot first and retain quantity one.
    move_item[3..7].fill(0);
    move_item[14..18].copy_from_slice(&100400003u32.to_le_bytes());
    let before = app.db.assets(2).unwrap();
    let control = rusqlite::Connection::open(&database).unwrap();
    control.execute_batch("CREATE TRIGGER block_talisman BEFORE UPDATE ON character_assets BEGIN SELECT RAISE(FAIL, 'blocked'); END;").unwrap();
    assert!(app.dispatch(&mut session, 19, &move_item, 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), before);
    control
        .execute_batch("DROP TRIGGER block_talisman;")
        .unwrap();
    let packets = app.dispatch(&mut session, 19, &move_item, 0).unwrap();
    assert_eq!(&packets[0].body[..4], &[1, 46, 2, 0]);
    assert_eq!(wire::u32at(&packets[2].body, 5).unwrap(), u32::MAX);
    let after = app.db.assets(2).unwrap();
    let retry = app
        .restore_inventory_retry(&session, 19, &move_item, 0)
        .unwrap();
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(&retry[1..], &packets[1..]);
    assert_eq!(app.db.assets(2).unwrap(), after);
    assert_eq!(
        after
            .items
            .iter()
            .find(|item| item.template == 563)
            .unwrap()
            .position,
        game::inventory::Position::talisman(2).unwrap()
    );
    drop(control);
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn rune_mount_replay_cold_read_and_return_on_talisman_exchange() {
    let base = std::env::temp_dir().join(format!("s9a5-runes-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(&items, br#"[
        {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,"client_equipment":{"template":100400000}},
        {"template":562,"name":"Replacement","max_stack":1,"equipment_slot":34,"client_equipment":{"template":100400002}},
        {"template":571,"name":"Rune","max_stack":1,"rune_color":3,"client_material":10355244},
        {"template":572,"name":"Other Rune","max_stack":1,"rune_color":1,"client_material":10355242}
    ]"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let grant = |app: &App, template, quantity| {
        let revision = app.db.assets(2).unwrap().revision;
        request(
            app,
            2,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    };
    for template in [561, 562, 571] {
        grant(&app, template, 1);
    }
    let rune_id = app
        .db
        .assets(2)
        .unwrap()
        .items
        .iter()
        .find(|item| item.template == 571)
        .unwrap()
        .id;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut talisman = [0; 28];
    talisman[0] = 46;
    talisman[3..7].copy_from_slice(&100400000u32.to_le_bytes());
    talisman[7] = 1;
    talisman[11] = 3;
    talisman[12] = 36;
    talisman[22..26].fill(255);
    app.dispatch(&mut session, 19, &talisman, 0).unwrap();
    let mut mount = [0; 8];
    mount[..2].copy_from_slice(&327u16.to_le_bytes());
    mount[2..4].copy_from_slice(&80u16.to_le_bytes());
    mount[4..].copy_from_slice(&10355244u32.to_le_bytes());
    assert!(
        app.dispatch(&mut session, wire::runes::MOUNT, &mount, 0)
            .is_err()
    );
    mount[..2].copy_from_slice(&328u16.to_le_bytes());
    let mut recent = crate::replay::RecentRequests::default();
    let packets = recent
        .dispatch(&app, &mut session, wire::runes::MOUNT, 25, &mount, 0)
        .unwrap();
    let list = &packets[0].body;
    assert_eq!(&list[..3], &[46, 2, 0]);
    assert_eq!(wire::u16at(list, 206).unwrap(), 328);
    let actor = &packets[2].body;
    let rune_vector = 347 + 2 * 131 + 4;
    assert_eq!(actor[rune_vector], 9);
    assert!(
        actor[rune_vector + 1..rune_vector + 33]
            .iter()
            .all(|&value| value == 0)
    );
    assert_eq!(wire::u32at(actor, rune_vector + 33).unwrap(), 10355244);
    assert_eq!(packets[3].id, 2265);
    assert_eq!(packets[4].id, wire::runes::MOUNT);
    assert_eq!(&packets[4].body[..3], &[1, 72, 1]);
    let mounted = app.db.assets(2).unwrap();
    assert_eq!(
        mounted
            .items
            .iter()
            .find(|item| item.id == rune_id)
            .unwrap()
            .position,
        game::inventory::Position::mounted_rune(8).unwrap()
    );
    let retry = recent
        .dispatch(&app, &mut session, wire::runes::MOUNT, 25, &mount, 0)
        .unwrap();
    assert_eq!(retry[0].body, [0, 0, 0]);
    assert_eq!(&retry[1..], &packets[..4]);
    assert_eq!(app.db.assets(2).unwrap(), mounted);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(app.db.assets(2).unwrap(), mounted);
    assert!(entered.contains(&packets[0]) && entered.contains(&packets[2]));
    let remove = app
        .dispatch(&mut session, wire::runes::REMOVE, &mount[..2], 0)
        .unwrap();
    assert_eq!(remove.last().unwrap().body, [1, 72, 1]);
    app.dispatch(&mut session, wire::runes::MOUNT, &mount, 0)
        .unwrap();

    grant(&app, 572, 240);
    let full = app.db.assets(2).unwrap();
    talisman[1] = 1;
    talisman[3..7].copy_from_slice(&100400002u32.to_le_bytes());
    talisman[14..18].copy_from_slice(&100400000u32.to_le_bytes());
    assert!(app.dispatch(&mut session, 19, &talisman, 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), full);
    app.db
        .edit_assets(2, full.revision, |assets, _| {
            let index = assets
                .items
                .iter()
                .position(|item| item.template == 572)
                .unwrap();
            assets.take(index, 1)
        })
        .unwrap();
    let swapped = app.dispatch(&mut session, 19, &talisman, 0).unwrap();
    assert_eq!(swapped[0].body[0], 1);
    let final_assets = app.db.assets(2).unwrap();
    assert_eq!(
        final_assets
            .items
            .iter()
            .find(|item| item.id == rune_id)
            .unwrap()
            .position,
        game::inventory::Position::rune(0).unwrap()
    );
    assert!(final_assets.items.iter().any(|item| item.template == 562
        && item.position == game::inventory::Position::worn(34).unwrap()));
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

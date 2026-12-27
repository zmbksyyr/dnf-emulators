use super::*;
#[test]
fn solo_backtracking_restores_uncollected_drops_after_reopen() {
    use game::inventory::BAG_MATERIAL_SLOTS;
    let database =
        std::env::temp_dir().join(format!("s9a5-room-drops-{}.sqlite", std::process::id()));
    let dungeon = database.with_extension("json");
    let items = database.with_extension("items.json");
    std::fs::write(
        &items,
        br#"[{"template":3,"name":"Clay tokens","max_stack":20,"client_material":811003,"bag_page":"materials"}]"#,
    )
    .unwrap();
    std::fs::write(
        &dungeon,
        br#"{
        "id":996,"town":39,"area":0,"allow_backtracking":true,
        "rooms":[{"cell":[0,0],"map":6101,"monsters":[
            {"ordinal":1,"template":7301,"level":1,"drops":[{"template":3,"quantity":2}]},
            {"ordinal":2,"template":7303,"level":1,"nonblocking":true}]},
            {"cell":[1,0],"map":6102},{"cell":[2,0],"map":6103,"monsters":[
                {"ordinal":1,"template":7304,"level":1,"boss":true,"nonblocking":true},
                {"ordinal":2,"template":7302,"level":1,"boss":true}]}]
    }"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&996u32.to_le_bytes());
    let enter = |app: &App| {
        let (mut session, _) = login(app, 11, 1);
        app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
        let packets = app.dispatch(&mut session, 16, &entry, 1).unwrap();
        app.dispatch(&mut session, 37, &[], 1).unwrap();
        (session, packets)
    };
    let mut right = [0; 11];
    right[0] = 1;
    let left = [0; 11];
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = enter(&app);
    let map = &entered.iter().find(|p| p.id == 29).unwrap().body;
    assert_eq!(map[36], 2);
    assert_eq!((map[58], map[80]), (0, 1));
    let actor_key = session.solo.as_ref().unwrap().keys()[1];
    let mut invalid_death = u32::from(actor_key).to_le_bytes().to_vec();
    invalid_death.extend(2u16.to_le_bytes());
    assert!(app.dispatch(&mut session, 39, &invalid_death, 2).is_err());
    assert!(app.dispatch(&mut session, 45, &right, 2).is_err());
    let key = session.solo.as_ref().unwrap().keys()[0];
    let mut death = u32::from(key).to_le_bytes().to_vec();
    death.extend(2u16.to_le_bytes());
    let packets = app.dispatch(&mut session, 39, &death, 2).unwrap();
    let mut pickup = [0; 20];
    pickup[..4].copy_from_slice(&packets[1].body[4..8]);
    app.dispatch(&mut session, 45, &right, 2).unwrap();
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, _) = enter(&app);
    assert!(app.dispatch(&mut session, 43, &pickup, 2).is_err());
    app.dispatch(&mut session, 45, &left, 2).unwrap();
    let replay = app.dispatch(&mut session, 37, &[], 2).unwrap();
    assert!(replay.contains(&packets[1]));
    assert!(
        !replay
            .iter()
            .any(|p| p.id == 38 && u16at(&p.body, 0).unwrap() == actor_key)
    );
    let material = app.resources.items.get(3).unwrap();
    let capacity = BAG_MATERIAL_SLOTS.len() as u32 * material.max_stack;
    app.db
        .edit_assets(2, app.db.assets(2).unwrap().revision, |assets, _| {
            assets.grant(material, capacity, serde_json::Value::Null)
        })
        .unwrap();
    let full = app.db.assets(2).unwrap();
    let checkpoint = session.solo.clone();
    let error = app.dispatch(&mut session, 43, &pickup, 2).unwrap_err();
    assert!(format!("{error:#}").contains("背包空间不足"));
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.solo_run(2, 996).unwrap(), checkpoint);
    assert_eq!(app.db.assets(2).unwrap(), full);
    app.db
        .edit_assets(2, full.revision, |assets, _| {
            assets.items.retain(|item| {
                item.template != 3 || item.position.slot != BAG_MATERIAL_SLOTS.start
            });
            Ok(())
        })
        .unwrap();
    let assets = app.db.assets(2).unwrap();
    let count = |assets: &game::inventory::Assets| {
        wire::inventory::visible_bag_quantity(assets, &app.resources.items, 3)
    };
    app.dispatch(&mut session, 43, &pickup, 2).unwrap();
    assert!(app.dispatch(&mut session, 43, &pickup, 2).is_err());
    assert_eq!(count(&app.db.assets(2).unwrap()), count(&assets) + 2);
    app.dispatch(&mut session, 45, &right, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 2).unwrap();
    app.dispatch(&mut session, 45, &left, 2).unwrap();
    let restored = app.dispatch(&mut session, 37, &[], 2).unwrap();
    assert!(restored.contains(&n(38, [key as u8, (key >> 8) as u8, 0, 0, 0, 0, 255, 0, 0])));
    assert!(app.dispatch(&mut session, 43, &pickup, 2).is_err());
    app.dispatch(&mut session, 45, &right, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 2).unwrap();
    let mut terminal = right;
    terminal[0] = 2;
    app.dispatch(&mut session, 45, &terminal, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 2).unwrap();
    let boss = session.solo.as_ref().unwrap().keys()[1];
    let mut report = u32::from(boss).to_le_bytes().to_vec();
    report.extend(2u16.to_le_bytes());
    let [lo, hi] = boss.to_le_bytes();
    let cleared = app.dispatch(&mut session, 39, &report, 2).unwrap();
    assert!(cleared.contains(&n(115, [1, 1, lo, hi])));
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(dungeon).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn solo_difficulty_is_advertised_and_survives_reopen() {
    let database =
        std::env::temp_dir().join(format!("s9a5-difficulty-{}.sqlite", std::process::id()));
    let dungeon = database.with_extension("json");
    std::fs::write(
        &dungeon,
        br#"{
        "id":992,"town":39,"area":0,"difficulty_level_bonus":[2,6],
        "rooms":[{"cell":[0,0],"map":1101,"monsters":[
            {"ordinal":1,"template":7301,"level":8,"boss":true}
        ]}]
    }"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, town) = login(&app, 11, 1);
    let permission = &town.iter().find(|p| p.id == 5).unwrap().body;
    assert_eq!((u32at(permission, 7).unwrap(), permission[11]), (992, 2));
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&992u32.to_le_bytes());
    entry[4] = 3;
    assert!(app.dispatch(&mut session, 16, &entry, 1).is_err());
    assert!(app.db.solo_run(2, 992).unwrap().is_none());
    entry[4] = 2;
    let entered = app.dispatch(&mut session, 16, &entry, 2).unwrap();
    assert_eq!((entered[1].body[4], entered[1].body[30]), (2, 2));
    assert_eq!(entered[2].body[49], 14);
    let checkpoint = app.db.solo_run(2, 992).unwrap().unwrap();
    assert_eq!(checkpoint.difficulty, 2);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let mut moved = [0; 13];
    moved[0] = 38;
    let outside = app.dispatch(&mut session, 36, &moved, 3).unwrap();
    assert!(
        outside
            .iter()
            .any(|packet| packet.id == 5 && packet.body[0] == 1)
    );
    moved[0] = 39;
    let came_back = app.dispatch(&mut session, 36, &moved, 3).unwrap();
    assert!(
        came_back
            .iter()
            .any(|packet| packet.id == 5 && packet.body[0] == 2)
    );
    app.dispatch(&mut session, 15, &[0; 4], 3).unwrap();
    entry[4] = 0;
    assert!(app.dispatch(&mut session, 16, &entry, 3).is_err());
    assert_eq!(app.db.solo_run(2, 992).unwrap(), Some(checkpoint));
    entry[4] = 2;
    assert_eq!(app.dispatch(&mut session, 16, &entry, 4).unwrap(), entered);
    let returned = app.dispatch(&mut session, 42, &[], 5).unwrap();
    assert!(
        returned
            .iter()
            .any(|packet| packet.id == 5 && packet.body[0] == 2)
    );
    assert!(app.db.solo_run(2, 992).unwrap().is_none());
    app.dispatch(&mut session, 15, &[0; 4], 6).unwrap();
    entry[4] = 1;
    let entered = app.dispatch(&mut session, 16, &entry, 7).unwrap();
    assert_eq!((entered[1].body[4], entered[2].body[49]), (1, 10));
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(dungeon).unwrap();
}

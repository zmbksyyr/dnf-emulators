use super::*;

#[test]
fn solo_retry_only_reopens_the_confirmed_route_once() {
    let dungeon = std::env::temp_dir().join(format!("s9a5-retry-{}.json", std::process::id()));
    let alternate = dungeon.with_extension("alternate.json");
    std::fs::write(
        &dungeon,
        br#"{"id":997,"town":39,"area":0,"maze":1,"difficulty_level_bonus":[2,6],
        "rooms":[{"cell":[0,0],"map":1101,"monsters":[
            {"ordinal":1,"template":7301,"level":8,"boss":true}]}]}"#,
    )
    .unwrap();
    std::fs::write(
        &alternate,
        br#"{"id":997,"town":39,"area":0,"maze":0,"minimum_level":111,"difficulty_level_bonus":[2,6,8],
        "rooms":[{"cell":[0,0],"map":1102,"monsters":[
            {"ordinal":1,"template":7302,"level":8,"boss":true}]}]}"#,
    )
    .unwrap();
    let database = dungeon.with_extension("sqlite");
    let mut app = App::fixture_from_config(&Config {
        database: database.clone(),
        solo_dungeon: Some(SoloConfig::Routes(vec![
            SoloConfig::File(alternate.clone()),
            SoloConfig::File(dungeon.clone()),
        ])),
        ..Config::default()
    })
    .unwrap();
    std::fs::remove_file(alternate).unwrap();
    std::fs::remove_file(dungeon).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let id = 997u32.to_le_bytes();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&id);
    entry[4] = 2;
    assert!(app.dispatch(&mut session, 15, &id, 1).is_err());
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    app.dispatch(&mut session, 16, &entry, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 3).unwrap();
    let run = session.solo.as_ref().unwrap();
    assert_eq!(run.maze(), Some(1));
    let first = run.id;
    let mut death = u32::from(run.keys()[0]).to_le_bytes().to_vec();
    death.extend(2u16.to_le_bytes());
    app.dispatch(&mut session, 39, &death, 4).unwrap();
    assert!(app.dispatch(&mut session, 72, &[1, 0, 1], 5).is_err());
    app.dispatch(&mut session, 46, &[], 6).unwrap();
    let (preview, facts) =
        crate::diagnostics::observe(|| app.dispatch(&mut session, 72, &[2, 0, 1], 7));
    assert_eq!(preview.unwrap(), [a(72, [1, 2, 0])]);
    assert_eq!(facts.operation, Some("echo_reply"));
    assert_eq!(facts.commits, 0);
    assert_eq!(session.scene, Scene::Solo);
    for option in [1, 2] {
        let mut control = session.clone();
        let (exit, facts) =
            crate::diagnostics::observe(|| app.dispatch(&mut control, 72, &[1, option, 1], 8));
        exit.unwrap();
        assert_ne!(facts.operation, Some("echo_reply"));
        assert_eq!(control.scene, Scene::Town);
        assert!(app.dispatch(&mut control, 15, &id, 9).is_err());
        if option == 1 {
            app.dispatch(&mut control, 15, &[0; 4], 9).unwrap();
            assert_eq!(control.scene, Scene::SoloSelection);
        }
        assert!(app.db.solo_run(2, 997).unwrap().is_none());
        app.db
            .checkpoint_solo(2, None, session.solo.as_ref())
            .unwrap();
    }
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_exit BEFORE DELETE ON solo_runs
        BEGIN SELECT RAISE(ABORT,'exit rollback'); END;",
    )
    .unwrap();
    assert!(app.dispatch(&mut session, 72, &[1, 0, 1], 8).is_err());
    assert_eq!(session.solo, app.db.solo_run(2, 997).unwrap());
    assert!(session.solo_retry.is_none());
    sql.execute_batch("DROP TRIGGER fail_exit").unwrap();
    app.dispatch(&mut session, 72, &[1, 0, 1], 8).unwrap();
    assert_eq!(session.scene, Scene::Town);
    assert!(app.db.solo_run(2, 997).unwrap().is_none());
    assert!(
        app.dispatch(&mut session, 72, &[1, 0, 1], 8)
            .unwrap()
            .is_empty()
    );
    let mut moved = session.clone();
    for town in [38, 39] {
        let mut position = [0; 13];
        position[0] = town;
        app.dispatch(&mut moved, 36, &position, 9).unwrap();
    }
    assert!(app.dispatch(&mut moved, 15, &id, 10).is_err());
    let mut reselected = session.clone();
    app.dispatch(&mut reselected, 15, &[0; 4], 10).unwrap();
    app.dispatch(&mut reselected, 42, &[], 10).unwrap();
    assert!(app.dispatch(&mut reselected, 15, &id, 10).is_err());
    let mut left = session.clone();
    app.dispatch(&mut left, 7, &[], 10).unwrap();
    assert!(left.solo_retry.is_none());
    assert!(
        app.dispatch(&mut session, 15, &996u32.to_le_bytes(), 11)
            .is_err()
    );

    // 同编号的另一条路线也已开放，重试仍只发布原迷宫的最高难度。
    app.resources.solo_dungeons.get_mut(&997).unwrap()[0].minimum_level = 1;
    let reopened = app.dispatch(&mut session, 15, &id, 20).unwrap();
    assert_eq!(session.solo_choices(), &[997]);
    assert_eq!(reopened[1].body[11], 2);
    app.resources.solo_dungeons.get_mut(&997).unwrap()[1].minimum_level = 111;
    assert!(app.dispatch(&mut session, 16, &entry, 21).is_err());
    assert_eq!(session.scene, Scene::SoloSelection);
    assert_eq!(session.solo_retry.unwrap().maze, 1);
    assert!(app.db.solo_run(2, 997).unwrap().is_none());
    app.resources.solo_dungeons.get_mut(&997).unwrap()[1].minimum_level = 1;
    entry[4] = 1;
    assert!(app.dispatch(&mut session, 16, &entry, 21).is_err());
    assert!(app.db.solo_run(2, 997).unwrap().is_none());
    entry[4] = 2;
    let mut pending = session.clone();
    sql.execute_batch(
        "CREATE TRIGGER fail_retry BEFORE INSERT ON solo_runs
        BEGIN SELECT RAISE(ABORT,'retry rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 16, &entry, 22).unwrap_err();
    assert!(format!("{error:#}").contains("retry rollback"));
    assert_eq!(session.scene, Scene::SoloSelection);
    assert!(app.db.solo_run(2, 997).unwrap().is_none());
    sql.execute_batch("DROP TRIGGER fail_retry").unwrap();
    let entered = app.dispatch(&mut session, 16, &entry, 22).unwrap();
    assert_eq!(entered[1].body[7], 1);
    assert_eq!(u32at(&entered[2].body, 32).unwrap(), 1101);
    assert!(session.solo_retry.is_none());
    assert!(
        app.dispatch(&mut session, 16, &entry, 22)
            .unwrap()
            .is_empty()
    );
    app.dispatch(&mut session, 37, &[], 23).unwrap();
    let retry = session.solo.as_ref().unwrap();
    assert_ne!(retry.id, first);
    assert_eq!((retry.maze(), retry.difficulty), (Some(1), 2));
    assert!(retry.loaded && !retry.settled && retry.cleared.is_none());
    assert!(app.dispatch(&mut pending, 16, &entry, 23).is_err());
    app.dispatch(&mut pending, 42, &[], 23).unwrap();
    assert_eq!(app.db.solo_run(2, 997).unwrap().as_ref(), Some(retry));
    app.dispatch(&mut session, 42, &[], 24).unwrap();
    assert!(app.dispatch(&mut session, 15, &id, 25).is_err());
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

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
    let mut recent = crate::replay::RecentRequests::default();
    assert!(recent.dispatch(&app, &mut session, 132, 2, &[], 0).unwrap().is_empty());
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let loc = session.loc;
    assert!(app.dispatch(&mut session, 132, &[1], 1).is_err());
    assert_eq!(session.scene, Scene::SoloSelection);
    let cancel = recent.dispatch(&app, &mut session, 132, 2, &[], 1).unwrap();
    assert_eq!(cancel[0], a(132, [1]));
    assert_eq!(
        cancel[1..].iter().map(|p| p.id).collect::<Vec<_>>(),
        [3, 23, 24, 19, 5]
    );
    assert_eq!(&cancel[5].body, permission);
    assert_eq!((session.scene, session.loc), (Scene::Town, loc));
    assert!(session.solo_choices.is_empty());
    assert!(app.db.solo_run(2, 992).unwrap().is_none());
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    assert_eq!(
        recent.dispatch(&app, &mut session, 132, 2, &[], 1).unwrap(),
        [a(132, [1])]
    );
    assert_eq!(session.scene, Scene::SoloSelection);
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
    assert!(app.dispatch(&mut session, 132, &[], 2).unwrap().is_empty());
    assert_eq!(session.scene, Scene::Solo);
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
    app.dispatch(&mut session, 132, &[], 3).unwrap();
    assert_eq!(app.db.solo_run(2, 992).unwrap().as_ref(), Some(&checkpoint));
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

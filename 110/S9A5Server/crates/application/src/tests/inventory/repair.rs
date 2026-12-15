use super::*;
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
    assert_eq!(repaired, [wire::a(23, [1, 18, 0, 0, 0, 0, 255, 255, 0, 0])]);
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
    session.scene = Scene::Island;
    session.island.stage = game::legions::Stage::Fighting;
    app.dispatch(&mut session, 48, &[14], 0).unwrap();
    session.scene = Scene::Town;
    let mut take_off = charm_move(14, 10000, 0, 9, 0);
    take_off[0] = 3;
    app.dispatch(&mut session, 19, &take_off, 0).unwrap();
    let single = app
        .dispatch(&mut session, 23, &[0, 9, 0, 255, 255, 0, 0, 0], 0)
        .unwrap();
    assert_eq!(single, [wire::a(23, [1, 12, 0, 0, 0, 0, 9, 0, 0, 0])]);
    let mut expected = saved.items.clone();
    expected
        .iter_mut()
        .find(|item| item.template == 121)
        .unwrap()
        .position = game::inventory::Position::bag(0).unwrap();
    expected.sort_by_key(|item| item.position);
    assert_eq!(app.db.assets(2).unwrap().items, expected);
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

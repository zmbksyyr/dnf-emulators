use super::*;
#[test]
fn ordinary_discard_commits_the_requested_quantity_and_deduplicates_replay() {
    let database = std::env::temp_dir().join(format!("s9a5-discard-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
          {"template":11,"name":"Material","max_stack":20,"client_material":5001},
          {"template":12,"name":"Protected","max_stack":20,"client_material":5002,"discard_blocked":true}
        ]"#,
    ).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":11,"quantity":25}),
    )
    .unwrap();
    request(
        &app,
        2,
        1,
        json!({"action":"grant","template":12,"quantity":1}),
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let make_body = |other_slot, other_template, other_quantity| {
        let payload = [
            16,
            0,
            26,
            9,
            8,
            1,
            16,
            9,
            24,
            137,
            39,
            32,
            3,
            26,
            9,
            8,
            0,
            16,
            other_slot,
            24,
            other_template,
            39,
            32,
            other_quantity,
            32,
            0,
        ];
        let mut body = (payload.len() as u32).to_le_bytes().to_vec();
        body.extend(payload);
        body.push(0);
        body
    };
    let before = app.db.assets(2).unwrap();
    for invalid in [
        make_body(11, 138, 1),
        make_body(10, 137, 6),
        make_body(9, 137, 1),
    ] {
        assert!(app.dispatch(&mut session, 18, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2).unwrap(), before);
    }
    let valid = make_body(10, 137, 5);
    let mut recent = crate::replay::RecentRequests::default();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_discard AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT, 'discard rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, 18, 23, &valid, 0)
        .unwrap_err();
    assert!(error.to_string().contains("discard rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_discard;").unwrap();
    let replies = recent
        .dispatch(&app, &mut session, 18, 23, &valid, 0)
        .unwrap();
    assert_eq!(
        replies[0],
        wire::a(
            18,
            [
                1, 20, 0, 0, 0, 8, 0, 18, 6, 8, 9, 16, 3, 24, 1, 18, 6, 8, 10, 16, 5, 24, 0, 24, 0,
            ]
        )
    );
    assert_eq!(replies[1].id, 13);
    let saved = app.db.assets(2).unwrap();
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.template == 11)
            .count(),
        1
    );
    let original = before
        .items
        .iter()
        .find(|item| item.template == 11)
        .unwrap();
    let remaining = saved
        .items
        .iter()
        .find(|item| item.id == original.id)
        .unwrap();
    assert_eq!(remaining.quantity, 17);
    assert_eq!(saved.gold, before.gold);
    assert_eq!(saved.next_item_id, before.next_item_id);
    let mut replay = valid.clone();
    *replay.last_mut().unwrap() = 1;
    let repeated = recent
        .dispatch(&app, &mut session, 18, 23, &replay, 0)
        .unwrap();
    assert_eq!(repeated[0].body[0], 0);
    assert_eq!(repeated[1], replies[1]);
    assert_eq!(app.db.assets(2).unwrap(), saved);

    recent.dispatch(&app, &mut session, 7, 24, &[], 0).unwrap();
    let (mut second, _) = crate::tests::login(&app, 11, 2);
    request(
        &app,
        3,
        0,
        json!({"action":"grant","template":11,"quantity":25}),
    )
    .unwrap();
    let other_before = app.db.assets(3).unwrap();
    let replay_other_role = recent
        .dispatch(&app, &mut second, 18, 23, &valid, 0)
        .unwrap();
    assert_eq!(replay_other_role[0].body[0], 0);
    assert_eq!(app.db.assets(3).unwrap(), other_before);
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

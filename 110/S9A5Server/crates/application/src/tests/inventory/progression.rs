use super::*;
#[test]
fn milestone_claim_retries_after_late_failure_without_double_reward() {
    let path = std::env::temp_dir().join(format!("s9a5-progress-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None).unwrap();
    let post = |app: &App, operation: Value| -> anyhow::Result<Value> {
        app.update_progress(2, 1, serde_json::from_value(operation)?)
    };
    let claim = json!({"action":"claim", "revision":0});
    assert!(post(&app, claim.clone()).is_err());
    assert!(post(&app, json!({"action":"record", "completed":4})).is_err());
    post(&app, json!({"action":"record", "completed":3})).unwrap();
    let repeated = post(&app, json!({"action":"record", "completed":2})).unwrap();
    assert_eq!(repeated, json!({"completed":3,"claimed":false}));
    assert_eq!(app.db.progress(3, 1).unwrap().completed, 0);
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&path).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_progress AFTER UPDATE ON character_progress WHEN NEW.claimed=1
         BEGIN SELECT RAISE(ABORT, 'late claim failure'); END;",
    )
    .unwrap();
    assert!(
        post(&app, claim.clone())
            .unwrap_err()
            .to_string()
            .contains("late claim failure")
    );
    assert!(!app.db.progress(2, 1).unwrap().claimed);
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_progress").unwrap();
    let result = post(&app, claim.clone()).unwrap();
    assert_eq!(result["progress"], json!({"completed":3,"claimed":true}));
    assert_eq!(result["assets"]["gold"], 100);
    assert_eq!(result["assets"]["items"][0]["quantity"], 2);
    drop(sql);
    drop(app);
    let app = App::fixture(&path, None).unwrap();
    assert_eq!(post(&app, claim).unwrap(), result);
    assert_eq!(app.db.assets(2).unwrap().revision, 1);
    drop(app);
    std::fs::remove_file(path).unwrap();
}

#[test]
fn practice_exit_advances_once_and_management_uses_the_same_assets() {
    let app = App::fixture(Path::new(":memory:"), None).unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&5000u32.to_le_bytes());
    for load in [false, true, true, true, true] {
        let before = app.db.progress(2, 1).unwrap().completed;
        app.dispatch(&mut session, 15, &5000u32.to_le_bytes(), 1)
            .unwrap();
        app.dispatch(&mut session, 16, &enter, 1).unwrap();
        if load {
            app.dispatch(&mut session, 37, &[], 1).unwrap();
            app.dispatch(&mut session, 37, &[], 1).unwrap();
        }
        app.dispatch(&mut session, 42, &[], 1).unwrap();
        app.dispatch(&mut session, 42, &[], 1).unwrap();
        assert_eq!(
            app.db.progress(2, 1).unwrap().completed,
            (before + u32::from(load)).min(3)
        );
    }
    app.update_progress(
        2,
        1,
        serde_json::from_value(json!({"action":"claim","revision":0})).unwrap(),
    )
    .unwrap();
    let buy = json!({"action":"buy","template":3,"quantity":2});
    trade(&app, 1, buy.clone()).unwrap();
    assert!(trade(&app, 1, buy).is_err());
    let saved = app.db.assets(2).unwrap();
    assert_eq!((saved.gold, saved.items[0].quantity), (84, 4));
}

#[test]
fn player_quest_accept_abandon_claim_and_reopen() {
    let work = std::env::temp_dir();
    let stem = format!("s9a5-player-quest-{}", std::process::id());
    let database = work.join(format!("{stem}.sqlite"));
    let milestones = work.join(format!("{stem}.json"));
    let items = work.join(format!("{stem}-items.json"));
    std::fs::write(
        &items,
        br#"[{"template":10,"name":"Test material","max_stack":20,"client_material":810010}]"#,
    )
    .unwrap();
    std::fs::write(
        &milestones,
        br#"[
            {"id":2,"name":"First","target":1,"track_practice":true,"client_quest":35001,
             "gold":15,"items":[{"template":10,"quantity":2}]},
            {"id":3,"name":"Second","target":2,"track_practice":true,"client_quest":35002,
             "requires":2,"gold":10}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: database.clone(),
        run_directory: work,
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: Some(milestones.clone()),
        vendor: None,
        solo_dungeon: None,
        debug_mixed: false,
        shared_materials: false,
        logging: Default::default(),
    };
    let quest_body = |op: u16, quest: u16, size| {
        let mut body = vec![0; size];
        body[..2].copy_from_slice(&op.to_le_bytes());
        body[2..4].copy_from_slice(&quest.to_le_bytes());
        body
    };
    let practice = |app: &App, session: &mut crate::session::Session| {
        let mut enter = [0; 25];
        enter[..4].copy_from_slice(&5000u32.to_le_bytes());
        for (op, body) in [(15, &enter[..4]), (16, &enter[..]), (37, &[])] {
            app.dispatch(session, op, body, 1).unwrap();
        }
        app.dispatch(session, 42, &[], 1).unwrap()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(&wire::n(21, [7, 0, 0, 0, 16, 110, 34, 3, 185, 145, 2])));
    assert!(
        app.dispatch(&mut session, 31, &quest_body(31, 35002, 4), 1)
            .is_err()
    );
    practice(&app, &mut session);
    assert_eq!(app.db.progress(2, 2).unwrap().completed, 0);

    let first = quest_body(31, 35001, 4);
    let claim = quest_body(34, 35001, 10);
    let started = app.dispatch(&mut session, 31, &first, 1).unwrap();
    assert_eq!(started[0], wire::a(31, [1, 185, 136, 1, 0, 0, 0, 0]));
    assert!(app.dispatch(&mut session, 34, &claim, 1).is_err());
    assert!(practice(&app, &mut session).contains(&wire::n(
        291,
        [1, 0, 185, 136, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
    )));
    let abandoned = app
        .dispatch(&mut session, 32, &quest_body(32, 35001, 4), 1)
        .unwrap();
    assert_eq!(abandoned[0], wire::a(32, [1, 185, 136]));
    assert_eq!(app.db.progress(2, 2).unwrap(), Default::default());

    app.dispatch(&mut session, 31, &first, 1).unwrap();
    practice(&app, &mut session);
    let db = rusqlite::Connection::open(&database).unwrap();
    db.execute_batch(
        "CREATE TRIGGER fail_quest BEFORE UPDATE OF claimed ON character_progress
         WHEN new.claimed=1 BEGIN SELECT RAISE(ABORT, 'test'); END;",
    )
    .unwrap();
    assert!(app.dispatch(&mut session, 34, &claim, 1).is_err());
    assert_eq!(app.db.assets(2).unwrap().gold, 0);
    assert!(!app.db.progress(2, 2).unwrap().claimed);
    db.execute_batch("DROP TRIGGER fail_quest;").unwrap();
    drop(db);

    let claimed = app.dispatch(&mut session, 34, &claim, 1).unwrap();
    assert_eq!(claimed[0], wire::a(34, [1, 185, 136, 4, 0, 0, 0, 0, 0, 0]));
    let assets = app.db.assets(2).unwrap();
    assert_eq!(
        (assets.gold, assets.items[0].quantity, assets.revision),
        (15, 2, 1)
    );
    assert_eq!(app.dispatch(&mut session, 34, &claim, 1).unwrap(), claimed);
    assert_eq!(app.db.assets(2).unwrap(), assets);
    let second = app
        .dispatch(&mut session, 31, &quest_body(31, 35002, 4), 1)
        .unwrap();
    assert_eq!(second[0], wire::a(31, [1, 186, 136, 2, 0, 0, 0, 0]));
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(&claimed[1]));
    let done = &entered
        .iter()
        .find(|p| p.kind == 0 && p.id == 342)
        .unwrap()
        .body;
    assert_eq!(
        wire::quests::known_completed(done).unwrap(),
        [3156, 10100, 35001]
    );
    assert!(entered.contains(&second[2]));
    assert!(!app.db.progress(3, 2).unwrap().claimed);
    drop(app);
    for path in [database, items, milestones] {
        std::fs::remove_file(path).unwrap();
    }
}

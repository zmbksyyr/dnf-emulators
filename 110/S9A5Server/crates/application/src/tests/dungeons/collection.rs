use super::*;
#[test]
fn configured_collection_is_granted_and_claimed_atomically() {
    use game::inventory::BAG_QUEST_SLOTS;
    const QUEST: u16 = 35019;
    const MILESTONE: u32 = 19;
    const ITEM: u32 = 904;
    const DUNGEON: u32 = 990;

    let dir = std::env::temp_dir();
    let stem = format!("s9a5-collection-{}", std::process::id());
    let paths = ["sqlite", "items.json", "quest.json", "dungeon.json"]
        .map(|suffix| dir.join(format!("{stem}.{suffix}")));
    let [database, items, milestones, dungeon] = &paths;
    std::fs::write(
        items,
        br#"[{"template":904,"name":"Ceramic seal","max_stack":10,"client_material":904,"bag_page":"quest"}]"#,
    )
    .unwrap();
    std::fs::write(
        milestones,
        br#"[{"id":19,"name":"Recover the ceramic seal","target":1,"client_quest":35019,"gold":45,
            "collection":{"required":[{"template":904,"quantity":1}],"sources":[
                {"dungeon":990,"monster":995,"template":904,"quantity":2,"percent":100}
            ]}}]"#,
    )
    .unwrap();
    std::fs::write(
        dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
            "monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        milestones: Some(milestones.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let sql = rusqlite::Connection::open(database).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let body = |op: u16, length| {
        let mut body = vec![0; length];
        body[..2].copy_from_slice(&op.to_le_bytes());
        body[2..4].copy_from_slice(&QUEST.to_le_bytes());
        body
    };
    let claim = body(34, 10);
    let accepted = app.dispatch(&mut session, 31, &body(31, 4), 1).unwrap();
    assert_eq!(u32at(&accepted[0].body, 3).unwrap(), 1);
    assert!(app.dispatch(&mut session, 34, &claim, 1).is_err());
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    app.dispatch(&mut session, 16, &enter, 1).unwrap();
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let before = app.db.assets(2).unwrap();
    let run = session.solo.clone().unwrap();
    let mut hit = u32::from(run.keys()[0]).to_le_bytes().to_vec();
    hit.extend(2u16.to_le_bytes());

    sql.execute_batch(
        "CREATE TRIGGER reject_grant AFTER INSERT ON character_items
         WHEN NEW.template=904 BEGIN SELECT RAISE(ABORT,'grant rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 39, &hit, 2).unwrap_err();
    assert!(format!("{error:#}").contains("grant rollback"));
    assert_eq!(app.db.solo_run(2, DUNGEON).unwrap(), Some(run));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_grant").unwrap();

    let cleared = app.dispatch(&mut session, 39, &hit, 2).unwrap();
    assert!(
        cleared
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 14)
    );
    assert_eq!(
        cleared.last(),
        Some(&wire::quests::active_progress(&[(QUEST, 0)]).unwrap())
    );
    let granted = app.db.assets(2).unwrap();
    let seal = granted
        .items
        .iter()
        .find(|item| item.template == ITEM)
        .unwrap();
    assert_eq!(
        (seal.quantity, seal.position.slot),
        (1, BAG_QUEST_SLOTS.start)
    );
    app.dispatch(&mut session, 39, &hit, 2).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), granted);
    app.dispatch(&mut session, 46, &[], 2).unwrap();
    app.dispatch(&mut session, 72, &[1, 2, 1], 2).unwrap();

    sql.execute_batch(
        "CREATE TRIGGER reject_claim AFTER UPDATE ON character_progress
         WHEN NEW.claimed=1 BEGIN SELECT RAISE(ABORT,'claim rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 34, &claim, 3).unwrap_err();
    assert!(format!("{error:#}").contains("claim rollback"));
    assert_eq!(app.db.assets(2).unwrap(), granted);
    assert!(!app.db.progress(2, MILESTONE).unwrap().claimed);
    sql.execute_batch("DROP TRIGGER reject_claim").unwrap();
    let claimed = app.dispatch(&mut session, 34, &claim, 3).unwrap();
    assert_eq!(
        claimed[0],
        wire::quests::collection_claim(QUEST, &[(BAG_QUEST_SLOTS.start, 1)]).unwrap()
    );
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, before.gold + 45);
    assert!(saved.items.iter().all(|item| item.template != ITEM));
    drop(app);
    drop(sql);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let replay = app.dispatch(&mut session, 34, &claim, 4).unwrap();
    assert_eq!(
        replay[0],
        wire::quests::collection_claim(QUEST, &[]).unwrap()
    );
    assert_eq!(app.db.assets(2).unwrap(), saved);
    assert!(app.db.progress(2, MILESTONE).unwrap().claimed);
    drop(app);
    for path in paths {
        std::fs::remove_file(path).unwrap();
    }
}

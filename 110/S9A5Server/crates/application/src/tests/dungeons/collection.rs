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
    let paths = ["sqlite", "items.json", "quest.json", "dungeon.json", "other.json"]
        .map(|suffix| dir.join(format!("{stem}.{suffix}")));
    let [database, items, milestones, dungeon, other] = &paths;
    std::fs::write(
        items,
        br#"[{"template":904,"name":"Ceramic seal","max_stack":10,"client_material":904,"bag_page":"quest"},
             {"template":905,"name":"Seal fragment","max_stack":10,"client_material":905,"bag_page":"quest"}]"#,
    )
    .unwrap();
    std::fs::write(
        milestones,
        br#"[{"id":19,"name":"Recover the ceramic seal","target":1,"client_quest":35019,"gold":45,
            "collection":{"required":[{"template":905,"quantity":2},{"template":904,"quantity":1}],"sources":[
                {"dungeon":990,"monster":995,"template":904,"quantity":2,"percent":100},
                {"dungeon":990,"monster":995,"template":905,"quantity":2,"percent":100}
            ]}}]"#,
    )
    .unwrap();
    std::fs::write(
        dungeon,
        br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
            "monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#,
    )
    .unwrap();
    std::fs::write(
        other,
        br#"{"id":990,"town":39,"area":0,"maze":1,"rooms":[{"cell":[0,0],"map":992,
            "monsters":[{"ordinal":1,"template":996,"level":12,"boss":true}]}]}"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        milestones: Some(milestones.clone()),
        solo_dungeon: Some(SoloConfig::Routes(vec![
            SoloConfig::File(other.clone()),
            SoloConfig::File(dungeon.clone()),
        ])),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let sql = rusqlite::Connection::open(database).unwrap();
    let (mut session, town) = login(&app, 11, 1);
    let body = |op: u16, length| {
        let mut body = vec![0; length];
        body[..2].copy_from_slice(&op.to_le_bytes());
        body[2..4].copy_from_slice(&QUEST.to_le_bytes());
        body
    };
    let claim = body(34, 10);
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    enter[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let mut unaccepted = session.clone();
    app.dispatch(&mut unaccepted, 15, &[0; 4], 1).unwrap();
    assert!(app.dispatch(&mut unaccepted, 16, &enter, 1).is_err());
    assert!(app.db.solo_run(2, DUNGEON).unwrap().is_none());
    let accepted = app.dispatch(&mut session, 31, &body(31, 4), 1).unwrap();
    assert_eq!(u32at(&accepted[0].body, 3).unwrap(), 3);
    assert!(app.dispatch(&mut session, 34, &claim, 1).is_err());
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let cancel = app.dispatch(&mut session, 132, &[], 1).unwrap();
    assert!(!cancel.iter().any(|p| matches!(p.id, 342 | 291 | 21)));
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    // 两个普通迷宫都已开放，只有其中一个能产出该任务物品。
    for wrong in [0, MILESTONE, u32::from(QUEST) + 65536] {
        let mut invalid = enter;
        invalid[16..20].copy_from_slice(&wrong.to_le_bytes());
        assert!(app.dispatch(&mut session, 16, &invalid, 1).is_err());
        assert_eq!(session.scene, Scene::SoloSelection);
    }
    assert!(app.db.solo_run(2, DUNGEON).unwrap().is_none());
    let entered = app.dispatch(&mut session, 16, &enter, 1).unwrap();
    let detail = town.iter().find(|p| p.id == 2 && p.body.first() == Some(&1)).unwrap();
    assert_eq!(entered.iter().map(|p| p.id).collect::<Vec<_>>(), [16, 28, 29, 2]);
    assert_eq!(&entered[3], detail);
    let initial = session.solo.as_ref().unwrap();
    assert_eq!(initial.maze(), Some(0));
    let (mut session, _) = login(&app, 11, 1);
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let mut resume = enter;
    resume[16..20].fill(0);
    app.dispatch(&mut session, 16, &resume, 1).unwrap();
    assert_eq!(session.solo.as_ref().unwrap().id, initial.id);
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
        wire::quests::collection_claim(QUEST, &[(BAG_QUEST_SLOTS.start, 1), (BAG_QUEST_SLOTS.start + 1, 2)]).unwrap()
    );
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, before.gold + 45);
    assert!(saved.items.iter().all(|item| !matches!(item.template, ITEM | 905)));
    for (index, slot) in [BAG_QUEST_SLOTS.start + 1, BAG_QUEST_SLOTS.start + 2].into_iter().enumerate() {
        let update = &claimed[index + 1];
        assert_eq!((update.kind, update.id), (0, 14));
        assert_eq!(u16at(&update.body, 3).unwrap(), slot);
        assert_eq!(u32at(&update.body, 5).unwrap(), u32::MAX);
        assert_eq!(u32at(&update.body, 9).unwrap(), 0);
    }
    assert_eq!(claimed[3], wire::inventory::gold_update(&saved));
    assert!(!claimed.iter().any(|packet| packet.id == 13));
    let retry = app.dispatch(&mut session, 34, &claim, 3).unwrap();
    assert_eq!(retry[0], wire::quests::collection_claim(QUEST, &[]).unwrap());
    assert_eq!(retry[1].id, 13);
    assert!(!retry.iter().any(|packet| packet.id == 14));
    assert_eq!(app.db.assets(2).unwrap(), saved);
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
    assert_eq!(replay[1], retry[1]);
    assert!(!replay.iter().any(|packet| packet.id == 14));
    assert!(app.db.progress(2, MILESTONE).unwrap().claimed);
    app.dispatch(&mut session, 15, &[0; 4], 4).unwrap();
    assert!(app.dispatch(&mut session, 16, &enter, 4).is_err());
    assert!(app.db.solo_run(2, DUNGEON).unwrap().is_none());
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    for path in paths {
        std::fs::remove_file(path).unwrap();
    }
}

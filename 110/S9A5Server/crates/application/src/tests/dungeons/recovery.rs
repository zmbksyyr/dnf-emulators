use super::*;

#[test]
fn sequential_dungeon_query_preserves_selection_and_saved_run() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("solo-sequential-{}.json", std::process::id()));
    std::fs::write(&path, br#"{"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":1,"boss":true}]}]}"#)?;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Config::default()
    })?;
    std::fs::remove_file(path)?;
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    let (mut first, _) = login(&app, 11, 1);
    app.dispatch(&mut first, 15, &[0; 4], 1)?;
    app.dispatch(&mut first, 16, &entry, 2)?;
    app.dispatch(&mut first, 37, &[], 3)?;
    let saved = app.db.solo_run(2, 990)?;
    let wallet = app.assets(2)?;

    let (mut s, _) = login(&app, 11, 1);
    for phase in [Scene::Town, Scene::SoloSelection] {
        assert_eq!(s.scene, phase);
        let choices = s.solo_choices().to_vec();
        for map in [28u32, 42, 194] {
            let (result, facts) = crate::diagnostics::observe(|| {
                app.dispatch(&mut s, 863, &map.to_le_bytes(), 4)
            });
            assert!(result?.is_empty());
            assert_eq!(facts.operation, Some("sequential_dungeon_query"));
            assert_eq!(facts.commits, 0);
        }
        assert!(app.dispatch(&mut s, 863, &[0; 3], 4).is_err());
        assert!(wire::rejected(863, &[0; 3]).is_empty());
        assert_eq!(s.scene, phase);
        assert_eq!(s.solo_choices(), choices);
        assert_eq!(app.db.solo_run(2, 990)?, saved);
        assert_eq!(app.assets(2)?, wallet);
        if phase == Scene::Town {
            app.dispatch(&mut s, 15, &[0; 4], 5)?;
        }
    }
    app.dispatch(&mut s, 16, &entry, 6)?;
    app.dispatch(&mut s, 37, &[], 7)?;
    assert_eq!(s.solo.as_ref().unwrap().id, saved.as_ref().unwrap().id);
    assert_eq!(app.assets(2)?, wallet);
    Ok(())
}

#[test]
fn solo_walk_replays_only_an_unconfirmed_move_on_this_connection() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("solo-walk-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"{"id":990,"town":39,"area":0,"allow_backtracking":true,"rooms":[
            {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":1}]},
            {"cell":[1,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":1}]},
            {"cell":[2,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":1,"boss":true}]}]}"#,
    )?;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Config::default()
    })?;
    std::fs::remove_file(path)?;
    let enter = |now| -> anyhow::Result<crate::ClientSession> {
        let mut client = crate::ClientSession::new(11, 33102);
        client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", now)?;
        client.dispatch(&app, 4, 2, &[1, 0], now)?;
        client.dispatch(&app, 666, 3, &[], now)?;
        client.dispatch(&app, 15, 4, &[0; 4], now)?;
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&990u32.to_le_bytes());
        client.dispatch(&app, 16, 5, &entry, now)?;
        Ok(client)
    };
    let death = |client: &crate::ClientSession| {
        let key = client.session.solo.as_ref().unwrap().keys()[0];
        let mut body = u32::from(key).to_le_bytes().to_vec();
        body.extend(2u16.to_le_bytes());
        body
    };
    let left = [0; 11];
    let mut middle = left;
    middle[0] = 1;
    let mut end = left;
    end[0] = 2;
    let mut client = enter(10)?;
    assert!(client.dispatch(&app, 45, 6, &left, 10).is_err());
    client.dispatch(&app, 37, 7, &[], 10)?;
    let first = death(&client);
    client.dispatch(&app, 39, 8, &first, 11)?;
    let moved = client.dispatch(&app, 45, 9, &middle, 12)?;
    assert_eq!(moved.len(), 2);
    let pending = client.session.solo.clone();
    for seq in [9, 10] {
        assert_eq!(client.dispatch(&app, 45, seq, &middle, 13)?, [a(45, [1])]);
    }
    let mut changed = middle;
    changed[2] = 1;
    assert!(client.dispatch(&app, 45, 11, &changed, 13).is_err());
    changed = middle;
    changed[10] = 1;
    assert!(client.dispatch(&app, 45, 11, &changed, 13).is_err());
    assert!(client.dispatch(&app, 45, 11, &end, 13).is_err());
    assert_eq!(client.session.solo, pending);
    assert_eq!(app.db.solo_run(2, 990)?, pending);
    client.dispatch(&app, 37, 12, &[], 14)?;
    assert_eq!(
        client.dispatch(&app, 45, 9, &middle, 14)?,
        wire::rejected(45, &middle)
    );
    assert!(client.dispatch(&app, 45, 13, &middle, 14).is_err());
    let second = death(&client);
    assert_ne!(first, second);
    assert!(client.dispatch(&app, 39, 14, &first, 15).is_err());
    client.dispatch(&app, 39, 15, &second, 15)?;

    // 回到同一地图、同一格时，前一次经过该门的序号已经失效。
    client.dispatch(&app, 45, 16, &left, 16)?;
    client.dispatch(&app, 37, 17, &[], 16)?;
    assert_eq!(client.dispatch(&app, 45, 18, &middle, 17)?, moved);
    assert_eq!(
        client.dispatch(&app, 45, 9, &middle, 17)?,
        wire::rejected(45, &middle)
    );
    assert_eq!(client.dispatch(&app, 45, 19, &middle, 17)?, [a(45, [1])]);
    client.dispatch(&app, 37, 20, &[], 18)?;
    client.dispatch(&app, 45, 21, &end, 19)?;
    let last = death(&client);
    drop(client);

    // 断线后可以独立练习，不能清除原副本的待加载房间或改变资产。
    let checkpoint = app.db.solo_run(2, 990)?;
    let wallet = app.assets(2)?;
    let (mut practice, _) = login(&app, 11, 1);
    let mut training = [0; 25];
    training[..4].copy_from_slice(&5000u32.to_le_bytes());
    app.dispatch(&mut practice, 15, &5000u32.to_le_bytes(), 24)?;
    app.dispatch(&mut practice, 16, &training, 25)?;
    assert_eq!(practice.scene, Scene::Loading);
    assert!(practice.solo.is_none());
    app.dispatch(&mut practice, 37, &[], 26)?;
    assert_eq!(practice.scene, Scene::Training);
    assert_eq!(app.dispatch(&mut practice, 37, &[], 26)?, [a(37, [1])]);
    assert!(app.dispatch(&mut practice, 38, &[0; 15], 27)?.is_empty());
    assert_eq!(app.db.solo_run(2, 990)?, checkpoint);
    app.dispatch(&mut practice, 42, &[], 28)?;
    assert_eq!(practice.scene, Scene::Town);
    assert_eq!(app.db.solo_run(2, 990)?, checkpoint);
    assert_eq!(app.assets(2)?, wallet);

    // 重登从检查点恢复第三格，但新连接没有旧移动的成功回执。
    let mut client = enter(30)?;
    assert_eq!(client.session.solo.as_ref().unwrap().id, checkpoint.as_ref().unwrap().id);
    assert_eq!(client.session.solo.as_ref().unwrap().room, 2);
    assert_eq!(death(&client), last);
    assert!(client.dispatch(&app, 45, 21, &end, 30).is_err());
    assert!(client.dispatch(&app, 39, 22, &last, 30).is_err());
    client.dispatch(&app, 37, 23, &[], 31)?;
    assert!(client.dispatch(&app, 39, 24, &second, 31).is_err());
    let cleared = client.dispatch(&app, 39, 25, &last, 32)?;
    assert!(cleared.contains(&n(31, [0])));
    let repeated = client.dispatch(&app, 39, 26, &last, 33)?;
    assert!(!repeated.contains(&n(31, [0])));
    assert_eq!(client.session.solo.as_ref().unwrap().cleared, Some(32));
    Ok(())
}

#[test]
fn solo_resume_checks_monster_drop_ownership_and_keeps_gaps() -> anyhow::Result<()> {
    use crate::tests::dispatch;
    use game::dungeons::{Drop, Run};

    const ID: u32 = 997;
    let path = std::env::temp_dir().join(format!("s9a5-drop-keys-{}.json", std::process::id()));
    let items = path.with_extension("items.json");
    std::fs::write(
        &items,
        br#"[{"template":14,"name":"Clay","max_stack":20,"client_material":810014,"bag_page":"materials"}]"#,
    )?;
    std::fs::write(
        &path,
        br#"{"id":997,"town":39,"area":0,"rooms":[
            {"cell":[0,0],"map":991,"monsters":[
                {"ordinal":1,"template":993,"level":1,"drops":[{"template":14,"quantity":4}]}]},
            {"cell":[1,0],"map":992,"monsters":[
                {"ordinal":1,"template":993,"level":1,"drops":[
                    {"template":14,"quantity":1},{"template":14,"quantity":2},{"template":14,"quantity":3}]},
                {"ordinal":2,"template":994,"level":1,"boss":true}]}]}"#,
    )?;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Config::default()
    })?;
    std::fs::remove_file(path)?;
    std::fs::remove_file(items)?;

    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&ID.to_le_bytes());
    let (mut s, _) = login(&app, 11, 1);
    dispatch(&app, &mut s, 15, &[0; 4]);
    dispatch(&app, &mut s, 16, &entry);
    let defeat_first = |s: &mut crate::session::Session| {
        dispatch(&app, s, 37, &[]);
        let key = s.solo.as_ref().unwrap().keys()[0];
        let mut death = u32::from(key).to_le_bytes().to_vec();
        death.extend(2u16.to_le_bytes());
        dispatch(&app, s, 39, &death);
    };
    defeat_first(&mut s);
    let mut walk = [0; 11];
    walk[0] = 1;
    dispatch(&app, &mut s, 45, &walk);
    defeat_first(&mut s);
    let (_, drops) = s.solo.as_ref().unwrap().defeated().next().unwrap();
    assert_eq!(drops.iter().map(|d| d.key as u8).collect::<Vec<_>>(), [1, 2, 3]);
    let mut pickup = [0; 20];
    pickup[..4].copy_from_slice(&drops[1].key.to_le_bytes());
    dispatch(&app, &mut s, 43, &pickup);
    let saved = app.db.solo_run(2, ID)?.unwrap();
    let assets = app.db.assets(2)?;

    // 调整掉落配置后，续局仍使用已落地的实物。
    for room in &mut app.resources.solo_dungeons.get_mut(&ID).unwrap()[0].rooms {
        std::sync::Arc::make_mut(room).monsters[0].drops = Box::default();
    }
    let (mut cold, _) = login(&app, 11, 1);
    dispatch(&app, &mut cold, 15, &[0; 4]);
    let mut reject = |data| -> anyhow::Result<()> {
        let damaged: Run = serde_json::from_value(data)?;
        app.db.checkpoint_solo(2, Some(&saved), Some(&damaged))?;
        assert!(app.dispatch(&mut cold, 16, &entry, 2).is_err());
        assert_eq!(cold.scene, Scene::SoloSelection);
        assert!(cold.solo.is_none());
        assert_eq!(app.db.solo_run(2, ID)?.as_ref(), Some(&damaged));
        assert_eq!(app.db.assets(2)?, assets);
        app.db.checkpoint_solo(2, Some(&damaged), Some(&saved))
    };
    let snapshot = serde_json::to_value(&saved)?;
    let mut damaged = snapshot.clone();
    damaged["ground"] = snapshot["visited"]["0"]["ground"].clone();
    reject(damaged)?;
    let mut damaged = snapshot.clone();
    damaged["visited"]["0"]["ground"] = snapshot["ground"].clone();
    reject(damaged)?;
    let mut damaged = snapshot.clone();
    damaged["ground"][drops[0].key.to_string()]["key"] = drops[2].key.into();
    reject(damaged)?;
    for key in [drops[0].key & !255, (u32::from(saved.keys()[1]) << 8) | 1] {
        let mut damaged = snapshot.clone();
        damaged["ground"][key.to_string()] = serde_json::to_value(Drop { key, ..drops[0] })?;
        reject(damaged)?;
    }

    dispatch(&app, &mut cold, 16, &entry);
    let loaded = dispatch(&app, &mut cold, 37, &[]);
    let replay = loaded.iter().find(|p| p.id == 38).unwrap();
    assert_eq!(u16at(&replay.body, 2)?, 2);
    let run = cold.solo.as_ref().unwrap();
    assert_eq!(run.defeated().next().unwrap().1, [drops[0], drops[2]]);
    assert!(app.dispatch(&mut cold, 43, &pickup, 3).is_err());
    pickup[..4].copy_from_slice(&drops[2].key.to_le_bytes());
    dispatch(&app, &mut cold, 43, &pickup);
    assert_eq!(wire::inventory::visible_bag_quantity(&app.db.assets(2)?, &app.resources.items, 14), 5);
    assert_eq!(app.db.solo_run(2, ID)?, cold.solo);
    Ok(())
}

#[test]
fn same_dungeon_legacy_maze_resumes_frozen_route() {
    use game::Repository;

    const ID: u32 = 990;
    let dir = std::env::temp_dir();
    let stem = format!("s9a5-solo-variants-{}", std::process::id());
    let database = dir.join(format!("{stem}.sqlite"));
    let ordinary = dir.join(format!("{stem}-ordinary.json"));
    let alternate = dir.join(format!("{stem}-alternate.json"));
    std::fs::write(&ordinary, br#"{"id":990,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":991,"monsters":[{"ordinal":1,"template":993,"level":1,"boss":true}]}]}"#).unwrap();
    std::fs::write(&alternate, br#"{"id":990,"town":39,"area":0,"maze":1,"minimum_level":110,
        "difficulty_level_bonus":[1],"rooms":[
        {"cell":[0,0],"map":992,"monsters":[{"ordinal":2,"template":994,"level":1,"boss":true}]}]}"#).unwrap();
    let app = App::fixture_from_config(&Config {
        database: database.clone(),
        solo_dungeon: Some(SoloConfig::Routes(vec![
            SoloConfig::File(ordinary.clone()),
            SoloConfig::File(alternate.clone()),
        ])),
        ..Config::default()
    })
    .unwrap();
    let set_level = |level| {
        app.db
            .change(2, |role| {
                role.level = level;
                Ok(())
            })
            .unwrap()
    };
    let open = |session: &mut crate::session::Session, max_difficulty| {
        let packets = app.dispatch(session, 15, &[0; 4], 6).unwrap();
        assert_eq!(session.solo_choices(), [ID]);
        assert_eq!(
            packets[1],
            n(5, [2, 0, 136, 19, 0, 0, 0, 222, 3, 0, 0, max_difficulty])
        );
    };
    let entry = |difficulty, quest: u32| {
        let mut body = [0; 25];
        body[..4].copy_from_slice(&ID.to_le_bytes());
        body[4] = difficulty;
        body[16..20].copy_from_slice(&quest.to_le_bytes());
        body
    };

    set_level(109);
    let (mut session, _) = login(&app, 11, 1);
    open(&mut session, 0);
    let entered = app.dispatch(&mut session, 16, &entry(0, 0), 7).unwrap();
    assert_eq!(entered[1].body[7], 0);
    assert_eq!(u32at(&entered[2].body, 32).unwrap(), 991);
    app.dispatch(&mut session, 42, &[], 8).unwrap();

    set_level(110);
    let (mut session, _) = login(&app, 11, 1);
    open(&mut session, 1);
    assert!(app.dispatch(&mut session, 16, &entry(0, 0), 7).is_err());
    let run = game::dungeons::Run::new(985549, 5, &app.resources.solo_dungeons[&ID][1]);
    let old_json = serde_json::to_string(&run)
        .unwrap()
        .replace(",\"maze\":1", "");
    let db = rusqlite::Connection::open(&database).unwrap();
    db.execute(
        "INSERT INTO solo_runs VALUES (2, ?1, ?2)",
        rusqlite::params![ID, &old_json],
    )
    .unwrap();
    let stored = || {
        db.query_row(
            "SELECT state FROM solo_runs WHERE character_id=2 AND dungeon_id=?1",
            [ID],
            |row| row.get::<_, String>(0),
        )
        .unwrap()
    };
    let read = app.db.solo_run(2, ID).unwrap().unwrap();
    assert_eq!(read.maze(), None);
    assert_eq!(serde_json::to_string(&read).unwrap(), old_json);
    assert!(app.dispatch(&mut session, 16, &entry(0, 3145), 7).is_err());
    assert!(app.dispatch(&mut session, 16, &entry(1, 0), 7).is_err());
    assert_eq!(stored(), old_json);
    let entered = app.dispatch(&mut session, 16, &entry(0, 0), 7).unwrap();
    assert_eq!(entered[1].body[7], 1);
    assert_eq!(u32at(&entered[2].body, 32).unwrap(), 992);
    let restored = session.solo.as_ref().unwrap();
    assert_eq!(
        (restored.id, restored.maze(), restored.keys()),
        (run.id, Some(1), run.keys())
    );
    assert_eq!(stored(), serde_json::to_string(restored).unwrap());
    app.dispatch(&mut session, 37, &[], 8).unwrap();
    let mut death = u32::from(run.keys()[0]).to_le_bytes().to_vec();
    death.extend(2u16.to_le_bytes());
    app.dispatch(&mut session, 39, &death, 9).unwrap();
    app.dispatch(&mut session, 46, &[], 10).unwrap();
    app.dispatch(&mut session, 72, &[1, 2, 1], 10).unwrap();
    assert!(app.db.solo_run(2, ID).unwrap().is_none());
    drop(db);
    drop(app);
    for path in [database, ordinary, alternate] {
        std::fs::remove_file(path).unwrap();
    }
}

#[test]
fn solo_resumes_two_rooms_and_keeps_pickup_and_checkpoint_atomic() {
    let dir = std::env::temp_dir();
    let stem = format!("s9a5-solo-{}", std::process::id());
    let database = dir.join(format!("{stem}.sqlite"));
    let items = dir.join(format!("{stem}-items.json"));
    let dungeon = dir.join(format!("{stem}-dungeon.json"));
    let milestones = dir.join(format!("{stem}-milestones.json"));
    std::fs::write(
        &items,
        br#"[{"template":14,"name":"Test material","max_stack":20,"client_material":810014,"bag_page":"materials"}]"#,
    )
    .unwrap();
    std::fs::write(
        &milestones,
        br#"[
            {"id":15,"name":"Defeat a monster","target":1,"client_quest":35015,
             "solo":{"kind":"clear_map","dungeon":990,"map":991},"gold":10},
            {"id":16,"name":"Clear the dungeon","target":1,"client_quest":35016,
             "solo":{"kind":"clear","dungeon":990},"gold":20,"items":[{"template":14,"quantity":1}]},
            {"id":17,"name":"Defeat the boss","target":2,"client_quest":35017,
             "solo":{"kind":"kill","dungeon":990,"monster":994},"gold":30},
            {"id":18,"name":"Unaccepted goal","target":1,"client_quest":35018,
             "solo":{"kind":"kill","dungeon":990,"monster":993},"gold":40}
        ]"#,
    )
    .unwrap();
    std::fs::write(
        &dungeon,
        br#"{
        "town":39,"area":0,"id":990,"minimum_level":10,
        "rooms":[
            {"cell":[0,0],"map":991,"monsters":[{"ordinal":2,"template":993,"level":12,
                "drops":[{"template":14,"quantity":2}]}]},
            {"cell":[1,0],"map":992,"monsters":[{"ordinal":5,"template":994,"level":13,"boss":true,
                "drops":[{"template":14,"quantity":1}]}]}
        ]
    }"#,
    )
    .unwrap();
    let config = Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: database.clone(),
        run_directory: dir,
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: Some(milestones.clone()),
        vendor: None,
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Default::default()
    };
    drop(App::fixture_from_config(&config).unwrap());
    let db = rusqlite::Connection::open(&database).unwrap();
    db.execute(
        "INSERT INTO solo_drop_receipts VALUES (3,x'FFFFFFFFFFFFFFFF',1)",
        [],
    )
    .unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    let original_assets = app.db.assets(2).unwrap();
    let other_assets = app.db.assets(3).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    let quest_body = |op: u16, quest: u16, size| {
        let mut body = vec![0; size];
        body[..2].copy_from_slice(&op.to_le_bytes());
        body[2..4].copy_from_slice(&quest.to_le_bytes());
        body
    };
    for quest in 35015..=35017 {
        let accepted = app
            .dispatch(&mut session, 31, &quest_body(31, quest, 4), 19)
            .unwrap();
        assert_eq!(u16at(&accepted[0].body, 1).unwrap(), quest);
    }
    let read_clear = quest_body(33, 35016, 9);
    let reported = app.dispatch(&mut session, 33, &read_clear, 19).unwrap();
    assert_eq!(u32at(&reported[0].body, 3).unwrap(), 1);
    let (mut low_level, _) = login(&app, 11, 0);
    assert!(app.dispatch(&mut low_level, 15, &[0; 4], 20).is_err());
    let selected = app.dispatch(&mut session, 15, &[0; 4], 20).unwrap();
    assert_eq!(selected[0], a(15, [1]));
    assert_eq!(selected[1], n(5, [2, 0, 136, 19, 0, 0, 0, 222, 3, 0, 0, 0]));
    let mut request = [0; 25];
    request[..4].copy_from_slice(&999u32.to_le_bytes());
    assert!(app.dispatch(&mut session, 16, &request, 20).is_err());
    request[..4].copy_from_slice(&990u32.to_le_bytes());
    let entered = app.dispatch(&mut session, 16, &request, 20).unwrap();
    let death_request = |map: &Packet| {
        assert_eq!(map.id, 29);
        let mut request = vec![];
        request.extend(u32::from(u16at(&map.body, 43).unwrap()).to_le_bytes());
        request.extend(2u16.to_le_bytes());
        request
    };
    let first_death = death_request(&entered[2]);
    assert_eq!(u32at(&entered[2].body, 39).unwrap(), 2);
    assert_eq!(u32at(&entered[2].body, 45).unwrap(), 993);
    assert!(app.dispatch(&mut session, 39, &first_death, 20).is_err());
    let ready = app.dispatch(&mut session, 37, &[], 21).unwrap();
    assert_eq!(ready.last(), Some(&n(30, [0; 5])));
    assert_eq!(
        app.dispatch(&mut session, 37, &[], 21).unwrap(),
        [a(37, [1])]
    );
    let mut walk = [0; 11];
    walk[0] = 1;
    assert!(app.dispatch(&mut session, 45, &walk, 21).is_err());
    db.execute_batch(
        "CREATE TRIGGER fail_progress AFTER UPDATE ON character_progress
         BEGIN SELECT RAISE(ABORT,'test'); END;",
    )
    .unwrap();
    assert!(app.dispatch(&mut session, 39, &first_death, 22).is_err());
    assert_eq!(app.db.solo_run(2, 990).unwrap(), session.solo);
    assert_eq!(app.db.progress(2, 15).unwrap().completed, 0);
    db.execute_batch("DROP TRIGGER fail_progress").unwrap();
    let eliminated = app.dispatch(&mut session, 39, &first_death, 22).unwrap();
    let progress_packet = |rows: [(u16, u32); 3]| {
        let mut body = 3u16.to_le_bytes().to_vec();
        for (quest, remaining) in rows {
            body.extend(quest.to_le_bytes());
            body.extend(remaining.to_le_bytes());
        }
        body.extend([0; 8]);
        n(291, body)
    };
    let first_progress = progress_packet([(35015, 0), (35016, 1), (35017, 2)]);
    assert_eq!(eliminated.last(), Some(&first_progress));
    assert_eq!(app.db.progress(2, 18).unwrap().completed, 0);
    let body = &eliminated[1].body;
    assert_eq!(body.len(), 224);
    assert_eq!(u16at(body, 2).unwrap(), 1);
    assert_eq!(u32at(body, 10).unwrap(), 810014);
    assert_eq!(u32at(body, 14).unwrap(), 2);
    assert_eq!(&body[211..219], &[0, 0, 0, 0, 255, 255, 2, 0]);
    let ground = u32at(body, 4).unwrap();
    let repeat = app.dispatch(&mut session, 39, &first_death, 22).unwrap();
    assert_eq!(u16at(&repeat[1].body, 2).unwrap(), 0);
    assert_eq!(repeat.len(), 2);

    let mut pickup = [0; 20];
    pickup[..4].copy_from_slice(&ground.to_le_bytes());
    let mut stale = session.clone();
    let original_run = session.solo.as_ref().unwrap().id;
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.solo_run(2, 990).unwrap(), stale.solo);
    let (mut session, town) = login(&app, 11, 1);
    assert!(town.contains(&first_progress));
    app.dispatch(&mut session, 15, &[0; 4], 121).unwrap();
    let resumed = app.dispatch(&mut session, 16, &request, 122).unwrap();
    assert_eq!(resumed, entered);
    assert_eq!(session.solo.as_ref().unwrap().id, original_run);
    assert!(app.dispatch(&mut session, 43, &pickup, 122).is_err());
    let replayed = app.dispatch(&mut session, 37, &[], 122).unwrap();
    assert_eq!(replayed.last(), eliminated.get(1));
    assert_eq!(
        app.dispatch(&mut session, 37, &[], 122).unwrap(),
        [a(37, [1])]
    );
    let receipts = || {
        db.query_row("SELECT count(*) FROM solo_drop_receipts", [], |row| {
            row.get::<_, u32>(0)
        })
        .unwrap()
    };
    assert!(app.dispatch(&mut stale, 43, &pickup, 123).is_err());
    assert_eq!(receipts(), 1);
    assert_eq!(app.db.assets(2).unwrap(), original_assets);

    db.execute_batch(
        "CREATE TRIGGER fail_drop AFTER UPDATE ON solo_runs
       BEGIN SELECT RAISE(ABORT,'test'); END;",
    )
    .unwrap();
    assert!(app.dispatch(&mut session, 43, &pickup, 123).is_err());
    assert_eq!(receipts(), 1);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), session.solo);
    assert_eq!(app.db.assets(2).unwrap(), original_assets);
    db.execute_batch("DROP TRIGGER fail_drop").unwrap();
    let collected = app.dispatch(&mut session, 43, &pickup, 123).unwrap();
    assert_eq!(collected[0], a(43, [1]));
    assert_eq!(u32at(&collected[1].body, 0).unwrap(), ground);
    assert_eq!(u16at(&collected[1].body, 16).unwrap(), 121);
    assert_eq!(u16at(&collected[2].body, 3).unwrap(), 121);
    assert_eq!(u32at(&collected[2].body, 9).unwrap(), 2);
    assert!(app.dispatch(&mut session, 43, &pickup, 123).is_err());
    assert_eq!(receipts(), 2);

    let next = app.dispatch(&mut session, 45, &walk, 124).unwrap();
    let boss = death_request(&next[1]);
    assert!(app.dispatch(&mut session, 46, &[], 124).is_err());
    assert!(app.dispatch(&mut session, 39, &boss, 124).is_err());
    app.dispatch(&mut session, 37, &[], 125).unwrap();
    assert!(app.dispatch(&mut session, 39, &first_death, 125).is_err());
    let died = app.dispatch(&mut session, 40, &[], 125).unwrap();
    let (mut session, _) = login(&app, 11, 1);
    app.dispatch(&mut session, 15, &[0; 4], 225).unwrap();
    let resumed = app.dispatch(&mut session, 16, &request, 225).unwrap();
    assert_eq!(resumed[2], next[1]);
    let ready = app.dispatch(&mut session, 37, &[], 225).unwrap();
    assert_eq!(ready.last(), died.last());
    assert!(app.dispatch(&mut session, 39, &boss, 225).is_err());
    let target = 2u16.to_le_bytes();
    assert!(app.dispatch(&mut session, 41, &target, 225).is_err());
    assert!(session.solo.as_ref().unwrap().dead);
    let wallet = app.db.assets(2).unwrap();
    app.db
        .edit_assets(2, wallet.revision, |assets, role| {
            assets.apply(
                &app.resources.items,
                role,
                game::inventory::InventoryAction::GrantRevivalCoins { quantity: 3 },
            )
        })
        .unwrap();
    assert!(
        app.dispatch(&mut session, 41, &3u16.to_le_bytes(), 225)
            .is_err()
    );
    let mut recent = crate::replay::RecentRequests::default();
    let funded = app.db.assets(2).unwrap();
    assert_eq!(funded.revival_coins, 3);
    let dead = session.solo.clone();
    let deadline = session.solo_death_deadline().unwrap();
    assert_eq!(app.db.solo_run(2, 990).unwrap(), dead);
    // 复活先写战局，再扣复活币；资产晚写失败必须撤销整个事务及本次会话更新。
    db.execute_batch(
        "CREATE TRIGGER fail_revival AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'revival write failed'); END;",
    )
    .unwrap();
    let failed = recent
        .dispatch(&app, &mut session, 41, 51, &target, 225)
        .unwrap_err();
    assert!(format!("{failed:#}").contains("revival write failed"));
    assert_eq!(session.solo, dead);
    assert_eq!(session.scene, Scene::Solo);
    assert_eq!(session.solo_death_deadline(), Some(deadline));
    assert_eq!(app.db.solo_run(2, 990).unwrap(), dead);
    assert_eq!(app.db.assets(2).unwrap(), funded);
    db.execute_batch("DROP TRIGGER fail_revival").unwrap();

    let revived = recent
        .dispatch(&app, &mut session, 41, 51, &target, 225)
        .unwrap();
    assert_eq!(
        revived,
        [
            a(41, [1, 2, 0]),
            n(32, [2, 0, 1, 0]),
            wire::inventory::revival_coin_update(2)
        ]
    );
    assert!(session.solo_death_deadline().is_none());
    assert!(!session.solo.as_ref().unwrap().dead);
    let first_alive = session.solo.clone();
    assert_eq!(app.db.solo_run(2, 990).unwrap(), first_alive);
    let mut paid = funded.clone();
    paid.revision += 1;
    paid.revival_coins -= 1;
    assert_eq!(app.db.assets(2).unwrap(), paid);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 41, 51, &target, 225)
            .unwrap(),
        wire::rejected(41, &target)
    );
    assert!(app.dispatch(&mut session, 41, &target, 225).is_err());
    assert_eq!(session.solo, first_alive);
    assert_eq!(app.db.assets(2).unwrap(), paid);

    // 原复活回执仍在本连接的防重记录内，下一次真实死亡不可用旧序号复活。
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 40, 52, &[], 226)
            .unwrap(),
        [a(40, [1]), n(32, [2, 0, 0, 0])]
    );
    let second_dead = session.solo.clone();
    let second_deadline = session.solo_death_deadline().unwrap();
    assert!(second_dead.as_ref().unwrap().dead);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), second_dead);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 41, 51, &target, 226)
            .unwrap(),
        wire::rejected(41, &target)
    );
    assert_eq!(session.solo, second_dead);
    assert_eq!(session.solo_death_deadline(), Some(second_deadline));
    assert_eq!(app.db.solo_run(2, 990).unwrap(), second_dead);
    assert_eq!(app.db.assets(2).unwrap(), paid);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 41, 53, &target, 226)
            .unwrap(),
        [
            a(41, [1, 2, 0]),
            n(32, [2, 0, 1, 0]),
            wire::inventory::revival_coin_update(1)
        ]
    );
    assert!(!session.solo.as_ref().unwrap().dead);
    assert!(session.solo_death_deadline().is_none());
    let second_alive = session.solo.clone();
    assert_eq!(app.db.solo_run(2, 990).unwrap(), second_alive);
    paid.revision += 1;
    paid.revival_coins -= 1;
    assert_eq!(app.db.assets(2).unwrap(), paid);
    for seq in [51, 53] {
        assert_eq!(
            recent
                .dispatch(&app, &mut session, 41, seq, &target, 226)
                .unwrap(),
            wire::rejected(41, &target)
        );
    }
    assert_eq!(session.solo, second_alive);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), second_alive);
    assert_eq!(app.db.assets(2).unwrap(), paid);
    let clear = app.dispatch(&mut session, 39, &boss, 226).unwrap();
    assert_eq!(clear[3], n(31, [0]));
    let clear_progress = progress_packet([(35015, 0), (35016, 0), (35017, 1)]);
    assert_eq!(clear.last(), Some(&clear_progress));
    pickup[..4].copy_from_slice(&u32at(&clear[1].body, 4).unwrap().to_le_bytes());
    assert!(app.dispatch(&mut session, 70, &[], 226).is_err());
    let result = app.dispatch(&mut session, 46, &[], 226).unwrap();
    let mut clear_info = [0; 9];
    clear_info[1..5].copy_from_slice(&6000_u32.to_le_bytes());
    assert_eq!(result, [a(46, [1]), n(34, clear_info), n(35, [0; 257])]);
    assert_eq!(
        app.dispatch(&mut session, 69, &[], 226).unwrap(),
        [a(69, [1])]
    );
    let mut selection = vec![1];
    selection.extend([255; 16]);
    assert_eq!(
        app.dispatch(&mut session, 70, &[], 226).unwrap(),
        [a(70, selection)]
    );
    let (invalid, facts) =
        crate::diagnostics::observe(|| app.dispatch(&mut session, 71, &[1, 0], 226));
    assert!(invalid.is_err());
    assert_ne!(facts.operation, Some("fixed_reply"));
    let mut cards = vec![1];
    cards.extend([255, 255, 0, 0].repeat(8));
    let (confirmed, facts) =
        crate::diagnostics::observe(|| app.dispatch(&mut session, 71, &[0, 0], 226));
    assert_eq!(confirmed.unwrap(), [a(71, cards.clone())]);
    assert_eq!(facts.operation, Some("fixed_reply"));
    assert_eq!(facts.commits, 0);
    assert_eq!(
        wire::rejected(71, &[1, 0]),
        [a(71, [[0, 19, 0].as_slice(), &cards[1..]].concat())]
    );
    assert_eq!(
        app.dispatch(&mut session, 71, &[0, 0], 226).unwrap(),
        [a(71, cards)]
    );
    // 空奖单确认后仍能回收掉落，重连不得再次领取。
    let collected = app.dispatch(&mut session, 43, &pickup, 227).unwrap();
    assert_eq!(collected[0], a(43, [1]));
    assert_eq!(u32at(&collected[1].body, 0).unwrap(), u32at(&pickup, 0).unwrap());

    let (mut session, town) = login(&app, 11, 1);
    assert!(town.contains(&clear_progress));
    app.dispatch(&mut session, 15, &[0; 4], 300).unwrap();
    let resumed = app.dispatch(&mut session, 16, &request, 300).unwrap();
    assert_eq!(resumed[2], next[1]);
    assert!(app.dispatch(&mut session, 46, &[], 300).is_err());
    let ready = app.dispatch(&mut session, 37, &[], 300).unwrap();
    assert_eq!(&ready[4..], &clear[2..4]);
    assert_eq!(u16at(&ready[3].body, 2).unwrap(), 0);
    assert_eq!(app.dispatch(&mut session, 46, &[], 300).unwrap(), result);
    assert!(app.dispatch(&mut session, 43, &pickup, 300).is_err());
    app.dispatch(&mut session, 72, &[1, 2, 1], 301).unwrap();
    assert_eq!(session.scene, Scene::Town);
    assert_eq!(receipts(), 3);
    assert!(app.db.solo_run(2, 990).unwrap().is_none());
    let reported = app.dispatch(&mut session, 33, &read_clear, 301).unwrap();
    assert_eq!(u32at(&reported[0].body, 3).unwrap(), 0);
    for (quest, gold) in [(35015, 10), (35016, 20)] {
        let body = quest_body(34, quest, 10);
        let before = app.db.assets(2).unwrap();
        let mut reply = app.dispatch(&mut session, 34, &body, 301).unwrap();
        assert_eq!(u16at(&reply[0].body, 1).unwrap(), quest);
        let paid = app.db.assets(2).unwrap();
        assert_eq!(paid.gold, before.gold + gold);
        if quest == 35015 {
            // 清图首次交付在主背包之后通知金币槽，重发只恢复快照。
            assert_eq!(reply[1].id, 13);
            assert_eq!(reply.remove(2), wire::builders::inventory::gold_update(&paid));
        }
        assert!(!reply.iter().any(|p| p.kind == 0 && p.id == 14));
        assert_eq!(app.dispatch(&mut session, 34, &body, 301).unwrap(), reply);
        assert_eq!(app.db.assets(2).unwrap(), paid);
    }
    assert!(
        app.dispatch(&mut session, 34, &quest_body(34, 35017, 10), 301)
            .is_err()
    );
    app.dispatch(&mut session, 15, &[0; 4], 302).unwrap();
    let fresh = app.dispatch(&mut session, 16, &request, 302).unwrap();
    assert_ne!(session.solo.as_ref().unwrap().id, original_run);
    app.dispatch(&mut session, 37, &[], 302).unwrap();
    app.dispatch(&mut session, 39, &death_request(&fresh[2]), 302)
        .unwrap();
    let next = app.dispatch(&mut session, 45, &walk, 302).unwrap();
    app.dispatch(&mut session, 37, &[], 302).unwrap();
    let mut silent = death_request(&next[1]);
    silent.resize(70, 0);
    silent[68] = 7;
    let cleared_silently = app.dispatch(&mut session, 39, &silent, 302).unwrap();
    assert_eq!(cleared_silently.last(), Some(&n(31, [0])));
    assert_eq!(app.db.progress(2, 17).unwrap().completed, 1);
    app.dispatch(&mut session, 3, &[1], 302).unwrap();
    assert!(app.db.solo_run(2, 990).unwrap().is_some());
    let (mut session, _) = login(&app, 11, 1);
    app.dispatch(&mut session, 15, &[0; 4], 303).unwrap();
    app.dispatch(&mut session, 42, &[], 303).unwrap();
    assert_eq!(session.scene, Scene::Town);
    assert!(app.db.solo_run(2, 990).unwrap().is_none());

    app.dispatch(&mut session, 15, &[0; 4], 304).unwrap();
    app.dispatch(&mut session, 16, &request, 304).unwrap();
    app.dispatch(&mut session, 37, &[], 304).unwrap();
    app.dispatch(&mut session, 40, &[], 304).unwrap();
    let deadline = session.solo_death_deadline().unwrap();
    assert_eq!(
        app.dispatch(&mut session, 40, &[], deadline - 1).unwrap(),
        [a(40, [1])]
    );
    assert_eq!(session.solo_death_deadline(), Some(deadline));
    assert!(
        app.expire_solo_death(&mut session, deadline - 1)
            .unwrap()
            .is_none()
    );
    assert!(app.dispatch(&mut session, 41, &target, deadline).is_err());
    db.execute_batch("CREATE TRIGGER fail_timeout BEFORE DELETE ON solo_runs BEGIN SELECT RAISE(ABORT,'retry'); END;").unwrap();
    assert!(app.expire_solo_death(&mut session, deadline).is_err());
    assert!(session.solo.as_ref().unwrap().dead);
    db.execute_batch("DROP TRIGGER fail_timeout;").unwrap();
    let returned = app
        .expire_solo_death(&mut session, deadline + 1)
        .unwrap()
        .unwrap();
    assert!(
        returned
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 3)
    );
    assert!(returned.iter().all(|packet| packet.kind == 0));
    assert_eq!(session.scene, Scene::Town);
    let mut updates = app.quest_snapshots(2).unwrap().to_vec();
    updates.push(app.solo_permissions(&session).unwrap());
    assert!(returned.ends_with(&updates));
    assert!(
        app.expire_solo_death(&mut session, deadline + 2)
            .unwrap()
            .is_none()
    );
    assert!(app.db.solo_run(2, 990).unwrap().is_none());
    assert_eq!(app.db.assets(2).unwrap().revival_coins, 1);
    drop(db);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let assets = app.db.assets(2).unwrap();
    assert_eq!((assets.gold, assets.items[0].quantity), (30, 4));
    assert!(app.db.progress(2, 16).unwrap().claimed);
    assert_eq!(app.db.progress(2, 17).unwrap().completed, 1);
    assert_eq!(app.db.assets(3).unwrap(), other_assets);
    assert_eq!(app.db.progress(3, 15).unwrap().completed, 0);
    drop(app);
    for path in [database, items, dungeon, milestones] {
        std::fs::remove_file(path).unwrap();
    }
}

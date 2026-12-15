use super::*;
#[test]
fn solo_kill_awards_experience_and_quest_progress_in_one_checkpoint() {
    use game::Repository;

    const ID: u32 = 998;
    let dir = std::env::temp_dir().join(format!("s9a5-kill-exp-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let database = dir.join("kill.sqlite");
    let catalog_file = dir.join("catalog.json");
    let dungeon = dir.join("dungeon.json");
    let milestones = dir.join("milestones.json");
    let mut catalog: resources::Catalog =
        serde_json::from_slice(include_bytes!("../../../../../resources/catalog.json")).unwrap();
    catalog.experience = (0..110).map(|step| step * 100).collect();
    std::fs::write(&catalog_file, serde_json::to_vec(&catalog).unwrap()).unwrap();
    std::fs::write(
        &dungeon,
        br#"{"id":998,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":1100,"monsters":[{"ordinal":1,"template":7300,"level":1},
            {"ordinal":2,"template":7301,"level":1,"boss":true}]}]}"#,
    )
    .unwrap();
    std::fs::write(
        &milestones,
        br#"[{"id":15,"name":"Boss","target":1,"client_quest":35015,"gold":1,
        "solo":{"kind":"kill","dungeon":998,"monster":7301}}]"#,
    )
    .unwrap();
    let mut app = App::fixture_from_config(&Config {
        database: database.clone(),
        catalog: Some(catalog_file.clone()),
        milestones: Some(milestones.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    })
    .unwrap();
    let room = &mut app.resources.solo_dungeons.get_mut(&ID).unwrap()[0].rooms[0];
    for actor in &mut std::sync::Arc::make_mut(room).monsters {
        actor.experience = 250;
    }
    let (mut session, _) = login(&app, 11, 0);
    let mut quest = 31u16.to_le_bytes().to_vec();
    quest.extend(35015u16.to_le_bytes());
    app.dispatch(&mut session, 31, &quest, 100).unwrap();
    app.dispatch(&mut session, 15, &[0; 4], 100).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&ID.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 100).unwrap();
    app.dispatch(&mut session, 37, &[], 101).unwrap();
    let report = |index, owner: u16| {
        let mut body = u32::from(session.solo.as_ref().unwrap().keys()[index])
            .to_le_bytes()
            .to_vec();
        body.extend(owner.to_le_bytes());
        body
    };
    let anonymous = report(0, u16::MAX);
    let attributed = report(1, 1);
    let before = app.db.get(1).unwrap();
    let packets = app.dispatch(&mut session, 39, &anonymous, 102).unwrap();
    assert!(
        !packets
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 37)
    );
    assert_eq!(app.db.get(1).unwrap().experience, before.experience);

    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_growth AFTER UPDATE OF state ON characters
        BEGIN SELECT RAISE(ABORT,'experience rollback'); END;",
    )
    .unwrap();
    let checkpoint = session.solo.clone();
    let error = app
        .dispatch(&mut session, 39, &attributed, 103)
        .unwrap_err();
    assert!(format!("{error:#}").contains("experience rollback"));
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.solo_run(1, ID).unwrap(), checkpoint);
    assert_eq!(app.db.get(1).unwrap().experience, before.experience);
    assert_eq!(app.db.progress(1, 15).unwrap().completed, 0);
    sql.execute_batch("DROP TRIGGER fail_growth").unwrap();

    let packets = app.dispatch(&mut session, 39, &attributed, 104).unwrap();
    let notice = &packets
        .iter()
        .find(|packet| packet.kind == 0 && packet.id == 37)
        .unwrap()
        .body;
    assert_eq!(notice[0], 3);
    assert_eq!(notice[1..9], 250u64.to_le_bytes());
    assert_eq!(session.level(), Some(3));
    assert_eq!(app.db.progress(1, 15).unwrap().completed, 1);
    let packets = app.dispatch(&mut session, 39, &attributed, 105).unwrap();
    assert!(
        !packets
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 37)
    );
    assert_eq!(app.db.get(1).unwrap().experience, Some(250));
    drop(app);
    drop(sql);
    for file in [catalog_file, dungeon, milestones, database] {
        std::fs::remove_file(file).unwrap();
    }
    std::fs::remove_dir(dir).unwrap();
}

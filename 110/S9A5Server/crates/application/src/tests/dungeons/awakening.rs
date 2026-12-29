use super::*;

#[test]
fn muse_awakening_waits_for_six_targets_before_switching_layer() -> anyhow::Result<()> {
    use resources::dungeons::Layer;

    for early in [true, false] {
        // 只保留一觉迷宫末两格。左门可通行，不能因缺少相邻格而误判折返失败。
        let path = std::env::temp_dir()
            .join(format!("awakening-{}.json", crate::session::Session::serial()));
        std::fs::write(
            &path,
            br#"{"id":7123,"maze":80,"town":39,"area":0,"allow_backtracking":true,"rooms":[
                {"cell":[6,0],"map":100008905},
                {"cell":[7,0],"map":100008906,"monsters":[
                    {"ordinal":0,"template":7,"level":1,"boss":true}]}]}"#,
        )?;
        let loaded = App::fixture_from_config(&Config {
            database: ":memory:".into(),
            solo_dungeon: Some(SoloConfig::File(path.clone())),
            ..Config::default()
        });
        std::fs::remove_file(path)?;
        let mut app = loaded?;
        let route = &mut app.resources.solo_dungeons.get_mut(&7123).unwrap()[0];
        assert_eq!(route.destination(1, [6, 0]), Some(0));
        let room = std::sync::Arc::make_mut(&mut route.rooms[1]);
        let boss = room.monsters.pop().unwrap();
        room.monsters = (0..6)
            .map(|ordinal| {
                let mut actor = boss.clone();
                actor.ordinal = ordinal;
                actor.boss = false;
                actor
            })
            .collect();
        room.layers.push(Layer {
            map: 100008696,
            monsters: vec![boss],
            key_offset: 6,
            object_rewards: vec![],
        });
        let enter = |now| -> anyhow::Result<_> {
            let (mut s, _) = login(&app, 11, 0);
            let mut entry = [0; 25];
            entry[..4].copy_from_slice(&7123u32.to_le_bytes());
            app.dispatch(&mut s, 15, &[0; 4], now)?;
            app.dispatch(&mut s, 16, &entry, now)?;
            let loaded = app.dispatch(&mut s, 37, &[], now)?;
            Ok((s, loaded))
        };
        let (mut s, _) = enter(3)?;
        let mut change = [0; 11];
        change[0] = 7;
        app.dispatch(&mut s, 45, &change, 4)?;
        app.dispatch(&mut s, 37, &[], 5)?;
        change[10] = 1;
        if early {
            assert_eq!(app.dispatch(&mut s, 45, &change, 6)?, [a(45, [1])]);
        }

        let keys = s.solo.as_ref().unwrap().keys().to_vec();
        assert_eq!(keys.len(), 6);
        let mut replies = Vec::new();
        // 重复确认一个目标不能代替第六个。
        for key in std::iter::once(keys[0]).chain(keys.iter().copied()) {
            let mut death = u32::from(key).to_le_bytes().to_vec();
            death.extend(1u16.to_le_bytes());
            replies = app.dispatch(&mut s, 39, &death, 7)?;
            assert_eq!(replies[0], a(39, [1]));
            assert!(!replies.iter().any(|p| p.id == 31));
            if key != keys[5] || !early {
                assert!(!replies.iter().any(|p| p.id == 29));
                assert_eq!(s.solo.as_ref().unwrap().current_map(), 100008906);
            }
        }
        if !early {
            let before = s.solo.clone();
            let mut left = [0; 11];
            left[0] = 6;
            assert!(app.dispatch(&mut s, 45, &left, 8).is_err());
            assert_eq!(s.solo, before);
            assert_eq!(app.db.solo_run(1, 7123)?, before);
            let (resumed, loaded) = enter(9)?;
            s = resumed;
            assert_eq!(s.solo.as_ref().unwrap().current_map(), 100008906);
            let mut restored = loaded.iter().filter(|p| p.id == 38)
                .map(|p| u16at(&p.body, 0)).collect::<anyhow::Result<Vec<_>>>()?;
            restored.sort_unstable();
            let mut expected = keys;
            expected.sort_unstable();
            assert_eq!(restored, expected);
            replies = app.dispatch(&mut s, 45, &change, 9)?;
        }
        let mut maps = replies.iter().filter(|p| p.id == 29);
        assert_eq!(u32at(&maps.next().unwrap().body, 32)?, 100008696);
        assert!(maps.next().is_none());
        app.dispatch(&mut s, 37, &[], 10)?;
        assert_eq!(s.solo.as_ref().unwrap().current_map(), 100008696);
        assert_eq!(app.db.solo_run(1, 7123)?, s.solo);
    }
    Ok(())
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_hunter_awakening_retires_scripted_actors_and_commits_stage() {
    use game::Repository;
    const TRIAL: u32 = 100003947;
    const FINAL: u16 = 22611;
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database = std::env::temp_dir().join(format!(
        "s9a5-hunter-awakening-{}.sqlite",
        std::process::id()
    ));
    config.database = database.clone();
    config.solo_dungeon = None;
    let mut app = App::fixture_from_config(&config).unwrap();
    let role_id = 4;
    let slot = 3;
    let history = app.wire.characters[slot]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let count = u32at(&history.body, 0).unwrap() + 2;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(3514u32.to_le_bytes());
    history.body.extend(3678u32.to_le_bytes());
    app.db
        .change(role_id, |role| {
            assert_eq!((role.job, role.grow), (16, 3));
            role.edit(&app.resources.catalog, 1, 1000, 20)
        })
        .unwrap();
    for id in 22608..=FINAL {
        assert!(
            app.resources.quests.native_quests.get(id).is_some(),
            "原始任务 {id} 未载入"
        );
    }
    let (mut session, _) = login(&app, 11, slot as u16);
    let visit = |session: &mut crate::session::Session, town: u32, area: u32| {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend([1, 0, 1, 0, 0]);
        app.dispatch(session, 36, &body, 1).unwrap()
    };
    let quest = |session: &mut crate::session::Session, op: u16, id: u16| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.resize(
            match op {
                33 => 9,
                34 => 10,
                _ => 4,
            },
            0,
        );
        app.dispatch(session, op, &body, 1)
    };
    assert!(
        app.resources
            .town_shops
            .has_npc((6, 0), 110, &[3514, 3678], 59)
    );
    visit(&mut session, 6, 0);
    assert!(quest(&mut session, 31, 22609).is_err());
    for op in [31, 33, 34] {
        assert_eq!(quest(&mut session, op, 22608).unwrap()[0].body[0], 1);
    }
    quest(&mut session, 31, 22609).unwrap();
    visit(&mut session, 194, 65);
    assert!(
        app.dispatch(&mut session, 15, &367u32.to_le_bytes(), 1)
            .is_err()
    );
    for op in [33, 34] {
        quest(&mut session, op, 22609).unwrap();
    }
    quest(&mut session, 31, 22610).unwrap();
    let open = |session: &mut crate::session::Session| {
        visit(session, 194, 65);
        app.dispatch(session, 15, &367u32.to_le_bytes(), 1).unwrap();
        let mut enter = [0; 25];
        enter[..4].copy_from_slice(&TRIAL.to_le_bytes());
        enter[16..20].copy_from_slice(&22610u32.to_le_bytes());
        app.dispatch(session, 16, &enter, 1).unwrap()
    };
    open(&mut session);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let mut move_room = [0; 11];
    move_room[0] = 1;
    let moved = app.dispatch(&mut session, 45, &move_room, 1).unwrap();
    assert_eq!(u32at(&moved[1].body, 32).unwrap(), 100012076);
    let keys = session.solo.as_ref().unwrap().keys().to_vec();
    assert_eq!(keys.len(), 2);
    let report = |key: u16, reporter: u16, reason| {
        let mut body = [0; 70];
        body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
        body[4..6].copy_from_slice(&reporter.to_le_bytes());
        body[68] = reason;
        body
    };
    let retire = report(keys[0], u16::MAX, 7);
    assert!(app.dispatch(&mut session, 39, &retire, 2).is_err());
    app.dispatch(&mut session, 37, &[], 2).unwrap();
    // flag 7 决定无奖励，角色本人上报同样有效。重报普通死亡也不补发奖励。
    let retired = app
        .dispatch(&mut session, 39, &report(keys[0], role_id, 7), 2)
        .unwrap();
    assert_eq!(retired[0], a(39, [1]));
    assert_eq!(u16at(&retired[1].body, 2).unwrap(), 0);
    let before = session.solo.clone();
    assert!(before.as_ref().unwrap().defeated_actor(keys[0]));
    let repeated = app
        .dispatch(&mut session, 39, &report(keys[0], role_id, 0), 2)
        .unwrap();
    assert_eq!(repeated[0], a(39, [1]));
    assert_eq!(u16at(&repeated[1].body, 2).unwrap(), 0);
    assert_eq!(session.solo, before);
    assert!(session.solo.as_ref().unwrap().cleared.is_none());
    let (mut session, _) = login(&app, 11, slot as u16);
    assert_eq!(open(&mut session)[2], moved[1]);
    app.dispatch(&mut session, 37, &[], 2).unwrap();
    app.dispatch(&mut session, 39, &retire, 2).unwrap();
    let cleared = app
        .dispatch(&mut session, 39, &report(keys[1], u16::MAX, 7), 2)
        .unwrap();
    assert!(cleared.contains(&n(31, [0])));
    assert_eq!(u16at(&cleared[1].body, 2).unwrap(), 0);
    app.dispatch(&mut session, 46, &[], 2).unwrap();
    app.dispatch(&mut session, 72, &[1, 0, 1], 2).unwrap();
    quest(&mut session, 34, 22610).unwrap();
    for op in [31, 33] {
        quest(&mut session, op, FINAL).unwrap();
    }
    let sql = rusqlite::Connection::open(&database).unwrap();
    let before = app.db.assets(role_id).unwrap();
    let quests = &app.resources.quests.native_quests;
    let final_quest = quests.get(FINAL).unwrap();
    let progress_id = final_quest.progress.id;
    // 模拟曲线变更后的旧档。交付有经验奖励，但现有累计值已经超过新上限。
    let cap = *app.resources.catalog.experience.last().unwrap();
    let level = final_quest.level.0;
    assert!(quests.experience(final_quest, level).unwrap() > 0);
    let original = app.db.change(role_id, |role| {
        role.level = level;
        role.experience = Some(cap + 1);
        role.skills.clear();
        role.edit(&app.resources.catalog, 1, 1000, 20)?;
        Ok(role.clone())
    }).unwrap();
    session.refresh_role(original.clone());
    let notice = wire::character::experience(&original, &app.resources.catalog).unwrap();
    assert_eq!(&notice.body[1..9], &cap.to_le_bytes());
    sql.execute_batch(
        "CREATE TRIGGER reject_awakening AFTER UPDATE ON characters
        WHEN NEW.id=4 BEGIN SELECT RAISE(ABORT,'awakening rollback'); END;",
    )
    .unwrap();
    let error = quest(&mut session, 34, FINAL).unwrap_err();
    assert!(
        format!("{error:#}").contains("awakening rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.get(role_id).unwrap().stage, 1);
    assert_eq!(app.db.get(role_id).unwrap().experience, Some(cap + 1));
    assert_eq!(app.db.assets(role_id).unwrap(), before);
    assert!(!app.db.progress(role_id, progress_id).unwrap().claimed);
    sql.execute_batch("DROP TRIGGER reject_awakening").unwrap();
    let outcome = quest(&mut session, 34, FINAL).unwrap();
    let ack = outcome
        .iter()
        .find(|packet| packet.kind == 1 && packet.id == 34)
        .unwrap();
    assert_eq!(&ack.body[8..11], &[0, 2, 2]);
    assert_eq!(u32at(&ack.body, 4).unwrap(), 0);
    let notice = outcome.iter().find(|packet| packet.id == 37).unwrap();
    assert_eq!(&notice.body[1..9], &cap.to_le_bytes());
    assert!(outcome.iter().any(|packet| packet.id == 19));
    let awakened = app.db.get(role_id).unwrap();
    assert_eq!(awakened.stage, 2);
    assert_eq!(awakened.experience, Some(cap));
    assert_eq!(
        usize::from(awakened.level),
        app.resources.catalog.experience.len()
    );
    assert_eq!(
        (awakened.bonus_sp, awakened.bonus_tp),
        (original.bonus_sp, original.bonus_tp)
    );
    assert!(awakened.skills.iter().any(|skill| {
        skill.floor > 0
            && !original
                .skills
                .iter()
                .any(|old| old.id == skill.id && old.floor >= skill.floor)
    }));
    let after = app.db.assets(role_id).unwrap();
    assert!(app.db.progress(role_id, progress_id).unwrap().claimed);
    let (_, entered) = login(&app, 11, slot as u16);
    assert!(
        entered.contains(&wire::character::skill_book(&awakened, &app.resources.catalog).unwrap())
    );
    let repeated = quest(&mut session, 34, FINAL).unwrap();
    assert!(!repeated.iter().any(|packet| packet.id == 37));
    assert_eq!(app.db.get(role_id).unwrap().experience, Some(cap));
    assert_eq!(app.db.assets(role_id).unwrap(), after);
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_hunter_third_awakening_switches_layer_and_commits_stage() {
    use crate::tests::dispatch;
    use game::Repository;
    const TRIAL: u32 = 100003949;
    const FINAL: u16 = 22619;
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database =
        std::env::temp_dir().join(format!("s9a5-hunter-third-{}.sqlite", std::process::id()));
    config.database = database.clone();
    config.solo_dungeon = None;
    let mut app = App::fixture_from_config(&config).unwrap();
    let (role, slot) = (4, 3);
    let history = app.wire.characters[slot]
        .town
        .iter_mut()
        .find(|packet| packet.id == 342)
        .unwrap();
    let count = u32at(&history.body, 0).unwrap() + 2;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    for id in [3514u32, 12422] {
        history.body.extend(id.to_le_bytes());
    }
    app.db
        .change(role, |role| role.edit(&app.resources.catalog, 2, 1000, 20))
        .unwrap();
    for id in 22616..=FINAL {
        assert!(
            app.resources.quests.native_quests.get(id).is_some(),
            "原始任务 {id} 未载入"
        );
    }
    let visit = |session: &mut crate::session::Session, town: u32, area: u32| {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend([1, 0, 1, 0, 0]);
        app.dispatch(session, 36, &body, 1).unwrap();
    };
    let quest = |session: &mut crate::session::Session, op: u16, id: u16| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.resize(
            match op {
                33 => 9,
                34 => 10,
                _ => 4,
            },
            0,
        );
        app.dispatch(session, op, &body, 1)
            .unwrap_or_else(|error| panic!("任务 {id} C{op}: {error:#}"))
    };
    let (mut session, _) = login(&app, 11, slot as u16);
    assert!(
        app.resources
            .town_shops
            .has_npc((17, 1), 110, &[3514, 12422], 154)
    );
    visit(&mut session, 17, 1);
    for op in [31, 33, 34] {
        quest(&mut session, op, 22616);
    }
    quest(&mut session, 31, 22617);
    visit(&mut session, 195, 65);
    for op in [33, 34] {
        quest(&mut session, op, 22617);
    }
    quest(&mut session, 31, 22618);
    let open = |session: &mut crate::session::Session| {
        visit(session, 195, 65);
        app.dispatch(session, 15, &368u32.to_le_bytes(), 1).unwrap();
        let mut enter = [0; 25];
        enter[..4].copy_from_slice(&TRIAL.to_le_bytes());
        enter[16..20].copy_from_slice(&22618u32.to_le_bytes());
        app.dispatch(session, 16, &enter, 1).unwrap()
    };
    open(&mut session);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let mut move_room = [0; 11];
    move_room[0] = 1;
    let moved = app.dispatch(&mut session, 45, &move_room, 1).unwrap();
    assert_eq!(u32at(&moved[1].body, 32).unwrap(), 100012080);
    let base_keys = session.solo.as_ref().unwrap().keys().to_vec();
    let report = |key: u16| {
        let mut body = [0; 70];
        body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
        body[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
        body[68] = 7;
        body
    };
    move_room[10] = 1;
    assert!(app.dispatch(&mut session, 45, &move_room, 1).is_err());
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let retired = app
        .dispatch(&mut session, 39, &report(base_keys[0]), 1)
        .unwrap();
    assert_eq!(retired[0], a(39, [1]));
    assert_eq!(u16at(&retired[1].body, 2).unwrap(), 0);
    assert!(app.dispatch(&mut session, 46, &[], 1).is_err());
    let layered = app.dispatch(&mut session, 45, &move_room, 1).unwrap();
    assert_eq!(u32at(&layered[1].body, 32).unwrap(), 100012083);
    assert_eq!(layered[1].body[2], 1);
    assert_eq!(
        app.dispatch(&mut session, 45, &move_room, 1).unwrap(),
        [a(45, [1])]
    );
    let layer_key = session.solo.as_ref().unwrap().keys()[0];
    assert!(!base_keys.contains(&layer_key));
    let (mut session, _) = login(&app, 11, slot as u16);
    // 重进副本先建基础房，地图和演员仍来自存档所在层。
    let mut resumed = layered[1].clone();
    resumed.body[2] = 0;
    assert_eq!(open(&mut session)[2], resumed);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    assert!(
        app.dispatch(&mut session, 39, &report(base_keys[0]), 1)
            .is_err()
    );
    let clear = app
        .dispatch(&mut session, 39, &report(layer_key), 1)
        .unwrap();
    assert!(clear.contains(&n(31, [0])));
    app.dispatch(&mut session, 46, &[], 1).unwrap();
    app.dispatch(&mut session, 72, &[1, 0, 1], 1).unwrap();
    quest(&mut session, 34, 22618);
    quest(&mut session, 31, FINAL);
    quest(&mut session, 33, FINAL);
    // 已完成目标但尚未交付。两项被动和两级主动仍需 45 + 80 + 200 + 100 SP。
    let buy = [0, 3, 94, 0, 0, 1, 98, 0, 0, 1, 101, 0, 0, 2, 0];
    let learned = dispatch(&app, &mut session, 29, &buy);
    let ack = &learned[0].body;
    assert_eq!(u16at(ack, 2).unwrap(), 575);
    let before = app.db.get(role).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_skill_grant AFTER UPDATE ON characters
         WHEN NEW.id=4 BEGIN SELECT RAISE(ABORT,'skill grant rollback'); END;",
    )
    .unwrap();
    let mut claim = [0; 10];
    claim[..2].copy_from_slice(&34u16.to_le_bytes());
    claim[2..4].copy_from_slice(&FINAL.to_le_bytes());
    let error = app.dispatch(&mut session, 34, &claim, 1).unwrap_err();
    assert!(format!("{error:#}").contains("skill grant rollback"));
    let rolled_back = app.db.get(role).unwrap();
    assert_eq!(rolled_back.skills, before.skills);
    assert_eq!(rolled_back.points(&app.resources.catalog).unwrap(), (575, 20));
    assert_eq!(session.role.as_ref().unwrap().stage, 2);
    let progress = resources::quests::quest_progress_id(FINAL);
    assert!(!app.db.progress(role, progress).unwrap().claimed);
    sql.execute_batch("DROP TRIGGER reject_skill_grant").unwrap();
    drop(sql);
    let claimed = quest(&mut session, 34, FINAL);
    let awakened = app.db.get(role).unwrap();
    assert_eq!(awakened.stage, 3);
    let catalog = &app.resources.catalog;
    assert_eq!(awakened.points(catalog).unwrap(), (925, 20));
    for (id, floor, level, slot) in [
        (94, 1, 2, ack[7]),
        (98, 1, 2, ack[12]),
        (101, 6, 6, ack[17]),
    ] {
        let row = awakened.skills.iter().find(|r| r.id == id).unwrap();
        assert_eq!(
            (row.floor, row.level, row.slot),
            (floor, level, u16::from(slot))
        );
    }
    let book = wire::character::skill_book(&awakened, catalog).unwrap();
    assert!(claimed.contains(&book));
    let resources_after = app.db.assets(role).unwrap();
    assert!(
        quest(&mut session, 34, FINAL)
            .iter()
            .any(|packet| packet.kind == 1 && packet.id == 34 && packet.body[0] == 1)
    );
    assert_eq!(app.db.assets(role).unwrap(), resources_after);
    assert_eq!(app.db.get(role).unwrap().skills, awakened.skills);
    let (mut rejoined, packets) = login(&app, 11, slot as u16);
    assert!(packets.contains(&book));
    let refund = [0, 2, 94, 0, 1, 1, 98, 0, 1, 1, 0];
    let refunded = dispatch(&app, &mut rejoined, 29, &refund);
    assert_eq!(u16at(&refunded[0].body, 2).unwrap(), 1000);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

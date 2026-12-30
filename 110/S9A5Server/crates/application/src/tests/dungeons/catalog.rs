use super::*;
#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_discovers_original_routes_without_selector_configuration() {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })
    .unwrap();
    let former = [
        (3, 0, 38, 2),
        (3, 1, 38, 2),
        (5, 0, 38, 2),
        (5, 1, 38, 2),
        (6, 1, 38, 2),
        (9, 0, 38, 2),
        (9, 1, 38, 2),
        (7, 1, 38, 2),
        (8, 1, 38, 2),
        (1000, 1, 38, 2),
        (1000, 2, 38, 2),
        (11, 0, 40, 7),
        (11, 3, 40, 7),
        (12, 4, 40, 7),
        (13, 2, 40, 7),
        (100002885, 0, 140, 1),
        (100002886, 0, 140, 1),
        (100002887, 0, 140, 1),
        (100002889, 0, 140, 1),
        (100002890, 0, 140, 1),
        (100002891, 0, 140, 1),
        (100002896, 0, 140, 1),
        (100002897, 0, 140, 1),
        (100002898, 0, 140, 1),
        (100002899, 0, 140, 1),
        (100002901, 0, 140, 1),
        (100002903, 0, 140, 1),
        (100002906, 0, 140, 1),
        (100002907, 0, 140, 1),
        (100002908, 0, 140, 1),
        (100002910, 0, 140, 1),
        (100002912, 0, 140, 1),
        (100002914, 0, 140, 1),
        (100002916, 0, 140, 1),
        (100002918, 0, 140, 1),
        (100002921, 0, 140, 1),
        (100002922, 0, 140, 1),
        (100002924, 0, 140, 1),
        (100002925, 0, 140, 1),
        (100002926, 0, 140, 1),
        (100002928, 0, 140, 1),
        (100002930, 0, 140, 1),
        (100002932, 0, 140, 1),
        (100003220, 0, 162, 1),
        (100003221, 0, 162, 1),
        (100003947, 0, 194, 65),
        (100003949, 0, 195, 65),
    ];
    let routes = app
        .resources
        .solo_dungeons
        .values()
        .flatten()
        .filter(|route| route.tutorial.is_none())
        .map(|route| (route.id, route.maze, route.town, route.area))
        .collect::<std::collections::BTreeSet<_>>();
    let missing = former
        .iter()
        .filter(|route| !routes.contains(*route))
        .collect::<Vec<_>>();
    eprintln!("发现 {} 条路线，旧样本缺失 {missing:?}", routes.len());
    assert!(missing.is_empty() && routes.len() > former.len());
    assert!(app.resources.catalog.island_entrance.allows(100, &[], &[]));
    assert!(!app.resources.catalog.island_entrance.allows(99, &[], &[]));
    assert!(!app.resources.catalog.island_entrance.allows_channel_entry(100, &[21284], &[]));
    assert!(!app.resources.catalog.island_entrance.allows_channel_entry(110, &[], &[21284]));
    assert!(app.resources.catalog.island_entrance.allows_channel_entry(110, &[21284], &[]));
    assert!(app.quest_progress_ids().any(|id| id == resources::quests::quest_progress_id(21284)));
    assert_eq!(app.resources.catalog.island_entrance.gate, 330);

    let (mut session, _) = login(&app, 11, 3);
    let route = app
        .resources
        .solo_dungeons
        .values()
        .flatten()
        .find(|route| {
            route.tutorial.is_none()
                && route.story_quest().is_none()
                && !route.has_entry_quests()
                && route.minimum_level <= 110
                && !former.contains(&(route.id, route.maze, route.town, route.area))
        })
        .expect("需要一条可直接进入的新资源路线");
    let mut travel = [0; 13];
    travel[..4].copy_from_slice(&route.town.to_le_bytes());
    travel[4..8].copy_from_slice(&route.area.to_le_bytes());
    app.dispatch(&mut session, 36, &travel, 100).unwrap();
    app.dispatch(&mut session, 15, &0u32.to_le_bytes(), 101)
        .unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&route.id.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 102).unwrap();
    assert_eq!(session.solo.as_ref().unwrap().dungeon_id(), route.id);
    assert_eq!(
        session.solo.as_ref().unwrap().current_map(),
        route.rooms[0].map
    );
    assert!(
        app.dispatch(&mut session, 37, &[], 103)
            .unwrap()
            .contains(&a(37, [1]))
    );
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_ordinary_after_story_uses_original_maze_on_resume_and_exit() -> anyhow::Result<()> {
    use resources::dungeons::PvfDungeon;
    let route = |maze| {
        SoloConfig::Pvf(PvfDungeon {
            id: 5,
            town: 38,
            area: 2,
            selection: 0,
            maze,
            drops: Default::default(),
            clear_experience: None,
        })
    };
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        solo_dungeon: Some(SoloConfig::Routes(vec![route(0), route(1)])),
        ..Config::default()
    })?;
    let variants = &app.resources.solo_dungeons[&5];
    let quest = variants[0].story_quest().unwrap();
    assert_eq!(variants[1].story_quest(), None);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5u32.to_le_bytes());
    let select = || -> anyhow::Result<_> {
        let (mut s, _) = login(&app, 11, 3);
        let mut travel = [0; 13];
        travel[..4].copy_from_slice(&38u32.to_le_bytes());
        travel[4..8].copy_from_slice(&2u32.to_le_bytes());
        app.dispatch(&mut s, 36, &travel, 100)?;
        app.dispatch(&mut s, 15, &2u32.to_le_bytes(), 101)?;
        assert_eq!(s.solo_choices(), [5]);
        Ok(s)
    };
    let mut s = select()?;
    let character = s.selected.unwrap();
    let mut invalid = entry;
    invalid[4] = 1;
    assert!(app.dispatch(&mut s, 16, &invalid, 102).is_err());
    invalid = entry;
    invalid[16..20].copy_from_slice(&quest.to_le_bytes());
    assert!(app.dispatch(&mut s, 16, &invalid, 102).is_err());
    assert!(app.db.solo_run(character, 5)?.is_none());
    let packets = app.dispatch(&mut s, 16, &entry, 102)?;
    assert_eq!(packets[1].body[7], 1);
    assert_eq!(u32at(&packets[2].body, 32)?, variants[1].rooms[0].map);
    app.dispatch(&mut s, 37, &[], 103)?;
    let first = s.solo.take().unwrap();
    assert_eq!(first.maze(), Some(1));
    assert!(first.loaded);
    drop(s);
    let mut s = select()?;
    let resumed = app.dispatch(&mut s, 16, &entry, 104)?;
    assert_eq!(resumed[1].body[7], 1);
    let run = s.solo.as_ref().unwrap();
    assert_eq!(
        (run.id, run.maze(), run.current_map(), run.keys()),
        (first.id, first.maze(), first.current_map(), first.keys())
    );
    app.dispatch(&mut s, 37, &[], 105)?;
    app.dispatch(&mut s, 42, &[], 106)?;
    assert_eq!(s.scene, Scene::Town);
    assert!(s.solo.is_none() && app.db.solo_run(character, 5)?.is_none());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_followup_accept_needs_claim_and_settlement() {
    use game::{Repository, dungeons::Run};
    use resources::dungeons::{PvfDungeon, SoloDungeon};
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(serde_json::from_value(serde_json::json!({"path":path})).unwrap()),
        solo_dungeon: Some(SoloConfig::Routes(
            [(12, 4), (13, 2)]
                .into_iter()
                .map(|(id, maze)| {
                    SoloConfig::Pvf(PvfDungeon {
                        id,
                        maze,
                        town: 40,
                        area: 7,
                        selection: 0,
                        drops: Default::default(),
                        clear_experience: None,
                    })
                })
                .collect(),
        )),
        ..Config::default()
    })
    .unwrap();
    let (mut session, _) = login(&app, 11, 0);
    let character = session.selected.unwrap();
    let previous = &app
        .resources
        .quests
        .native_quests
        .get(3169)
        .unwrap()
        .progress;
    let next = app.resources.quests.native_quests.get(3170).unwrap();
    let role = app
        .db
        .change(character, |role| {
            role.level = next.level.0;
            role.experience = Some(app.resources.catalog.experience[usize::from(role.level - 1)]);
            role.skills.clear();
            Ok(role.clone())
        })
        .unwrap();
    session.refresh_role(role);
    let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
        "id":12, "town":40, "area":7, "maze":4, "rooms":[{"cell":[0,0],"map":57911}]
    }))
    .unwrap();
    let mut run = Run::new(7, 100, &dungeon);
    run.loaded = true;
    run.cleared = Some(102);
    run.settled = true;
    session.scene = Scene::Solo;
    session.solo = Some(run);
    let follow = [31, 0, 0x62, 0x0c];
    assert!(app.dispatch(&mut session, 31, &follow, 106).is_err());
    app.db
        .record_progress(character, previous.id, |progress| {
            progress.accepted = true;
            progress.completed = previous.target;
            progress.claimed = true;
            Ok(())
        })
        .unwrap();
    session.solo.as_mut().unwrap().settled = false;
    assert!(app.dispatch(&mut session, 31, &follow, 107).is_err());
    session.solo.as_mut().unwrap().settled = true;
    let packets = app.dispatch(&mut session, 31, &follow, 108).unwrap();
    assert_eq!(packets[0], wire::quests::acknowledgment(31, 3170, 1));
    let progress = app.db.progress(character, next.progress.id).unwrap();
    assert!(progress.accepted && !progress.claimed && progress.completed == 0);
}

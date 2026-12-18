use super::*;
use crate::{Config, PvfConfig, SoloConfig, tests::login};
use game::inventory::{BAG_QUEST_SLOTS, Container};
use resources::dungeons::{PvfDungeon, SoloDungeon};
use wire::a;

#[test]
fn quest_progress_batch_filters_rows_and_preserves_defaults() -> Result<()> {
    let app = App::fixture(std::path::Path::new(":memory:"), None)?;
    let saved = app.db.accept_quest(1, 17, None)?;
    app.db.accept_quest(1, 18, None)?;
    app.db.accept_quest(2, 19, None)?;
    let states = app.db.quest_progress(1, [17, 19, 17, 20])?;
    assert_eq!(
        states,
        BTreeMap::from([
            (17, saved),
            (19, Progress::default()),
            (20, Progress::default()),
        ])
    );
    assert!(app.db.quest_progress(1, [])?.is_empty());
    assert!(app.db.quest_progress(u16::MAX, []).is_err());
    assert!(app.db.quest_progress(u16::MAX, [17]).is_err());
    Ok(())
}

#[test]
fn practice_return_rolls_back_when_quest_projection_fails() {
    let mut app = App::fixture(std::path::Path::new(":memory:"), None).unwrap();
    app.resources.quests.client_quests.push(1);
    let (mut session, _) = login(&app, 11, 1);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5000u32.to_le_bytes());
    app.dispatch(&mut session, 15, &5000u32.to_le_bytes(), 1)
        .unwrap();
    app.dispatch(&mut session, 16, &entry, 1).unwrap();
    app.dispatch(&mut session, 37, &[], 1).unwrap();

    let town = &mut app.wire.characters[1].town;
    let index = town
        .iter()
        .position(|packet| (packet.kind, packet.id) == (0, 342))
        .unwrap();
    let saved = town.remove(index);
    let error = app.dispatch(&mut session, 42, &[], 2).unwrap_err();
    assert_eq!(error.to_string(), "缺少基础任务完成列表");
    assert_eq!(session.scene, Scene::Training);
    assert_eq!(app.db.progress(2, 1).unwrap().completed, 0);

    app.wire.characters[1].town.insert(index, saved);
    assert!(
        app.dispatch(&mut session, 42, &[], 2)
            .unwrap()
            .contains(&a(42, [1]))
    );
    assert_eq!(session.scene, Scene::Town);
    app.dispatch(&mut session, 42, &[], 2).unwrap();
    assert_eq!(app.db.progress(2, 1).unwrap().completed, 1);
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_solo_clear_quest_ack_uses_persisted_progress() {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let database =
        std::env::temp_dir().join(format!("s9a5-solo-clear-ack-{}.sqlite", std::process::id()));
    let app = App::fixture_from_config(&Config {
        database: database.clone(),
        pvf: Some(PvfConfig { path }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 3,
            town: 38,
            area: 2,
            selection: 0,
            maze: 1,
            drops: BTreeMap::new(),
            clear_experience: None,
        })),
        ..Config::default()
    })
    .unwrap();
    let quest = app.resources.quests.native_quests.get(3145).unwrap();
    let (mut session, _) = login(&app, 11, 0);
    let run_at = |map| {
        let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
            "id": 3, "town": 38, "area": 2, "rooms": [{"cell": [0, 0], "map": map}]
        }))
        .unwrap();
        let mut run = Run::new(7, 100, &dungeon);
        run.loaded = true;
        run
    };
    session.scene = Scene::Solo;
    session.solo = Some(run_at(76126));
    let body = [33, 0, 0x49, 0x0c, 0, 0, 0, 0, 0];
    assert!(app.dispatch(&mut session, 33, &body, 101).is_err());
    session.solo.as_mut().unwrap().cleared = Some(102);
    assert!(app.dispatch(&mut session, 33, &body, 103).is_err());
    app.db.accept_quest(1, quest.progress.id, None).unwrap();
    let progress = app
        .db
        .record_progress(1, quest.progress.id, |progress| {
            progress.completed = quest.progress.target;
            Ok(())
        })
        .unwrap();
    let mut wrong_map = run_at(76125);
    wrong_map.cleared = Some(102);
    let mut wrong = session.clone();
    wrong.solo = Some(wrong_map);
    assert!(app.dispatch(&mut wrong, 33, &body, 104).is_err());
    let checkpoint = session.solo.clone();
    for now in [105, 106] {
        assert_eq!(
            app.dispatch(&mut session, 33, &body, now).unwrap(),
            [a(33, [1, 0x49, 0x0c, 0, 0, 0, 0])]
        );
    }
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.progress(1, quest.progress.id).unwrap(), progress);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_solo_quest_claim_is_scoped_and_replay_safe() {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        solo_dungeon: Some(SoloConfig::Routes(
            [
                (5, 0, 38, 2),
                (6, 1, 38, 2),
                (1000, 1, 38, 2),
                (1000, 2, 38, 2),
                (11, 3, 40, 7),
                (12, 4, 40, 7),
                (13, 2, 40, 7),
            ]
            .into_iter()
            .map(|(id, maze, town, area)| {
                SoloConfig::Pvf(PvfDungeon {
                    id,
                    maze,
                    town,
                    area,
                    selection: 0,
                    drops: BTreeMap::new(),
                    clear_experience: None,
                })
            })
            .collect(),
        )),
        ..Config::default()
    })
    .unwrap();
    assert_eq!(
        app.resources
            .quests
            .native_quests
            .get(3169)
            .unwrap()
            .complete_npc,
        Some(1250)
    );
    assert_eq!(
        app.resources
            .quests
            .native_quests
            .get(3170)
            .unwrap()
            .accept_npc,
        1250
    );
    for (slot, previous_id, id, dungeon_id, maze, map) in [
        (0, 3146, 3147, 6, 1, 76146),
        (1, 3151, 3154, 1000, 2, 76196),
        (2, 3160, 3168, 11, 3, 57894),
        (3, 21094, 3169, 12, 4, 57911),
    ] {
        let preceding = app.resources.quests.native_quests.get(previous_id).unwrap();
        let quest = app.resources.quests.native_quests.get(id).unwrap();
        let (mut session, _) = login(&app, 11, slot);
        let character = session.selected.unwrap();
        let role = app
            .db
            .change(character, |role| {
                role.level = quest.level.0;
                role.experience =
                    Some(app.resources.catalog.experience[usize::from(role.level - 1)]);
                role.skills.clear();
                Ok(role.clone())
            })
            .unwrap();
        session.refresh_role(role);
        app.db
            .record_progress(character, preceding.progress.id, |progress| {
                progress.accepted = true;
                progress.completed = preceding.progress.target;
                Ok(())
            })
            .unwrap();
        let ending = |maze, map| {
            let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
                "id":dungeon_id, "town":38, "area":2, "maze":maze,
                "rooms":[{"cell":[0,0],"map":map}],
            }))
            .unwrap();
            let mut run = Run::new(7, 100, &dungeon);
            run.loaded = true;
            run
        };
        let [low, high] = id.to_le_bytes();
        let body = [34, 0, low, high, 0xff, 0xff, 1, 0, 0xff, 0xff];
        session.scene = Scene::Solo;
        session.solo = Some(ending(maze, map));
        assert!(app.dispatch(&mut session, 34, &body, 101).is_err());
        session.solo.as_mut().unwrap().cleared = Some(102);
        assert!(app.dispatch(&mut session, 34, &body, 103).is_err());
        app.db
            .record_progress(character, quest.progress.id, |progress| {
                progress.accepted = true;
                progress.completed = quest.progress.target;
                Ok(())
            })
            .unwrap();
        assert!(app.dispatch(&mut session, 34, &body, 104).is_err());
        app.db
            .record_progress(character, preceding.progress.id, |progress| {
                progress.claimed = true;
                Ok(())
            })
            .unwrap();
        for (wrong_maze, wrong_map) in [(maze, map - 1), (0, map)] {
            let mut wrong = session.clone();
            let mut wrong_room = ending(wrong_maze, wrong_map);
            wrong_room.cleared = Some(102);
            wrong.solo = Some(wrong_room);
            assert!(app.dispatch(&mut wrong, 34, &body, 104).is_err());
        }
        let mut unavailable = session.clone();
        unavailable.solo.as_mut().unwrap().loaded = false;
        assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
        unavailable.solo.as_mut().unwrap().loaded = true;
        unavailable.solo.as_mut().unwrap().dead = true;
        assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
        let before = app.db.assets(character).unwrap();
        let response = app.dispatch(&mut session, 34, &body, 105).unwrap();
        assert_eq!(response[0], quests::acknowledgment(34, id, 0));
        assert!(
            app.db
                .progress(character, quest.progress.id)
                .unwrap()
                .claimed
        );
        let assets = app.db.assets(character).unwrap();
        if id == 3168 {
            for template in [100310840, 100310581, 100320649] {
                assert_eq!(
                    inventory::visible_bag_quantity(&assets, &app.resources.items, template),
                    inventory::visible_bag_quantity(&before, &app.resources.items, template) + 1
                );
            }
        } else if id == 3169 {
            let heart_quantity = |assets: &Assets| {
                assets
                    .items
                    .iter()
                    .filter(|item| {
                        item.template == 10164787
                            && item.position.container == Container::Bag
                            && BAG_QUEST_SLOTS.contains(&item.position.slot)
                    })
                    .map(|item| item.quantity)
                    .sum::<u32>()
            };
            assert_eq!(heart_quantity(&assets), heart_quantity(&before) + 1);
        }
        let role = app.db.get(character).unwrap();
        let response = app.dispatch(&mut session, 34, &body, 106).unwrap();
        assert_eq!(response[0], quests::acknowledgment(34, id, 0));
        assert_eq!(app.db.assets(character).unwrap(), assets);
        assert_eq!(app.db.get(character).unwrap().experience, role.experience);
    }
}

use super::*;
use crate::session::Session;
use game::Repository;
use resources::tutorial::GATE;

const ID: u32 = 100003327;
const FINISH_GUIDE: [u8; 6] = [0, 31, 0, 0, 0, 1];

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_tutorial_flow_resolves_original_jobs_and_locations() {
    use resources::{
        TownSpawn, dungeons::SoloDungeon, items::ItemCatalog, pvf::Archive, tutorial::Catalog,
    };
    let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&source).unwrap();
    let catalog = Catalog::load(&mut archive).unwrap();
    assert_eq!(catalog.get(0, 1).unwrap().dungeon, 7115);
    assert_eq!(catalog.get(2, 5).unwrap().dungeon, 7110);
    for grow in 1..=4 {
        let archer = catalog.get(16, grow).unwrap();
        assert_eq!(archer.dungeon, 100003327);
        assert_eq!(
            archer.destination,
            TownSpawn {
                town: 38,
                area: 0,
                x: 1677,
                y: 222
            }
        );
    }
    let route = catalog.get(16, 3).unwrap();
    let mut items = ItemCatalog::parse(b"[]").unwrap();
    let dungeon = SoloDungeon::from_tutorial(&mut archive, route, &mut items).unwrap();
    assert_eq!(dungeon.tutorial, Some(route.destination));
    assert_eq!(
        dungeon
            .rooms
            .iter()
            .map(|room| room.map)
            .collect::<Vec<_>>(),
        (100008879..=100008883).collect::<Vec<_>>()
    );
    assert_eq!(
        dungeon.rooms[0]
            .enemies()
            .filter(|actor| actor.cinematic_retirement)
            .count(),
        1
    );
    let second = &dungeon.rooms[1];
    assert_eq!(second.monsters.len(), 3);
    assert_eq!(
        second
            .enemies()
            .map(|actor| actor.template)
            .collect::<std::collections::BTreeSet<_>>(),
        [109015963, 109016083].into()
    );
    assert!(
        second
            .monsters
            .iter()
            .any(|actor| actor.ordinal == 2 && actor.template == 70216 && actor.nonblocking)
    );
    assert_eq!(
        dungeon.rooms[2]
            .monsters
            .iter()
            .filter(|actor| actor.nonblocking && actor.cinematic_retirement)
            .map(|actor| actor.ordinal)
            .collect::<Vec<_>>(),
        [0, 1, 2]
    );
    assert_eq!(dungeon.rooms[3].enemies().count(), 0);
    let last: Vec<_> = dungeon.rooms[4].enemies().collect();
    assert!(
        matches!(last.as_slice(), [actor] if actor.ordinal == 8 && actor.boss && actor.cinematic_retirement)
    );
}

fn tutorial_app() -> (App, std::path::PathBuf) {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database = std::env::temp_dir().join(format!("s9a5-tutorial-{}.sqlite", Session::serial()));
    config.database.clone_from(&database);
    config.solo_dungeon = None;
    (App::fixture_from_config(&config).unwrap(), database)
}

fn create_opening(app: &App, job: u8, grow: u8) -> u16 {
    let mut creation = Session::new(11, 33102);
    app.dispatch(&mut creation, 1, b"\x05\0\0\x0010001", 1)
        .unwrap();
    let mut create = vec![job];
    create.extend(b"\x07\0\0\0Opening");
    create.extend([0, 0, 0, 0, 255, 0, grow, 0, 0, 0, 0]);
    let created = app
        .dispatch(&mut creation, wire::character::CREATE, &create, 1)
        .unwrap();
    u16at(&created[0].body, 1).unwrap()
}

fn new_archer() -> (App, std::path::PathBuf, u16) {
    let (app, database) = tutorial_app();
    let slot = create_opening(&app, 16, 3);
    let role = app.db.role_at_slot(slot).unwrap();
    assert_eq!((role.job, role.grow), (16, 3));
    assert_eq!(role.pending_tutorial, Some(ID));
    (app, database, slot)
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地雾神版本原始资源"]
fn v50_all_careers_enter_own_tutorial() {
    // 按职业号核对原始副本和首图，不能只遍历加载成功的教程。
    let expected = [
        (7115, 53127),
        (7114, 76028),
        (7110, 53118),
        (7111, 76020),
        (7113, 76024),
        (7116, 53131),
        (7119, 310001),
        (7112, 53122),
        (7117, 53135),
        (10001, 61007),
        (10002, 61014),
        (7118, 91206),
        (7124, 57796),
        (10005, 61030),
        (7125, 57801),
        (7145, 70576),
        (ID, 100008879),
    ];
    let (app, database) = tutorial_app();
    assert_eq!(app.resources.catalog.jobs.len(), expected.len());
    let mut branches = 0;
    for (&job, career) in &app.resources.catalog.jobs {
        let (id, first_map) = expected[usize::from(job)];
        for grow in (0..=15).filter(|&grow| career.supports_creation(grow)) {
            let slot = create_opening(&app, job, grow);
            let role = app.db.role_at_slot(slot).unwrap();
            assert_eq!((role.job, role.grow), (job, grow));
            assert_eq!(role.pending_tutorial, Some(id), "职业 {job} 分支 {grow}");
            let (mut session, selection) = select_character(&app, slot);
            let ack = selection.iter().find(|p| p.kind == 1 && p.id == 4).unwrap();
            assert_eq!(ack.body[227], 0);
            let map = enter_tutorial(&app, &mut session, GATE, id);
            assert_eq!(u32at(&map.body, 32).unwrap(), first_map);
            app.dispatch(&mut session, 37, &[], 2).unwrap();
            assert!(session.solo.as_ref().unwrap().loaded);
            if grow == 0 {
                clear_tutorial(&app, &mut session, id, role.id);
            } else {
                app.dispatch(&mut session, 42, &[], 2).unwrap();
            }
            if session.solo.is_some() {
                // 非过场清场仍可在重选后复用已清场检查点。
                (session, _) = select_character(&app, slot);
                enter_tutorial(&app, &mut session, id, id);
                let replay = app.dispatch(&mut session, 37, &[], 3).unwrap();
                assert!(replay.iter().any(|p| p.kind == 0 && p.id == 115));
                assert!(!replay.iter().any(|p| p.kind == 0 && p.id == 31));
            }
            app.dispatch(&mut session, 143, &FINISH_GUIDE, 3).unwrap();
            assert_eq!(app.db.get(role.id).unwrap().pending_tutorial, None);
            assert_eq!(app.db.solo_run(role.id, id).unwrap(), None);
            assert!(
                app.dispatch(&mut session, 15, &GATE.to_le_bytes(), 3)
                    .is_err()
            );
            app.dispatch(&mut session, 7, &[], 3).unwrap();
            let mut delete = slot.to_le_bytes().to_vec();
            delete.extend(b"\x07\0\0\0Opening");
            app.dispatch(&mut session, wire::character::DELETE, &delete, 3)
                .unwrap();
            branches += 1;
        }
    }
    println!("{} 个职业，{branches} 个可创建组合", expected.len());
    drop(app);
    std::fs::remove_file(database).unwrap();
}

fn clear_tutorial(app: &App, session: &mut Session, id: u32, character: u16) {
    for (index, room) in app.solo_tutorial(id).unwrap().rooms.iter().enumerate() {
        if index != 0 {
            let mut movement = [0; 11];
            movement[..2].copy_from_slice(&room.cell);
            let packets = app.dispatch(session, 45, &movement, 2).unwrap();
            let map = packets.iter().find(|p| p.kind == 0 && p.id == 29).unwrap();
            assert_eq!(u32at(&map.body, 32).unwrap(), room.map);
            let rows = &map.body[37..37 + usize::from(map.body[36]) * 22];
            match room.map {
                53129 => {
                    // 鬼剑士两名友方 APC 的序号从零起，与前五名怪物共用对象键空间。
                    assert_eq!(map.body[36], 7);
                    for (ordinal, row) in rows.chunks_exact(22).skip(5).enumerate() {
                        assert_eq!(u32at(row, 2).unwrap(), ordinal as u32);
                        assert_eq!(u32at(row, 8).unwrap(), 316 + ordinal as u32);
                        assert_eq!((row[13], row[21]), (5, 1));
                    }
                }
                53121 => {
                    let boss = rows.chunks_exact(22).last().unwrap();
                    assert_eq!(u32at(boss, 8).unwrap(), 10445);
                    assert_eq!((boss[13], boss[21]), (8, 0));
                }
                61032 => assert_eq!((rows[12], rows[13], rows[21]), (15, 5, 0)),
                _ => {}
            }
            app.dispatch(session, 37, &[], 2).unwrap();
        }
        assert!(room.object_rewards.is_empty());
        let keys = session.solo.as_ref().unwrap().keys().to_vec();
        for (actor, key) in room.monsters.iter().zip(keys) {
            if actor.nonblocking {
                continue;
            }
            let mut death = u32::from(key).to_le_bytes().to_vec();
            death.extend(character.to_le_bytes());
            if actor.cinematic_retirement {
                death[4..6].fill(255);
                death.resize(70, 0);
                death[68] = 7;
            }
            let packets = app.dispatch(session, 39, &death, 2).unwrap();
            assert!(!packets.iter().any(|p| p.kind == 0 && p.id == 31));
            if session.solo.is_none() {
                assert!(actor.cinematic_retirement && index + 1 == app.solo_tutorial(id).unwrap().rooms.len());
                assert_eq!(session.scene, Scene::Town);
                assert!(packets.iter().any(|p| p.kind == 0 && p.id == 115));
                return;
            }
            if session.solo.as_ref().unwrap().cleared.is_some() {
                let clear = packets.iter().find(|p| p.kind == 0 && p.id == 115).unwrap();
                assert_eq!(u16at(&clear.body, 2).unwrap(), key);
            }
        }
    }
    assert!(
        session.solo.as_ref().unwrap().cleared.is_some(),
        "教程 {id}"
    );
}

fn select_character(app: &App, slot: u16) -> (Session, Vec<Packet>) {
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 1)
        .unwrap();
    let packets = app
        .dispatch(&mut session, 4, &slot.to_le_bytes(), 1)
        .unwrap();
    app.dispatch(&mut session, 666, &[], 1).unwrap();
    (session, packets)
}

fn tutorial_fixture() -> anyhow::Result<(App, u16, u32)> {
    let mut app = crate::tests::app();
    let mut route = resources::dungeons::SoloDungeon::parse(
        br#"{"id":991,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":1101,
        "monsters":[{"ordinal":1,"template":7,"level":1,"boss":true}]}]}"#,
        &app.resources.items,
    )?;
    route.tutorial = Some(resources::TownSpawn { town: 39, area: 0, x: 12, y: 34 });
    std::sync::Arc::make_mut(&mut route.rooms[0]).monsters[0].cinematic_retirement = true;
    let id = route.id;
    app.resources.solo_dungeons.insert(id, vec![route]);
    let slot = create_opening(&app, 16, 1);
    let character = app.db.role_at_slot(slot)?.id;
    app.db.change(character, |role| {
        role.pending_tutorial = Some(id);
        Ok(())
    })?;
    Ok((app, slot, id))
}

#[test]
fn cinematic_clear_returns_to_town_and_commits_growth_once() -> anyhow::Result<()> {
    let (mut app, slot, id) = tutorial_fixture()?;
    app.resources.catalog.experience = vec![0, 1200, 3000];
    let (mut session, _) = login(&app, 11, slot);
    let character = session.selected.unwrap();
    enter_tutorial(&app, &mut session, id, id);
    app.dispatch(&mut session, 37, &[], 1)?;
    let before = session.solo.clone().unwrap();
    let key = before.keys()[0];
    let mut death = vec![0; 74];
    death[..2].copy_from_slice(&key.to_le_bytes());
    death[4..6].fill(255);
    death[68] = 7;

    // 经验表缺失时原战局、待做标记和等级必须共同保留。
    let curve = std::mem::take(&mut app.resources.catalog.experience);
    let error = app.dispatch(&mut session, 39, &death, 2).unwrap_err();
    assert!(format!("{error:#}").contains("教程二级经验门槛"));
    assert_eq!(session.solo.as_ref(), Some(&before));
    assert_eq!(app.db.solo_run(character, id)?, Some(before));
    let role = app.db.get(character)?;
    assert_eq!((role.pending_tutorial, role.level), (Some(id), 1));
    app.resources.catalog.experience = curve;

    let packets = app.dispatch(&mut session, 39, &death, 3)?;
    assert_eq!(
        packets.iter().map(|p| p.id).collect::<Vec<_>>(),
        [39, 38, 115, 3, 23, 24, 2, 2, 2265, 37, 19, 5]
    );
    assert_eq!(packets[9].body[0], 2);
    assert_eq!((session.town_region(), session.level()), (Some((39, 0)), Some(2)));
    assert!(session.solo.is_none() && app.db.solo_run(character, id)?.is_none());
    let role = app.db.get(character)?;
    assert_eq!((role.pending_tutorial, role.last_town), (None, session.town_position()));
    assert_eq!((role.level, role.experience), (2, Some(1200)));
    let mut report = [0; 39];
    report[..2].copy_from_slice(&character.to_le_bytes());
    report[2..4].copy_from_slice(&(key ^ 1).to_le_bytes());
    assert!(app.dispatch(&mut session, 117, &report, 4)?.is_empty());
    report[2..4].copy_from_slice(&key.to_le_bytes());
    assert_eq!(app.dispatch(&mut session, 117, &report, 4)?, [packets[2].clone()]);
    for _ in 0..2 {
        assert_eq!(app.dispatch(&mut session, 143, &FINISH_GUIDE, 4)?, [a(143, [1, 0])]);
    }
    assert!(app.dispatch(&mut session, 117, &report, 5)?.is_empty());
    assert!(app.dispatch(&mut session, 39, &death, 5)?.is_empty());
    assert_eq!(app.db.get(character)?.experience, role.experience);
    let (mut rejoined, _) = login(&app, 11, slot);
    assert_eq!(rejoined.level(), Some(2));
    assert!(app.dispatch(&mut rejoined, 15, &id.to_le_bytes(), 6).is_err());
    Ok(())
}

#[test]
fn fresh_tutorial_repeats_equipment_after_the_map_only_on_first_entry() -> anyhow::Result<()> {
    let (app, slot, id) = tutorial_fixture()?;
    let character = app.db.role_at_slot(slot)?.id;
    let before = app.db.assets(character)?;
    for fresh in [true, false] {
        let (mut session, town) = login(&app, 11, slot);
        let detail = town.iter().find(|p| p.id == 2 && p.body.first() == Some(&1)).unwrap();
        assert_eq!(&detail.body[346..348], &[1, 12]);
        app.dispatch(&mut session, 15, &id.to_le_bytes(), 1)?;
        let mut request = [0; 25];
        request[..4].copy_from_slice(&id.to_le_bytes());
        let packets = app.dispatch(&mut session, 16, &request, 2)?;
        assert_eq!(packets.iter().take(3).map(|p| p.id).collect::<Vec<_>>(), [16, 28, 29]);
        assert_eq!(packets.len(), if fresh { 4 } else { 3 });
        if fresh {
            assert_eq!(&packets[3], detail);
        }
        assert_eq!(app.db.assets(character)?, before);
    }
    Ok(())
}

fn enter_tutorial(app: &App, session: &mut Session, gate: u32, id: u32) -> Packet {
    let choices = app.dispatch(session, 15, &gate.to_le_bytes(), 1).unwrap();
    assert_eq!(u32at(&choices[1].body, 7).unwrap(), id);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&id.to_le_bytes());
    entry[9..11].fill(255);
    let mut entered = app.dispatch(session, 16, &entry, 1).unwrap();
    assert_eq!(entered[1].id, 28);
    let map = entered.remove(2);
    assert_eq!(map.id, 29);
    map
}

fn open_tutorial(app: &App, session: &mut Session) {
    enter_tutorial(app, session, ID, ID);
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，关闭主线经验和名望补足，从真实建角检查自然成长"]
fn v50_natural_epic_growth_after_tutorial() -> anyhow::Result<()> {
    use crate::tests::mainline::{path, play_step, sell_for_3259, sell_for_reward};
    use anyhow::Context;
    use game::inventory::Container;

    let app = App::from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    assert!(!app.debug_epic_level_top_up && !app.debug_epic_fame_top_up);
    let slot = create_opening(&app, 16, 1);
    let role = app.db.role_at_slot(slot)?;
    assert_eq!((role.job, role.grow, role.level), (16, 1, 1));
    let (mut session, _) = select_character(&app, slot);
    let tutorial = role.pending_tutorial.unwrap();
    enter_tutorial(&app, &mut session, tutorial, tutorial);
    app.dispatch(&mut session, 37, &[], 1)?;
    clear_tutorial(&app, &mut session, tutorial, role.id);
    app.dispatch(&mut session, 143, &FINISH_GUIDE, 3)?;
    assert!(app.db.get(role.id)?.pending_tutorial.is_none());

    assert_eq!(session.scene, Scene::Town);
    let quests = &app.resources.quests.native_quests;
    let reject = |session: &mut Session, id: u16| -> anyhow::Result<()> {
        let key = quests.get(id).unwrap().progress.id;
        let before = app.db.progress(role.id, key)?;
        assert!(!before.accepted && !before.claimed);
        let saved = app.db.get(role.id)?;
        let assets = app.db.assets(role.id)?;
        let mut request = 31u16.to_le_bytes().to_vec();
        request.extend(id.to_le_bytes());
        assert!(
            app.dispatch(session, 31, &request, 10).is_err(),
            "Q{id} 提前接取"
        );
        assert_eq!(app.db.progress(role.id, key)?, before);
        assert_eq!(app.db.assets(role.id)?, assets);
        let current = app.db.get(role.id)?;
        assert_eq!(
            (current.level, current.experience),
            (saved.level, saved.experience)
        );
        Ok(())
    };
    // 只用脚本排出本段接续顺序。每一步仍须经实际角色的任务书、接取和交付校验。
    let mut steps = vec![3145u16];
    let mut stage = role.stage;
    while let Some(&last) = steps.last() {
        if last == 21095 {
            break;
        }
        if let Some(new_stage) = quests.get(last).unwrap().awakening {
            stage = new_stage;
        }
        let previous: Vec<u32> = steps.iter().copied().map(u32::from).collect();
        let next = quests
            .successors(last)
            .iter()
            .copied()
            .filter(|&id| {
                !steps.contains(&id)
                    && quests.get(id).is_some_and(|q| {
                        q.epic
                            && q.matches_character(role.job, role.grow, stage)
                            && q.prerequisites_met(&previous)
                    })
            })
            .min_by_key(|&id| (quests.get(id).unwrap().level.0, id))
            .with_context(|| format!("Q{last} 之后缺少本职业主线"))?;
        steps.push(next);
    }
    let delivery = |id| match &quests.get(id).unwrap().objective {
        resources::quests::Objective::Deliver(items) => items,
        _ => panic!("Q{id} 缺少交付材料"),
    };
    assert_eq!(delivery(3173).len(), 2);
    for id in [
        4873, 3149, 3154, 3168, 3169, 3171, 3173, 3178, 3181, 3191, 21029, 3193, 3196, 3197, 3201,
        3214, 3215, 3216, 3217, 3223, 3226, 3227, 3230, 3231, 21001, 3232, 3240, 3244, 3247, 3257,
        3259, 3332, 3355, 21096, 21095,
    ] {
        assert!(steps.contains(&id), "主线未经过 Q{id}");
    }
    let full_bag = steps.iter().position(|&id| id == 3259).unwrap();
    let other_branches = [21137u16, 22606, 22607];
    assert!(!steps.contains(&3237) && other_branches.iter().all(|q| !steps.contains(q)));
    for (index, &id) in steps.iter().enumerate() {
        let saved = app.db.get(role.id)?;
        let mut before = app.db.assets(role.id)?;
        let state = app.character_quests(&saved)?;
        let quest = quests.get(id).unwrap();
        let story = app.resources.quests.story_room(quest);
        if matches!(
            id,
            3146..=3151 | 3154 | 3168 | 3169 | 3214 | 3215 | 3230 | 3244 | 3247
        ) {
            assert!(story.is_some(), "Q{id} 缺少剧情迷宫");
        }
        let minimum = if let Some((dungeon, _)) = story {
            // 同一剧情可从不同城镇进入。预估等级时也要求该入口在接取后开放。
            let mut active = state.active.clone();
            active.push(id.into());
            let entry = app.resources.solo_dungeons[&dungeon]
                .iter()
                .filter(|route| route.story_quest() == Some(u32::from(id)))
                .filter(|route| route.allows_entry(route.minimum_level, &state.completed, &active))
                .map(|route| route.minimum_level)
                .min()
                .with_context(|| format!("Q{id} 当前阶段缺少剧情入口"))?;
            quest.level.0.max(entry)
        } else {
            quest.level.0
        };
        let mut xp = saved.cumulative_experience(&app.resources.catalog)?;
        let need = app.resources.catalog.experience[usize::from(minimum - 1)];
        let fame = saved.fame(
            &app.resources.catalog,
            &app.resources.items,
            before.fame_equipment(),
        );
        eprintln!(
            "Q{id} 角色等级 {}，任务最低 {}，含入口最低 {minimum}，经验 {xp}/{need}，名望 {fame}/{}",
            saved.level, quest.level.0, quest.minimum_fame
        );
        let mut available = app.available_quests(&saved, &state, Some(&before))?;
        if id == 4873 {
            assert_eq!((saved.level, quest.level.0), (4, 5));
            assert!(xp < need);
        }
        assert!(fame >= quest.minimum_fame);
        assert!(quest.prerequisites_met(&state.completed), "Q{id} 缺少前置");
        if saved.level < quest.level.0 {
            assert!(!available.contains(&id));
            reject(&mut session, id)?;
        } else {
            assert!(available.contains(&id), "Q{id} 未开放");
        }
        if xp < need {
            // 从最近交付的剧情入口找当前可进入的普通迷宫，保留原副本号和迷宫号。
            let entrance = steps[..index]
                .iter()
                .rev()
                .find_map(|&previous| {
                    let (dungeon, _) = app.resources.quests.story_room(quests.get(previous)?)?;
                    let routes = app.resources.solo_dungeons.get(&dungeon)?;
                    routes
                        .iter()
                        .filter(|r| r.story_quest() == Some(previous.into()))
                        .find_map(|episode| {
                            routes.iter().find(|r| {
                                r.tutorial.is_none()
                                    && r.story_quest().is_none()
                                    && r.shares_entrance(episode)
                                    && r.allows_entry(saved.level, &state.completed, &state.active)
                            })
                        })
                })
                .with_context(|| format!("Q{id} 前没有符合条件的普通迷宫"))?;
            let mut entry = [0; 25];
            entry[..4].copy_from_slice(&entrance.id.to_le_bytes());
            let mut clears = 0;
            while xp < need {
                session.loc = wire::town::Location::new(entrance.town, entrance.area, 1, 1);
                app.dispatch(&mut session, 15, &entrance.selection.to_le_bytes(), 100)?;
                assert!(session.solo_choices().contains(&entrance.id));
                app.dispatch(&mut session, 16, &entry, 100)?;
                let run = session.solo.as_ref().context("普通副本未建局")?;
                assert_eq!(run.dungeon_id(), entrance.id);
                let route = app.resources.solo_dungeons[&run.dungeon_id()]
                    .iter()
                    .find(|r| {
                        Some(r.maze) == run.maze()
                            && r.shares_entrance(entrance)
                            && r.story_quest().is_none()
                    })
                    .context("未找到当前入口的普通迷宫")?;
                for i in path(route)? {
                    let room = &route.rooms[i];
                    if i != 0 {
                        let mut movement = [0; 11];
                        movement[..2].copy_from_slice(&room.cell);
                        app.dispatch(&mut session, 45, &movement, 101)?;
                    }
                    app.dispatch(&mut session, 37, &[], 101)?;
                    let run = session.solo.as_ref().unwrap();
                    assert_eq!((run.room, run.current_map()), (i, room.map));
                    let keys = run.keys().to_vec();
                    for (actor, key) in room.monsters.iter().zip(keys) {
                        if actor.nonblocking || actor.deferred_parent.is_some() {
                            continue;
                        }
                        let mut death = u32::from(key).to_le_bytes().to_vec();
                        death.extend(role.id.to_le_bytes());
                        app.dispatch(&mut session, 39, &death, 102)?;
                    }
                }
                app.dispatch(&mut session, 46, &[], 103)?;
                let settled = session.solo.as_ref().unwrap();
                assert!(settled.settled && settled.cleared.is_some());
                let kills = settled.experience.kill_total();
                let clear = settled.experience.clear_total();
                let town = app.dispatch(&mut session, 72, &[1, 2, 1], 104)?;
                assert!(session.solo.is_none() && app.db.solo_run(role.id, route.id)?.is_none());
                assert!(town.contains(&app.quest_snapshots(role.id)?[2]));
                let grown = app.db.get(role.id)?;
                let after = grown.cumulative_experience(&app.resources.catalog)?;
                clears += 1;
                eprintln!(
                    "普通副本 {} 迷宫 {} 第 {clears} 次通关，等级 {}，经验 {after}/{need}，击杀 {kills}，通关 {clear}",
                    route.id, route.maze, grown.level
                );
                assert!(after > xp, "Q{id} 前普通路线未获得经验，当前 {xp}/{need}");
                assert_eq!(after, xp + kills + clear);
                xp = after;
            }
            let grown = app.db.get(role.id)?;
            assert!(grown.level >= minimum);
            let state = app.character_quests(&grown)?;
            before = app.db.assets(role.id)?;
            available = app.available_quests(&grown, &state, Some(&before))?;
            assert!(available.contains(&id));
        }
        assert!(xp >= need);
        if let Some(&next) = steps.get(index + 1) {
            let successor = quests.get(next).unwrap();
            if successor.requires_quest(id) && !successor.prerequisites_met(&state.completed) {
                reject(&mut session, next)?;
            }
        }
        if matches!(id, 21001 | 3232) {
            assert!(!available.contains(&3237));
            reject(&mut session, 3237)?;
        }
        if id == 21096 {
            assert_eq!(saved.stage, 0);
            assert_eq!(quest.awakening, Some(1));
            assert!(state.completed.contains(&3332) && state.completed.contains(&3355));
            for other in other_branches {
                assert!(!available.contains(&other));
                reject(&mut session, other)?;
            }
        }
        if index > full_bag {
            sell_for_reward(&app, &mut session, quest, &mut before)
                .with_context(|| format!("为 Q{id} 奖励腾位"))?;
        }
        if id == 3259 {
            session = sell_for_3259(&app, slot, true)?;
        } else {
            play_step(&app, &mut session, id, 0, Some(slot))
                .with_context(|| format!("自然成长交付 Q{id}"))?;
        }
        let saved = app.db.get(role.id)?;
        let after = saved.cumulative_experience(&app.resources.catalog)?;
        eprintln!("交付 Q{id}，等级 {}，累计经验 {after}", saved.level);
        assert!(after >= xp);
        if let Some((dungeon, _)) = story {
            assert!(session.solo.is_none() && app.db.solo_run(role.id, dungeon)?.is_none());
        }
        let assets = app.db.assets(role.id)?;
        if matches!(id, 3145 | 3149 | 3154) {
            let mut expected: Vec<_> = quest
                .rewards_for_character(role.job, role.grow)
                .filter(|r| {
                    !quest
                        .rewards_for_character(role.job, 0)
                        .any(|base| base.template == r.template)
                })
                .map(|r| (r.template, r.quantity))
                .collect();
            assert_eq!(expected.len(), 6, "Q{id} 职业装备");
            let mut received = Vec::new();
            for item in &assets.items {
                if item.position.container == Container::Bag
                    && expected
                        .iter()
                        .any(|&(template, _)| template == item.template)
                    && !before
                        .items
                        .iter()
                        .any(|old| old.identity() == item.identity())
                {
                    assert!(
                        app.resources
                            .items
                            .get(item.template)?
                            .client_equipment
                            .is_some()
                    );
                    assert!(wire::inventory::client_bag_slot(item).is_some());
                    received.push((item.template, item.quantity));
                }
            }
            expected.sort_unstable();
            received.sort_unstable();
            assert_eq!(received, expected, "Q{id} 职业装备入袋");
            eprintln!("Q{id} 职业装备入袋 {} 件", received.len());
        } else if matches!(id, 3168 | 3169 | 3171 | 3178 | 3181) {
            let rewards = &quest.progress.items;
            if id == 3168 {
                assert_eq!(rewards.len(), 3);
            } else {
                let consumer = match id {
                    3178 => 3181,
                    3181 => 3193,
                    _ => 3173,
                };
                let required = delivery(consumer);
                let material = rewards
                    .iter()
                    .find(|r| required.iter().any(|m| m.template == r.template))
                    .with_context(|| format!("Q{id} 未发放 Q{consumer} 所需材料"))?;
                let item = app.resources.items.get(material.template)?;
                assert_eq!(
                    game::quests::collection_held(&assets, item),
                    game::quests::collection_held(&before, item) + material.quantity,
                    "Q{id} 奖励未进入任务栏"
                );
                eprintln!(
                    "Q{id} 任务道具 {} 禁丢 {}",
                    item.template, item.discard_blocked
                );
            }
            for reward in rewards {
                let quantity = |bag| {
                    wire::inventory::visible_bag_quantity(
                        bag,
                        &app.resources.items,
                        reward.template,
                    )
                };
                assert_eq!(
                    quantity(&assets),
                    quantity(&before) + u64::from(reward.quantity),
                    "Q{id} 背包奖励 {}",
                    reward.template
                );
            }
        } else if id == 3191 {
            assert!(
                assets.items.iter().any(|item| {
                    item.metadata["force_trade_attach"] == true
                        && !before
                            .items
                            .iter()
                            .any(|old| old.identity() == item.identity())
                }),
                "Q3191 未发放绑定职业装备"
            );
        }
        if matches!(id, 3201 | 3215 | 3216 | 3257) || index >= full_bag {
            let gear = |template| {
                app.resources
                    .items
                    .get(template)
                    .is_ok_and(|def| def.ordinary_shop_equipment())
            };
            let mut expected: Vec<_> = quest
                .progress
                .items
                .iter()
                .chain(quest.rewards_for_character(role.job, role.grow))
                .filter(|reward| gear(reward.template))
                .flat_map(|reward| {
                    std::iter::repeat_n((reward.template, 1), reward.quantity as usize)
                })
                .collect();
            let mut received = Vec::new();
            let mut occupied = 0;
            for item in &assets.items {
                if item.position.container == Container::Bag && gear(item.template) {
                    occupied += 1;
                    if !before
                        .items
                        .iter()
                        .any(|old| old.identity() == item.identity())
                    {
                        received.push((item.template, item.quantity));
                    }
                }
            }
            expected.sort_unstable();
            received.sort_unstable();
            assert_eq!(received, expected, "Q{id} 装备奖励");
            if matches!(id, 3257 | 3259) {
                assert_eq!(occupied, usize::from(game::inventory::BAG_EQUIPMENT_PAGE));
            }
            eprintln!(
                "Q{id} 直奖装备 {} 件，装备栏余 {} 格",
                received.len(),
                usize::from(game::inventory::BAG_EQUIPMENT_PAGE) - occupied
            );
        }
        if let resources::quests::Objective::Deliver(required) = &quest.objective {
            for cost in required {
                let item = app.resources.items.get(cost.template)?;
                assert_eq!(
                    game::quests::collection_held(&before, item),
                    game::quests::collection_held(&assets, item) + cost.quantity,
                    "Q{id} 未按要求扣除 {}",
                    item.template
                );
            }
        }
        let (resumed, town) = login(&app, 11, slot);
        session = resumed;
        let current = session.role.as_ref().unwrap();
        assert_eq!((current.id, current.job, current.grow), (role.id, 16, 1));
        assert_eq!(
            (current.level, current.experience),
            (saved.level, saved.experience)
        );
        assert_eq!(current.skills, saved.skills);
        assert_eq!(app.db.assets(role.id)?, assets);
        let bag = wire::inventory::main_inventory(
            app.main_bag_template_for(&saved)?,
            &assets,
            &app.resources.items,
        )?;
        assert!(town.contains(&bag), "Q{id} 重登主背包与存档不一致");
        if id == 3196 {
            let state = app.character_quests(current)?;
            let offers = app.available_quests(current, &state, Some(&assets))?;
            assert!(town.contains(&wire::quests::available(current.level, &offers)?));
            assert_eq!(
                offers.contains(&3197),
                current.level >= quests.get(3197).unwrap().level.0
            );
        }
        let history = town
            .iter()
            .find(|p| p.kind == 0 && p.id == 342)
            .context("重登缺少任务完成列表")?;
        let completed = wire::quests::known_completed(&history.body)?;
        if matches!(id, 3232 | 3240) {
            assert!(completed.contains(&21001) && completed.contains(&3232));
            assert!(!completed.contains(&3237));
        }
        if matches!(id, 21096 | 21095) {
            assert_eq!((current.stage, saved.stage), (1, 1));
            assert_eq!(completed.iter().filter(|&&q| q == 21096).count(), 1);
            for other in [21137, 22606, 22607, 12463, 12498] {
                assert!(!completed.contains(&other));
            }
            let catalog = &app.resources.catalog;
            assert_eq!(current.points(catalog)?, saved.points(catalog)?);
            assert!(town.contains(&wire::character::skill_book(&saved, catalog)?));
            assert!(town.contains(&wire::character::experience(&saved, catalog)?));
            for snapshot in app.quest_snapshots(role.id)? {
                assert!(town.contains(&snapshot), "Q{id} 重登任务书不一致");
            }
            let state = app.character_quests(current)?;
            let offers = app.available_quests(current, &state, Some(&assets))?;
            let next: Vec<_> = quests
                .successors(id)
                .iter()
                .copied()
                .filter(|&next| offers.contains(&next) && quests.get(next).is_some_and(|q| q.epic))
                .collect();
            eprintln!("Q{id} 重登后可接的后续主线 {next:?}");
            if id == 21096 {
                assert!(next.contains(&21095));
            }
        }
        for &done in &steps[..=index] {
            assert!(completed.contains(&u32::from(done)), "重登缺少 Q{done}");
            assert!(
                app.db
                    .progress(role.id, quests.get(done).unwrap().progress.id)?
                    .claimed
            );
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，普通建角选择缪斯，跳过教程后连续交付至 3154"]
fn v50_archer_creation_branch_reaches_first_epics() -> anyhow::Result<()> {
    use game::inventory::Container;

    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    };
    config.features.debug_epic_level_top_up = true;
    let app = App::fixture_from_config(&config)?;
    let slot = create_opening(&app, 16, 1);
    let role = app.db.role_at_slot(slot)?;
    assert_eq!((role.job, role.grow, role.level), (16, 1, 1));
    let weapon = app.resources.starter_weapons[&(role.job, role.grow)];
    assert!(app.db.assets(role.id)?.items.iter().any(|i| {
        i.position.container == Container::Worn && i.position.slot == 0 && i.template == weapon
    }));
    let (mut session, _) = select_character(&app, slot);
    let tutorial = role.pending_tutorial.unwrap();
    enter_tutorial(&app, &mut session, tutorial, tutorial);
    app.dispatch(&mut session, 37, &[], 1)?;
    app.dispatch(&mut session, 42, &[], 2)?;
    app.dispatch(&mut session, 143, &FINISH_GUIDE, 3)?;

    // 重选后只走主线命令，不发首次转职，也不清理背包。
    let (mut session, _) = select_character(&app, slot);
    let loaded = app.db.get(role.id)?;
    assert_eq!((loaded.grow, loaded.pending_tutorial), (1, None));
    assert_eq!(loaded.skills, role.skills);
    for id in [3145, 4873, 3146, 3147, 3148, 3149, 3150, 3151, 3154] {
        crate::tests::mainline::play(&app, &mut session, id, 0)?;
        if matches!(id, 3145 | 3149 | 3154) {
            let q = app.resources.quests.native_quests.get(id).unwrap();
            let assets = app.db.assets(role.id)?;
            let rewards: Vec<_> = q
                .rewards_for_character(role.job, role.grow)
                .filter(|r| {
                    !q.rewards_for_character(role.job, 0)
                        .any(|b| b.template == r.template)
                })
                .collect();
            assert_eq!(rewards.len(), 6, "Q{id}");
            for reward in rewards {
                assert!(
                    assets.items.iter().any(|item| {
                        item.position.container == Container::Bag
                            && item.template == reward.template
                    }),
                    "Q{id} 缺少分支奖励 {}",
                    reward.template
                );
            }
        }
    }
    assert_eq!(app.db.get(role.id)?.grow, role.grow);
    Ok(())
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_new_archer_skips_opening_after_return() {
    let (app, database, slot) = new_archer();
    let (mut session, _) = select_character(&app, slot);
    let id = session.selected.unwrap();
    open_tutorial(&app, &mut session);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    assert!(app.dispatch(&mut session, 143, &FINISH_GUIDE, 1).is_err());
    app.dispatch(&mut session, 42, &[], 2).unwrap();
    assert_eq!(app.db.solo_run(id, ID).unwrap(), None);
    assert_eq!(app.db.get(id).unwrap().pending_tutorial, Some(ID));

    // 跳过后客户端先同步返城位置，再确认教程 31。
    let mut movement = [0; 25];
    movement[0] = 38;
    movement[8..10].copy_from_slice(&622u16.to_le_bytes());
    movement[10..12].copy_from_slice(&196u16.to_le_bytes());
    app.dispatch(&mut session, 36, &movement, 2).unwrap();
    let position = session.town_position();
    app.dispatch(&mut session, 143, &[0, 30, 0, 0, 0, 1], 2)
        .unwrap();
    assert_eq!(app.db.get(id).unwrap().pending_tutorial, Some(ID));

    // 重新选角后，不能沿用上次返城的跳过资格。
    let mut reselected = session.clone();
    app.dispatch(&mut reselected, 7, &[], 2).unwrap();
    app.dispatch(&mut reselected, 4, &slot.to_le_bytes(), 2)
        .unwrap();
    app.dispatch(&mut reselected, 666, &[], 2).unwrap();
    assert!(
        app.dispatch(&mut reselected, 143, &FINISH_GUIDE, 2)
            .is_err()
    );

    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch("CREATE TRIGGER reject_skip AFTER UPDATE ON characters BEGIN SELECT RAISE(ABORT,'skip rollback'); END;").unwrap();
    let error = app
        .dispatch(&mut session, 143, &FINISH_GUIDE, 3)
        .unwrap_err();
    assert!(format!("{error:#}").contains("skip rollback"), "{error:#}");
    assert_eq!(app.db.get(id).unwrap().pending_tutorial, Some(ID));
    assert_eq!(session.role.as_ref().unwrap().pending_tutorial, Some(ID));
    sql.execute_batch("DROP TRIGGER reject_skip").unwrap();

    let revision = || {
        sql.query_row("SELECT revision FROM characters WHERE id=?1", [id], |row| {
            row.get::<_, i64>(0)
        })
        .unwrap()
    };
    let before = revision();
    for _ in 0..2 {
        assert_eq!(
            app.dispatch(&mut session, 143, &FINISH_GUIDE, 4).unwrap(),
            [a(143, [1, 0])]
        );
        assert_eq!(revision(), before + 1);
    }
    let role = app.db.get(id).unwrap();
    assert_eq!((role.pending_tutorial, role.last_town), (None, position));
    assert_eq!(session.role.as_ref().unwrap().pending_tutorial, None);
    let (mut relogin, selection) = select_character(&app, slot);
    let ack = selection.iter().find(|p| p.kind == 1 && p.id == 4).unwrap();
    assert_eq!(&ack.body[227..229], &[1, 31]);
    assert_eq!(relogin.town_position(), position);
    assert!(
        app.dispatch(&mut relogin, 15, &GATE.to_le_bytes(), 5)
            .is_err()
    );
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_new_archer_finishes_opening_and_restores_town() {
    let (app, database, slot) = new_archer();
    let role = app.db.role_at_slot(slot).unwrap();
    assert!(
        app.dispatch(&mut login(&app, 11, 3).0, 15, &GATE.to_le_bytes(), 1)
            .is_err()
    );
    assert!(
        app.dispatch(&mut login(&app, 11, 3).0, 15, &ID.to_le_bytes(), 1)
            .is_err()
    );
    let (mut session, selection) = select_character(&app, slot);
    let selected = selection
        .iter()
        .find(|packet| packet.kind == 1 && packet.id == 4)
        .unwrap();
    assert_eq!(selected.body[227], 0);
    assert!(app.dispatch(&mut session, 143, &FINISH_GUIDE, 1).is_err());
    assert!(
        app.dispatch(&mut session, 15, &7115_u32.to_le_bytes(), 1)
            .is_err()
    );
    open_tutorial(&app, &mut session);
    app.dispatch(&mut session, 42, &[], 1).unwrap();
    assert!(app.dispatch(&mut session, 143, &FINISH_GUIDE, 1).is_err());
    assert_eq!(app.db.get(role.id).unwrap().pending_tutorial, Some(ID));
    open_tutorial(&app, &mut session);
    for (index, room) in app.resources.solo_dungeons[&ID][0].rooms.iter().enumerate() {
        if index != 0 {
            let mut movement = [0; 11];
            movement[..2].copy_from_slice(&room.cell);
            let packets = app.dispatch(&mut session, 45, &movement, 2).unwrap();
            if index == 1 {
                let map = packets
                    .iter()
                    .find(|packet| packet.kind == 0 && packet.id == 29)
                    .unwrap();
                assert_eq!(map.body[36], 3);
                assert_eq!([map.body[58], map.body[80], map.body[102]], [0, 0, 1]);
            }
        }
        app.dispatch(&mut session, 37, &[], 2).unwrap();
        for (actor, key) in room
            .monsters
            .iter()
            .zip(session.solo.as_ref().unwrap().keys().to_vec())
        {
            if actor.nonblocking {
                if index == 2 && actor.ordinal < 3 {
                    let before = session.solo.clone();
                    let mut death = u32::from(key).to_le_bytes().to_vec();
                    death.extend(role.id.to_le_bytes());
                    assert!(app.dispatch(&mut session, 39, &death, 2).is_err());
                    death[4..6].fill(255);
                    death.resize(70, 0);
                    death[68] = 7;
                    for _ in 0..2 {
                        let packets = app.dispatch(&mut session, 39, &death, 2).unwrap();
                        assert_eq!(packets[0], a(39, [1]));
                        assert_eq!(packets[1].id, 38);
                        assert_eq!(u16at(&packets[1].body, 2).unwrap(), 0);
                        assert_eq!(session.solo, before);
                    }
                }
                continue;
            }
            if index == 1 {
                let mut movement = [0; 11];
                movement[..2].copy_from_slice(&app.resources.solo_dungeons[&ID][0].rooms[2].cell);
                assert!(app.dispatch(&mut session, 45, &movement, 2).is_err());
            }
            let mut death = u32::from(key).to_le_bytes().to_vec();
            death.extend(role.id.to_le_bytes());
            let packets = app.dispatch(&mut session, 39, &death, 2).unwrap();
            assert_eq!(packets[0], a(39, [1]));
            if actor.cinematic_retirement {
                // 普通死亡可先于剧情撤场，后到的撤场回执不得二次结算。
                let before = session.solo.clone();
                assert!(before.as_ref().unwrap().defeated_actor(key));
                death[4..6].fill(255);
                death.resize(70, 0);
                death[68] = 7;
                let repeated = app.dispatch(&mut session, 39, &death, 2).unwrap();
                assert_eq!(repeated[0], a(39, [1]));
                assert_eq!(u16at(&repeated[1].body, 2).unwrap(), 0);
                assert_eq!(session.solo, before);
            }
            assert!(
                !packets
                    .iter()
                    .any(|packet| packet.kind == 0 && packet.id == 31)
            );
        }
    }
    let (mut session, _) = select_character(&app, slot);
    assert!(app.dispatch(&mut session, 143, &FINISH_GUIDE, 3).is_err());
    open_tutorial(&app, &mut session);
    app.dispatch(&mut session, 37, &[], 3).unwrap();
    let before = session.solo.clone();
    assert!(before.as_ref().unwrap().cleared.is_some());
    assert!(app.dispatch(&mut session, 46, &[], 3).is_err());
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch("CREATE TRIGGER reject_tutorial AFTER UPDATE ON characters BEGIN SELECT RAISE(ABORT,'tutorial rollback'); END;").unwrap();
    let error = app
        .dispatch(&mut session, 143, &FINISH_GUIDE, 3)
        .unwrap_err();
    assert!(format!("{error:#}").contains("tutorial rollback"));
    assert_eq!(app.db.solo_run(role.id, ID).unwrap(), before);
    assert_eq!(session.solo, before);
    sql.execute_batch("DROP TRIGGER reject_tutorial").unwrap();
    assert_eq!(
        app.dispatch(&mut session, 143, &FINISH_GUIDE, 4).unwrap()[0],
        a(143, [1, 0])
    );
    assert_eq!(session.town_region(), Some((38, 0)));
    assert_eq!(app.db.solo_run(role.id, ID).unwrap(), None);
    let committed = app.db.get(role.id).unwrap();
    assert_eq!(
        (committed.pending_tutorial, committed.last_town),
        (None, session.town_position())
    );
    assert!(
        app.dispatch(&mut session, 15, &GATE.to_le_bytes(), 4)
            .is_err()
    );
    assert!(
        app.dispatch(&mut session, 15, &ID.to_le_bytes(), 4)
            .is_err()
    );
    assert_eq!(
        app.dispatch(&mut session, 143, &FINISH_GUIDE, 4).unwrap(),
        [a(143, [1, 0])]
    );
    let (relogin, selection) = select_character(&app, slot);
    let selected = selection
        .iter()
        .find(|packet| packet.kind == 1 && packet.id == 4)
        .unwrap();
    assert_eq!(&selected.body[227..229], &[1, 31]);
    assert_eq!(relogin.town_position(), committed.last_town);
    drop(sql);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

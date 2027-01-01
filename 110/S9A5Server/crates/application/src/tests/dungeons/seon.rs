use super::*;
use anyhow::{Context, Result};
use crate::session::Session;

const RAIN: u32 = 100003307;
const CLOUD: u32 = 100003306;

fn permission_level(packets: &[Packet], id: u32) -> Option<u8> {
    packets.iter().filter(|packet| packet.kind == 0 && packet.id == 5)
        .flat_map(|packet| packet.body[2..].chunks_exact(5))
        .find(|row| u32at(row, 0).ok() == Some(id))
        .map(|row| row[4])
}

fn rain_region(app: &App, area: u8, now: u64) -> Result<(Session, Vec<Packet>)> {
    let (mut session, _) = login(app, 11, 1);
    let mut region = [0; 13];
    region[..4].copy_from_slice(&168u32.to_le_bytes());
    region[4..8].copy_from_slice(&u32::from(area).to_le_bytes());
    let packets = app.dispatch(&mut session, 36, &region, now)?;
    Ok((session, packets))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_rain_waterfall_seon_permissions_and_four_room_entry_then_abandon() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    let history = app.wire.characters[1].town.iter_mut().find(|packet| packet.id == 342).unwrap();
    let count = u32at(&history.body, 0)? + 3;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend([21191u32, 21194, 21237].into_iter().flat_map(u32::to_le_bytes));

    let routes = app.resources.solo_dungeons.get(&RAIN).context("缺少流雨瀑布原生入口")?;
    let mut rain: Vec<_> = routes.iter().filter(|route| (route.town, route.area) == (168, 5)).collect();
    rain.sort_by_key(|route| route.maximum_difficulty());
    assert_eq!(rain.len(), 5);
    for (difficulty, route) in rain.iter().enumerate() {
        let difficulty = difficulty as u8;
        assert_eq!(route.designated_difficulty(), Some(difficulty));
        assert_eq!(route.minimum_fame, [23259, 29369, 33989, 38095, 42821][difficulty as usize]);
        assert_eq!((route.minimum_level, route.maze, route.rooms.len()), (110, 0, 12));
        assert!(route.matches_selection(352) && route.story_quest().is_none());
        assert!(route.allows_difficulty(difficulty));
        assert!(!route.allows_difficulty((difficulty + 1) % 5));
        assert_eq!(route.rooms[0].map, 100009334);
        assert_eq!(route.rooms.last().unwrap().cell, [6, 0]);
    }

    // 旧测试角色的名望底值用于隔离档位边界。生产资源阈值和选图规则没有改写。
    app.resources.catalog.fame = 23258;
    let (mut below, denied) = rain_region(&app, 5, 100)?;
    assert_eq!(permission_level(&denied, RAIN), Some(4));
    let displayed = app.dispatch(&mut below, 15, &[0; 4], 100)?;
    assert_eq!(permission_level(&displayed, RAIN), Some(4));
    assert!(!below.solo_choices().contains(&RAIN));
    let mut locked = [0; 25];
    locked[..4].copy_from_slice(&RAIN.to_le_bytes());
    assert!(app.dispatch(&mut below, 16, &locked, 100).is_err());
    app.dispatch(&mut below, 132, &[], 100)?;
    assert!(app.db.solo_run(2, RAIN)?.is_none());
    app.resources.catalog.fame = 42820;
    let (_, lower) = rain_region(&app, 5, 101)?;
    assert_eq!(permission_level(&lower, RAIN), Some(4));
    app.resources.catalog.fame = 42821;
    let (_, elsewhere) = rain_region(&app, 1, 102)?;
    assert_eq!(permission_level(&elsewhere, RAIN), None);
    app.resources.catalog.fame = 58539;
    let (mut session, permissions) = rain_region(&app, 5, 103)?;
    assert_eq!(permission_level(&permissions, RAIN), Some(4));
    assert_eq!(permission_level(&permissions, CLOUD), Some(4));
    // 高阶建队拒绝后仍能在白海打开普通三行入口，按原有入场规则进入流雨瀑布。
    let ordinary = permissions.iter().find(|p| p.kind == 0 && p.id == 5).unwrap();
    assert_eq!(ordinary.body.len(), 17);
    assert_eq!(permission_level(&permissions, 5000), Some(0));
    let who = session.selected.unwrap();
    let bag = app.db.assets(who)?;
    let original = session.town_position();
    for (dungeon, kind) in [(100003312, 18), (100003318, 19)] {
        let body = super::party_mismatch::request(15, dungeon, kind);
        let response = app.dispatch(&mut session, 12, &body, 103)?;
        assert_eq!(response.len(), 2);
        assert_eq!(response[0], a(12, [0, 19, 0]));
        assert_eq!((response[1].kind, response[1].id), (0, 488));
        assert_eq!(session.town_position(), original);
        assert_eq!(app.db.assets(who)?, bag);
        assert!(session.solo.is_none() && app.db.resume(who)?.is_none());
    }
    let opened = app.dispatch(&mut session, 15, &[0; 4], 104)?;
    assert!(opened.contains(ordinary));
    assert!(opened.contains(&a(15, [1])));
    assert_eq!(permission_level(&opened, RAIN), Some(4));
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&RAIN.to_le_bytes());
    entry[4] = 4;

    // 已发布的 N5 不替代入场实时名望复核。
    app.resources.catalog.fame = 42820;
    assert!(app.dispatch(&mut session, 16, &entry, 105).is_err());
    assert!(app.db.solo_run(2, RAIN)?.is_none());
    app.resources.catalog.fame = 42821;
    let entered = app.dispatch(&mut session, 16, &entry, 106)?;
    assert!(entered.contains(&a(16, [1])));
    let start = entered.iter().find(|packet| packet.id == 28).context("缺少 N28")?;
    assert_eq!(u32at(&start.body, 0)?, RAIN);
    assert_eq!((start.body[4], start.body[7], start.body[30]), (4, 0, 4));
    assert_eq!(&start.body[8..10], &[6, 0]);

    // 现场四房、三个 C45、三组击杀与 C37 加载。第四房尚未到真正首领，不触发结算。
    let mut now = 107;
    let stages = [([0, 1], 100009334, 0), ([1, 1], 100009335, 9),
        ([1, 2], 100009340, 8), ([2, 2], 100009341, 1)];
    for (index, (cell, map, actors)) in stages.into_iter().enumerate() {
        let packets = if index == 0 { entered.clone() } else {
            let mut move_room = [0; 118];
            move_room[..2].copy_from_slice(&cell);
            let packets = app.dispatch(&mut session, 45, &move_room, now)?;
            assert!(packets.contains(&a(45, [1])));
            packets
        };
        let map_packet = packets.iter().find(|packet| packet.id == 29).context("缺少 N29")?;
        assert_eq!((u32at(&map_packet.body, 32)?, map_packet.body[36]), (map, actors));
        assert_eq!(map_packet.body.len(), 41 + usize::from(actors) * 22);
        assert!(map_packet.body[37..37 + usize::from(actors) * 22].chunks_exact(22).all(|row| row[12] == 140));
        assert!(app.dispatch(&mut session, 37, &[0; 8], now)?.contains(&a(37, [1])));
        let keys = session.solo.as_ref().unwrap().keys().to_vec();
        for key in keys {
            let mut death = [0; 6];
            death[..2].copy_from_slice(&key.to_le_bytes());
            death[4..].copy_from_slice(&2u16.to_le_bytes());
            let killed = app.dispatch(&mut session, 39, &death, now)?;
            assert!(killed.contains(&a(39, [1])) && killed.iter().any(|packet| packet.id == 38));
            assert!(session.solo.as_ref().unwrap().defeated_actor(key));
            now += 1;
        }
        assert!(session.solo.as_ref().unwrap().cleared.is_none());
    }

    // 新连接只能恢复原局的迷宫及难度。读回后按实际路径发主动放弃。
    let saved = app.db.solo_run(2, RAIN)?.context("缺少已保存的原局")?;
    assert_eq!(saved.current_map(), 100009341);
    let (mut session, _) = rain_region(&app, 5, now)?;
    app.dispatch(&mut session, 15, &[0; 4], now)?;
    let mut wrong_difficulty = entry;
    wrong_difficulty[4] = 3;
    assert!(app.dispatch(&mut session, 16, &wrong_difficulty, now).is_err());
    assert_eq!(app.db.solo_run(2, RAIN)?.as_ref(), Some(&saved));
    app.dispatch(&mut session, 16, &entry, now)?;
    assert_eq!(session.solo.as_ref().unwrap().id, saved.id);
    assert_eq!(session.solo.as_ref().unwrap().current_map(), 100009341);
    app.dispatch(&mut session, 37, &[0; 8], now)?;
    let exited = app.dispatch(&mut session, 42, &[], now + 1)?;
    assert!(exited.contains(&a(42, [1])) && exited.iter().any(|packet| packet.id == 23));
    assert_eq!(session.scene, Scene::Town);
    assert_eq!(session.town_region(), Some((168, 5)));
    assert_eq!(permission_level(&exited, RAIN), Some(4));
    assert!(app.db.solo_run(2, RAIN)?.is_none());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_seon_six_dungeons_keep_five_native_difficulties_and_gate_identity() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    let completed = [21166u32, 21185, 21191, 21192, 21194, 21221, 21237];
    let history = app.wire.characters[1].town.iter_mut().find(|packet| packet.id == 342).unwrap();
    let count = u32at(&history.body, 0)? + completed.len() as u32;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    app.resources.catalog.fame = 42821;

    let gates = [(5u8, 352u32, 100003343u32), (6, 353, 100003363), (7, 354, 100003386)];
    let dungeons = [
        (CLOUD, 100009322u32, [0, 1], 100009331u32, [6, 2]),
        (RAIN, 100009334, [0, 1], 100009345, [6, 0]),
        (100003308, 100009346, [0, 1], 100009353, [6, 0]),
        (100003309, 100009358, [0, 0], 100009365, [6, 1]),
        (100003310, 100009370, [0, 2], 100009377, [6, 1]),
        (100003311, 100009382, [0, 1], 100009389, [6, 2]),
    ];
    let thresholds = [23259, 29369, 33989, 38095, 42821];
    let mut now = 200;
    for (index, (id, first_map, start_cell, boss_map, boss_cell)) in dungeons.into_iter().enumerate() {
        let (area, gate, story) = gates[index / 2];
        let region = (168, u32::from(area));
        let routes: Vec<_> = app.resources.routes_in(region).filter(|route| route.id == id).collect();
        assert_eq!(routes.len(), 5, "{id} W{gate} 的原生普通档位不完整");
        let (mut session, permissions) = rain_region(&app, area, now)?;
        for (other_index, (other, ..)) in dungeons.into_iter().enumerate() {
            assert_eq!(permission_level(&permissions, other), (other_index / 2 == index / 2).then_some(4));
        }
        let foreign_gate = gates[(index / 2 + 1) % gates.len()].1;
        assert!(app.solo_routes_here(&session, Some(foreign_gate)).is_empty());

        for (difficulty, required) in thresholds.into_iter().enumerate() {
            let difficulty = difficulty as u8;
            let route = routes.iter().copied().find(|route| route.designated_difficulty() == Some(difficulty))
                .with_context(|| format!("{id} 缺少难度 {difficulty}"))?;
            assert_eq!((route.maximum_difficulty(), route.minimum_level, route.minimum_fame, route.maze), (difficulty, 110, required, 0));
            assert!(route.matches_selection(gate) && route.story_quest().is_none());
            assert!(!route.matches_selection(foreign_gate));
            assert_eq!(route.rooms.len(), 12);
            assert_eq!((route.rooms[0].map, route.rooms[0].cell), (first_map, start_cell));
            let boss = route.rooms.last().unwrap();
            assert_eq!((boss.map, boss.cell), (boss_map, boss_cell));
            assert!(route.allows_entry_with_fame(110, &completed, &[], required));
            assert!(!route.allows_entry_with_fame(110, &completed, &[], required - 1));
            assert!(!route.allows_entry_with_fame(110, &[], &completed, required));

            let opened = app.dispatch(&mut session, 15, &gate.to_le_bytes(), now)?;
            assert!(opened.contains(&a(15, [1])));
            assert_eq!(permission_level(&opened, id), Some(4));
            let mut entry = [0; 25];
            entry[..4].copy_from_slice(&id.to_le_bytes());
            entry[4] = difficulty;
            if difficulty == 0 {
                // 普通门不会吸纳别门白图、未接取的剧情或专用高级本，也不接收其他迷宫和难度。
                let foreign = dungeons[(index + 2) % dungeons.len()].0;
                for other in [foreign, story, 100003312, 100003318] {
                    assert!(!session.solo_choices().contains(&other));
                    let mut invalid = entry;
                    invalid[..4].copy_from_slice(&other.to_le_bytes());
                    assert!(app.dispatch(&mut session, 16, &invalid, now).is_err());
                    assert!(app.db.solo_run(2, other)?.is_none());
                }
                let mut invalid = entry;
                invalid[4] = 5;
                assert!(app.dispatch(&mut session, 16, &invalid, now).is_err());
                invalid = entry;
                invalid[7] = 1;
                assert!(app.dispatch(&mut session, 16, &invalid, now).is_err());
                invalid = entry;
                invalid[16..20].copy_from_slice(&completed[0].to_le_bytes());
                assert!(app.dispatch(&mut session, 16, &invalid, now).is_err());
                assert!(app.db.solo_run(2, id)?.is_none());
            }
            let entered = app.dispatch(&mut session, 16, &entry, now)?;
            assert!(entered.contains(&a(16, [1])));
            let start = entered.iter().find(|packet| packet.id == 28).context("缺少 N28")?;
            assert_eq!((u32at(&start.body, 0)?, start.body[4], start.body[7]), (id, difficulty, 0));
            assert_eq!(&start.body[8..10], &boss_cell);
            let map = entered.iter().find(|packet| packet.id == 29).context("缺少 N29")?;
            assert_eq!(u32at(&map.body, 32)?, first_map);
            let loaded = app.dispatch(&mut session, 37, &[0; 8], now)?;
            assert!(loaded.contains(&a(37, [1])));
            let saved = app.db.solo_run(2, id)?.context("缺少原局")?;
            assert!(saved.loaded);
            assert_eq!((saved.dungeon_id(), saved.maze(), saved.difficulty), (id, Some(0), difficulty));
            assert_eq!(session.solo.as_ref().unwrap().id, saved.id);
            assert_eq!(app.dispatch(&mut session, 37, &[0; 8], now + 1)?, [a(37, [1])]);
            assert_eq!(app.db.solo_run(2, id)?.as_ref(), Some(&saved));
            saved.validate_route(route)?;
            assert!(routes.iter().filter(|other| other.designated_difficulty() != Some(difficulty))
                .all(|other| saved.validate_route(other).is_err()));
            assert_eq!(app.frozen_solo_route(&saved).unwrap().designated_difficulty(), Some(difficulty));

            // W352 的另一普通入口仍使用相同原局身份；入口本身有独立的城镇许可。
            if gate == 352 {
                let alternate = app.resources.routes_in((177, 1)).find(|other| other.id == id
                    && other.designated_difficulty() == Some(difficulty)).context("缺少 W352 另一原生入口")?;
                assert!(alternate.matches_selection(gate));
                assert_eq!(alternate.maze, 0);
                saved.validate_route(alternate)?;
                // 旧阶段的选图条件与原局匹配是两次独立检查，不推断实际主线可同时到达两地。
                assert!(alternate.allows_entry_with_fame(110, &[21166, 21194], &[], required));
                assert!(!alternate.allows_entry_with_fame(110, &completed, &[], required));
                if id == RAIN && difficulty == 4 {
                    let (mut closed, _) = login(&app, 11, 1);
                    let mut destination = [0; 13];
                    destination[..4].copy_from_slice(&177u32.to_le_bytes());
                    destination[4..8].copy_from_slice(&1u32.to_le_bytes());
                    let projected = app.dispatch(&mut closed, 36, &destination, now)?;
                    assert_eq!(permission_level(&projected, id), None);
                    assert!(app.dispatch(&mut closed, 15, &gate.to_le_bytes(), now).is_err());
                    assert_eq!(app.db.solo_run(2, id)?.as_ref(), Some(&saved));
                    // 拒绝跨入口后，回到合法入口仍可恢复这份原局。
                    (session, _) = rain_region(&app, area, now)?;
                    app.dispatch(&mut session, 15, &gate.to_le_bytes(), now)?;
                    app.dispatch(&mut session, 16, &entry, now)?;
                    assert_eq!(session.solo.as_ref().unwrap().id, saved.id);
                }
            }
            let exited = app.dispatch(&mut session, 42, &[], now + 1)?;
            assert!(exited.contains(&a(42, [1])));
            assert_eq!(session.town_region(), Some(region));
            assert!(app.db.solo_run(2, id)?.is_none());
            now += 2;
        }
    }
    Ok(())
}

fn resume_seon_route(
    app: &App, area: u8, entry: &[u8; 25], saved: &game::dungeons::Run, now: u64,
) -> Result<Session> {
    let (mut session, _) = rain_region(app, area, now)?;
    let character = session.selected.unwrap();
    app.dispatch(&mut session, 15, &[0; 4], now)?;
    let mut wrong = *entry;
    wrong[4] = (saved.difficulty + 1) % 5;
    assert!(app.dispatch(&mut session, 16, &wrong, now).is_err());
    assert_eq!(app.db.solo_run(character, saved.dungeon_id())?.as_ref(), Some(saved));
    let entered = app.dispatch(&mut session, 16, entry, now)?;
    assert!(entered.contains(&a(16, [1])));
    let map = entered.iter().find(|packet| packet.id == 29).context("恢复缺少 N29")?;
    assert_eq!(u32at(&map.body, 32)?, saved.current_map());
    let loaded = app.dispatch(&mut session, 37, &[0; 8], now)?;
    assert!(loaded.contains(&a(37, [1])));
    if saved.cleared.is_some() {
        assert!(loaded.contains(&n(31, [0])));
    }
    let current = session.solo.as_ref().context("恢复缺少原局")?;
    assert_eq!((current.id, current.maze(), current.difficulty, current.room),
        (saved.id, saved.maze(), saved.difficulty, saved.room));
    assert_eq!(current.current_map(), saved.current_map());
    assert_eq!(current.keys(), saved.keys());
    assert_eq!(current.cleared, saved.cleared);
    for &key in current.keys() {
        assert_eq!(current.defeated_actor(key), saved.defeated_actor(key));
    }
    Ok(session)
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_seon_six_dungeons_clear_native_routes_and_resume_original_difficulty() -> Result<()> {
    use crate::tests::mainline::path;
    use game::Repository;

    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    let completed = [21166u32, 21185, 21191, 21192, 21194, 21221, 21237];
    let history = app.wire.characters[1].town.iter_mut().find(|packet| packet.id == 342).unwrap();
    let count = u32at(&history.body, 0)? + completed.len() as u32;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
    app.resources.catalog.fame = 42821;
    let mut now = 1000;
    for (dungeon, area) in [(CLOUD, 5), (RAIN, 5), (100003308, 6),
        (100003309, 6), (100003310, 7), (100003311, 7)] {
        for difficulty in 0..5u8 {
            let route = app.resources.routes_in((168, area.into())).find(|route| {
                route.id == dungeon && route.designated_difficulty() == Some(difficulty)
            }).with_context(|| format!("缺少神界普通图 {dungeon} 的 {difficulty} 档"))?;
            assert!(route.story_quest().is_none());
            assert_eq!(route.maze, 0);
            let path = path(route)?;
            assert_eq!(path.last().copied(), Some(route.rooms.len() - 1));
            let (mut session, _) = rain_region(&app, area, now)?;
            let character = session.selected.unwrap();
            app.dispatch(&mut session, 15, &[0; 4], now)?;
            let mut entry = [0; 25];
            entry[..4].copy_from_slice(&dungeon.to_le_bytes());
            entry[4] = difficulty;
            let entered = app.dispatch(&mut session, 16, &entry, now)?;
            assert!(entered.contains(&a(16, [1])));
            let run_id = session.solo.as_ref().unwrap().id;
            let mut resumed = false;
            for (ordinal, &room_index) in path.iter().enumerate() {
                let room = &route.rooms[room_index];
                assert!(room.battle_layers().is_empty() && !room.return_to_original);
                now += 1;
                let packets = if ordinal == 0 {
                    entered.clone()
                } else {
                    let mut request = [0; 118];
                    request[..2].copy_from_slice(&room.cell);
                    let packets = app.dispatch(&mut session, 45, &request, now)?;
                    assert!(packets.contains(&a(45, [1])));
                    packets
                };
                let map = packets.iter().find(|packet| packet.id == 29).context("进房缺少 N29")?;
                assert_eq!(u32at(&map.body, 32)?, room.map);
                assert!(app.dispatch(&mut session, 37, &[0; 8], now)?.contains(&a(37, [1])));
                let run = session.solo.as_ref().unwrap();
                assert_eq!((run.id, run.room, run.difficulty), (run_id, room_index, difficulty));
                if ordinal == 0 {
                    let saved = run.clone();
                    let mut skip = [0; 118];
                    skip[..2].copy_from_slice(&route.rooms.last().unwrap().cell);
                    assert!(app.dispatch(&mut session, 45, &skip, now).is_err());
                    assert!(app.dispatch(&mut session, 46, &[], now).is_err());
                    assert_eq!(app.db.solo_run(character, dungeon)?.as_ref(), Some(&saved));
                }
                let run = session.solo.as_ref().unwrap();
                let keys = run.keys().to_vec();
                let actors = run.current_monsters(room);
                let mut last_report = None;
                let mut clear_notified = false;
                for (key, actor) in keys.into_iter().zip(actors) {
                    if actor.nonblocking || session.solo.as_ref().unwrap().defeated_actor(key) {
                        continue;
                    }
                    let mut report = u32::from(key).to_le_bytes().to_vec();
                    if actor.cinematic_retirement {
                        report.extend([255, 255]);
                        report.resize(70, 0);
                        report[68] = 7;
                    } else {
                        report.extend(character.to_le_bytes());
                    }
                    let killed = app.dispatch(&mut session, 39, &report, now)?;
                    assert!(killed.contains(&a(39, [1])));
                    assert!(session.solo.as_ref().unwrap().defeated_actor(key));
                    clear_notified |= killed.contains(&n(31, [0]));
                    last_report = Some(report);
                }
                let final_room = room_index == route.rooms.len() - 1;
                assert_eq!(clear_notified, final_room);
                let saved = app.db.solo_run(character, dungeon)?.context("缺少房间检查点")?;
                assert_eq!((saved.id, saved.room, saved.difficulty), (run_id, room_index, difficulty));
                assert_eq!(saved.cleared.is_some(), final_room, "{dungeon}/{difficulty} 末房清场不符");
                if difficulty != 0 && !resumed && last_report.is_some() {
                    session = resume_seon_route(&app, area, &entry, &saved, now + 1)?;
                    resumed = true;
                }
                if final_room {
                    // 已完成的最终对象重复到达不能追加击杀或奖励。
                    let before = app.db.solo_run(character, dungeon)?.unwrap();
                    let assets = app.db.assets(character)?;
                    let last = last_report.as_ref().context("末房缺少最终击杀")?;
                    let repeated = app.dispatch(&mut session, 39, last, now + 1)?;
                    assert!(repeated.contains(&a(39, [1])));
                    assert!(!repeated.contains(&n(31, [0])));
                    assert_eq!(app.db.solo_run(character, dungeon)?.as_ref(), Some(&before));
                    assert_eq!(app.db.assets(character)?, assets);
                }
            }
            if difficulty == 0 {
                let cleared = app.db.solo_run(character, dungeon)?.context("缺少末房检查点")?;
                session = resume_seon_route(&app, area, &entry, &cleared, now + 2)?;
            } else {
                assert!(resumed, "{dungeon}/{difficulty} 缺少战斗中途原局复核");
            }
            let first = app.dispatch(&mut session, 46, &[], now + 3)?;
            let result = first.iter().find(|packet| packet.id == 35).context("缺少普通结算结果")?;
            let settled = app.db.solo_run(character, dungeon)?.context("缺少结算检查点")?;
            assert!(settled.can_confirm_result());
            assert_eq!((settled.id, settled.difficulty), (run_id, difficulty));
            let assets = app.db.assets(character)?;
            let role = serde_json::to_value(app.db.get(character)?)?;
            let repeated = app.dispatch(&mut session, 46, &[], now + 4)?;
            assert_eq!(repeated.iter().find(|packet| packet.id == 35), Some(result));
            assert_eq!(app.db.solo_run(character, dungeon)?.as_ref(), Some(&settled));
            assert_eq!(app.db.assets(character)?, assets);
            assert_eq!(serde_json::to_value(app.db.get(character)?)?, role);
            let retry = dungeon == RAIN && difficulty == 2;
            let exited = app.dispatch(&mut session, 72, &[1, u8::from(!retry), 1], now + 5)?;
            assert_eq!(session.town_region(), Some((168, area.into())));
            assert_eq!(permission_level(&exited, dungeon), Some(4));
            assert!(app.db.solo_run(character, dungeon)?.is_none());
            if retry {
                app.dispatch(&mut session, 15, &dungeon.to_le_bytes(), now + 6)?;
                let mut wrong = entry;
                wrong[4] = 3;
                assert!(app.dispatch(&mut session, 16, &wrong, now + 6).is_err());
                app.dispatch(&mut session, 16, &entry, now + 7)?;
                let next = session.solo.as_ref().unwrap();
                assert_ne!(next.id, run_id);
                assert_eq!((next.difficulty, next.maze()), (difficulty, Some(0)));
                app.dispatch(&mut session, 42, &[], now + 8)?;
                assert!(app.db.solo_run(character, dungeon)?.is_none());
            }
            now += 10;
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_seon_each_fame_threshold_is_rechecked_on_entry_and_resume() -> Result<()> {
    use game::Repository;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    let history = app.wire.characters[1].town.iter_mut().find(|packet| packet.id == 342).unwrap();
    let count = u32at(&history.body, 0)? + 3;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend([21191u32, 21194, 21237].into_iter().flat_map(u32::to_le_bytes));

    let mut now = 300;
    for (difficulty, required) in [23259, 29369, 33989, 38095, 42821].into_iter().enumerate() {
        let difficulty = difficulty as u8;
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&RAIN.to_le_bytes());
        entry[4] = difficulty;
        app.resources.catalog.fame = required - 1;
        let (_, lower) = rain_region(&app, 5, now)?;
        assert_eq!(permission_level(&lower, RAIN), Some(4));

        app.resources.catalog.fame = required;
        let (mut session, exact) = rain_region(&app, 5, now + 1)?;
        assert_eq!(permission_level(&exact, RAIN), Some(4));
        let character = session.selected.unwrap();
        if difficulty == 0 {
            app.db.change(character, |role| { role.level = 109; Ok(()) })?;
            assert_eq!(session.level(), Some(110));
            let permissions = app.solo_permissions(&session)?;
            assert_eq!(permission_level(&[permissions], RAIN), None);
            if let Ok(opened) = app.dispatch(&mut session, 15, &[0; 4], now + 2) {
                assert_eq!(permission_level(&opened, RAIN), None);
                assert!(!session.solo_choices().contains(&RAIN));
                app.dispatch(&mut session, 132, &[], now + 2)?;
            }
            assert_eq!(session.scene, Scene::Town);
            session.refresh_role(app.db.get(character)?);
            app.db.change(character, |role| { role.level = 110; Ok(()) })?;
            assert_eq!(session.level(), Some(109));
            let permissions = app.solo_permissions(&session)?;
            assert_eq!(permission_level(&[permissions], RAIN), Some(4));
            session.refresh_role(app.db.get(character)?);
        }
        let opened = app.dispatch(&mut session, 15, &[0; 4], now + 2)?;
        assert_eq!(permission_level(&opened, RAIN), Some(4));
        let choices = session.solo_choices().to_vec();
        app.resources.catalog.fame = required - 1;
        assert!(app.dispatch(&mut session, 16, &entry, now + 3).is_err());
        assert_eq!(session.scene, Scene::SoloSelection);
        assert_eq!(session.solo_choices(), choices);
        assert!(app.db.solo_run(2, RAIN)?.is_none());
        app.resources.catalog.fame = required;
        if difficulty == 0 {
            app.db.change(character, |role| { role.level = 109; Ok(()) })?;
            assert_eq!(session.level(), Some(110));
            assert!(app.dispatch(&mut session, 16, &entry, now + 3).is_err());
            assert_eq!(session.scene, Scene::SoloSelection);
            assert!(app.db.solo_run(character, RAIN)?.is_none());
            session.refresh_role(app.db.get(character)?);
            app.db.change(character, |role| { role.level = 110; Ok(()) })?;
            assert_eq!(session.level(), Some(109));
        }
        app.dispatch(&mut session, 16, &entry, now + 4)?;
        let saved = app.db.solo_run(2, RAIN)?.context("缺少神界原局")?;
        assert_eq!((saved.maze(), saved.difficulty), (Some(0), difficulty));

        let (mut resumed, _) = rain_region(&app, 5, now + 5)?;
        app.dispatch(&mut resumed, 15, &[0; 4], now + 6)?;
        app.resources.catalog.fame = required - 1;
        assert!(app.dispatch(&mut resumed, 16, &entry, now + 7).is_err());
        assert_eq!(app.db.solo_run(2, RAIN)?.as_ref(), Some(&saved));
        app.resources.catalog.fame = required;
        if difficulty == 0 {
            app.db.change(character, |role| { role.level = 109; Ok(()) })?;
            assert_eq!(resumed.level(), Some(110));
            assert!(app.dispatch(&mut resumed, 16, &entry, now + 7).is_err());
            assert_eq!(app.db.solo_run(character, RAIN)?.as_ref(), Some(&saved));
            app.db.change(character, |role| { role.level = 110; Ok(()) })?;
        }
        let mut wrong = entry;
        wrong[4] = difficulty.checked_sub(1).unwrap_or(1);
        assert!(app.dispatch(&mut resumed, 16, &wrong, now + 8).is_err());
        assert_eq!(app.db.solo_run(2, RAIN)?.as_ref(), Some(&saved));
        app.dispatch(&mut resumed, 16, &entry, now + 9)?;
        assert_eq!(resumed.solo.as_ref().unwrap().id, saved.id);
        app.dispatch(&mut resumed, 42, &[], now + 10)?;
        assert!(app.db.solo_run(2, RAIN)?.is_none());

        // 仅放入通用 C72 完成后已有的再次挑战入口条件，独立复核选图，不模拟神界清场奖励。
        if difficulty == 2 {
            resumed.solo_retry = Some(crate::session::SoloRetry { character: 2, dungeon: RAIN, maze: 0, difficulty });
            let reopened = app.dispatch(&mut resumed, 15, &RAIN.to_le_bytes(), now + 11)?;
            assert_eq!(permission_level(&reopened, RAIN), Some(4));
            assert!(app.dispatch(&mut resumed, 16, &wrong, now + 12).is_err());
            app.resources.catalog.fame = required - 1;
            assert!(app.dispatch(&mut resumed, 16, &entry, now + 13).is_err());
            assert_eq!(resumed.solo_retry.unwrap().difficulty, difficulty);
            assert_eq!(resumed.scene, Scene::SoloSelection);
            assert!(app.db.solo_run(2, RAIN)?.is_none());
            app.resources.catalog.fame = required;
            app.dispatch(&mut resumed, 16, &entry, now + 14)?;
            let run = resumed.solo.as_ref().unwrap();
            assert_ne!(run.id, saved.id);
            assert_eq!((run.maze(), run.difficulty), (Some(0), difficulty));
            app.dispatch(&mut resumed, 42, &[], now + 15)?;
        }
        now += 20;
    }
    Ok(())
}

// 三处菜单在后续普通图任务尚未完成时也有两行，当前角色只能看到这些档位。
#[test]
#[ignore = "需要本版原始资源"]
fn v50_seon_display_keeps_both_rows_without_granting_the_missing_quest() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    app.resources.catalog.fame = 35878;
    for (town, area, prerequisite, first) in [
        (177u32, 1u32, 21166u32, CLOUD),
        (168, 6, 21192, 100003308),
        (168, 7, 21194, 100003310),
    ] {
        let history = app.wire.characters[1].town.iter_mut().find(|packet| packet.id == 342).unwrap();
        let mut completed = wire::quests::known_completed(&history.body)?;
        completed.retain(|id| !matches!(*id, 21166 | 21185 | 21192 | 21194 | 21221 | 21237));
        completed.push(prerequisite);
        history.body = (completed.len() as u32).to_le_bytes().to_vec();
        history.body.extend(completed.into_iter().flat_map(u32::to_le_bytes));
        let (mut session, _) = login(&app, 11, 1);
        let mut position = [0; 13];
        position[..4].copy_from_slice(&town.to_le_bytes());
        position[4..8].copy_from_slice(&area.to_le_bytes());
        let entered = app.dispatch(&mut session, 36, &position, 501)?;
        let opened = app.dispatch(&mut session, 15, &[0; 4], 502)?;
        for id in [first, first + 1] {
            assert_eq!(permission_level(&entered, id), Some(4), "{town}/{area} {id}");
            assert_eq!(permission_level(&opened, id), Some(4));
            assert!(!session.solo_choices().contains(&id));
            let mut request = [0; 25];
            request[..4].copy_from_slice(&id.to_le_bytes());
            for difficulty in [0, 4] {
                request[4] = difficulty;
                assert!(app.dispatch(&mut session, 16, &request, 503).is_err());
            }
            assert!(app.db.solo_run(2, id)?.is_none());
        }
        let cancelled = app.dispatch(&mut session, 132, &[], 504)?;
        assert!(cancelled.contains(&a(132, [1])));
        assert_eq!(permission_level(&cancelled, first), Some(4));
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_seon_story_menus_keep_ordinary_rows_and_load_the_selected_quest() -> Result<()> {
    use resources::quests::quest_progress_id;

    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into() }),
        ..Config::default()
    })?;
    app.resources.catalog.fame = 35878;
    let character = 2;
    // 模拟已接取但未完成的同门剧情及其相应阶段的城镇资格。
    let cases = [
        (177u32, 1u32, 21166u32, CLOUD, 100003342u32, 21171u16, 3u8),
        (168, 5, 21194, CLOUD, 100003383, 21224, 2),
        (168, 6, 21192, 100003308, 100003362, 21201, 2),
        (168, 7, 21194, 100003310, 100003384, 21225, 2),
        (168, 7, 21194, 100003310, 100003402, 21236, 3),
    ];
    for (town, area, prerequisite, ordinary, story, quest, difficulty) in cases {
        let history = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
        *history = wire::quests::completed(&[prerequisite])?;
        let key = quest_progress_id(quest);
        let progress = app.db.record_progress(character, key, |state| {
            state.accepted = true;
            Ok(())
        })?;
        let (mut s, _) = login(&app, 11, 1);
        let original_assets = app.db.assets(character)?;
        let expected = [(5000, 0), (ordinary, 4), (ordinary + 1, 4), (story, 3)];
        let menu = |packets: &[Packet]| -> Result<()> {
            let mut permissions = packets.iter().filter(|p| p.kind == 0 && p.id == 5);
            let permission = permissions.next().context("缺少同门 N5")?;
            assert!(permissions.next().is_none());
            assert_eq!(permission.body.len(), 2 + 5 * expected.len());
            let rows = permission.body[2..].chunks_exact(5)
                .map(|row| Ok((u32at(row, 0)?, row[4])))
                .collect::<Result<Vec<_>>>()?;
            assert_eq!(rows, expected, "{town}/{area} {quest}");
            Ok(())
        };

        let mut region = [0; 13];
        region[..4].copy_from_slice(&town.to_le_bytes());
        region[4..8].copy_from_slice(&area.to_le_bytes());
        menu(&app.dispatch(&mut s, 36, &region, 600)?)?;
        let opened = app.dispatch(&mut s, 15, &[0; 4], 601)?;
        assert!(opened.contains(&a(15, [1])));
        menu(&opened)?;
        assert!(s.solo_choices().contains(&story));
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&ordinary.to_le_bytes());
        entry[4] = 4;
        // 五档展示不会授权低名望角色进入普通噩梦档。
        assert!(app.dispatch(&mut s, 16, &entry, 602).is_err());
        assert!(app.db.solo_run(character, ordinary)?.is_none());

        if (town, area) == (168, 5) {
            // 有进行中剧情时，同门满足实际资格的普通档仍使用独立原局。
            entry[4] = 0;
            assert!(app.dispatch(&mut s, 16, &entry, 603)?.contains(&a(16, [1])));
            let normal = app.db.solo_run(character, ordinary)?.context("缺少普通档原局")?;
            assert_eq!(app.frozen_solo_route(&normal).unwrap().story_quest(), None);
            assert!(app.db.solo_run(character, story)?.is_none());
            app.dispatch(&mut s, 37, &[0; 8], 604)?;
            menu(&app.dispatch(&mut s, 42, &[], 605)?)?;
            assert!(app.db.solo_run(character, ordinary)?.is_none());
            assert_eq!(app.db.progress(character, key)?, progress);
            menu(&app.dispatch(&mut s, 15, &[0; 4], 606)?)?;
            entry[4] = 4;
        }

        if story == 100003402 {
            let choices = s.solo_choices().to_vec();
            let repeated = app.dispatch(&mut s, 15, &u32::MAX.to_le_bytes(), 603)?;
            assert!(!repeated.contains(&a(15, [1])));
            assert_eq!(s.solo_choices(), choices);
            let canceled = app.dispatch(&mut s, 132, &[], 604)?;
            assert!(canceled.contains(&a(132, [1])));
            assert_eq!(s.town_region(), Some((town, area)));
            menu(&canceled)?;
            assert!(app.db.solo_run(character, story)?.is_none());
            menu(&app.dispatch(&mut s, 15, &[0; 4], 605)?)?;
        }

        entry[..4].copy_from_slice(&story.to_le_bytes());
        entry[16..20].copy_from_slice(&u32::from(quest).to_le_bytes());
        assert!(app.dispatch(&mut s, 16, &entry, 606).is_err(), "剧情没有第五档");
        entry[4] = difficulty;
        let entered = app.dispatch(&mut s, 16, &entry, 607)?;
        assert!(entered.contains(&a(16, [1])));
        let start = entered.iter().find(|p| p.kind == 0 && p.id == 28).context("缺少剧情 N28")?;
        assert_eq!((u32at(&start.body, 0)?, start.body[4], start.body[7]), (story, difficulty, 0));
        let run = app.db.solo_run(character, story)?.context("缺少剧情原局")?;
        let route = app.frozen_solo_route(&run).context("缺少本档原生剧情")?;
        assert_eq!(route.story_quest(), Some(u32::from(quest)));
        let map = entered.iter().find(|p| p.kind == 0 && p.id == 29).context("缺少剧情 N29")?;
        assert_eq!(u32at(&map.body, 32)?, route.rooms[0].map);
        assert_eq!(run.current_map(), route.rooms[0].map);
        assert!(app.dispatch(&mut s, 37, &[0; 8], 608)?.contains(&a(37, [1])));
        assert!(app.db.solo_run(character, story)?.unwrap().loaded);
        let exited = app.dispatch(&mut s, 42, &[], 609)?;
        assert!(exited.contains(&a(42, [1])));
        assert_eq!(s.town_region(), Some((town, area)));
        menu(&exited)?;
        assert!(app.db.solo_run(character, story)?.is_none());
        assert_eq!(app.db.progress(character, key)?, progress);
        assert_eq!(app.db.assets(character)?, original_assets);
        app.db.record_progress(character, key, |state| {
            *state = Default::default();
            Ok(())
        })?;
    }
    Ok(())
}

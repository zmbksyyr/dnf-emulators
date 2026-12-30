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
    let (_, denied) = rain_region(&app, 5, 100)?;
    assert_eq!(permission_level(&denied, RAIN), None);
    app.resources.catalog.fame = 42820;
    let (_, lower) = rain_region(&app, 5, 101)?;
    assert_eq!(permission_level(&lower, RAIN), Some(3));
    app.resources.catalog.fame = 42821;
    let (_, elsewhere) = rain_region(&app, 1, 102)?;
    assert_eq!(permission_level(&elsewhere, RAIN), None);
    let (mut session, permissions) = rain_region(&app, 5, 103)?;
    assert_eq!(permission_level(&permissions, RAIN), Some(4));
    assert_eq!(permission_level(&permissions, CLOUD), Some(4));
    let opened = app.dispatch(&mut session, 15, &[0; 4], 104)?;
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

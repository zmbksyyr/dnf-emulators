mod airship;

use super::*;

#[test]
fn town_presence_tracks_committed_outdoors_only() -> anyhow::Result<()> {
    use crate::session::Scene;
    let app = app();
    let mut client = crate::ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
    client.dispatch(&app, 4, 2, &[1, 0], 2)?;
    assert_eq!(client.town_presence(&app), None);
    client.dispatch(&app, 666, 3, &[], 3)?;
    let room = [38, 0, 0, 0, 1, 0, 0, 0, 32, 2, 55, 1, 0];
    client.dispatch(&app, 36, 4, &room, 4)?;
    assert_eq!(client.town_presence(&app), None);
    client.dispatch(&app, 1418, 5, &[], 5)?;
    let outside = client.town_presence(&app).unwrap();
    assert_eq!((outside.channel, outside.character), (11, 2));
    assert_eq!((outside.location.town, outside.location.area), (38, 0));
    client.dispatch(&app, 35, 6, &[51, 2, 193, 0, 3], 6)?;
    let moved = client.town_presence(&app).unwrap();
    assert!(outside.same_area(moved));
    assert_eq!(
        (moved.location.x, moved.location.y, moved.location.movement),
        (563, 193, 3)
    );
    assert!(client.dispatch(&app, 36, 7, &[1], 7).is_err());
    assert_eq!(client.town_presence(&app), Some(moved));
    client.dispatch(&app, 623, 8, &[51, 2, 193, 0, 0], 8)?;
    assert_eq!(client.town_presence(&app).unwrap().location.movement, 0);
    let mut destination = [0; 13];
    for town in [76, 255] {
        destination[0] = town;
        client.dispatch(&app, 36, 9, &destination, 9)?;
        assert_eq!(client.town_presence(&app), None);
    }
    destination[0] = 40;
    client.dispatch(&app, 36, 10, &destination, 10)?;
    assert!(!outside.same_area(client.town_presence(&app).unwrap()));
    // 切场可能保留城镇落点。副本、练习场和特殊频道不能靠旧坐标加入同场。
    for scene in [Scene::SoloSelection, Scene::Solo, Scene::Training, Scene::Island] {
        client.session.scene = scene;
        assert_eq!(client.town_presence(&app), None);
    }
    client.session.scene = Scene::Town;
    client.session.channel = 91;
    assert_eq!(client.town_presence(&app), None);
    client.session.channel = 11;
    client.dispatch(&app, 7, 11, &[], 11)?;
    assert_eq!(client.town_presence(&app), None);
    Ok(())
}

#[test]
fn town_presence_admitted_recruitment_is_public_but_camp_is_private() -> anyhow::Result<()> {
    let app = app();
    let mut client = crate::ClientSession::new(91, 33104);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", 1)?;
    client.dispatch(&app, 4, 2, &[1, 0], 2)?;
    client.dispatch(&app, 666, 3, &[], 3)?;
    let entrance = &app.resources.catalog.island_entrance;
    assert!(client.session.island_admitted);
    let visible = client.town_presence(&app).unwrap();
    assert_eq!(visible.channel, 91);
    assert_eq!(visible.location.town, entrance.recruit.town);
    assert_eq!(visible.location.area, entrance.recruit.area);
    let mut camp = [0; 13];
    camp[..4].copy_from_slice(&entrance.camp.town.to_le_bytes());
    camp[4..8].copy_from_slice(&entrance.camp.area.to_le_bytes());
    client.dispatch(&app, 36, 4, &camp, 4)?;
    assert_eq!(client.town_presence(&app), None);
    Ok(())
}

#[test]
fn five_roles_channels_training_and_town() {
    let app = app();
    for slot in 0..5 {
        for ch in [11, 91, 11] {
            let (mut s, town) = login(&app, ch, slot);
            let completed = &town.iter().find(|p| p.id == 342).unwrap().body;
            let quests: Vec<_> = completed[4..]
                .as_chunks::<4>()
                .0
                .iter()
                .copied()
                .map(u32::from_le_bytes)
                .collect();
            assert!(quests.contains(&10100));
            let expected_fame = if slot > 0 { 57067 } else { 0 };
            if slot > 0 {
                assert!(!quests.contains(&21284));
                let weekly = &town.iter().find(|p| p.id == 2262).unwrap().body;
                assert_eq!(&weekly[40..48], &[0; 8]);
                let fame = &town.iter().find(|p| p.id == 2265).unwrap().body;
                assert_eq!(wire::u32at(fame, 4).unwrap(), expected_fame);
                assert_eq!(wire::u32at(fame, 8).unwrap(), expected_fame);
            }
            let area = town.iter().find(|p| p.id == 23).unwrap();
            assert_eq!(wire::u16at(&area.body, 0).unwrap(), slot + 1);
            assert_eq!(
                wire::u32at(&area.body, 2).unwrap(),
                if ch == 11 { 39 } else { 178 }
            );
            let baseline = &app.wire.characters[slot as usize].town;
            let r = app.db.get(slot + 1).unwrap();
            for mut p in town.into_iter().filter(|p| p.id == 2) {
                assert_eq!(p.body[4], ch);
                p.body[4] = 11;
                let old = baseline
                    .iter()
                    .find(|v| v.id == 2 && v.body[0] == p.body[0])
                    .unwrap();
                let fame_offset = if p.body[0] == 0 { 151 } else { 26 };
                assert_eq!(wire::u32at(&p.body, fame_offset).unwrap(), expected_fame);
                p.body[fame_offset..fame_offset + 4]
                    .copy_from_slice(&old.body[fame_offset..fame_offset + 4]);
                if p.body[0] == 0 {
                    let name = r.name.as_bytes();
                    assert_eq!(&p.body[44..44 + name.len()], name);
                    assert!(p.body[44 + name.len()..61].iter().all(|&b| b == 0));
                    assert_eq!(wire::u32at(&p.body, 217).unwrap() as usize, name.len());
                    assert_eq!(&p.body[221..221 + name.len()], name);
                    p.body[44..61].copy_from_slice(&old.body[44..61]);
                    let old_end = 221 + wire::u32at(&old.body, 217).unwrap() as usize;
                    p.body.splice(
                        217..221 + name.len(),
                        old.body[217..old_end].iter().copied(),
                    );
                }
                assert_eq!(p.body, old.body, "N2 slot {slot}");
                if slot != 0 && p.body[0] == 1 {
                    assert_eq!(wire::u16at(&p.body, 334).unwrap(), 4400);
                }
            }
            let (_, v) = login(&app, ch, slot);
            let book = |role| wire::character::skill_book(role, &app.resources.catalog).unwrap();
            assert!(v.contains(&book(&r)), "N19 slot {slot}");
            let mut legacy = r.clone();
            if slot != 0 {
                // 旧模板的一觉主动只有首级，单独核对成长后，其余字段仍逐字对照。
                let id = [57, 24, 95, 127][usize::from(slot - 1)];
                let skill = legacy.skills.iter_mut().find(|s| s.id == id).unwrap();
                assert_eq!((skill.floor, skill.level), (13, 13));
                skill.floor = 1;
                skill.level = 1;
            }
            if slot != 3 {
                let old = baseline.iter().find(|v| v.id == 19).unwrap();
                assert_eq!(book(&legacy).body, old.body, "N19 slot {slot}");
            }
            dispatch(&app, &mut s, 36, &[9, 0, 0, 0, 3, 0, 0, 0, 9, 1, 0, 2, 5]);
            dispatch(&app, &mut s, 15, &5000u32.to_le_bytes());
            let mut enter = [0; 25];
            enter[..4].copy_from_slice(&5000u32.to_le_bytes());
            let v = dispatch(&app, &mut s, 16, &enter);
            assert_eq!(wire::u32at(&v[2].body, 32).unwrap(), 36250);
            dispatch(&app, &mut s, 37, &[]);
            let v = dispatch(&app, &mut s, 42, &[]);
            assert_eq!(wire::u32at(&v[2].body, 2).unwrap(), 9);
            dispatch(&app, &mut s, 7, &[]);
            assert!(s.selected.is_none())
        }
    }
}
#[test]
fn v50_elvengard_seria_door_saves_the_outdoor_position() {
    let app = app();
    let room = resources::TownSpawn {
        town: 38,
        area: 1,
        x: 544,
        y: 311,
    };
    app.db
        .change(2, |role| {
            role.created = true;
            role.last_town = Some(room);
            Ok(())
        })
        .unwrap();
    let enter_town = || {
        let mut session = Session::new(11, 33102);
        dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
        dispatch(&app, &mut session, 4, &1u16.to_le_bytes());
        dispatch(&app, &mut session, 666, &[]);
        session
    };
    let mut session = enter_town();
    assert_eq!(session.town_position(), Some(room));
    let ack = wire::a(1418, [1, 38, 0, 0, 0]);
    assert_eq!(dispatch(&app, &mut session, 1418, &[1]), [ack.clone()]);
    assert_eq!(session.town_position(), Some(room));

    let packets = dispatch(&app, &mut session, 1418, &[]);
    assert_eq!(packets.len(), 3);
    assert_eq!(packets[0], ack);
    assert_eq!(
        packets[1],
        wire::n(23, [2, 0, 38, 0, 0, 0, 0, 0, 0, 0, 110, 2, 196, 0, 0, 1])
    );
    assert_eq!(
        packets[2],
        wire::n(
            24,
            [38, 0, 0, 0, 0, 0, 0, 0, 1, 0, 2, 0, 110, 2, 196, 0, 0, 1, 1]
        )
    );
    let outside = resources::TownSpawn {
        town: 38,
        area: 0,
        x: 622,
        y: 196,
    };
    assert_eq!(session.town_position(), Some(outside));
    assert_eq!(app.db.get(2).unwrap().last_town, Some(outside));
    assert_eq!(dispatch(&app, &mut session, 1418, &[]), [ack]);
    assert_eq!(enter_town().town_position(), Some(outside));
}

#[test]
fn v50_west_coast_seria_door_waits_for_client_return_movement() {
    let mut app = app();
    let route = resources::dungeons::SoloDungeon::parse(
        br#"{"id":991,"town":40,"area":0,"rooms":[{"cell":[0,0],"map":1101,
        "monsters":[{"ordinal":1,"template":7,"level":1,"boss":true}]}]}"#,
        &app.resources.items,
    )
    .unwrap();
    app.resources.solo_dungeons.insert(route.id, vec![route]);
    let west_coast = resources::TownSpawn {
        town: 40,
        area: 0,
        x: 470,
        y: 180,
    };
    let room = resources::TownSpawn {
        town: 38,
        area: 1,
        x: 544,
        y: 311,
    };
    app.db
        .change(2, |role| {
            role.created = true;
            role.last_town = Some(west_coast);
            Ok(())
        })
        .unwrap();
    let select_role = |session: &mut Session| {
        dispatch(&app, session, 4, &1u16.to_le_bytes());
        dispatch(&app, session, 666, &[]);
    };
    let connect = || {
        let mut session = Session::new(11, 33102);
        dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001");
        select_role(&mut session);
        session
    };
    let move_town = |from: resources::TownSpawn, to: resources::TownSpawn, movement: u8| {
        let mut request = [0; 25];
        request[..4].copy_from_slice(&to.town.to_le_bytes());
        request[4..8].copy_from_slice(&to.area.to_le_bytes());
        request[8..10].copy_from_slice(&to.x.to_le_bytes());
        request[10..12].copy_from_slice(&to.y.to_le_bytes());
        request[12] = movement;
        request[13..17].copy_from_slice(&from.town.to_le_bytes());
        request[17..19].copy_from_slice(&(from.area as u16).to_le_bytes());
        request
    };
    let mut session = connect();
    let enter = move_town(west_coast, room, 0);
    let ack_west_coast = wire::a(1418, [1, 40, 0, 0, 0]);
    let ack_elvengard = wire::a(1418, [1, 38, 0, 0, 0]);

    for _ in 0..2 {
        assert_eq!(
            dispatch(&app, &mut session, 36, &enter)[0],
            wire::a(36, [1])
        );
    }
    assert_eq!(
        dispatch(&app, &mut session, 1418, &[1]),
        [ack_elvengard.clone()]
    );
    for _ in 0..2 {
        assert_eq!(
            dispatch(&app, &mut session, 1418, &[]),
            [ack_west_coast.clone()]
        );
    }
    assert_eq!(session.town_position(), Some(room));
    assert_eq!(app.db.get(2).unwrap().last_town, Some(room));

    let packets = dispatch(&app, &mut session, 36, &move_town(room, west_coast, 5));
    assert_eq!(packets[0], wire::a(36, [1]));
    assert_eq!(packets[1].id, 23);
    assert_eq!(packets[2].id, 24);
    assert_eq!(session.town_position(), Some(west_coast));
    assert_eq!(app.db.get(2).unwrap().last_town, Some(west_coast));

    // A request giving a different source cannot use the West Coast return path.
    dispatch(&app, &mut session, 36, &move_town(room, room, 0));
    let packets = dispatch(&app, &mut session, 1418, &[]);
    assert_eq!(packets[0], ack_elvengard);
    assert_eq!(session.town_region(), Some((38, 0)));

    let dungeon_gate = resources::TownSpawn {
        town: 40,
        area: 3,
        x: 103,
        y: 92,
    };
    dispatch(&app, &mut session, 36, &move_town(room, dungeon_gate, 0));
    dispatch(&app, &mut session, 36, &enter);
    assert_eq!(dispatch(&app, &mut session, 1418, &[])[0], ack_elvengard);
    assert_eq!(session.town_region(), Some((38, 0)));

    dispatch(&app, &mut session, 36, &move_town(room, west_coast, 0));
    dispatch(&app, &mut session, 36, &enter);
    dispatch(&app, &mut session, 7, &[]);
    select_role(&mut session);
    assert_eq!(session.town_position(), Some(room));

    // 重选后可以直接选传送目的地，无需先询问房门返程位置。
    assert!(dispatch(&app, &mut session, 623, &[20, 0, 30, 0, 0]).is_empty());
    assert_eq!(session.town_region(), Some((38, 1)));
    assert_eq!(app.db.get(2).unwrap().last_town, Some(room));
    let packets = dispatch(&app, &mut session, 36, &move_town(room, west_coast, 5));
    assert_eq!(packets[0], wire::a(36, [1]));
    assert_eq!(packets.iter().map(|p| p.id).collect::<Vec<_>>(), [36, 23, 24, 5]);
    assert_eq!(session.town_position(), Some(west_coast));
    assert_eq!(app.db.get(2).unwrap().last_town, Some(west_coast));

    dispatch(&app, &mut session, 36, &enter);
    dispatch(&app, &mut session, 7, &[]);
    select_role(&mut session);
    assert_eq!(session.town_position(), Some(room));
    assert_eq!(dispatch(&app, &mut session, 1418, &[])[0], ack_elvengard);
    assert_eq!(session.town_region(), Some((38, 0)));
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn v50_seria_room_returns_to_admitted_pvf_town() -> anyhow::Result<()> {
    use game::quests::ProgressRepository;
    use resources::{TownSpawn, quests::quest_progress_id};

    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Default::default()
    })?;
    let room = app.resources.catalog.starting_town.unwrap();
    let outside = app.resources.town_shops.seria_outdoor.unwrap();
    let move_town = |from: TownSpawn, to: TownSpawn| {
        let mut request = [0; 25];
        request[..4].copy_from_slice(&to.town.to_le_bytes());
        request[4..8].copy_from_slice(&to.area.to_le_bytes());
        request[8..10].copy_from_slice(&to.x.to_le_bytes());
        request[10..12].copy_from_slice(&to.y.to_le_bytes());
        request[13..17].copy_from_slice(&from.town.to_le_bytes());
        request[17..19].copy_from_slice(&(from.area as u16).to_le_bytes());
        request
    };
    for (slot, town, history, admitted) in [
        (1, 39, &[3156][..], true),
        (2, 60, &[6201][..], true),
        (3, 60, &[][..], false),
    ] {
        let id = app.db.role_at_slot(slot)?.id;
        app.db.change(id, |role| {
            role.created = true;
            role.last_town = Some(room);
            Ok(())
        })?;
        for &quest in history {
            app.db.record_progress(id, quest_progress_id(quest), |progress| {
                progress.claimed = true;
                Ok(())
            })?;
        }
        if town == 60 {
            app.db.record_progress(id, quest_progress_id(6202), |progress| {
                progress.accepted = true;
                Ok(())
            })?;
        }
        let (mut s, _) = login(&app, 11, slot);
        let warp = app.resources.town_shops.seria_warps[&town];
        let (completed, active) = app.entry_quest_states(id)?;
        assert!(history.iter().all(|quest| completed.contains(&u32::from(*quest))));
        assert_eq!(
            app.resources.town_shops.allows_region((warp.town, warp.area), s.role.as_ref().unwrap().level, &completed, &active),
            admitted,
            "返程用例的原生区域资格与预期不符：{town}"
        );
        let origin = TownSpawn { x: warp.x - 11, y: warp.y + 7, ..warp };
        let enter = move_town(origin, room);
        let stale_return = move_town(room, warp);
        let position = |s: &mut Session, op, point: TownSpawn, movement| {
            let mut body = [0; 5];
            body[..2].copy_from_slice(&point.x.to_le_bytes());
            body[2..4].copy_from_slice(&point.y.to_le_bytes());
            body[4] = movement;
            dispatch(&app, s, op, &body);
        };
        let walk_to_origin = |s: &mut Session| {
            position(s, 35, origin, 3);
            position(s, 623, origin, 0);
        };
        dispatch(&app, &mut s, 36, &move_town(room, warp));
        walk_to_origin(&mut s);
        assert_eq!(s.town_position(), Some(origin));
        assert_eq!(app.db.get(id)?.last_town, Some(warp));
        for _ in 0..2 {
            dispatch(&app, &mut s, 36, &enter);
        }
        assert_eq!(s.town_position(), Some(room));
        assert_eq!(app.db.get(id)?.last_town, Some(room));
        assert_eq!(dispatch(&app, &mut s, 1418, &[1]), [wire::a(1418, [1, 38, 0, 0, 0])]);
        let packets = dispatch(&app, &mut s, 1418, &[]);
        if admitted {
            let at_origin = wire::town::Location::new(origin.town, origin.area, origin.x, origin.y);
            assert_eq!(packets[..3], [wire::a(1418, [1, town as u8, 0, 0, 0]), at_origin.area_update(id), at_origin.users(id)]);
            assert_eq!(s.town_position(), Some(origin));
            assert_eq!(app.db.get(id)?.last_town, Some(origin));
            // 无效目的地解析不能丢失本次返程确认状态。紧随的原生静态点重申才有效。
            assert!(app.dispatch(&mut s, 36, &[1], 1).is_err());
            // 同坐标移动状态同步并未改变实际落点，随后旧房静态点仍只是确认。
            for (op, movement) in [(35, 3), (623, 0)] {
                position(&mut s, op, origin, movement);
                let expected = wire::town::Location { movement, ..at_origin };
                assert_eq!(dispatch(&app, &mut s, 36, &stale_return), [wire::a(36, [1]), expected.area_update(id), expected.users(id)]);
                assert_eq!(s.town_position(), Some(origin));
                assert_eq!(app.db.get(id)?.last_town, Some(origin));
            }
            for _ in 0..2 {
                assert_eq!(dispatch(&app, &mut s, 36, &stale_return), [wire::a(36, [1]), at_origin.area_update(id), at_origin.users(id)]);
                assert_eq!(s.town_position(), Some(origin));
                assert_eq!(app.db.get(id)?.last_town, Some(origin));
            }
            // 相同静态目的地由当前真实区域提出时仍是普通移动。
            dispatch(&app, &mut s, 36, &move_town(origin, warp));
            assert_eq!(s.town_position(), Some(warp));
            assert_eq!(app.db.get(id)?.last_town, Some(warp));

            walk_to_origin(&mut s);
            dispatch(&app, &mut s, 36, &enter);
            dispatch(&app, &mut s, 1418, &[]);
            // 旧房来源但实际目的地并非本城原生静态点，不属于返程确认。
            let moved = TownSpawn { x: origin.x - 3, ..origin };
            dispatch(&app, &mut s, 36, &move_town(room, moved));
            assert_eq!(s.town_position(), Some(moved));
            assert_eq!(app.db.get(id)?.last_town, Some(moved));

            for (op, movement) in [(35, 3), (623, 0)] {
                walk_to_origin(&mut s);
                dispatch(&app, &mut s, 36, &enter);
                dispatch(&app, &mut s, 1418, &[]);
                // 实际移动后即使走回原坐标，也不恢复已经结束的返程确认。
                position(&mut s, op, moved, movement);
                assert_eq!(s.town_position(), Some(moved));
                position(&mut s, op, origin, 0);
                assert_eq!(s.town_position(), Some(origin));
                assert_eq!(app.db.get(id)?.last_town, Some(origin));
                dispatch(&app, &mut s, 36, &stale_return);
                assert_eq!(s.town_position(), Some(warp));
                assert_eq!(app.db.get(id)?.last_town, Some(warp));
            }

            walk_to_origin(&mut s);
            dispatch(&app, &mut s, 36, &enter);
            dispatch(&app, &mut s, 7, &[]);
            dispatch(&app, &mut s, 4, &slot.to_le_bytes());
            dispatch(&app, &mut s, 666, &[]);
            assert_eq!(s.town_position(), Some(room));
            let packets = dispatch(&app, &mut s, 1418, &[]);
            assert_eq!(packets[0], wire::a(1418, [1, 38, 0, 0, 0]));
            assert_eq!(s.town_position(), Some(outside));
        } else {
            assert_eq!(packets[0], wire::a(1418, [1, 38, 0, 0, 0]));
            assert_eq!(s.town_position(), Some(outside));
        }
        assert_eq!(app.db.get(id)?.last_town, Some(outside));
    }
    Ok(())
}

#[test]
fn integrated_world_town_channels_are_distinct_from_special_channels() {
    use crate::session::Session;
    for channel in [11, 12, 13, 14, 15, 16, 17, 19] {
        assert!(Session::new(channel, 33102).integrated_world_town_channel());
    }
    for channel in [18, 91, 92, 93, 94, 95] {
        assert!(!Session::new(channel, 33102).integrated_world_town_channel());
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn v50_integrated_world_town_position_and_seria_return_keep_mode_boundaries() -> anyhow::Result<()> {
    use game::quests::ProgressRepository;
    use resources::{TownSpawn, quests::quest_progress_id};

    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Default::default()
    })?;
    let room = app.resources.catalog.starting_town.unwrap();
    let warp = app.resources.town_shops.seria_warps[&39];
    let origin = TownSpawn { x: warp.x - 11, y: warp.y + 7, ..warp };
    let slot = 1;
    let id = app.db.role_at_slot(slot)?.id;
    app.db.change(id, |role| {
        role.created = true;
        role.last_town = Some(room);
        Ok(())
    })?;
    app.db.record_progress(id, quest_progress_id(3156), |progress| {
        progress.claimed = true;
        Ok(())
    })?;
    let (mut s, _) = login(&app, 11, slot);
    let (completed, active) = app.entry_quest_states(id)?;
    assert!(app.resources.town_shops.allows_region((warp.town, warp.area), s.level().unwrap(), &completed, &active));
    let move_town = |from: TownSpawn, to: TownSpawn| {
        let mut body = [0; 25];
        body[..4].copy_from_slice(&to.town.to_le_bytes());
        body[4..8].copy_from_slice(&to.area.to_le_bytes());
        body[8..10].copy_from_slice(&to.x.to_le_bytes());
        body[10..12].copy_from_slice(&to.y.to_le_bytes());
        body[13..17].copy_from_slice(&from.town.to_le_bytes());
        body[17..19].copy_from_slice(&(from.area as u16).to_le_bytes());
        body
    };
    let reselect = |s: &mut crate::session::Session, channel| {
        // 只在应用夹具中选择已知普通世界类型，不新增连接或频道配置。
        s.channel = channel;
        dispatch(&app, s, 7, &[]);
        dispatch(&app, s, 4, &slot.to_le_bytes());
        dispatch(&app, s, 666, &[])
    };
    let mut expected = room;
    for channel in [12, 13, 16, 17, 19] {
        let entered = reselect(&mut s, channel);
        assert_eq!(s.town_position(), Some(expected));
        assert!(entered.contains(&s.loc.area_update(id)) && entered.contains(&s.loc.users(id)));
        assert_eq!(app.db.get(id)?.last_town, Some(expected));
        if expected == room {
            let moved = dispatch(&app, &mut s, 36, &move_town(room, warp));
            assert_eq!(moved[0], wire::a(36, [1]));
            assert!(moved.contains(&s.loc.area_update(id)));
            assert_eq!(app.db.get(id)?.last_town, Some(warp));
        }
        let mut walking = [0; 7];
        walking[..2].copy_from_slice(&origin.x.to_le_bytes());
        walking[2..4].copy_from_slice(&origin.y.to_le_bytes());
        walking[4] = 3;
        assert!(dispatch(&app, &mut s, 35, &walking).is_empty());
        let mut stopped = [0; 13];
        stopped[..4].copy_from_slice(&walking[..4]);
        assert!(dispatch(&app, &mut s, 623, &stopped).is_empty());
        assert_eq!(s.town_position(), Some(origin));
        dispatch(&app, &mut s, 36, &move_town(origin, room));
        assert_eq!(app.db.get(id)?.last_town, Some(room));
        let returned = dispatch(&app, &mut s, 1418, &[]);
        assert_eq!(returned[0], wire::a(1418, [1, 39, 0, 0, 0]));
        assert_eq!(s.town_position(), Some(origin));
        assert_eq!(app.db.get(id)?.last_town, Some(origin));
        let stale = dispatch(&app, &mut s, 36, &move_town(room, warp));
        assert!(stale.contains(&s.loc.area_update(id)) && stale.contains(&s.loc.users(id)));
        assert_eq!(s.town_position(), Some(origin));
        assert!(s.solo.is_none());
        assert_eq!(app.db.get(id)?.last_town, Some(origin));
        expected = origin;
    }
    let unknown = TownSpawn { town: u32::MAX, ..origin };
    // 旧位置的兼容读回不能让缺少原生布局的候选写入普通世界落点。
    let mut candidate = s.clone();
    candidate.loc = wire::town::Location::new(unknown.town, unknown.area, unknown.x, unknown.y);
    app.save_town_location(&s, &mut candidate, 36)?;
    assert_eq!(app.db.get(id)?.last_town, Some(origin));
    app.db.change(id, |role| { role.last_town = Some(unknown); Ok(()) })?;
    reselect(&mut s, 17);
    assert_eq!(s.town_position(), Some(room));
    assert_eq!(app.db.get(id)?.last_town, Some(unknown));
    app.db.change(id, |role| { role.last_town = Some(origin); Ok(()) })?;
    reselect(&mut s, 91);
    assert_eq!(app.db.get(id)?.last_town, Some(origin));
    assert!(!s.saves_town_position());
    reselect(&mut s, 11);
    assert_eq!(s.town_position(), Some(origin));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn rejoin_skips_closed_awakening_area() -> anyhow::Result<()> {
    use game::quests::{Progress, ProgressRepository};
    use resources::quests::quest_progress_id;

    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut app = App::from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Default::default()
    })?;
    let catalog = &app.resources.catalog;
    let room = catalog.starting_town.unwrap();
    let outdoor = app.resources.town_shops.seria_outdoor.unwrap();
    let [x, y] = app.resources.town_shops
        .quest_npc_positions((194, 51), 100002241, 75, &[22156, 22158], &[22159])
        .next().unwrap();
    let saved = resources::TownSpawn { town: 194, area: 51, x: x.try_into()?, y: y.try_into()? };
    let quest = app.resources.quests.native_quests.get(22159).unwrap();
    let (job, grow) = catalog.jobs.iter().find_map(|(&job, career)| {
        career.branches.iter().copied()
            .find(|&grow| quest.matches_character(job, grow, 1))
            .map(|grow| (job, grow))
    }).unwrap();
    let mut role = game::Role::new_character(catalog, "回城".into(), job, grow)?;
    role.level = 75;
    role.set_awakening(catalog, 1)?;
    role.last_town = Some(saved);
    let (slot, id) = app.db.create_role(role, 1, None, |slot, role, _| Ok((slot, role.id)))?;
    let claim = |quest| app.db.record_progress(id, quest_progress_id(quest), |p| {
        p.claimed = true;
        Ok(())
    });
    claim(22156)?;
    claim(22158)?;
    let finish = quest_progress_id(22159);
    app.db.accept_quest(id, finish, None)?;

    let select = |app: &App, channel| {
        let mut s = Session::new(channel, if channel == 91 { 33104 } else { 33102 });
        dispatch(app, &mut s, 1, b"\x05\0\0\x0010001");
        dispatch(app, &mut s, 4, &slot.to_le_bytes());
        s
    };
    let rejoin = |app: &App, expected: resources::TownSpawn| -> anyhow::Result<()> {
        let mut s = select(app, 11);
        let packets = dispatch(app, &mut s, 666, &[]);
        assert_eq!(s.town_position(), Some(expected));
        assert!(packets.contains(&s.loc.area_update(id)));
        assert!(packets.contains(&s.loc.users(id)));
        let spawn = &packets.iter().find(|p| p.id == 22).unwrap().body;
        assert_eq!((wire::u16at(spawn, 2)?, wire::u16at(spawn, 4)?), (expected.x, expected.y));
        assert_eq!(app.db.get(id)?.last_town, Some(saved));
        Ok(())
    };
    rejoin(&app, saved)?;
    app.db.record_progress(id, finish, Progress::abandon)?;
    rejoin(&app, room)?;
    app.db.accept_quest(id, finish, None)?;
    rejoin(&app, saved)?;
    claim(22159)?;
    rejoin(&app, room)?;
    app.resources.catalog.starting_town = None;
    rejoin(&app, outdoor)?;
    app.resources.catalog.starting_town = Some(saved);
    app.resources.town_shops.seria_outdoor = None;
    let mut s = select(&app, 11);
    assert!(app.dispatch(&mut s, 666, &[], 1).is_err());
    assert_eq!(s.scene, crate::session::Scene::Selection);
    let mut island = select(&app, 91);
    dispatch(&app, &mut island, 666, &[]);
    assert_eq!(island.town_position(), Some(app.resources.catalog.island_entrance.recruit));
    assert_eq!(app.db.get(id)?.last_town, Some(saved));
    Ok(())
}

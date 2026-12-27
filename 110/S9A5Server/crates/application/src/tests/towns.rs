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
            if slot != 3 {
                let old = baseline.iter().find(|v| v.id == 19).unwrap();
                let (_, v) = login(&app, ch, slot);
                let new = v.iter().find(|p| p.id == 19).unwrap();
                assert_eq!(
                    new.body,
                    old.body,
                    "N19 slot {slot}, skills {:?}",
                    r.skills.iter().map(|s| s.id).collect::<Vec<_>>()
                );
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
    let app = app();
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
    assert_eq!(dispatch(&app, &mut session, 1418, &[])[0], ack_elvengard);
    assert_eq!(session.town_region(), Some((38, 0)));
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT"]
fn v50_seria_room_returns_to_admitted_pvf_town() -> anyhow::Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Default::default()
    })?;
    let room = app.resources.catalog.starting_town.unwrap();
    let outside = app.resources.town_shops.seria_outdoor.unwrap();
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&room.town.to_le_bytes());
    enter[4..8].copy_from_slice(&room.area.to_le_bytes());
    enter[8..10].copy_from_slice(&room.x.to_le_bytes());
    enter[10..12].copy_from_slice(&room.y.to_le_bytes());
    for (slot, town, history, admitted) in [
        (1, 39, &[3156][..], true),
        (2, 60, &[6212][..], true),
        (3, 60, &[][..], false),
    ] {
        *app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .unwrap() = wire::quests::completed(history)?;
        let (mut s, _) = login(&app, 11, slot as u16);
        let origin = app.resources.town_shops.seria_warps[&town];
        s.loc = wire::town::Location::new(town, origin.area, origin.x, origin.y);
        enter[13..17].copy_from_slice(&town.to_le_bytes());
        enter[17..19].copy_from_slice(&(origin.area as u16).to_le_bytes());
        dispatch(&app, &mut s, 36, &enter);
        let packets = dispatch(&app, &mut s, 1418, &[]);
        if admitted {
            assert_eq!(packets, [wire::a(1418, [1, town as u8, 0, 0, 0])]);
            assert_eq!(s.town_position(), Some(room));
        } else {
            assert_eq!(packets[0], wire::a(1418, [1, 38, 0, 0, 0]));
            assert_eq!(s.town_position(), Some(outside));
        }
    }
    Ok(())
}

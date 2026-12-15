use super::*;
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

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_new_archer_finishes_opening_and_restores_town() {
    use game::Repository;
    use resources::tutorial::GATE;
    const ID: u32 = 100003327;
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database =
        std::env::temp_dir().join(format!("s9a5-archer-opening-{}.sqlite", std::process::id()));
    config.database.clone_from(&database);
    config.solo_dungeon = Some(SoloConfig::Routes(Vec::new()));
    let app = App::fixture_from_config(&config).unwrap();
    let mut creation = crate::session::Session::new(11, 33102);
    app.dispatch(&mut creation, 1, b"\x05\0\0\x0010001", 1)
        .unwrap();
    let mut create = b"\x10\x07\0\0\0Opening".to_vec();
    create.extend([0, 0, 0, 0, 255, 0, 3, 0, 0, 0, 0]);
    let created = app
        .dispatch(&mut creation, wire::character::CREATE, &create, 1)
        .unwrap();
    let slot = u16at(&created[0].body, 1).unwrap();
    let role = app.db.role_at_slot(slot).unwrap();
    assert_eq!((role.job, role.grow), (16, 3));
    assert_eq!(role.pending_tutorial, Some(ID));
    assert!(
        app.dispatch(&mut login(&app, 11, 3).0, 15, &GATE.to_le_bytes(), 1)
            .is_err()
    );
    assert!(
        app.dispatch(&mut login(&app, 11, 3).0, 15, &ID.to_le_bytes(), 1)
            .is_err()
    );
    let select = || {
        let mut session = crate::session::Session::new(11, 33102);
        app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 1)
            .unwrap();
        let packets = app
            .dispatch(&mut session, 4, &slot.to_le_bytes(), 1)
            .unwrap();
        app.dispatch(&mut session, 666, &[], 1).unwrap();
        (session, packets)
    };
    let open = |session: &mut crate::session::Session| {
        let packets = app.dispatch(session, 15, &ID.to_le_bytes(), 1).unwrap();
        assert_eq!(u32at(&packets[1].body, 7).unwrap(), ID);
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&ID.to_le_bytes());
        entry[9..11].fill(255);
        app.dispatch(session, 16, &entry, 1).unwrap();
    };
    let (mut session, selection) = select();
    let selected = selection
        .iter()
        .find(|packet| packet.kind == 1 && packet.id == 4)
        .unwrap();
    assert_eq!(selected.body[227], 0);
    assert!(
        app.dispatch(&mut session, 143, &[0, 31, 0, 0, 0, 1], 1)
            .is_err()
    );
    assert!(
        app.dispatch(&mut session, 15, &7115_u32.to_le_bytes(), 1)
            .is_err()
    );
    open(&mut session);
    app.dispatch(&mut session, 42, &[], 1).unwrap();
    assert_eq!(app.db.get(role.id).unwrap().pending_tutorial, Some(ID));
    open(&mut session);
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
            if actor.cinematic_retirement {
                assert!(app.dispatch(&mut session, 39, &death, 2).is_err());
                death[4..6].fill(255);
                death.resize(70, 0);
                death[68] = 7;
            }
            let packets = app.dispatch(&mut session, 39, &death, 2).unwrap();
            assert!(
                !packets
                    .iter()
                    .any(|packet| packet.kind == 0 && packet.id == 31)
            );
        }
    }
    let (mut session, _) = select();
    let finish_guide = [0, 31, 0, 0, 0, 1];
    assert!(app.dispatch(&mut session, 143, &finish_guide, 3).is_err());
    open(&mut session);
    app.dispatch(&mut session, 37, &[], 3).unwrap();
    let before = session.solo.clone();
    assert!(before.as_ref().unwrap().cleared.is_some());
    assert!(app.dispatch(&mut session, 46, &[], 3).is_err());
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch("CREATE TRIGGER reject_tutorial AFTER UPDATE ON characters BEGIN SELECT RAISE(ABORT,'tutorial rollback'); END;").unwrap();
    let error = app
        .dispatch(&mut session, 143, &finish_guide, 3)
        .unwrap_err();
    assert!(format!("{error:#}").contains("tutorial rollback"));
    assert_eq!(app.db.solo_run(role.id, ID).unwrap(), before);
    assert_eq!(session.solo, before);
    sql.execute_batch("DROP TRIGGER reject_tutorial").unwrap();
    assert_eq!(
        app.dispatch(&mut session, 143, &finish_guide, 4).unwrap()[0],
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
        app.dispatch(&mut session, 143, &finish_guide, 4).unwrap(),
        [a(143, [1, 0])]
    );
    let (relogin, selection) = select();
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

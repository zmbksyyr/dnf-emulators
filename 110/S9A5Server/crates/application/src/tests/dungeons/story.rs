use super::*;

#[test]
fn opening_layer_waits_for_retirements_with_or_without_a_skip_record() -> anyhow::Result<()> {
    use resources::dungeons::Layer;
    let path = std::env::temp_dir().join(format!("opening-{}.json", crate::session::Session::serial()));
    std::fs::write(&path, br#"{"id":977,"town":39,"area":0,"rooms":[
        {"cell":[0,2],"map":1101,"monsters":[{"ordinal":0,"template":73,"level":1}]},
        {"cell":[1,2],"map":1103,"monsters":[{"ordinal":0,"template":74,"level":1,"boss":true}]}]}"#)?;
    let loaded = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(path.clone())),
        ..Config::default()
    });
    std::fs::remove_file(path)?;
    let mut app = loaded?;
    let first = std::sync::Arc::make_mut(&mut app.resources.solo_dungeons.get_mut(&977).unwrap()[0].rooms[0]);
    let base = first.monsters.pop().unwrap();
    let actors = |count, retire| (0..count).map(|ordinal| {
        let mut actor = base.clone();
        actor.ordinal = ordinal;
        actor.cinematic_retirement = retire;
        actor
    }).collect();
    first.monsters = actors(12, true);
    first.layers.push(Layer { map: 1102, monsters: actors(6, false), key_offset: 12, object_rewards: vec![] });

    for (slot, skip) in [(0, false), (1, true)] {
        let (mut s, _) = login(&app, 11, slot);
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&977u32.to_le_bytes());
        app.dispatch(&mut s, 15, &[0; 4], 1)?;
        app.dispatch(&mut s, 16, &entry, 2)?;
        app.dispatch(&mut s, 37, &[], 3)?;
        let mut layer = [0; 11];
        layer[1] = 2;
        layer[10] = 1;
        assert_eq!(app.dispatch(&mut s, 45, &layer, 4)?, [a(45, [1])]);
        if skip {
            assert!(app.dispatch(&mut s, 1417, &9u16.to_le_bytes(), 5)?.is_empty());
        }
        let mut right = [0; 11];
        right[..2].copy_from_slice(&[1, 2]);
        let keys = s.solo.as_ref().unwrap().keys().to_vec();
        assert_eq!(keys.len(), 12);
        for (i, key) in keys.into_iter().enumerate() {
            let mut report = [0; 74];
            report[..4].copy_from_slice(&u32::from(key).to_le_bytes());
            report[4..6].copy_from_slice(&u16::MAX.to_le_bytes());
            report[68] = 7;
            if i == 11 {
                // 走向相邻格的失败不能覆盖之前合法的同格请求。
                assert!(app.dispatch(&mut s, 45, &right, 6).is_err());
                assert_eq!(s.solo.as_ref().unwrap().current_map(), 1101);
            }
            let reply = app.dispatch(&mut s, 39, &report, 7)?;
            assert_eq!(reply[0], a(39, [1]));
            assert!(!reply.iter().any(|p| matches!(p.id, 31 | 37)));
            assert_eq!(reply.iter().filter(|p| p.id == 29).count(), usize::from(i == 11));
        }
        assert_eq!(s.solo.as_ref().unwrap().current_map(), 1102);
        assert_eq!(app.db.solo_run(s.selected.unwrap(), 977)?, s.solo);
        app.dispatch(&mut s, 37, &[], 8)?;
        assert_eq!(s.solo.as_ref().unwrap().keys().len(), 6);
        assert!(app.dispatch(&mut s, 45, &right, 9).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_clear_experience_uses_pvf_and_settles_once() {
    use game::Repository;
    const ROUTE: u32 = 100002885;
    const NO_EXP: u32 = 100003221;
    const AMOUNT: u64 = 119_996_786;
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database =
        std::env::temp_dir().join(format!("s9a5-clear-exp-{}.sqlite", std::process::id()));
    config.database = database.clone();
    config.solo_dungeon = Some(
        serde_json::from_value(serde_json::json!([
            {"id": ROUTE, "town": 140, "area": 1},
            {"id": NO_EXP, "town": 162, "area": 1},
        ]))
        .unwrap(),
    );
    let mut app = App::fixture_from_config(&config).unwrap();
    let tables = &app.resources.experience;
    assert_eq!(tables.rating(ROUTE, 1, 0, 1000), Some((100, 2000)));
    assert_eq!(tables.rating(ROUTE, 1, 0, 0), None);
    assert_eq!(tables.growth.get(&84), Some(&2000));
    let contract_bp = u64::from(tables.growth[&84]);
    assert_eq!(tables.premium.get(&56), Some(&500));
    assert_eq!(tables.adventure.get(&2), Some(&1000));
    assert_eq!(tables.fatigue.get(&1), Some(&10000));
    app.set_dungeon_benefits(|_, id, _| {
        assert_eq!(id, 4);
        crate::DungeonBenefits {
            growth_contract: Some(84),
            black_diamond: Some(56),
            adventure_level: Some(2),
            lucky_party_bp: 10000,
            ..Default::default()
        }
    });
    assert_eq!(
        app.resources.solo_dungeons[&ROUTE][0].clear_experience,
        AMOUNT as u32
    );
    assert_eq!(app.resources.solo_dungeons[&NO_EXP][0].clear_experience, 0);
    assert!(
        app.resources.solo_dungeons[&NO_EXP][0]
            .rooms
            .iter()
            .flat_map(|room| room.enemies())
            .all(|actor| actor.experience == 0)
    );
    let history = app.wire.characters[3]
        .town
        .iter_mut()
        .find(|packet| packet.id == 342)
        .unwrap();
    let town_history = [13433u32, 13435, 13436];
    let count = u32at(&history.body, 0).unwrap() + town_history.len() as u32;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    for quest in town_history {
        history.body.extend(quest.to_le_bytes());
    }
    app.db
        .change(4, |role| {
            role.level = 108;
            role.experience = None;
            role.skills.clear();
            role.refresh(&app.resources.catalog, false)
        })
        .unwrap();
    let before = app
        .db
        .get(4)
        .unwrap()
        .cumulative_experience(&app.resources.catalog)
        .unwrap();
    let cap = *app.resources.catalog.experience.last().unwrap();
    let items = &app.resources.items;
    let potion = items.get(7377).unwrap();
    let boost = potion.use_recipe.as_ref().unwrap().clear_boost.unwrap();
    assert_eq!((boost.basis_points, boost.seconds), (10000, 7200));
    let saved = app
        .db
        .edit_assets(4, app.db.asset_revision(4).unwrap(), |assets, role| {
            assets.grant(potion, 1, serde_json::Value::Null)?;
            let gear = items
                .definitions()
                .find(|i| {
                    i.kill_experience_bp > 0
                        && i.worn_slot().is_some_and(|s| {
                            i.can_wear_in_slot(s, role.level, role.job, role.grow, |_| false)
                        })
                })
                .unwrap();
            assets.grant(gear, 1, serde_json::Value::Null)?;
            let source = assets
                .items
                .iter()
                .find(|item| item.template == gear.template)
                .unwrap()
                .position;
            let target = game::inventory::Position::worn(u16::from(gear.worn_slot().unwrap()))?;
            assets.equip(items, role, source, target)
        })
        .unwrap();
    let mut use_potion = [0; 15];
    let slot = saved
        .items
        .iter()
        .find(|i| i.template == potion.template)
        .and_then(wire::inventory::client_bag_slot)
        .unwrap();
    use_potion[..2].copy_from_slice(&slot.to_le_bytes());
    use_potion[7..11].copy_from_slice(&potion.template.to_le_bytes());
    let (mut session, _) = login(&app, 11, 3);
    let visit = |session: &mut crate::session::Session, town: u32, area: u32| {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend([1, 0, 1, 0, 0]);
        app.dispatch(session, 36, &body, 1).unwrap();
    };
    visit(&mut session, 139, 0);
    let mut accept = 31u16.to_le_bytes().to_vec();
    accept.extend(13437u16.to_le_bytes());
    app.dispatch(&mut session, 31, &accept, 1).unwrap();
    visit(&mut session, 140, 1);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&ROUTE.to_le_bytes());
    entry[16..20].copy_from_slice(&13437u32.to_le_bytes());
    app.dispatch(&mut session, 15, &327u32.to_le_bytes(), 1)
        .unwrap();
    app.dispatch(&mut session, 16, &entry, 1).unwrap();
    let definition = &app.resources.solo_dungeons[&ROUTE][0];
    let mut previous = None;
    let (mut kills, mut contract) = (0u64, 0u64);
    for (index, room) in definition.rooms.iter().enumerate() {
        if let Some(previous) = previous {
            assert_eq!(definition.destination(previous, room.cell), Some(index));
            let mut movement = [0; 11];
            movement[..2].copy_from_slice(&room.cell);
            app.dispatch(&mut session, 45, &movement, 2).unwrap();
        }
        app.dispatch(&mut session, 37, &[], 2).unwrap();
        if index == 0 {
            let sql = rusqlite::Connection::open(&database).unwrap();
            sql.execute_batch(
                "CREATE TRIGGER reject_potion AFTER UPDATE ON characters
                BEGIN SELECT RAISE(ABORT,'potion rollback'); END;",
            )
            .unwrap();
            let err = app.dispatch(&mut session, 44, &use_potion, 2).unwrap_err();
            assert!(format!("{err:#}").contains("potion rollback"), "{err:#}");
            assert!(app.db.get(4).unwrap().clear_potion.is_none());
            assert_eq!(app.db.assets(4).unwrap(), saved);
            sql.execute_batch("DROP TRIGGER reject_potion").unwrap();
            app.dispatch(&mut session, 44, &use_potion, 2).unwrap();
            assert_eq!(
                app.db.get(4).unwrap().clear_potion.unwrap().expires_at,
                7202
            );
            assert!(
                !app.db
                    .assets(4)
                    .unwrap()
                    .items
                    .iter()
                    .any(|i| i.template == potion.template)
            );
        }
        let keys = session.solo.as_ref().unwrap().keys().to_vec();
        for (actor, key) in room
            .monsters
            .iter()
            .zip(keys)
            .filter(|(actor, _)| !actor.nonblocking)
        {
            let mut death = u32::from(key).to_le_bytes().to_vec();
            assert!(!actor.cinematic_retirement);
            death.extend(4u16.to_le_bytes());
            app.dispatch(&mut session, 39, &death, 2).unwrap();
            // 分别按每只实际击杀对象取整，检查服务端入账没有额外按角色等级乘减。
            let base = u64::from(actor.experience);
            kills += base;
            contract += base * contract_bp / 10_000;
        }
        previous = Some(index);
    }
    let after_kills = app
        .db
        .get(4)
        .unwrap()
        .cumulative_experience(&app.resources.catalog)
        .unwrap();
    assert!(after_kills > before);
    let ledger = &session.solo.as_ref().unwrap().experience;
    assert_eq!(ledger.kill_total(), after_kills - before);
    assert_eq!((ledger.kill, ledger.growth_contract), (kills, contract));
    assert!(ledger.equipment > 0 && ledger.growth_contract > 0 && ledger.boss > 0);
    let expected = (after_kills + AMOUNT * 2 + AMOUNT / 10 + AMOUNT / 5 + AMOUNT / 20).min(cap);
    assert!(expected > after_kills);
    let after = app.dispatch(&mut session, 46, &[], 7203).unwrap();
    assert!(
        after
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 37 && packet.body.len() == 91)
    );
    assert_eq!(app.db.get(4).unwrap().experience, Some(expected));
    let ledger = app.db.solo_run(4, ROUTE).unwrap().unwrap().experience;
    assert_eq!(ledger.clear_total(), expected - after_kills);
    assert_eq!(
        (ledger.clear, ledger.potion, ledger.lucky_party),
        (AMOUNT, AMOUNT, 0)
    );
    assert_eq!(ledger.rating, AMOUNT / 5);
    assert_eq!((after[0].id, after[1].id, after[2].id), (46, 34, 35));
    assert_eq!(after[1].body[6], 100);
    let line = |at: usize| {
        u64::from(u32::from_le_bytes(
            after[2].body[at..at + 4].try_into().unwrap(),
        ))
    };
    assert_eq!(after[2].body.len(), 257);
    assert_eq!(
        (line(0), line(4), line(21)),
        (AMOUNT, ledger.rating, ledger.potion)
    );
    assert_eq!(
        (line(25), line(189)),
        (ledger.black_diamond, ledger.adventure)
    );
    assert_eq!(
        (line(85), line(93), line(131)),
        (ledger.growth_contract, ledger.equipment, ledger.boss)
    );
    assert_eq!(line(177), ledger.kill_total());
    assert_eq!(
        line(177) + line(0) + line(4) + line(21) + line(25) + line(189),
        expected - before
    );
    app.set_dungeon_benefits(|_, _, _| panic!("结算重发不能重取权益"));
    let replay = app.dispatch(&mut session, 46, &[], 7204).unwrap();
    assert_eq!(replay[..3], after[..3]);
    assert_eq!(app.db.get(4).unwrap().experience, Some(expected));
    drop(app);
    let reopened = store::Store::open(
        &database,
        crate::handlers::accounts::LOCAL_ACCOUNT,
        &[],
        config.shared_materials,
    )
    .unwrap();
    assert_eq!(reopened.get(4).unwrap().experience, Some(expected));
    assert_eq!(
        reopened.solo_run(4, ROUTE).unwrap().unwrap().experience,
        ledger
    );
    drop(reopened);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_range_story_claims_at_scripted_guard_locations() {
    use game::Repository;

    let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(serde_json::from_value(serde_json::json!({ "path": source })).unwrap()),
        solo_dungeon: Some(SoloConfig::Pvf(resources::dungeons::PvfDungeon {
            id: 11,
            town: 40,
            area: 7,
            selection: 0,
            maze: 3,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..Config::default()
    })
    .unwrap();
    assert!(app.resources.quests.native_quests.get(3169).is_none());
    for slot in [1, 2, 3] {
        let history = app.wire.characters[slot]
            .town
            .iter_mut()
            .find(|packet| packet.id == 342)
            .unwrap();
        let mut completed = wire::quests::known_completed(&history.body).unwrap();
        assert!(completed.contains(&3156));
        if slot != 2 {
            completed.retain(|&id| id != 3156);
        }
        if !completed.contains(&3155) {
            completed.push(3155);
        }
        history.body = (completed.len() as u32).to_le_bytes().to_vec();
        history
            .body
            .extend(completed.into_iter().flat_map(u32::to_le_bytes));
    }
    let (mut session, _) = login(&app, 11, 1);
    let character = session.selected.unwrap();
    let visit = |session: &mut crate::session::Session, town: u32, area: u32, x: u16, y: u16| {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend(x.to_le_bytes());
        body.extend(y.to_le_bytes());
        body.push(0);
        app.dispatch(session, 36, &body, 1).unwrap();
    };
    let quest = |session: &mut crate::session::Session, op: u16, id: u16| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        match op {
            33 => body.extend([0; 5]),
            34 => body.extend([255, 255, 1, 0, 255, 255]),
            _ => {}
        }
        app.dispatch(session, op, &body, 1)
    };
    let to_hendon = app
        .resources
        .quests
        .native_quests
        .get(3156)
        .expect("原始任务 3156 未载入");
    assert!(!to_hendon.prerequisites_met(&[]));
    assert!(to_hendon.prerequisites_met(&[3155]));
    assert_eq!(to_hendon.accept_collisions, [12497]);
    assert!(to_hendon.conflicts_with_active(&[12497]));
    assert!(to_hendon.prerequisites_met(&[3155, 12497]));
    let to_west_coast = app
        .resources
        .quests
        .native_quests
        .get(3160)
        .expect("原始任务 3160 未载入");
    assert!(!to_west_coast.prerequisites_met(&[3155]));
    assert!(to_west_coast.prerequisites_met(&[3156]));
    let (mut legacy, packets) = login(&app, 11, 2);
    let history = packets
        .iter()
        .find(|packet| packet.kind == 0 && packet.id == 342)
        .unwrap();
    let legacy_completed = wire::quests::known_completed(&history.body).unwrap();
    assert_eq!(legacy_completed.iter().filter(|&&id| id == 3156).count(), 1);
    let legacy_character = legacy.selected.unwrap();
    let legacy_assets = app.db.assets(legacy_character).unwrap();
    visit(&mut legacy, 38, 1, 561, 234);
    assert!(quest(&mut legacy, 31, 3156).is_err());
    visit(&mut legacy, 38, 3, 560, 240);
    assert!(quest(&mut legacy, 34, 3156).is_err());
    assert_eq!(
        app.db
            .progress(legacy_character, to_hendon.progress.id)
            .unwrap(),
        Default::default()
    );
    assert_eq!(app.db.assets(legacy_character).unwrap(), legacy_assets);

    visit(&mut session, 38, 1, 561, 234);
    assert!(quest(&mut session, 31, 3160).is_err());
    for (id, town, npc, inside_x, outside_x, accept_location) in [
        (3156, 38, 100001817, 560, 900, (38, 1, 561, 234)),
        (3160, 40, 501, 1060, 900, (38, 1, 561, 234)),
        (21094, 40, 2, 600, 1070, (39, 3, 122, 171)),
    ] {
        let definition = app.resources.quests.native_quests.get(id).unwrap();
        assert_eq!(definition.complete_npc, Some(npc));
        assert!(
            !app.resources
                .town_shops
                .has_npc((town, 3), 110, &[3155, 3156], npc)
        );
        let (accept_town, accept_area, accept_x, accept_y) = accept_location;
        if id == 21094 {
            let previous = app
                .resources
                .quests
                .native_quests
                .get(3168)
                .expect("原始任务 3168 未载入");
            assert_eq!(definition.accept_npc, 444);
            assert!(app.resources.town_shops.has_npc((39, 3), 110, &[3156], 444));
            visit(&mut session, accept_town, accept_area, accept_x, accept_y);
            app.db
                .record_progress(character, previous.progress.id, |progress| {
                    progress.accepted = true;
                    progress.completed = previous.progress.target;
                    Ok(())
                })
                .unwrap();
            assert!(quest(&mut session, 31, id).is_err());
            app.db
                .record_progress(character, previous.progress.id, |progress| {
                    progress.claimed = true;
                    Ok(())
                })
                .unwrap();
        }
        visit(&mut session, town, 3, inside_x, 240);
        assert!(quest(&mut session, 33, id).is_err());
        assert!(quest(&mut session, 34, id).is_err());
        // A remote C31 still needs the prerequisite above, but not the source NPC.
        visit(&mut session, 38, 1, 561, 234);
        assert_eq!(
            quest(&mut session, 31, id).unwrap()[0],
            wire::quests::acknowledgment(31, id, 1)
        );
        visit(&mut session, town, 3, outside_x, 240);
        assert!(quest(&mut session, 33, id).is_err());
        assert!(quest(&mut session, 34, id).is_err());
        visit(&mut session, town, 3, inside_x, 240);
        let confirmation = quest(&mut session, 33, id).unwrap();
        assert_eq!(confirmation[0], wire::quests::acknowledgment(33, id, 0));
        assert_eq!(confirmation.last().unwrap().id, 5);
        visit(&mut session, town, 0, inside_x, 240);
        assert!(quest(&mut session, 34, id).is_err());
        assert!(
            !app.db
                .progress(character, definition.progress.id)
                .unwrap()
                .claimed
        );
        if id == 3156 {
            visit(&mut session, 38, 1, 561, 234);
            assert!(quest(&mut session, 31, 3160).is_err());
        }

        visit(&mut session, town, 3, outside_x, 240);
        let xp = || app.db.get(character).unwrap().cumulative_experience(&app.resources.catalog).unwrap();
        let before = xp();
        let claimed = quest(&mut session, 34, id).unwrap();
        assert_eq!(claimed[0], wire::quests::range_claim(id, (xp() - before).try_into().unwrap()));
        let history = claimed
            .iter()
            .find(|packet| packet.kind == 0 && packet.id == 342)
            .unwrap();
        assert!(
            wire::quests::known_completed(&history.body)
                .unwrap()
                .contains(&u32::from(id))
        );
        assert!(
            app.db
                .progress(character, definition.progress.id)
                .unwrap()
                .claimed
        );
        let assets = app.db.assets(character).unwrap();
        assert_eq!(quest(&mut session, 34, id).unwrap()[0], wire::quests::range_claim(id, 0));
        assert_eq!(app.db.assets(character).unwrap(), assets);
    }

    // 同一份旧模板分别覆盖已交和刚接取的 3156。切换模板只影响任务书，不改存档。
    let (mut pending, _) = login(&app, 11, 3);
    let active = wire::quests::active_progress(&[(3156, 1)]).unwrap();
    assert!(quest(&mut pending, 31, 3156).unwrap().contains(&active));
    for (slot, role, claimed) in [
        (1u16, character, true),
        (3, pending.selected.unwrap(), false),
    ] {
        let progress = app.db.progress(role, to_hendon.progress.id).unwrap();
        assert_eq!(progress.claimed, claimed);
        assert!(claimed || progress.accepted);
        let assets = app.db.assets(role).unwrap();
        let experience = app.db.get(role).unwrap().experience;
        let index = app.wire.characters[usize::from(slot)]
            .town
            .iter()
            .position(|p| (p.kind, p.id) == (0, 342))
            .unwrap();
        let original = std::mem::replace(
            &mut app.wire.characters[usize::from(slot)].town[index],
            history.clone(),
        );
        let (_, town) = login(&app, 11, slot);
        let mut expected = legacy_completed.clone();
        if claimed {
            expected.extend([3160, 3168, 21094]);
        }
        assert!(town.contains(&wire::quests::completed(&expected).unwrap()));
        assert!(town.contains(&wire::quests::active_progress(&[]).unwrap()));
        assert_eq!(
            app.db.progress(role, to_hendon.progress.id).unwrap(),
            progress
        );
        assert_eq!(app.db.assets(role).unwrap(), assets);
        assert_eq!(app.db.get(role).unwrap().experience, experience);

        app.wire.characters[usize::from(slot)].town[index] = original;
        if !claimed {
            let (_, restored) = login(&app, 11, slot);
            assert!(restored.contains(&active));
        }
    }
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_original_story_unlocks_airship_after_real_quest_completion() {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").unwrap();
    let mut config = Config::load(std::path::Path::new(&path)).unwrap();
    let database =
        std::env::temp_dir().join(format!("s9a5-story-airship-{}.sqlite", std::process::id()));
    config.database = database.clone();
    let story: Config =
        serde_json::from_str(include_str!("../../../../../server.example.json")).unwrap();
    config.solo_dungeon = story.solo_dungeon;
    let mut app = App::fixture_from_config(&config).unwrap();
    let base = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let past = [3514u32, 3616, 12122, 13433, 13434, 13595];
    let count = u32at(&base.body, 0).unwrap() + past.len() as u32;
    base.body[..4].copy_from_slice(&count.to_le_bytes());
    for previous in past {
        base.body.extend(previous.to_le_bytes());
    }
    for id in [
        13435, 13436, 13437, 13438, 13439, 13441, 13442, 13443, 13444, 13448, 13449, 13451, 13452,
        13453, 13454, 13456, 13458, 13461, 13462, 13463, 13465, 13467, 13469, 13471, 13473, 13476,
        13477, 13479, 13480, 13481, 13483, 13485, 13487, 13488,
    ] {
        assert!(
            app.resources.quests.native_quests.get(id).is_some(),
            "原始任务 {id} 未载入"
        );
    }
    assert!(
        app.resources
            .town_shops
            .has_npc((139, 0), 110, &past, 100001445)
    );
    assert!(app.resources.town_shops.places_npc(100001449));
    assert!(
        !app.resources
            .town_shops
            .has_npc((140, 0), 110, &[], 100001449)
    );
    assert!(app.resources.town_shops.has_npc((11, 0), 110, &past, 126));
    let (mut session, _) = login(&app, 11, 1);
    let visit_point =
        |session: &mut crate::session::Session, town: u32, area: u32, x: u16, y: u16| {
            let mut body = town.to_le_bytes().to_vec();
            body.extend(area.to_le_bytes());
            body.extend(x.to_le_bytes());
            body.extend(y.to_le_bytes());
            body.push(0);
            app.dispatch(session, 36, &body, 1).unwrap()
        };
    let visit =
        |session: &mut crate::session::Session, town, area| visit_point(session, town, area, 1, 1);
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
    visit(&mut session, 162, 1);
    assert!(app.dispatch(&mut session, 15, &[0; 4], 1).is_err());
    visit(&mut session, 140, 0);
    assert!(quest(&mut session, 31, 13488).is_err());
    assert!(quest(&mut session, 31, 13487).is_err());
    assert!(quest(&mut session, 31, 13485).is_err());

    for (id, town, inside, outside) in [
        (13435, 139, [1280, 100], [1380, 100]),
        (13436, 140, [7, 204], [7, 203]),
    ] {
        visit(&mut session, 139, 0);
        assert_eq!(quest(&mut session, 31, id).unwrap()[0].body[0], 1);
        assert!(quest(&mut session, 34, id).is_err());
        visit_point(&mut session, town, 0, outside[0], outside[1]);
        assert!(quest(&mut session, 33, id).is_err());
        visit_point(&mut session, town, 0, inside[0], inside[1]);
        assert_eq!(
            u32at(&quest(&mut session, 33, id).unwrap()[0].body, 3).unwrap(),
            0
        );
        // 确认到达后可以离开触发点，但交付仍须位于目标区域。
        if town != 139 {
            visit(&mut session, 139, 0);
            assert!(quest(&mut session, 34, id).is_err());
        }
        visit(&mut session, town, 0);
        let xp = |s: &crate::session::Session| {
            s.role.as_ref().unwrap().cumulative_experience(&app.resources.catalog).unwrap()
        };
        let before = xp(&session);
        let claimed = quest(&mut session, 34, id).unwrap();
        let gained = (xp(&session) - before).try_into().unwrap();
        assert_eq!(claimed[0], wire::quests::range_claim(id, gained));
    }

    for (id, npc_town, dungeon, claim_towns) in [
        (13437, 139, 100002885u32, &[139][..]),
        (13438, 139, 100002886, &[140, 139]),
        (13439, 139, 100002887, &[140, 139]),
        (13441, 140, 100002889, &[140, 139]),
        (13442, 139, 100002890, &[140, 139]),
        (13444, 140, 100002891, &[139]),
        (13449, 140, 100002896, &[11]),
        (13451, 140, 100002897, &[139]),
        (13452, 140, 100002898, &[139]),
        (13454, 140, 100002899, &[139]),
        (13456, 140, 100002901, &[140]),
        (13458, 140, 100002903, &[139]),
        (13461, 140, 100002906, &[140]),
        (13462, 140, 100002907, &[139]),
        (13463, 139, 100002908, &[140]),
        (13465, 140, 100002910, &[140]),
        (13467, 140, 100002912, &[140]),
        (13469, 139, 100002914, &[140]),
        (13471, 140, 100002916, &[140]),
        (13473, 140, 100002918, &[140]),
        (13476, 140, 100002921, &[140]),
        (13477, 140, 100002922, &[140]),
        (13479, 140, 100002924, &[140]),
        (13480, 140, 100002925, &[140]),
        (13481, 140, 100002926, &[140]),
        (13483, 140, 100002928, &[140]),
        (13485, 139, 100002930, &[140]),
        (13487, 140, 100002932, &[140]),
    ] {
        let meeting = match id {
            13444 => Some((13443, 139)),
            13449 => Some((13448, 139)),
            13454 => Some((13453, 140)),
            _ => None,
        };
        if let Some((meeting, town)) = meeting {
            visit(&mut session, town, 0);
            quest(&mut session, 31, meeting)
                .unwrap_or_else(|error| panic!("会面任务 {meeting} 无法接取: {error:#}"));
            visit(&mut session, 140, 0);
            quest(&mut session, 33, meeting).unwrap();
            quest(&mut session, 34, meeting).unwrap();
        }
        visit(&mut session, npc_town, 0);
        let accepted = quest(&mut session, 31, id)
            .unwrap_or_else(|error| panic!("任务 {id} 在城镇 {npc_town} 接取失败: {error:#}"));
        assert_eq!(accepted[0].body[0], 1);
        assert!(quest(&mut session, 34, id).is_err());
        visit(&mut session, 140, 1);
        let selected = app
            .dispatch(&mut session, 15, &327u32.to_le_bytes(), 1)
            .unwrap_or_else(|error| panic!("任务 {id} 的地下城列表读取失败: {error:#}"));
        assert_eq!(u32at(&selected[1].body, 7).unwrap(), dungeon);
        let mut enter = [0; 25];
        enter[..4].copy_from_slice(&dungeon.to_le_bytes());
        enter[16..20].copy_from_slice(&13488u32.to_le_bytes());
        assert!(app.dispatch(&mut session, 16, &enter, 2).is_err());
        enter[16..20].copy_from_slice(&u32::from(id).to_le_bytes());
        let entered = app
            .dispatch(&mut session, 16, &enter, 2)
            .unwrap_or_else(|error| panic!("任务 {id} 的地下城 {dungeon} 无法进入: {error:#}"));
        assert_eq!(entered[0], a(16, [1]));
        let definition = &app.resources.solo_dungeons[&dungeon][0];
        let boss = definition.rooms.len() - 1;
        let mut path = vec![0];
        let mut visited = std::collections::BTreeSet::from([0]);
        let mut pending = std::collections::VecDeque::from([(0, path.clone())]);
        while let Some((room, taken)) = pending.pop_front() {
            if room == boss {
                path = taken;
                break;
            }
            for next in &definition.rooms {
                if let Some(next) = definition.destination(room, next.cell)
                    && visited.insert(next)
                {
                    let mut route = taken.clone();
                    route.push(next);
                    pending.push_back((next, route));
                }
            }
        }
        assert_eq!(path.last(), Some(&boss));
        for (step, &room_index) in path.iter().enumerate() {
            let room = &definition.rooms[room_index];
            assert_eq!(session.solo.as_ref().unwrap().room, room_index);
            app.dispatch(&mut session, 37, &[], 2).unwrap();
            let keys = session.solo.as_ref().unwrap().keys().to_vec();
            if room.map == 100005903 {
                assert_eq!(keys.len(), 33);
                let expanded = keys[32];
                assert!(!definition.rooms[room_index].monsters[7].nonblocking);
                let mut neutral_death = u32::from(expanded).to_le_bytes().to_vec();
                neutral_death.extend(2u16.to_le_bytes());
                assert!(app.dispatch(&mut session, 39, &neutral_death, 2).is_err());
            }
            for (actor, key) in room.monsters.iter().zip(keys) {
                if actor.cinematic_retirement {
                    let mut death = u32::from(key).to_le_bytes().to_vec();
                    death.extend(2u16.to_le_bytes());
                    if actor.nonblocking {
                        assert!(app.dispatch(&mut session, 39, &death, 2).is_err());
                    } else {
                        // 敌对目标也能先被击杀。用战局副本核对，不改变后续撤场路线。
                        let mut probe = session.solo.clone().unwrap();
                        let killed = probe.kill(definition, key, 2, true, false).unwrap();
                        assert!(killed.is_some() || session.solo.as_ref().unwrap().defeated_actor(key));
                    }
                    death[4..6].fill(255);
                    death.resize(70, 0);
                    death[68] = 7;
                    let retired = app.dispatch(&mut session, 39, &death, 2).unwrap();
                    assert_eq!(u16at(&retired[1].body, 2).unwrap(), 0);
                } else if !actor.nonblocking {
                    let mut death = u32::from(key).to_le_bytes().to_vec();
                    death.extend(2u16.to_le_bytes());
                    app.dispatch(&mut session, 39, &death, 2).unwrap();
                }
            }
            if let Some(&next) = path.get(step + 1) {
                let mut movement = [0; 11];
                movement[..2].copy_from_slice(&definition.rooms[next].cell);
                app.dispatch(&mut session, 45, &movement, 2).unwrap();
            }
        }
        assert!(session.solo.as_ref().unwrap().cleared.is_some());
        if id == 13458 {
            assert_eq!(
                definition.rooms[boss]
                    .enemies()
                    .filter(|actor| actor.boss)
                    .count(),
                2
            );
        }
        let saved = app
            .db
            .progress(
                2,
                app.resources
                    .quests
                    .native_quests
                    .get(id)
                    .unwrap()
                    .progress
                    .id,
            )
            .unwrap();
        assert_eq!((saved.completed, saved.claimed), (1, false));
        app.dispatch(&mut session, 46, &[], 2).unwrap();
        app.dispatch(&mut session, 72, &[1, 0, 1], 2).unwrap();
        let claimed = claim_towns
            .iter()
            .find_map(|&town| {
                visit(&mut session, town, 0);
                quest(&mut session, 34, id).ok()
            })
            .unwrap_or_else(|| panic!("任务 {id} 未能交付"));
        let completed = claimed.iter().find(|p| p.id == 342).unwrap();
        assert!(
            wire::quests::known_completed(&completed.body)
                .unwrap()
                .contains(&u32::from(id))
        );
        if id == 13462 {
            assert_eq!(
                wire::inventory::visible_bag_quantity(
                    &app.db.assets(2).unwrap(),
                    &app.resources.items,
                    10343633
                ),
                1
            );
        }
    }

    quest(&mut session, 31, 13488).unwrap();
    assert!(quest(&mut session, 34, 13488).is_err());
    assert_eq!(
        u32at(&quest(&mut session, 33, 13488).unwrap()[0].body, 3).unwrap(),
        0
    );
    quest(&mut session, 34, 13488).unwrap();
    let (mut session, entered) = login(&app, 11, 1);
    let completed = entered.iter().find(|p| p.id == 342).unwrap();
    assert!(
        wire::quests::known_completed(&completed.body)
            .unwrap()
            .contains(&13488)
    );
    let gate = visit(&mut session, 162, 1);
    let available = gate.iter().find(|p| p.id == 5).unwrap();
    let routes: Vec<_> = available.body[7..].chunks_exact(5)
        .map(|row| u32at(row, 0).unwrap()).collect();
    assert!(routes.contains(&100003220) && routes.contains(&100003221));
    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    super::native::native_collection_from_v50_pvf(&app, &database);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

use super::*;

fn unlock_airship(app: &mut App) {
    let completed = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let count = u32at(&completed.body, 0).unwrap() + 4;
    completed.body[..4].copy_from_slice(&count.to_le_bytes());
    for id in [3514u32, 12122, 13488, 13595] {
        completed.body.extend(id.to_le_bytes());
    }
}

fn wear_gear(slot: u16, gear: u32, worn: u8) -> [u8; 28] {
    let mut wear = [0; 28];
    wear[1..3].copy_from_slice(&slot.to_le_bytes());
    wear[3..7].copy_from_slice(&gear.to_le_bytes());
    wear[7] = 1;
    wear[11] = 3;
    wear[12] = 12 + worn;
    wear[22..26].fill(255);
    wear
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_discovered_native_earring_survives_pickup_and_wear() -> anyhow::Result<()> {
    const DUNGEON: u32 = 100003221;
    const GEAR: u32 = 100390990;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    // 只设置已完成的入场前置任务。使用自动发现的普通路线，不接取收集任务。
    unlock_airship(&mut app);
    let mut gate = 162u32.to_le_bytes().to_vec();
    gate.extend(1u32.to_le_bytes());
    gate.extend([1, 0, 1, 0, 0]);
    let (mut session, _) = login(&app, 11, 1);
    app.dispatch(&mut session, 36, &gate, 0)?;
    app.dispatch(&mut session, 15, &340u32.to_le_bytes(), 0)?;
    assert!(session.solo_choices().contains(&DUNGEON));
    let route = app.resources.solo_dungeons[&DUNGEON]
        .iter()
        .find(|r| (r.town, r.area, r.maze) == (162, 1, 0))
        .unwrap();
    assert!(
        route.rooms.iter().flat_map(|r| r.enemies()).all(|m| m.drops.is_empty())
    );
    // 只固定空白首房的战局编号，击杀走原生概率、权重和装备实例生成。
    let checkpoint = game::dungeons::Run::new(985549, 0, route);
    app.db.checkpoint_solo(2, None, Some(&checkpoint))?;
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    app.dispatch(&mut session, 16, &enter, 0)?;
    app.dispatch(&mut session, 37, &[], 0)?;
    let mut next = [0; 11];
    next[1] = 1;
    let entered = app.dispatch(&mut session, 45, &next, 1)?;
    assert_eq!(u32at(&entered[1].body, 45)?, 109015161);
    app.dispatch(&mut session, 37, &[], 1)?;
    let mut death = [0; 6];
    death[..2].copy_from_slice(&entered[1].body[43..45]);
    death[4..].copy_from_slice(&2u16.to_le_bytes());
    let killed = app.dispatch(&mut session, 39, &death, 2)?;
    let ground = killed.iter().find(|p| p.id == 38).unwrap();
    assert_native_wear(&app, &mut session, ground, GEAR, 13, Some([3040, 3041, 3042, 3043]))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_discovered_native_low_level_equipment() -> anyhow::Result<()> {
    use game::Repository;
    const GEAR: u32 = 400070176;
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    app.db.change(2, |role| {
        role.level = 5;
        Ok(())
    })?;
    let route = app.resources.solo_dungeons[&5]
        .iter()
        .find(|r| (r.town, r.area, r.maze) == (38, 2, 1))
        .unwrap();
    assert!(route.story_quest().is_none());
    assert_eq!(route.rooms[0].map, 58554);
    assert!(route.rooms[0].monsters[0].drops.is_empty());
    let (mut session, _) = login(&app, 11, 1);
    let mut gate = [0; 13];
    gate[..4].copy_from_slice(&38u32.to_le_bytes());
    gate[4..8].copy_from_slice(&2u32.to_le_bytes());
    app.dispatch(&mut session, 36, &gate, 0)?;
    app.dispatch(&mut session, 15, &2u32.to_le_bytes(), 0)?;
    assert!(session.solo_choices().contains(&5));
    // 固定原局编号，不指定怪物掉落，也不替换资源权重。
    let checkpoint = game::dungeons::Run::new(110, 0, route);
    app.db.checkpoint_solo(2, None, Some(&checkpoint))?;
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&5u32.to_le_bytes());
    let entered = app.dispatch(&mut session, 16, &entry, 0)?;
    assert_eq!(u32at(&entered[2].body, 32)?, 58554);
    app.dispatch(&mut session, 37, &[], 1)?;
    let mut death = [0; 6];
    let key = session.solo.as_ref().unwrap().keys()[0];
    death[..2].copy_from_slice(&key.to_le_bytes());
    death[4..].copy_from_slice(&2u16.to_le_bytes());
    let killed = app.dispatch(&mut session, 39, &death, 2)?;
    let ground = killed.iter().find(|p| p.id == 38).unwrap();
    assert_native_wear(&app, &mut session, ground, GEAR, 2, None)
}

fn assert_native_wear(
    app: &App,
    session: &mut crate::session::Session,
    ground: &Packet,
    template: u32,
    worn: u8,
    growth: Option<[u16; 4]>,
) -> anyhow::Result<()> {
    let gear = ground.body[4..]
        .chunks_exact(215)
        .find(|row| u32at(row, 6).ok() == Some(template))
        .unwrap();
    let mut collect = [0; 20];
    collect[..4].copy_from_slice(&gear[..4]);
    let identity = (2, app.db.assets(2)?.next_item_id);
    let picked = app.dispatch(session, 43, &collect, 3)?;
    assert_eq!(picked[0], a(43, [1]));
    let slot = u16at(&picked[1].body, 16)?;
    assert_eq!(&picked[2].body[5..], &gear[6..207]);
    let saved = app.db.assets(2)?;
    let mut item = saved.items.iter().find(|i| i.identity() == identity).unwrap().clone();
    assert_eq!(item.template, template);
    assert_eq!(item.durability, Some(u16at(gear, 15)?));
    assert_eq!(item.fixed_growth(), growth);
    assert!(app.dispatch(session, 43, &collect, 4).is_err());
    assert_eq!(app.db.assets(2)?, saved);
    app.dispatch(session, 42, &[], 5)?;
    let equipped = app.dispatch(session, 19, &wear_gear(slot, template, worn), 6)?;
    assert_eq!(equipped[0].body[0], 1);
    item.position = game::inventory::Position::worn(u16::from(worn))?;
    let _ = login(app, 11, 1);
    assert!(app.db.assets(2)?.items.contains(&item));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_solo_collection_selection_uses_active_source() -> anyhow::Result<()> {
    const QUEST: u16 = 12485;
    const DUNGEON: u32 = 100003221;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        solo_dungeon: Some(SoloConfig::Pvf(resources::dungeons::PvfDungeon {
            id: DUNGEON,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..Config::default()
    })?;
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let previous = [3514u32, 12122, 13488, 13595, 12482, 12608];
    let count = u32at(&history.body, 0)? + previous.len() as u32;
    history.body[..4].copy_from_slice(&count.to_le_bytes());
    history.body.extend(previous.into_iter().flat_map(u32::to_le_bytes));
    let mut gate = 162u32.to_le_bytes().to_vec();
    gate.extend(1u32.to_le_bytes());
    gate.extend([1, 0, 1, 0, 0]);
    let (mut session, _) = login(&app, 11, 1);
    app.dispatch(&mut session, 36, &gate, 0)?;
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&DUNGEON.to_le_bytes());
    enter[16..20].copy_from_slice(&u32::from(QUEST).to_le_bytes());
    let mut unaccepted = session.clone();
    app.dispatch(&mut unaccepted, 15, &340u32.to_le_bytes(), 1)?;
    assert!(app.dispatch(&mut unaccepted, 16, &enter, 1).is_err());
    assert!(app.db.solo_run(2, DUNGEON)?.is_none());
    let mut accept = 31u16.to_le_bytes().to_vec();
    accept.extend(QUEST.to_le_bytes());
    app.dispatch(&mut session, 31, &accept, 2)?;
    app.dispatch(&mut session, 15, &340u32.to_le_bytes(), 2)?;
    let before = app.db.assets(2)?;
    let mut invalid = enter;
    invalid[4] = 1;
    assert!(app.dispatch(&mut session, 16, &invalid, 2).is_err());
    let entered = app.dispatch(&mut session, 16, &enter, 2)?;
    assert_eq!(u32at(&entered[2].body, 32)?, 100007920);
    assert_eq!(app.db.assets(2)?, before);
    let saved = app.db.solo_run(2, DUNGEON)?.unwrap();
    let (mut resumed, _) = login(&app, 11, 1);
    app.dispatch(&mut resumed, 36, &gate, 3)?;
    app.dispatch(&mut resumed, 15, &[0; 4], 3)?;
    app.dispatch(&mut resumed, 16, &enter, 3)?;
    assert_eq!(resumed.solo.as_ref().unwrap().id, saved.id);
    assert_eq!(app.db.assets(2)?, before);
    Ok(())
}

pub(crate) fn native_route_from_v50_pvf(app: &mut App, database: &std::path::Path) {
    let mut gate = 162u32.to_le_bytes().to_vec();
    gate.extend(1u32.to_le_bytes());
    gate.extend([1, 0, 1, 0, 0]);
    let (mut locked, _) = login(app, 11, 1);
    app.dispatch(&mut locked, 36, &gate, 0).unwrap();
    assert!(app.dispatch(&mut locked, 15, &[0; 4], 0).is_err());
    assert_eq!(locked.scene, Scene::Town);

    // Seed the existing 110 story completion in the selected character's fixture.
    unlock_airship(app);
    native_collection_from_v50_pvf(app, database);
}

pub(super) fn native_collection_from_v50_pvf(app: &App, database: &std::path::Path) {
    const DUNGEON: u32 = 100003221;
    const OTHER: u32 = 100003220;
    const QUEST: u16 = 12485;
    const QUEST_ITEM: u32 = 10335387;
    let mut gate = 162u32.to_le_bytes().to_vec();
    gate.extend(1u32.to_le_bytes());
    gate.extend([1, 0, 1, 0, 0]);
    assert!(app.resources.town_shops.places_npc(100001746));
    assert!(
        app.resources
            .town_shops
            .has_npc((162, 1), 110, &[13488], 100001746)
    );
    assert!(
        !app.resources
            .town_shops
            .has_npc((162, 1), 110, &[], 100001746)
    );
    for id in [12482, 12608, QUEST] {
        assert!(
            app.resources.quests.native_quests.get(id).is_some(),
            "原始任务 {id} 未载入"
        );
    }
    let (mut session, _) = login(app, 11, 1);
    let visit = |session: &mut crate::session::Session, town: u32, area: u32| {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend([1, 0, 1, 0, 0]);
        app.dispatch(session, 36, &body, 0).unwrap();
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
    assert!(quest(&mut session, 31, QUEST).is_err());
    visit(&mut session, 6, 3);
    for op in [31, 33, 34] {
        let packets = quest(&mut session, op, 12482).unwrap();
        assert_eq!(
            packets.first().map(|p| p.body[0]),
            Some(1),
            "任务 12482 C{op}"
        );
    }
    visit(&mut session, 162, 1);
    for op in [31, 33, 34] {
        let packets = quest(&mut session, op, 12608).unwrap();
        assert_eq!(
            packets.first().map(|p| p.body[0]),
            Some(1),
            "任务 12608 C{op}"
        );
    }
    assert_eq!(
        u32at(&quest(&mut session, 31, QUEST).unwrap()[0].body, 3).unwrap(),
        1
    );
    assert_eq!(
        u32at(&quest(&mut session, 33, QUEST).unwrap()[0].body, 3).unwrap(),
        1
    );
    assert!(quest(&mut session, 34, QUEST).is_err());
    let enter_gate = |session: &mut crate::session::Session| {
        app.dispatch(session, 36, &gate, 0).unwrap();
        let selected = app.dispatch(session, 15, &[0; 4], 0).unwrap();
        assert_eq!(selected[1].id, 5);
        // 以完整目录独立核对区域索引，支持同一入口新增可用副本。
        let (completed, active) = app.entry_quest_states(2).unwrap();
        let mut expected = std::collections::BTreeMap::new();
        for route in app.resources.solo_dungeons.values().flatten() {
            if route.tutorial.is_none()
                && (route.town, route.area) == (162, 1)
                && route.matches_selection(0)
                && route.allows_entry(110, &completed, &active)
            {
                let max = expected.entry(route.id).or_insert(0u8);
                *max = (*max).max(route.maximum_difficulty());
            }
        }
        let body = &selected[1].body;
        assert_eq!(usize::from(u16at(body, 0).unwrap()), expected.len() + 1);
        assert_eq!(u32at(body, 2).unwrap(), 5000);
        assert_eq!(body.len(), 7 + expected.len() * 5);
        assert!(expected.contains_key(&OTHER) && expected.contains_key(&DUNGEON));
        for (row, (id, difficulty)) in body[7..].chunks_exact(5).zip(expected) {
            assert_eq!((u32at(row, 0).unwrap(), row[4]), (id, difficulty));
        }
    };
    let load = |session: &mut crate::session::Session, dungeon: u32| {
        let mut enter = [0; 25];
        enter[..4].copy_from_slice(&dungeon.to_le_bytes());
        app.dispatch(session, 16, &enter, 0)
    };
    enter_gate(&mut session);
    assert!(load(&mut session, 100003294).is_err());
    // This run rolls the PVF booster, gold, and an earring on the first monster.
    let checkpoint = game::dungeons::Run::new(985549, 0, &app.resources.solo_dungeons[&DUNGEON][0]);
    app.db.checkpoint_solo(2, None, Some(&checkpoint)).unwrap();
    let entered = load(&mut session, DUNGEON).unwrap();
    assert_eq!(u32at(&entered[1].body, 0).unwrap(), DUNGEON);
    assert_eq!(&entered[1].body[7..10], &[0, 5, 1]);
    assert_eq!(u32at(&entered[2].body, 32).unwrap(), 100007920);
    assert_eq!(&entered[2].body[..2], &[0, 2]);
    assert_eq!(entered[2].body[36], 0);
    let move_request = |cell: [u8; 2]| {
        let mut body = [0; 11];
        body[..2].copy_from_slice(&cell);
        body
    };
    let death_request = |key: u16| {
        let mut body = [0; 88];
        body[..4].copy_from_slice(&u32::from(key).to_le_bytes());
        body[4..6].copy_from_slice(&2u16.to_le_bytes());
        body[30] = 1;
        body
    };
    let clear_room = |session: &mut crate::session::Session, room: &Packet| {
        (0..usize::from(room.body[36]))
            .map(|index| {
                assert_eq!(u32at(&room.body, 39 + 22 * index).unwrap(), index as u32);
                let key = u16at(&room.body, 43 + 22 * index).unwrap();
                app.dispatch(session, 39, &death_request(key), 1).unwrap()
            })
            .collect::<Vec<_>>()
    };
    app.dispatch(&mut session, 37, &[], 0).unwrap();
    let first = app
        .dispatch(&mut session, 45, &move_request([0, 1]), 0)
        .unwrap();
    let first = &first[1];
    assert_eq!(u32at(&first.body, 32).unwrap(), 100007921);
    assert_eq!(u32at(&first.body, 45).unwrap(), 109015161);
    assert_eq!(first.body[49], 140);
    app.dispatch(&mut session, 37, &[], 0).unwrap();
    assert!(
        app.dispatch(&mut session, 45, &move_request([1, 1]), 0)
            .is_err()
    );
    let first_death = death_request(u16at(&first.body, 43).unwrap());
    let defeated = app.dispatch(&mut session, 39, &first_death, 1).unwrap();
    let drop = &defeated[1].body;
    assert_eq!(u16at(drop, 2).unwrap(), 4);
    assert_eq!(
        (u32at(drop, 10).unwrap(), u32at(drop, 14).unwrap()),
        (10327281, 26)
    );
    assert_eq!(
        (u32at(drop, 225).unwrap(), u32at(drop, 229).unwrap()),
        (10327282, 14)
    );
    let gold_key = u32at(drop, 434).unwrap();
    let gold_amount = 2631u32;
    assert_eq!(
        (u32at(drop, 440).unwrap(), u32at(drop, 444).unwrap()),
        (0, gold_amount)
    );
    let gear = 100390990u32;
    let gear_key = u32at(drop, 649).unwrap();
    let equipment = app
        .resources
        .items
        .get(gear)
        .unwrap()
        .client_equipment
        .unwrap();
    let durability = equipment.durability;
    let options = [3040u16, 3041, 3042, 3043];
    let mut growth_block: Vec<_> = options.iter().flat_map(|id| id.to_le_bytes()).collect();
    growth_block.resize(21, 0);
    assert_eq!(equipment.fixed_growth, Some(options));
    assert_eq!(drop.len(), 869);
    assert_eq!(
        (u32at(drop, 655).unwrap(), u32at(drop, 659).unwrap()),
        (gear, 1)
    );
    assert_eq!(durability, 0);
    assert_eq!(u16at(drop, 664).unwrap(), durability);
    assert_eq!(&drop[807..828], growth_block);
    assert_eq!(&drop[856..864], &[0, 0, 0, 0, 255, 255, 2, 0]);
    let repeat = app.dispatch(&mut session, 39, &first_death, 1).unwrap();
    assert_eq!(u16at(&repeat[1].body, 2).unwrap(), 0);
    let mut session = login(app, 11, 1).0;
    enter_gate(&mut session);
    assert_eq!(&load(&mut session, DUNGEON).unwrap()[2], first);
    let replay = app.dispatch(&mut session, 37, &[], 1).unwrap();
    assert_eq!(replay.iter().find(|p| p.id == 38), Some(&defeated[1]));
    let mut pickup = [0; 20];
    for (offset, template, quantity) in [(4, 10327281, 26), (219, 10327282, 14)] {
        pickup[..4].copy_from_slice(&drop[offset..offset + 4]);
        assert_eq!(
            app.dispatch(&mut session, 43, &pickup, 1).unwrap()[0],
            a(43, [1])
        );
        let assets = app.db.assets(2).unwrap();
        assert_eq!(
            wire::inventory::visible_bag_quantity(&assets, &app.resources.items, template),
            quantity
        );
        assert!(app.dispatch(&mut session, 43, &pickup, 1).is_err());
        assert_eq!(app.db.assets(2).unwrap(), assets);
    }
    pickup[..4].copy_from_slice(&gold_key.to_le_bytes());
    let limit = app
        .resources
        .account_warehouse_rules
        .as_ref()
        .unwrap()
        .carry_limit(110)
        .unwrap();
    let assets = app.db.assets(2).unwrap();
    let initial_gold = assets.gold;
    let full = app
        .db
        .edit_assets(2, assets.revision, |assets, _| {
            assets.gold = i64::from(limit - gold_amount + 1);
            Ok(())
        })
        .unwrap();
    assert!(app.dispatch(&mut session, 43, &pickup, 1).is_err());
    assert_eq!(app.db.assets(2).unwrap(), full);
    assert_eq!(app.db.solo_run(2, DUNGEON).unwrap(), session.solo);
    app.db
        .edit_assets(2, full.revision, |assets, _| {
            assets.gold = initial_gold;
            Ok(())
        })
        .unwrap();
    let before = app.db.assets(2).unwrap();
    let collected = app.dispatch(&mut session, 43, &pickup, 1).unwrap();
    let mut notification = gold_key.to_le_bytes().to_vec();
    notification.extend([2, 0, 1]);
    notification.extend(gold_amount.to_le_bytes());
    notification.push(1);
    notification.extend([0; 43]);
    assert_eq!(collected[0], a(43, [1]));
    assert_eq!(collected[1], n(39, notification));
    assert_eq!((collected[2].kind, collected[2].id), (0, 14));
    assert_eq!(u32at(&collected[2].body, 5).unwrap(), 0);
    assert_eq!(
        u32at(&collected[2].body, 9).unwrap(),
        u32::try_from(initial_gold).unwrap() + gold_amount
    );
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, initial_gold + i64::from(gold_amount));
    assert_eq!(saved.items, before.items);
    assert_eq!(saved.next_item_id, before.next_item_id);
    assert!(app.dispatch(&mut session, 43, &pickup, 1).is_err());
    assert_eq!(app.db.assets(2).unwrap(), saved);
    pickup[..4].copy_from_slice(&gear_key.to_le_bytes());
    assert_eq!(
        wire::inventory::visible_bag_quantity(&saved, &app.resources.items, gear),
        0
    );
    let collected = app.dispatch(&mut session, 43, &pickup, 1).unwrap();
    assert_eq!(collected[0], a(43, [1]));
    assert_eq!(u32at(&collected[1].body, 0).unwrap(), gear_key);
    let slot = u16at(&collected[1].body, 16).unwrap();
    assert_eq!((collected[2].kind, collected[2].id), (0, 14));
    assert_eq!(u16at(&collected[2].body, 3).unwrap(), slot);
    assert_eq!(u32at(&collected[2].body, 5).unwrap(), gear);
    assert_eq!(u16at(&collected[2].body, 14).unwrap(), durability);
    assert_eq!(&collected[2].body[157..178], growth_block);
    let assets = app.db.assets(2).unwrap();
    let item = assets
        .items
        .iter()
        .find(|item| item.template == gear)
        .unwrap();
    let identity = item.identity();
    assert_eq!(item.durability, Some(durability));
    assert_eq!(item.fixed_growth(), Some(options));
    assert_eq!(assets.next_item_id, saved.next_item_id + 1);
    assert!(app.dispatch(&mut session, 43, &pickup, 1).is_err());
    assert_eq!(app.db.assets(2).unwrap(), assets);
    let remaining = clear_room(&mut session, first);
    let drops_by_monster: std::collections::BTreeMap<_, _> = remaining
        .iter()
        .map(|replies| &replies[1])
        .map(|packet| (u16at(&packet.body, 0).unwrap(), packet.clone()))
        .collect();
    let second = app
        .dispatch(&mut session, 45, &move_request([1, 1]), 1)
        .unwrap();
    let second = &second[1];
    assert_eq!(u32at(&second.body, 32).unwrap(), 100007922);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    clear_room(&mut session, second);
    assert!(
        app.dispatch(&mut session, 45, &move_request([2, 1]), 1)
            .is_err()
    );
    let mut session = login(app, 11, 1).0;
    enter_gate(&mut session);
    let other = load(&mut session, OTHER).unwrap();
    assert_eq!(u32at(&other[2].body, 32).unwrap(), 100007910);
    assert!(app.db.solo_run(2, DUNGEON).unwrap().is_some());
    let other_checkpoint = app.db.solo_run(2, OTHER).unwrap().unwrap();
    let mut session = login(app, 11, 1).0;
    enter_gate(&mut session);
    assert_eq!(&load(&mut session, DUNGEON).unwrap()[2], second);
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    let revisited = app
        .dispatch(&mut session, 45, &move_request([0, 1]), 1)
        .unwrap();
    assert_eq!(&revisited[1], first);
    let replay = app.dispatch(&mut session, 37, &[], 1).unwrap();
    assert_eq!(
        replay.iter().filter(|p| p.id == 38).count(),
        usize::from(revisited[1].body[36])
    );
    let first_key = u16at(&first.body, 43).unwrap();
    for packet in replay.iter().filter(|p| p.id == 38) {
        let key = u16at(&packet.body, 0).unwrap();
        if key == first_key {
            assert_eq!(u16at(&packet.body, 2).unwrap(), 0);
        } else {
            assert_eq!(packet, &drops_by_monster[&key]);
        }
    }
    app.dispatch(&mut session, 45, &move_request([1, 1]), 1)
        .unwrap();
    app.dispatch(&mut session, 37, &[], 1).unwrap();
    for (cell, map) in [
        ([1, 0], 100007923),
        ([2, 0], 100007924),
        ([2, 1], 100007925),
        ([3, 1], 100007926),
        ([4, 1], 100007927),
        ([5, 1], 100007928),
    ] {
        let room = app
            .dispatch(&mut session, 45, &move_request(cell), 2)
            .unwrap();
        let room = &room[1];
        assert_eq!(u32at(&room.body, 32).unwrap(), map);
        app.dispatch(&mut session, 37, &[], 2).unwrap();
        if map == 100007928 {
            assert_eq!(u32at(&room.body, 45).unwrap(), 109015165);
            assert_eq!(room.body[50], 3);
            let request = death_request(u16at(&room.body, 43).unwrap());
            let sql = rusqlite::Connection::open(database).unwrap();
            let before = app.db.assets(2).unwrap();
            sql.execute_batch(
                "CREATE TRIGGER fail_quest_drop AFTER UPDATE ON character_assets
                 BEGIN SELECT RAISE(ABORT, 'quest drop rollback'); END;",
            )
            .unwrap();
            let error = app.dispatch(&mut session, 39, &request, 2).unwrap_err();
            assert!(format!("{error:#}").contains("quest drop rollback"));
            assert_eq!(app.db.assets(2).unwrap(), before);
            assert_eq!(app.db.solo_run(2, DUNGEON).unwrap(), session.solo);
            sql.execute_batch("DROP TRIGGER fail_quest_drop").unwrap();
            let killed = clear_room(&mut session, room);
            let killed = killed.last().unwrap();
            assert!(killed.contains(&n(31, [0])));
            let acquired = killed.iter().find(|packet| packet.id == 14).unwrap();
            assert_eq!(u16at(&acquired.body, 3).unwrap(), 177);
            assert_eq!(u32at(&acquired.body, 5).unwrap(), QUEST_ITEM);
            assert_eq!(u32at(&acquired.body, 9).unwrap(), 1);
            assert!(killed.contains(&wire::quests::active_progress(&[(QUEST, 0)]).unwrap()));
            let after = app.db.assets(2).unwrap();
            let replay = app.dispatch(&mut session, 39, &request, 2).unwrap();
            assert!(!replay.iter().any(|packet| packet.id == 14));
            assert_eq!(app.db.assets(2).unwrap(), after);
        } else {
            let killed = clear_room(&mut session, room);
            assert!(killed.iter().flatten().all(|packet| packet.id != 14));
        }
    }
    assert_eq!(
        app.dispatch(&mut session, 46, &[], 3).unwrap()[0],
        a(46, [1])
    );
    app.dispatch(&mut session, 72, &[1, 2, 1], 3).unwrap();
    assert_eq!(session.scene, Scene::Town);
    assert!(app.db.solo_run(2, DUNGEON).unwrap().is_none());
    assert_eq!(app.db.solo_run(2, OTHER).unwrap(), Some(other_checkpoint));
    let (mut session, packets) = login(app, 11, 1);
    assert!(packets.contains(&wire::quests::active_progress(&[(QUEST, 0)]).unwrap()));
    assert!(quest(&mut session, 34, QUEST).is_err());
    visit(&mut session, 162, 1);
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_quest_claim AFTER UPDATE ON character_progress
         WHEN NEW.claimed=1 BEGIN SELECT RAISE(ABORT, 'quest claim rollback'); END;",
    )
    .unwrap();
    let error = quest(&mut session, 34, QUEST).unwrap_err();
    assert!(format!("{error:#}").contains("quest claim rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    assert!(
        !app.db
            .progress(
                2,
                app.resources
                    .quests
                    .native_quests
                    .get(QUEST)
                    .unwrap()
                    .progress
                    .id
            )
            .unwrap()
            .claimed
    );
    sql.execute_batch("DROP TRIGGER fail_quest_claim").unwrap();
    let claimed = quest(&mut session, 34, QUEST).unwrap();
    assert_eq!(
        claimed[0],
        a(
            34,
            [1, 197, 48, 0, 0, 0, 0, 0, 1, 0, 177, 0, 1, 0, 0, 0, 0, 0]
        )
    );
    let after = app.db.assets(2).unwrap();
    let gold = app
        .resources
        .quests
        .native_quests
        .gold(app.resources.quests.native_quests.get(QUEST).unwrap(), 110)
        .unwrap();
    assert_eq!(after.gold, before.gold + gold);
    assert_eq!(
        wire::inventory::visible_bag_quantity(&after, &app.resources.items, QUEST_ITEM),
        0
    );
    let replay = quest(&mut session, 34, QUEST).unwrap();
    assert_eq!(
        replay[0],
        wire::quests::collection_claim(QUEST, &[]).unwrap()
    );
    assert_eq!(replay[1..], claimed[1..]);
    assert_eq!(app.db.assets(2).unwrap(), after);
    let bag = packets
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap();
    let row = bag.body[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| u32at(*row, 2).unwrap() == gear)
        .unwrap();
    assert_eq!(
        (u16at(row, 0).unwrap(), u16at(row, 11).unwrap()),
        (slot, durability)
    );
    assert_eq!(&row[0x9a..0xaf], growth_block);
    let wear = wear_gear(slot, gear, 13);
    let equipped = app.dispatch(&mut session, 19, &wear, 3).unwrap();
    assert_eq!(equipped[0].body[0], 1);
    let actor = equipped
        .iter()
        .find(|packet| packet.kind == 0 && packet.id == 2 && packet.body[0] == 1)
        .unwrap();
    let row = actor.body[347..]
        .windows(5)
        .position(|row| row[0] == 25 && row[1..] == gear.to_le_bytes())
        .unwrap()
        + 347;
    assert_eq!(u32at(&actor.body, row + 108).unwrap(), 21);
    assert_eq!(&actor.body[row + 112..row + 133], growth_block);
    let assets = app.db.assets(2).unwrap();
    let item = assets
        .items
        .iter()
        .find(|item| item.identity() == identity)
        .unwrap();
    assert_eq!(item.position, game::inventory::Position::worn(13).unwrap());
    assert_eq!(item.durability, Some(durability));
    assert_eq!(item.fixed_growth(), Some(options));

    let mut remove = wear;
    remove[3..7].fill(0);
    remove[14..18].copy_from_slice(&gear.to_le_bytes());
    assert_eq!(
        app.dispatch(&mut session, 19, &remove, 3).unwrap()[0].body[0],
        1
    );
    assert!(slot < 128);
    let mut sale = app.db.assets(2).unwrap();
    let quote = app
        .resources
        .items
        .get(gear)
        .unwrap()
        .equipment_sale
        .unwrap();
    let price = (quote.value as f32 * quote.rate as f32 * 0.001) as i64 * 90 / 100;
    let saved_gold = sale.gold;
    assert_eq!(
        crate::handlers::shops::execute_purchase(
            &wire::shop::Purchase::Sell(vec![(slot, 1)]),
            &mut sale,
            &app.resources.items,
            None
        )
        .unwrap()
        .body[0],
        1
    );
    assert_eq!(sale.gold, saved_gold + price);
    assert!(!sale.items.iter().any(|item| item.identity() == identity));

    let mut template = gear;
    let mut entry = vec![16, slot as u8, 24];
    while template >= 128 {
        entry.push((template as u8 & 127) | 128);
        template >>= 7;
    }
    entry.extend([template as u8, 32, 1]);
    let mut discard = (u32::try_from(entry.len()).unwrap() + 2)
        .to_le_bytes()
        .to_vec();
    discard.extend([26, entry.len() as u8]);
    discard.extend(entry);
    let discarded = app.dispatch(&mut session, 18, &discard, 3).unwrap();
    assert_eq!(discarded[0].body[0], 1);
    let after = app.db.assets(2).unwrap();
    assert!(!after.items.iter().any(|item| item.identity() == identity));
    assert!(app.dispatch(&mut session, 18, &discard, 3).is_err());
    assert_eq!(app.db.assets(2).unwrap(), after);

    enter_gate(&mut session);
    app.dispatch(&mut session, 42, &[], 3).unwrap();
    assert!(app.db.solo_run(2, OTHER).unwrap().is_some());
}

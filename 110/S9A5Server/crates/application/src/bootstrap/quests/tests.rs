use super::*;
use crate::{App, Config, PvfConfig};
use resources::dungeons::Layer;
use std::sync::Arc;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对替代 NPC 直接引用的任务进度"]
fn native_alternative_npc_history() -> Result<()> {
    use crate::{session::Session, tests::login};
    use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
    use resources::quests::quest_progress_id;
    use wire::{quests, town::Location};

    let path = std::env::var_os("S9A5_PVF_INPUT")
        .context("缺少 PVF")?
        .into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    // 只保留会面任务，条件任务仍有脚本和旧档进度，本次没有可接定义。
    let mut native = std::mem::take(&mut app.resources.quests.native_quests);
    native.retain(|&id, _| id == 8672);
    app.resources.quests = QuestIndex::build(
        native,
        &app.resources.milestones,
        &app.resources.solo_dungeons,
        &app.resources.town_shops,
        &app.wire,
    )?;
    let index = &app.resources.quests;
    let quest = index.native_quests.get(8672).context("缺少会面任务")?;
    assert!(!quest.requires_quest(13434));
    let gate = quest_progress_id(13434);
    assert_eq!(index.history_only.get(&gate), Some(&13434));
    assert!(!index.client_quests.contains(&gate));
    // 8672 切换接取人，实际会面和交付人仍是 618。
    let origin = quest.accept_npc;
    let replacement = quest.npc(origin, &[13434]);
    assert_ne!(origin, replacement);
    assert!(matches!(quest.objective, Objective::Meet(618)));
    assert_eq!(quest.complete_npc, Some(618));
    assert_eq!(quest.npc(618, &[13434]), 618);
    eprintln!("8672 接取人 {origin} → {replacement}, 会面 618, 引导 {:?}", quest.meeting_guide);
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    *history = quests::completed(&[3514, 3616, 12122, 13433])?;
    let role = app.db.role_at_slot(1)?;
    let claim = |id| {
        app.db.record_progress(id, gate, |p| {
            p.claimed = true;
            Ok(())
        })
    };
    claim(app.db.role_at_slot(2)?.id)?;
    app.db.accept_quest(role.id, gate, None)?;
    let (mut s, _) = login(&app, 11, 1);
    let send = |s: &mut Session, op: u16, id: u16, tail: &[u8]| {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(id.to_le_bytes());
        body.extend(tail);
        app.dispatch(s, op, &body, 105)
    };
    let prior = app.db.progress(role.id, gate)?;
    assert!(send(&mut s, 31, 13434, &[])?.is_empty());
    assert_eq!(app.db.progress(role.id, gate)?, prior);
    send(&mut s, 31, 8672, &[]).context("会面任务应可独立接取")?;
    let state = app.character_quests(&role)?;
    assert!(!state.completed.contains(&13434));
    assert_eq!(state.active, [8672]);
    assert_eq!(quest.npc(origin, &state.completed), origin);

    claim(role.id)?;
    let (mut s, packets) = login(&app, 11, 1);
    let state = app.character_quests(&role)?;
    assert_eq!(quest.npc(origin, &state.completed), replacement);
    assert!(packets.contains(&quests::active_progress(&[(8672, 1)])?));
    assert!(packets.contains(&quests::completed(&state.completed)?));
    let shops = &app.resources.town_shops;
    let (town, area, npc) = if let Some(guide) = quest.meeting_guide {
        guide
    } else {
        let (town, area) = shops
            .quest_npc_regions(618, role.level, &state.completed, &state.active)
            .next()
            .context("会面 NPC 618 缺少开放地点")?;
        (town, area, 618)
    };
    let [x, y] = shops
        .quest_npc_positions((town, area), npc, role.level, &state.completed, &state.active)
        .next()
        .context("缺少会面 NPC 位置")?;
    let wrong = s.loc;
    assert_ne!(s.town_region(), Some((town, area)));
    let target = Location::new(town, area, x.try_into()?, y.try_into()?);
    let receipt = [255, 255, 1, 0, 255, 255];
    assert!(send(&mut s, 33, 8672, &[0; 5]).is_err());
    s.loc = target;
    send(&mut s, 33, 8672, &[0; 5])?;
    s.loc = wrong;
    assert!(send(&mut s, 34, 8672, &receipt).is_err());
    assert!(!app.db.progress(role.id, quest.progress.id)?.claimed);
    s.loc = target;
    send(&mut s, 34, 8672, &receipt)?;
    assert!(app.db.progress(role.id, quest.progress.id)?.claimed);
    let saved = app.db.assets(role.id)?;
    send(&mut s, 34, 8672, &receipt)?;
    assert_eq!(app.db.assets(role.id)?, saved);
    // 同键调试进度不能成为替代 NPC 的历史凭据。
    let debug = serde_json::json!([{"id":gate,"name":"独立进度","target":1,"gold":1}]);
    let milestones = MilestoneCatalog::parse(&serde_json::to_vec(&debug)?, &app.resources.items)?;
    let mixed = QuestIndex::build(
        std::mem::take(&mut app.resources.quests.native_quests),
        &milestones,
        &app.resources.solo_dungeons,
        &app.resources.town_shops,
        &app.wire,
    )?;
    assert!(!mixed.history_only.contains_key(&gate));
    Ok(())
}

fn source(monster: u32, template: u32, max_held: Option<u32>) -> MonsterReward {
    MonsterReward {
        dungeon: 7,
        monster,
        template,
        quantity: 1,
        percent: 100,
        max_held,
    }
}

#[test]
fn collection_sources_require_a_reachable_limit_for_each_item() -> Result<()> {
    let mut route: SoloDungeon = serde_json::from_value(serde_json::json!({
        "id":7, "town":1, "area":0, "rooms":[{"cell":[0,0], "map":8, "monsters":[
            {"ordinal":0, "template":10, "level":1},
            {"ordinal":1, "template":11, "level":1},
            {"ordinal":2, "template":12, "level":1, "nonblocking":true}
        ]}]
    }))?;
    let room = Arc::make_mut(&mut route.rooms[0]);
    let mut actor = room.monsters[0].clone();
    actor.template = 13;
    let mut apc = actor.clone();
    apc.ai_character = true;
    apc.template = 14;
    let mut ally = apc.clone();
    ally.nonblocking = true;
    ally.template = 15;
    room.layers.push(Layer {
        map: 9,
        monsters: vec![actor, apc, ally],
        key_offset: room.monsters.len(),
        object_rewards: vec![],
    });
    let routes = BTreeMap::from([(7, vec![route])]);
    let items = [
        RewardItem {
            template: 51,
            quantity: 2,
        },
        RewardItem {
            template: 52,
            quantity: 1,
        },
    ];
    let mut sources = vec![source(10, 51, None)];
    assert!(!retain_collection_sources(&items, &mut sources, &routes));
    sources.extend([
        source(10, 52, Some(0)),
        MonsterReward {
            percent: 0,
            ..source(11, 52, None)
        },
        source(12, 52, None),
        source(15, 52, None),
        MonsterReward {
            dungeon: 6,
            ..source(10, 52, None)
        },
    ]);
    assert!(!retain_collection_sources(&items, &mut sources, &routes));
    assert_eq!(sources.len(), 1);

    // 第二项只有战斗层能提供。第一项的两个上限 1 无法拼成 2。
    sources.push(source(13, 52, Some(1)));
    assert!(retain_collection_sources(&items, &mut sources, &routes));
    sources[0].max_held = Some(1);
    sources.push(source(11, 51, Some(1)));
    assert!(!retain_collection_sources(&items, &mut sources, &routes));
    sources.push(source(13, 51, Some(2)));
    assert!(retain_collection_sources(&items, &mut sources, &routes));
    assert_eq!(sources.len(), 4);
    // 敌对地图角色能产生击杀回执，同一层的协助角色不能。
    let mut alternatives = vec![source(14, 52, None), source(15, 52, None)];
    assert!(retain_collection_sources(
        &items[1..],
        &mut alternatives,
        &routes
    ));
    assert_eq!(alternatives.len(), 1);
    assert_eq!(alternatives[0].monster, 14);
    assert!(has_kill_target(&routes[&7], 14));
    assert!(!has_kill_target(&routes[&7], 15));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn hunt_target_in_a_combat_layer_reaches_the_progress_index() -> Result<()> {
    let mut app = App::from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    let mut route = app.resources.solo_dungeons[&26]
        .iter()
        .find(|route| route.story_quest() == Some(3215))
        .context("缺少 3215 迷宫")?
        .clone();
    route.rooms = vec![route.rooms.last().unwrap().clone()];
    let monster = 70160;
    assert!(
        !route.rooms[0]
            .enemies()
            .any(|actor| actor.template == monster)
    );
    assert!(has_kill_target(std::slice::from_ref(&route), monster));
    // 在真实镜像房间上替换测试目标，原生 3215 的推进条件保持不变。
    let target = SoloObjective::Kill {
        dungeon: 26,
        monster,
    };
    let mut catalog = std::mem::take(&mut app.resources.quests.native_quests);
    catalog.retain(|&id, quest| {
        if id != 3215 {
            return false;
        }
        quest.objective = Objective::Battle(target);
        quest.progress.solo = Some(target);
        quest.dungeon_movie = None;
        true
    });
    let routes = BTreeMap::from([(26, vec![route.clone()])]);
    let index = QuestIndex::build(
        catalog,
        &app.resources.milestones,
        &routes,
        &app.resources.town_shops,
        &app.wire,
    )?;
    let quest = index
        .native_quests
        .get(3215)
        .context("镜像层的击杀目标未装配")?;
    assert!(index.solo_targets[&target].contains(&(
        quest.progress.id,
        quest.progress.target,
        true
    )));
    assert_eq!(
        index.story_room(quest),
        Some((26, route.rooms[0].final_map()))
    );

    assert!(!has_kill_target(&[route], u32::MAX));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn story_materials_with_another_reward_or_drop_remain_discardable() -> Result<()> {
    let mut app = App::from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let resources = &mut app.resources;
    let protected = &resources.quests.story_delivery_materials;
    for template in [10164787, 10164789, 10165043] {
        assert!(protected.contains_key(&template), "缺少剧情道具 {template}");
    }
    let milestones = MilestoneCatalog::parse(
        br#"[{"id":1,"name":"extra","target":1,"items":[{"template":10164787,"quantity":1}]}]"#,
        &resources.items,
    )?;
    let room = resources
        .solo_dungeons
        .values_mut()
        .flatten()
        .flat_map(|route| &mut route.rooms)
        .find(|room| room.monsters.iter().any(|actor| !actor.nonblocking))
        .context("缺少战斗房间")?;
    let actor = Arc::make_mut(room)
        .monsters
        .iter_mut()
        .find(|actor| !actor.nonblocking)
        .unwrap();
    actor.drops = Box::new([RewardItem {
        template: 10164789,
        quantity: 1,
    }]);
    let rebuilt = QuestIndex::build(
        std::mem::take(&mut resources.quests.native_quests),
        &milestones,
        &resources.solo_dungeons,
        &resources.town_shops,
        &app.wire,
    )?;
    let protected = &rebuilt.story_delivery_materials;
    assert!(!protected.contains_key(&10164787));
    assert!(!protected.contains_key(&10164789));
    assert_eq!(protected.get(&10165043), Some(&(3178, 3181, 1)));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn native_collection_catalog_preserves_loaded_sources() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let app = App::from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    let index = &app.resources.quests;
    let mut loaded = vec![];
    for (&id, quest) in index.native_quests.definitions() {
        let Objective::Collect { sources, .. } = &quest.objective else {
            continue;
        };
        loaded.push(id);
        assert!(index.client_quests.contains(&quest.progress.id));
        assert!(!sources.is_empty());
        for source in sources {
            let key = (source.dungeon, source.monster);
            assert!(index.collection_kills[&key].contains(&quest.progress.id));
        }
    }
    for id in [3292, 3293, 3594, 12485] {
        assert!(loaded.contains(&id), "原有收集任务 {id} 未登记");
    }
    assert!(
        index.collection_kills[&(100003221, 109015165)]
            .contains(&resources::quests::quest_progress_id(12485))
    );
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn town_reentry_uses_claimed_history_without_loading_the_quest() -> Result<()> {
    use crate::tests::login;
    use game::{Repository, quests::ProgressRepository};
    use resources::quests::quest_progress_id;

    let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
    let mut app = App::from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    // 仅保留起始任务，区域开放条件不再是已登记任务的前置。
    let mut native = std::mem::take(&mut app.resources.quests.native_quests);
    native.retain(|&id, _| id == 3145);
    let occupied = quest_progress_id(3156);
    let gate = quest_progress_id(13488);
    assert!(native.scripts().contains_key(&3156) && native.scripts().contains_key(&13488));
    assert!(app.resources.town_shops.town_history_quests().any(|id| id == 3156));
    assert!(app.resources.town_shops.town_history_quests().any(|id| id == 13488));
    let debug = serde_json::json!([{"id": occupied, "name": "独立进度", "target": 1, "gold": 1}]);
    app.resources.milestones = MilestoneCatalog::parse(&serde_json::to_vec(&debug)?, &app.resources.items)?;
    app.resources.quests = QuestIndex::build(
        native,
        &app.resources.milestones,
        &app.resources.solo_dungeons,
        &app.resources.town_shops,
        &app.wire,
    )?;
    let index = &app.resources.quests;
    assert_eq!(index.history_only.get(&gate), Some(&13488));
    assert!(!index.history_only.contains_key(&occupied));
    assert!(!index.client_quests.contains(&gate));

    let catalog = &app.resources.catalog;
    let saved = resources::TownSpawn { town: 162, area: 1, x: 1, y: 1 };
    let mut role = game::Role::new_character(catalog, "返程".into(), 16, 1)?;
    role.level = 110;
    role.set_awakening(catalog, 2)?;
    role.last_town = Some(saved);
    let (slot, id) = app.db.create_role(role, 1, None, |slot, role, _| Ok((slot, role.id)))?;
    let claim = |key| app.db.record_progress(id, key, |p| {
        p.claimed = true;
        Ok(())
    });
    claim(occupied)?;
    app.db.accept_quest(id, gate, None)?;
    let (blocked, packets) = login(&app, 11, slot);
    assert_eq!(blocked.town_position(), catalog.starting_town);
    assert!(packets.contains(&wire::quests::completed(&[])?));
    assert!(packets.contains(&wire::quests::active_progress(&[])?));
    assert_eq!(app.db.get(id)?.last_town, Some(saved));

    claim(gate)?;
    let (resumed, packets) = login(&app, 11, slot);
    assert_eq!(resumed.town_position(), Some(saved));
    assert!(packets.contains(&wire::quests::completed(&[13488])?));
    assert!(packets.contains(&wire::quests::active_progress(&[])?));
    Ok(())
}

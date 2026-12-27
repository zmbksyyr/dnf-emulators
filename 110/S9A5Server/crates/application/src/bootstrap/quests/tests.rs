use super::*;
use crate::{App, Config, PvfConfig};
use resources::dungeons::Layer;
use std::sync::Arc;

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
    assert!(retain_collection_sources(&items[1..], &mut alternatives, &routes));
    assert_eq!(alternatives.len(), 1);
    assert_eq!(alternatives[0].monster, 14);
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

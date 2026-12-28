use super::*;
use crate::dungeons::story::replay_from;
use resources::{
    dungeons::{DungeonLoader, PvfDungeon},
    pvf::Archive,
};
use serde_json::Value;

fn source(id: u32, maze: u8) -> PvfDungeon {
    PvfDungeon {
        id,
        town: 54,
        area: 2,
        maze,
        selection: 0,
        drops: Default::default(),
        clear_experience: None,
    }
}

fn assets() -> Assets {
    Assets {
        revision: 0,
        gold: 0,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: Vec::new(),
        cooldowns: Default::default(),
        vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(),
        account_purchase_counts: Default::default(),
        shared_materials: false,
        character: 1,
        next_item_id: 1,
    }
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_harlem_daybreak_keeps_fixed_difficulty_and_seven_layouts() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut items = ItemCatalog::default();
    let entry = Entry {
        level: 95,
        fame: 3748,
        completed: &[5935, 6082],
        active: &[],
        fatigue: Some(8),
        selection: Selection::Daybreak { entered: 1 },
    };
    for maze in 0..7 {
        let dungeon = loader.daybreak(&source(530, maze), &mut items)?;
        let ticket = items.get(10161610)?;
        let mut bag = assets();
        bag.grant(ticket, 19, Value::Null)?;
        let start = |assets: &Assets, entry| Visit::prepare(123, 0, &dungeon, assets, entry);
        assert!(start(&bag, entry).is_err());
        bag.grant(ticket, 1, Value::Null)?;
        for invalid in [
            Entry { level: 94, ..entry },
            Entry {
                fame: 3747,
                ..entry
            },
            Entry {
                completed: &[5935],
                ..entry
            },
            Entry {
                fatigue: None,
                ..entry
            },
            Entry {
                fatigue: Some(7),
                ..entry
            },
            Entry {
                selection: Selection::Daybreak { entered: 2 },
                ..entry
            },
        ] {
            assert!(start(&bag, invalid).is_err());
        }
        assert!(Run::start(123, 0, &dungeon, 0).is_err());
        assert_eq!(Run::start(123, 0, &dungeon, 3)?.difficulty, 3);
        let mut visit = start(&bag, entry)?;
        assert_eq!(visit.run.difficulty, 3);
        assert_eq!(visit.run.current_map(), 41200);
        assert_eq!(dungeon.rooms.len(), 8);
        let mut wrong = visit.clone();
        wrong.run.difficulty = 0;
        assert!(wrong.resume(&dungeon, 1, 1).is_err());
        wrong.run.difficulty = 3;
        wrong.run.maze = None;
        assert!(wrong.resume(&dungeon, 1, 1).is_err());
        let other = loader.daybreak(&source(530, (maze + 1) % 7), &mut items)?;
        assert!(visit.resume(&other, 1, 1).is_err());
        replay_from(&mut visit.run, &dungeon, 41207).with_context(|| format!("黎明裂缝 {maze}"))?;
        let mut restored: Visit = serde_json::from_slice(&serde_json::to_vec(&visit)?)?;
        assert!(restored.resume(&dungeon, 2, 2).is_err());
        restored.resume(&dungeon, 1, 2)?;
        assert!(restored.run.confirm_loaded());
        assert!(restored.run.cleared.is_some());
        assert!(restored.settle_assault(&dungeon, &mut bag, &items).is_err());
        assert!(!restored.run.settled);
        assert_eq!(bag.items[0].quantity, 20);
    }
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_harlem_assault_replays_all_missions_and_grants_one_card_after_retry() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut items = ItemCatalog::default();
    for (mission, parent, day, goal) in [
        (7328, 7300, 1, 312366),
        (7330, 7300, 1, 310243),
        (7332, 7300, 1, 310269),
        (7334, 7300, 1, 312385),
        (7336, 7300, 1, 310290),
        (7320, 7327, 1, 312317),
        (7321, 7327, 2, 312324),
        (7323, 7327, 3, 312331),
        (7324, 7327, 4, 312338),
        (7325, 7327, 5, 312345),
        (7326, 7327, 6, 312352),
    ] {
        let dungeon = loader.assault(&source(mission, 0), parent, day, &mut items)?;
        let mut bag = assets();
        bag.grant(items.get(10161610)?, 10, Value::Null)?;
        let entry = Entry {
            level: 95,
            fame: 3748,
            completed: &[5935],
            active: &[],
            fatigue: Some(10),
            selection: Selection::Assault { parent, mission },
        };
        for invalid in [
            Selection::Assault { parent: 0, mission },
            Selection::Assault { parent, mission: 0 },
            Selection::Daybreak { entered: 0 },
        ] {
            assert!(
                Visit::prepare(
                    123,
                    0,
                    &dungeon,
                    &bag,
                    Entry {
                        selection: invalid,
                        ..entry
                    }
                )
                .is_err()
            );
        }
        let mut visit = Visit::prepare(u64::from(mission), 0, &dungeon, &bag, entry)?;
        assert!(visit.settle_assault(&dungeon, &mut bag, &items).is_err());
        replay_from(&mut visit.run, &dungeon, goal)
            .with_context(|| format!("突击任务 {mission}"))?;
        let mut other = bag.clone();
        other.character = 2;
        assert!(visit.settle_assault(&dungeon, &mut other, &items).is_err());
        let mut damaged = visit.clone();
        damaged.run.killed.clear();
        assert!(damaged.settle_assault(&dungeon, &mut bag, &items).is_err());
        let mut trial = visit.clone();
        let expected = trial
            .settle_assault(&dungeon, &mut bag.clone(), &items)?
            .unwrap();
        assert_eq!(expected.template, 10305786);
        assert!([25, 35, 45, 55, 100].contains(&expected.quantity));

        // 背包只够叠放一枚时，不能留下部分奖励或把战局提前标成已结算。
        let certificate = items.get(expected.template)?;
        let mut full = bag.clone();
        for slot in BAG_MATERIAL_SLOTS.skip(1) {
            full.grant(certificate, certificate.max_stack, Value::Null)?;
            assert_eq!(full.items.last().unwrap().position.slot, slot);
        }
        full.items.last_mut().unwrap().quantity -= 1;
        let before = full.clone();
        let saved = serde_json::to_vec(&visit)?;
        assert!(visit.settle_assault(&dungeon, &mut full, &items).is_err());
        assert_eq!(full, before);
        assert_eq!(serde_json::to_vec(&visit)?, saved);
        let mut restored: Visit = serde_json::from_slice(&saved)?;
        let (gate, weekday) = restored.assault_schedule().unwrap();
        assert_eq!((gate, weekday), (parent, day));
        if mission == 7328 || mission == 7326 {
            let changed = loader.assault(&source(mission, 0), gate, 0, &mut items)?;
            assert!(restored.resume(&changed, 1, 5).is_err());
        }
        let dungeon = loader.assault(
            &source(restored.run.dungeon_id(), 0),
            gate,
            weekday,
            &mut items,
        )?;
        restored.resume(&dungeon, 1, 5)?;
        assert!(restored.settle_assault(&dungeon, &mut bag, &items).is_err());
        restored.run.confirm_loaded();
        assert_eq!(
            restored.settle_assault(&dungeon, &mut bag, &items)?,
            Some(expected.clone())
        );
        assert_eq!(bag.items.len(), 2);
        assert_eq!(bag.items[1].quantity, expected.quantity);
        let awarded = bag.clone();
        let mut reopened: Visit = serde_json::from_slice(&serde_json::to_vec(&restored)?)?;
        reopened.resume(&dungeon, 1, 6)?;
        reopened.run.confirm_loaded();
        assert!(
            reopened
                .settle_assault(&dungeon, &mut bag, &items)?
                .is_none()
        );
        assert_eq!(bag, awarded);
    }
    Ok(())
}

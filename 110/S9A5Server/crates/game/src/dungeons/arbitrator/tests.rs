use super::*;
use resources::{
    dungeons::{DungeonLoader, PvfDungeon},
    items::ItemCatalog,
    pvf::Archive,
};

fn load(
    loader: &mut DungeonLoader<'_>,
    items: &mut ItemCatalog,
    maze: u8,
    difficulty: u8,
) -> Result<SoloDungeon> {
    loader.arbitrator(
        &PvfDungeon {
            id: 100003305,
            town: 78,
            area: 0,
            selection: 0,
            maze,
            drops: Default::default(),
            clear_experience: None,
        },
        difficulty,
        items,
    )
}

fn bag() -> Assets {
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

fn entry() -> Entry<'static> {
    Entry {
        level: 110,
        fame: 40047,
        completed: &[12122, 21237],
        active: &[],
        ticket: None,
        step: 1,
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原生资源"]
fn v50_arbitrator_entry_charges_only_an_eligible_first_visit() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let d = load(&mut loader, &mut items, 0, 0)?;
    let other = loader.arbitrator(
        &PvfDungeon {
            id: d.id,
            town: 174,
            area: 1,
            selection: 0,
            maze: d.maze,
            drops: Default::default(),
            clear_experience: None,
        },
        0,
        &mut items,
    )?;
    assert_eq!((other.id, other.maze), (d.id, d.maze));
    assert_eq!(other.designated_difficulty(), d.designated_difficulty());
    assert!(!other.allows_entry_with_fame(110, entry().completed, &[], 40047));
    assert!(other.allows_entry_with_fame(110, &[21115, 21237], &[], 40047));
    let mut bag = bag();
    let mut progress = Progress::new(1, 99)?;
    let mut fatigue = 35;
    let core = items.get(10345004)?;
    bag.grant(core, 71, serde_json::Value::Null)?;
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    bag.grant(core, 1, serde_json::Value::Null)?;
    let before = bag.clone();
    for invalid in [
        Entry {
            level: 109,
            ..entry()
        },
        Entry {
            fame: 40046,
            ..entry()
        },
        Entry {
            completed: &[],
            ..entry()
        },
        Entry {
            ticket: Some(10345004),
            ..entry()
        },
        Entry {
            ticket: Some(10350579),
            ..entry()
        },
        Entry { step: 4, ..entry() },
    ] {
        assert!(
            progress
                .enter(11, 0, &d, &mut bag, &mut fatigue, invalid)
                .is_err()
        );
        assert_eq!(bag, before);
    }
    assert_eq!(fatigue, 35);
    assert!(progress.run().is_none());
    bag.items[0].trade_lock_until = Some(0);
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    bag.items[0].trade_lock_until = None;
    bag.items[0].durability = Some(1);
    let incompatible = bag.clone();
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    assert_eq!(bag, incompatible);
    assert_eq!(fatigue, 35);
    assert!(progress.run().is_none());
    bag = before;
    bag.character = 2;
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    assert_eq!(bag.items[0].quantity, 72);
    assert_eq!(fatigue, 35);
    bag.character = 1;
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut 0, entry())
            .is_err()
    );
    let pass = items.get(10343901)?;
    bag.grant(pass, 1, serde_json::Value::Null)?;
    let ticket = Entry {
        ticket: Some(pass.template),
        ..entry()
    };
    progress.enter(11, 0, &d, &mut bag, &mut fatigue, ticket)?;
    assert_eq!(fatigue, 23);
    assert_eq!(bag.items.len(), 1);
    assert_eq!(
        (bag.items[0].template, bag.items[0].quantity),
        (core.template, 72)
    );
    assert!(
        progress
            .enter(11, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    assert!(
        progress
            .enter(12, 0, &d, &mut bag, &mut fatigue, entry())
            .is_err()
    );
    assert!(progress.resume(&d, 2, 11, 1).is_err());
    progress = serde_json::from_slice(&serde_json::to_vec(&progress)?)?;
    assert_eq!(progress.origin(), Some((78, 0)));
    // 共用战斗图和迷宫使普通战局校验仍然通过，但不能借用另一入口的续局资格。
    progress.run().unwrap().validate_route(&other)?;
    let saved = progress.clone();
    assert!(progress.resume(&other, 1, 11, 1).is_err());
    assert!(progress.resume(&d, 1, 12, 1).is_err());
    assert!(progress.confirm_loaded(&other, 1, 11, 1).is_err());
    assert!(progress.confirm_loaded(&d, 1, 12, 1).is_err());
    assert!(progress.confirm_loaded(&d, 2, 11, 1).is_err());
    assert_eq!(progress, saved);
    let mut legacy = serde_json::to_value(&progress)?;
    legacy["visit"].as_object_mut().unwrap().remove("origin");
    let mut legacy: Progress = serde_json::from_value(legacy)?;
    let legacy_before = legacy.clone();
    assert_eq!(legacy.origin(), None);
    assert!(legacy.resume(&d, 1, 11, 1).is_err());
    assert!(legacy.confirm_loaded(&d, 1, 11, 1).is_err());
    assert_eq!(legacy, legacy_before);
    progress.resume(&d, 1, 11, 1)?;
    assert!(progress.confirm_loaded(&d, 1, 11, 2)?);
    assert_eq!(progress.run().unwrap().checkpoint_at, 2);
    assert!(!progress.confirm_loaded(&d, 1, 11, 3)?);
    assert_eq!(progress.run().unwrap().checkpoint_at, 2);
    progress.walk(&d, 1, 11, [1, 0], 4)?;
    assert_eq!(progress.run().unwrap().checkpoint_at, 4);
    progress.resume(&d, 1, 11, 10)?;
    assert_eq!((progress.run().unwrap().started, progress.run().unwrap().checkpoint_at), (7, 10));
    assert_eq!(fatigue, 23);
    assert_eq!(progress.value(), 99);
    assert_eq!(bag.items[0].quantity, 72);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原生资源"]
fn v50_arbitrator_all_pillars_require_leader_and_advance_once_on_clear() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (maze, (before, after)) in [(96, 108), (108, 8), (100, 0), (200, 100)]
        .into_iter()
        .enumerate()
    {
        let d = load(&mut loader, &mut items, maze as u8, (maze % 2) as u8)?;
        let mut bag = bag();
        if maze == 0 {
            bag.grant(items.get(10345004)?, 70, serde_json::Value::Null)?;
            bag.grant(items.get(10345005)?, 3, serde_json::Value::Null)?;
        } else {
            bag.grant(items.get(10345004)?, 72, serde_json::Value::Null)?;
        }
        let mut progress = Progress::new(1, before)?;
        let mut fatigue = 1;
        progress.enter(11, 0, &d, &mut bag, &mut fatigue, entry())?;
        if maze == 0 {
            assert_eq!(bag.items.len(), 1);
            assert_eq!(
                (bag.items[0].template, bag.items[0].quantity),
                (10345005, 1)
            );
        } else {
            assert!(bag.items.is_empty());
        }
        assert_eq!(fatigue, 0);
        progress.confirm_loaded(&d, 1, 11, 0)?;
        let saved = progress.clone();
        assert!(progress.walk(&d, 1, 12, [1, 0], 0).is_err());
        assert_eq!(progress, saved);
        progress.walk(&d, 1, 11, [1, 0], 0)?;
        progress.confirm_loaded(&d, 1, 11, 0)?;
        let keys = progress.run().unwrap().keys().to_vec();
        let [ordinary @ .., leader, target] = keys.as_slice() else {
            panic!("缺少两阶段目标")
        };
        for &key in ordinary {
            let killed = progress.kill(&d, 1, 11, key, 1)?.unwrap();
            assert!(!killed.cleared && killed.drops.is_empty() && killed.experience == 0);
        }
        let saved = progress.clone();
        assert!(progress.kill(&d, 1, 11, *target, 2).is_err());
        assert!(progress.kill(&d, 1, 12, *leader, 2).is_err());
        assert_eq!(progress, saved);
        assert!(progress.finish(&d, 1, 11, 2).is_err());
        assert!(!progress.kill(&d, 1, 11, *leader, 3)?.unwrap().cleared);
        assert_eq!(progress.run().unwrap().checkpoint_at, 3);
        progress = serde_json::from_slice(&serde_json::to_vec(&progress)?)?;
        let before_resume = progress.clone();
        assert!(progress.resume(&d, 1, 11, 2).is_err());
        assert!(progress.kill(&d, 1, 11, *target, 2).is_err());
        assert_eq!(progress, before_resume);
        let wrong = load(
            &mut loader,
            &mut items,
            ((maze + 1) % 4) as u8,
            (maze % 2) as u8,
        )?;
        assert!(progress.resume(&wrong, 1, 11, 4).is_err());
        progress.resume(&d, 1, 11, 4)?;
        assert_eq!((progress.run().unwrap().started, progress.run().unwrap().checkpoint_at), (1, 4));
        progress.confirm_loaded(&d, 1, 11, 4)?;
        assert!(progress.kill(&d, 1, 11, *leader, 5)?.is_none());
        assert_eq!(progress.run().unwrap().checkpoint_at, 4);
        let killed = progress.kill(&d, 1, 11, *target, 6)?.unwrap();
        assert!(killed.cleared && killed.drops.is_empty());
        assert!(progress.kill(&d, 1, 11, *target, 7)?.is_none());
        assert_eq!((progress.run().unwrap().cleared, progress.run().unwrap().checkpoint_at), (Some(6), 6));
        assert_eq!(progress.value(), before);
        // 历史离线记录可能在最终死亡时没有维护检查点，仍可按已知清场时恢复。
        let mut legacy = progress.clone();
        legacy.visit.as_mut().unwrap().run.checkpoint_at = 4;
        let legacy_before = legacy.clone();
        assert!(legacy.resume(&d, 1, 11, 5).is_err());
        assert_eq!(legacy, legacy_before);
        legacy.resume(&d, 1, 11, 8)?;
        assert_eq!((legacy.run().unwrap().cleared, legacy.run().unwrap().checkpoint_at), (Some(6), 8));
        progress.resume(&d, 1, 11, 8)?;
        assert!(progress.finish(&d, 1, 11, 8).is_err());
        progress.confirm_loaded(&d, 1, 11, 8)?;
        let saved = progress.clone();
        assert!(progress.finish(&d, 1, 12, 9).is_err());
        assert_eq!(progress, saved);
        assert_eq!(
            progress.finish(&d, 1, 11, 9)?,
            Advance {
                before,
                after,
                full: before >= 100
            }
        );
        assert!(progress.finish(&d, 1, 11, 9).is_err());
        assert_eq!(progress.value(), after);

        bag.grant(items.get(10345004)?, 72, serde_json::Value::Null)?;
        let mut fatigue = 12;
        progress.enter(12, 9, &d, &mut bag, &mut fatigue, entry())?;
        let current = progress.clone();
        assert!(progress.resume(&d, 1, 11, 10).is_err());
        assert!(progress.confirm_loaded(&d, 1, 11, 10).is_err());
        assert!(progress.walk(&d, 1, 11, [1, 0], 10).is_err());
        assert!(progress.kill(&d, 1, 11, *target, 10).is_err());
        assert!(progress.finish(&d, 1, 11, 10).is_err());
        assert_eq!(progress, current);
        assert_eq!(progress.value(), after);
        assert!(progress.confirm_loaded(&d, 1, 12, 10)?);
    }
    Ok(())
}

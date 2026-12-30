use super::*;
use resources::{dungeons::DungeonLoader, items::ItemCatalog, pvf::Archive};

#[test]
#[ignore = "需要本版原始资源"]
fn v50_borderline_recovers_exact_path_and_settles_only_at_the_last_boss() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for tier in 0..=2 {
        for id in 1..=6 {
            let d = loader.borderline(tier, id, &mut items)?;
            assert!(Run::start(1, 100, &d, (tier + 1) % 3).is_err());
            let mut run = Run::start(1, 100, &d, tier)?;
            if tier == 0 && id == 1 {
                let other = loader.borderline(0, 2, &mut items)?;
                assert!(run.resume(&other, 100).is_err());
                let mut missing: Run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
                missing.borderline_route = None;
                assert!(missing.resume(&d, 100).is_err());
            }
            for (i, room) in d.rooms.iter().enumerate() {
                assert_eq!((run.room, run.current_map()), (i, room.map));
                if i == 2 {
                    let mut broken: Run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
                    broken.visited.remove(&0);
                    assert!(broken.resume(&d, 120).is_err());
                    run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
                    run.resume(&d, 121)?;
                }
                let next = d.rooms.get(i + 1);
                if let Some(next) = next {
                    assert!(run.walk(&d, next.cell).is_err());
                }
                assert!(run.confirm_loaded());
                if let Some(next) = next {
                    assert!(run.walk(&d, next.cell).is_err());
                }
                for key in run.keys().to_vec() {
                    let Some(death) = run.kill(&d, key, 150, true, false)? else {
                        continue;
                    };
                    assert!(death.drops.is_empty() && death.experience == 0);
                    if death.cleared {
                        assert!(next.is_none() && death.boss);
                        assert_eq!(death.template, 109016376);
                    }
                    assert!(run.kill(&d, key, 151, true, false)?.is_none());
                }
                if let Some(next) = next {
                    assert!(run.cleared.is_none());
                    if i + 2 < d.rooms.len() {
                        assert!(run.walk(&d, d.rooms.last().unwrap().cell).is_err());
                    }
                    run.walk(&d, next.cell)?;
                }
            }
            assert!(run.cleared.is_some());
            let before = run.clone();
            run.settle(&d)?;
            assert!(run.settled_in_last_room(&d));
            before.require_new_settlement(&run)?;
            assert!(run.require_new_settlement(&run).is_err());
            if tier == 0 && id == 1 {
                let other = loader.borderline(tier, 2, &mut items)?;
                assert!(!run.settled_in_last_room(&other));
                let mut swapped = before.clone();
                assert!(swapped.settle(&other).is_err());
                let mut altered = run.clone();
                altered.borderline_route = Some(2);
                assert!(before.require_new_settlement(&altered).is_err());
            }
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_borderline_rejects_premature_clear_and_bad_checkpoint() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let d = loader.borderline(0, 1, &mut ItemCatalog::default())?;
    let mut origin = Run::start(1, 100, &d, 0)?;
    origin.confirm_loaded();
    let mut early = origin.clone();
    early.cleared = Some(101);
    assert!(early.resume(&d, 102).is_err());
    assert!(early.settle(&d).is_err());
    let mut settled = origin.clone();
    settled.settled = true;
    assert!(settled.resume(&d, 103).is_err());
    let mut final_room = origin.clone();
    for room in d.rooms.iter().skip(1) {
        for key in final_room.keys().to_vec() {
            final_room.kill(&d, key, 105, false, false)?;
        }
        final_room.walk(&d, room.cell)?;
        final_room.confirm_loaded();
    }
    final_room.cleared = Some(110);
    assert!(final_room.validate_route(&d).is_err());
    assert!(final_room.settle(&d).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_borderline_revival_rechecks_route_before_charging() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let d = loader.borderline(0, 1, &mut items)?;
    let other = loader.borderline(0, 2, &mut items)?;
    let harder = loader.borderline(1, 1, &mut items)?;
    let mut dead = Run::start(1, 100, &d, 0)?;
    dead.confirm_loaded();
    dead.die()?;
    let mut revived = dead.clone();
    assert!(revived.revive(&other, 101, Some(110)).is_err());
    assert!(revived.revive(&harder, 101, Some(110)).is_err());
    assert_eq!(dead, revived);
    revived.revive(&d, 101, Some(110))?;
    let mut assets = crate::inventory::Assets {
        revision: 0,
        gold: 0,
        revival_coins: 1,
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
    };
    let mut mismatched = revived.clone();
    mismatched.borderline_route = Some(2);
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    mismatched = revived.clone();
    mismatched.difficulty = 1;
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    assert_eq!(assets.revival_coins, 1);
    dead.charge_revival(&revived, &mut assets)?;
    assert_eq!(assets.revival_coins, 0);
    Ok(())
}

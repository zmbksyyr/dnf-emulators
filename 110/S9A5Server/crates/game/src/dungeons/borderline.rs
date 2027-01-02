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
            assert_eq!(run.settle(&d)?, before.cleared.unwrap());
            assert!(run.settled_in_last_room(&d));
            before.require_new_settlement(&run)?;
            assert!(run.require_new_settlement(&run).is_err());
            if tier == 0 && id == 1 {
                let settled = run.clone();
                assert_eq!(run.settle(&d)?, before.cleared.unwrap());
                assert_eq!(run, settled);
                let mut resumed = run.clone();
                resumed.resume(&d, 160)?;
                assert!(!resumed.loaded && resumed.settled_in_last_room(&d));
                assert!(resumed.confirm_loaded());
                assert_eq!(resumed.settle(&d)?, before.cleared.unwrap());

                // 选取真实前序房间的必要击杀。索引连续而清房记录缺失时，恢复和结算均拒绝。
                let (room, key) = before.visited.iter().find_map(|(&index, saved)| {
                    let (actors, offset) = d.rooms[index].actors(saved.map)?;
                    Run::room_keys(before.id, index, actors.len(), offset)
                        .zip(actors)
                        .find(|(key, actor)| {
                            !actor.nonblocking && actor.deferred_parent.is_none()
                                && saved.killed.contains(key)
                        })
                        .map(|(key, _)| (index, key))
                }).context("异面边界缺少前序必杀对象")?;
                let mut broken = before.clone();
                assert!(broken.visited.get_mut(&room).unwrap().killed.remove(&key));
                let invalid = broken.clone();
                assert!(broken.validate_route(&d).is_err());
                assert!(broken.resume(&d, 160).is_err());
                assert!(broken.settle(&d).is_err());
                assert_eq!(broken, invalid);
                broken.settled = true;
                assert!(!broken.settled_in_last_room(&d));
                assert!(before.require_new_settlement(&broken).is_err());

                // 候选提交只能切换结算标记与合法推进检查点，不能顺便更改原局或账本。
                let mut changed = run.clone();
                changed.map = 0;
                assert!(before.require_new_settlement(&changed).is_err());
                changed = run.clone();
                changed.experience.clear += 1;
                assert!(before.require_new_settlement(&changed).is_err());
                let mut advanced = run.clone();
                advanced.mark_checkpoint(160);
                before.require_new_settlement(&advanced)?;
                advanced.checkpoint_at = before.checkpoint_at - 1;
                assert!(before.require_new_settlement(&advanced).is_err());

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
    for key in dead.keys().to_vec() {
        dead.kill(&d, key, 101, true, false)?;
    }
    dead.walk(&d, d.rooms[1].cell)?;
    dead.confirm_loaded();
    dead.mark_checkpoint(102);
    dead.die()?;
    let (room, key) = dead.visited.iter().find_map(|(&index, saved)| {
        let (actors, offset) = d.rooms[index].actors(saved.map)?;
        Run::room_keys(dead.id, index, actors.len(), offset)
            .zip(actors)
            .find(|(key, actor)| {
                !actor.nonblocking && actor.deferred_parent.is_none() && saved.killed.contains(key)
            })
            .map(|(key, _)| (index, key))
    }).context("异面边界缺少前序必杀对象")?;
    let mut damaged = dead.clone();
    assert!(damaged.visited.get_mut(&room).unwrap().killed.remove(&key));
    let before = damaged.clone();
    assert!(damaged.resume(&d, 103).is_err());
    assert!(damaged.revive(&d, 103, Some(110)).is_err());
    assert_eq!(damaged, before);

    // 原局从持久化状态恢复后仍能再次加载并复活。
    dead = serde_json::from_slice(&serde_json::to_vec(&dead)?)?;
    dead.resume(&d, 103)?;
    assert!(dead.confirm_loaded());
    let deadline = dead.revival_deadline(&d, 103).context("缺少复活倒计时")?;
    let mut revived = dead.clone();
    assert!(revived.revive(&other, 104, Some(deadline)).is_err());
    assert!(revived.revive(&harder, 104, Some(deadline)).is_err());
    assert!(revived.revive(&d, deadline, Some(deadline)).is_err());
    assert_eq!(dead, revived);
    revived.revive(&d, 104, Some(deadline))?;
    revived.mark_checkpoint(104);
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
    let wallet = assets.clone();
    let mut mismatched = revived.clone();
    mismatched.borderline_route = Some(2);
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    mismatched = revived.clone();
    mismatched.difficulty = 1;
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    mismatched = revived.clone();
    assert!(mismatched.visited.get_mut(&room).unwrap().killed.remove(&key));
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    mismatched = revived.clone();
    mismatched.experience.clear += 1;
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    mismatched = revived.clone();
    mismatched.checkpoint_at = dead.checkpoint_at - 1;
    assert!(dead.charge_revival(&mismatched, &mut assets).is_err());
    assert_eq!(assets, wallet);
    dead.charge_revival(&revived, &mut assets)?;
    assert_eq!(assets.revival_coins, 0);
    assert!(dead.charge_revival(&revived, &mut assets).is_err());
    assert_eq!(assets.revival_coins, 0);
    Ok(())
}

use super::*;
use crate::{
    dungeons::story::replay_from,
    inventory::{Item, Position},
};
use resources::{
    dungeons::{DungeonLoader, PvfDungeon, storm::Guide},
    items::ItemCatalog,
    pvf::Archive,
};

fn source(id: u32, maze: u8) -> PvfDungeon {
    PvfDungeon {
        id,
        maze,
        town: 162,
        area: 1,
        selection: 0,
        drops: Default::default(),
        clear_experience: None,
    }
}

fn entry() -> Entry<'static> {
    Entry {
        town: 162,
        area: 1,
        selection: 0,
        level: 110,
        fame: 30998,
        variable_fame: None,
        fatigue: Some(30),
        completed: &[13488],
        active: &[],
    }
}

fn clear_room(run: &mut Run, dungeon: &SoloDungeon) -> Result<()> {
    assert!(run.confirm_loaded());
    clear_loaded_room(run, dungeon)
}

fn clear_loaded_room(run: &mut Run, dungeon: &SoloDungeon) -> Result<()> {
    let room = &dungeon.rooms[run.room];
    let now = run.checkpoint_at.max(1);
    let mut cleared = false;
    for (key, actor) in run.keys().to_vec().into_iter().zip(&room.monsters) {
        if !actor.nonblocking && actor.deferred_parent.is_none() {
            let cinematic = actor.cinematic_retirement;
            if let Some(hit) = run.kill(dungeon, key, now, !cinematic, cinematic)?
                && hit.cleared
            {
                assert!(!cleared);
                assert_eq!(hit.cleared_map, Some(room.map));
                cleared = true;
            }
        }
    }
    assert_eq!(cleared, run.room + 1 == dungeon.rooms.len());
    Ok(())
}

fn enter_second_room(
    run: &mut Run,
    dungeon: &SoloDungeon,
    weekly: Option<(&Week, Participant)>,
) -> Result<()> {
    clear_room(run, dungeon)?;
    let exit = dungeon
        .rooms
        .iter()
        .find(|room| dungeon.destination(0, room.cell).is_some())
        .unwrap();
    if let Some((week, player)) = weekly {
        week.walk(player, dungeon, run, exit.cell)?;
    } else {
        run.walk(dungeon, exit.cell)?;
    }
    assert!(run.confirm_loaded());
    run.mark_checkpoint(2);
    assert_eq!(run.initialized_rooms(), 2);
    Ok(())
}

// 三档周常均为九房单线，读取每格剩余出口，不能用普通换房替代定向机关。
fn replay_week(week: &Week, who: Participant, dungeon: &SoloDungeon, run: &mut Run) -> Result<()> {
    let rules = dungeon.storm().unwrap();
    for i in 0..dungeon.rooms.len() {
        clear_room(run, dungeon)?;
        *run = serde_json::from_slice(&serde_json::to_vec(run)?)?;
        run.validate_route(dungeon)?;
        assert_eq!(run.initialized_rooms(), i + 1);
        if run.cleared.is_some() {
            break;
        }
        let mut exits = dungeon.rooms.iter().filter(|room| {
            dungeon
                .destination(run.room, room.cell)
                .is_some_and(|index| !run.visited.contains_key(&index))
        });
        let to = exits.next().context("周常下一房间不可达")?.cell;
        assert!(exits.next().is_none());
        if let Some(warp) = rules
            .warps
            .iter()
            .find(|w| w.from == dungeon.rooms[run.room].cell)
        {
            let first = warp
                .landings
                .iter()
                .find(|l| l.following.is_none())
                .unwrap();
            assert!(week.walk(who, dungeon, run, to).is_err());
            let event = WarpTrigger {
                run_id: run.id,
                map: run.current_map(),
                gate: warp.gate,
                to,
                action: first.action,
                frame: first.frame[0],
                distance: warp.distance,
                following: None,
            };
            assert_eq!(week.warp(who, dungeon, run, event)?, *first);
        } else {
            week.walk(who, dungeon, run, to)?;
        }
    }
    assert!(run.cleared.is_some());
    Ok(())
}

// 原档三个迷宫的最短路线。首房只剩一次用量时，后续清房和续局仍可继续。
fn replay_castle(
    visit: &mut Visit,
    d: &SoloDungeon,
    account: AccountId,
    mut remaining: u16,
) -> Result<()> {
    let paths = [
        [0, 2, 5, 8, 10, 11],
        [0, 1, 3, 2, 4, 11],
        [0, 1, 4, 7, 10, 11],
    ];
    for index in paths[usize::from(d.maze)] {
        if index != 0 {
            visit.run.walk(d, d.rooms[index].cell)?;
        }
        let due = remaining.min(1);
        assert_eq!(visit.load_castle_room(d, account, 1, remaining)?, Some(due));
        remaining -= due;
        assert_eq!(visit.load_castle_room(d, account, 1, remaining)?, None);
        clear_loaded_room(&mut visit.run, d)?;
    }
    assert_eq!(visit.run.initialized_rooms(), 6);
    Ok(())
}

#[test]
fn maze_draw_is_stable_for_the_same_start_and_reaches_every_native_slot() {
    for count in [1, 3, 24] {
        let mut seen = std::collections::BTreeSet::new();
        for id in 1..=512 {
            let choice = maze_draw(id)(count);
            assert!(choice < count);
            assert_eq!(choice, maze_draw(id)(count));
            seen.insert(choice);
        }
        assert!(seen.into_iter().eq(0..count));
    }
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_weekly_binds_once_resumes_and_counts_one_clear() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let who = Participant {
        account: AccountId(7),
        character: 1,
        week: 1,
    };
    let free = Entry {
        fatigue: Some(0),
        ..entry()
    };
    for difficulty in 0..=2 {
        let dungeon = loader.storm(&guide, &source(100003221, 0), difficulty, &mut items)?;
        let mut week = Week::new(who.account, who.week)?;
        assert!(week.binding(who)?.is_none());
        let empty = week.clone();
        for invalid in [
            free,
            Entry {
                town: 174,
                ..entry()
            },
            Entry { area: 0, ..entry() },
            Entry {
                selection: 350,
                ..entry()
            },
            Entry {
                level: 109,
                ..entry()
            },
            Entry {
                completed: &[],
                ..entry()
            },
            Entry {
                fame: dungeon.minimum_fame - 1,
                ..entry()
            },
            Entry {
                fatigue: Some(29),
                ..entry()
            },
            Entry {
                fatigue: None,
                ..entry()
            },
        ] {
            assert!(week.enter(who, &dungeon, invalid, 10, 0).is_err());
            assert_eq!(week, empty);
        }
        let (old, due) = week.enter(
            who,
            &dungeon,
            Entry {
                selection: 340,
                ..entry()
            },
            10,
            0,
        )?;
        assert_eq!(due, 30);
        assert!(week.enter(who, &dungeon, entry(), 11, 1).is_err());
        week.abandon(who, &dungeon, &old)?;
        assert!(!week.binding(who)?.unwrap().active);
        assert!(week.enter(who, &dungeon, entry(), 10, 1).is_err());
        let (mut run, due) = week.enter(who, &dungeon, free, 11, 1)?;
        assert_eq!((run.difficulty, due), (difficulty, 0));
        let bound = week.clone();
        assert!(week.abandon(who, &dungeon, &old).is_err());
        assert!(week.settle(who, &dungeon, &mut run).is_err());
        assert_eq!(week, bound);
        assert!(!run.settled);
        replay_week(&week, who, &dungeon, &mut run)?;
        assert_eq!(run.initialized_rooms(), 9);
        let mut skipped = run.clone();
        skipped.visited.remove(&1).unwrap();
        assert!(week.resume(who, &dungeon, &mut skipped, 4).is_err());
        assert!(week.settle(who, &dungeon, &mut skipped).is_err());
        assert_eq!(week, bound);
        let (mut week, mut run): (Week, Run) =
            serde_json::from_slice(&serde_json::to_vec(&(week, run))?)?;
        let record = week.binding(who)?.unwrap();
        assert!(record.active);
        assert_eq!(
            (record.last_run, record.dungeon, Some(record.maze)),
            (run.id, run.dungeon_id(), run.maze())
        );
        let mut invalid = week.clone();
        invalid.issued.remove(&record.last_run);
        assert!(invalid.binding(who).is_err());
        let mut saved = source(record.dungeon, record.maze);
        (saved.town, saved.area) = (record.town, record.area);
        let dungeon = loader.storm(&guide, &saved, run.difficulty, &mut items)?;
        for other in [
            Participant {
                account: AccountId(8),
                ..who
            },
            Participant { week: 2, ..who },
            Participant {
                character: 2,
                ..who
            },
        ] {
            if other.character == who.character {
                assert!(week.binding(other).is_err());
            } else {
                assert!(week.binding(other)?.is_none());
            }
            assert!(week.resume(other, &dungeon, &mut run, 4).is_err());
            assert!(week.settle(other, &dungeon, &mut run).is_err());
        }
        let mut wrong = run.clone();
        wrong.difficulty += 1;
        assert!(week.resume(who, &dungeon, &mut wrong, 4).is_err());
        week.resume(who, &dungeon, &mut run, 4)?;
        assert!(week.settle(who, &dungeon, &mut run).is_err());
        assert!(run.confirm_loaded());
        assert!(week.abandon(who, &dungeon, &run).is_err());
        week.settle(who, &dungeon, &mut run)?;
        assert!(run.settled_in_last_room(&dungeon));
        assert_eq!(week.binding(who)?.unwrap().claims, 1);
        let claimed = week.clone();
        assert!(week.settle(who, &dungeon, &mut run).is_err());
        let mut abandoned = week.clone();
        abandoned.members.get_mut(&who.character).unwrap().abandoned = true;
        assert!(abandoned.resume(who, &dungeon, &mut run, 5).is_err());
        // 结算已经生效，掉线后可以重新查看结果，不能再次领取或放弃。
        let mut result: Run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
        week.resume(who, &dungeon, &mut result, 5)?;
        assert!(!result.can_confirm_result());
        assert!(result.confirm_loaded() && result.can_confirm_result());
        let before = result.clone();
        assert!(week.settle(who, &dungeon, &mut result).is_err());
        assert!(week.abandon(who, &dungeon, &result).is_err());
        assert_eq!(result, before);
        assert!(week.enter(who, &dungeon, entry(), 12, 5).is_err());
        assert_eq!(week, claimed);
        for character in 2..=10 {
            let player = Participant { character, ..who };
            let (run, due) =
                week.enter(player, &dungeon, entry(), 100 + u64::from(character), 6)?;
            assert_eq!(due, 30);
            week.abandon(player, &dungeon, &run)?;
        }
        assert!(
            week.enter(
                Participant {
                    character: 11,
                    ..who
                },
                &dungeon,
                entry(),
                120,
                7
            )
            .is_err()
        );
        let mut next = Week::new(who.account, 2)?;
        assert_eq!(
            next.enter(Participant { week: 2, ..who }, &dungeon, entry(), 121, 8)?
                .1,
            30
        );
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_weekly_warp_requires_the_last_guard_and_preserves_revisits() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let d = DungeonLoader::new(&mut archive, None, None).storm(
        &guide,
        &source(100003221, 0),
        2,
        &mut ItemCatalog::default(),
    )?;
    let warp = &d.storm().unwrap().warps[0];
    let who = Participant {
        account: AccountId(7),
        character: 1,
        week: 1,
    };
    let mut week = Week::new(who.account, who.week)?;
    let (mut run, _) = week.enter(who, &d, entry(), 10, 0)?;
    assert_eq!((warp.distance, warp.following_distance), (150, Some(250)));
    let first = WarpTrigger {
        run_id: 10,
        map: 100008691,
        gate: warp.gate,
        to: warp.to,
        action: 0,
        frame: 10,
        distance: 150,
        following: None,
    };
    let follow = WarpTrigger {
        action: 2,
        frame: 8,
        distance: 250,
        following: Some(109110050),
        ..first
    };
    let reject = |run: &mut Run, event: WarpTrigger| {
        let before = run.clone();
        assert!(week.warp(who, &d, run, event).is_err());
        assert_eq!(*run, before);
    };
    assert!(run.confirm_loaded());
    let map = run.current_map();
    reject(&mut run, WarpTrigger { map, ..first });
    for x in 0..warp.from[0] {
        for key in run.keys().to_vec() {
            run.kill(&d, key, 1, false, false)?;
        }
        week.walk(who, &d, &mut run, [x + 1, 0])?;
        assert!(run.confirm_loaded());
    }
    assert_eq!(d.rooms[run.room].cell, warp.from);
    let keys = run.keys().to_vec();
    assert_eq!(keys.len(), 8);
    let (&last, rest) = keys.split_last().unwrap();
    for &key in rest {
        assert!(
            run.kill(&d, key, 2, false, false)?
                .unwrap()
                .cleared_map
                .is_none()
        );
    }
    let saved = run.clone();
    reject(&mut run, first);
    reject(&mut run, follow);
    assert!(week.walk(who, &d, &mut run, warp.to).is_err());
    assert_eq!(run, saved);
    let mut run: Run = serde_json::from_slice(&serde_json::to_vec(&saved)?)?;
    week.resume(who, &d, &mut run, 3)?;
    assert!(run.confirm_loaded());
    reject(&mut run, first);
    assert!(week.walk(who, &d, &mut run, warp.to).is_err());
    let hit = run.kill(&d, last, 4, false, false)?.unwrap();
    assert_eq!(hit.cleared_map, Some(run.current_map()));
    assert!(!hit.cleared);
    let cleared = run.clone();
    assert!(run.walk(&d, warp.to).is_err());
    assert!(week.walk(who, &d, &mut run, warp.to).is_err());
    assert_eq!(run, cleared);
    for invalid in [
        WarpTrigger {
            run_id: 11,
            ..first
        },
        WarpTrigger { map, ..first },
        WarpTrigger {
            gate: warp.checker,
            ..first
        },
        WarpTrigger {
            to: warp.from,
            ..first
        },
        WarpTrigger { action: 1, ..first },
        WarpTrigger { frame: 9, ..first },
        WarpTrigger {
            distance: 151,
            ..first
        },
        WarpTrigger {
            frame: 10,
            ..follow
        },
        WarpTrigger {
            distance: 251,
            ..follow
        },
        WarpTrigger {
            following: None,
            distance: 249,
            ..follow
        },
        WarpTrigger {
            following: Some(warp.gate),
            ..follow
        },
    ] {
        reject(&mut run, invalid);
    }
    let before = run.clone();
    let mut abandoned = week.clone();
    abandoned.abandon(who, &d, &run)?;
    assert!(abandoned.warp(who, &d, &mut run, first).is_err());
    assert_eq!(run, before);
    week.resume(who, &d, &mut run, 5)?;
    reject(&mut run, first);
    assert!(run.confirm_loaded());
    assert_eq!(
        week.warp(who, &d, &mut run, first)?.position,
        [610, 260, 600]
    );
    assert_eq!(d.rooms[run.room].cell, warp.to);
    reject(&mut run, first);
    assert!(run.confirm_loaded());
    for key in run.keys().to_vec() {
        run.kill(&d, key, 5, false, false)?;
    }
    week.walk(who, &d, &mut run, warp.from)?;
    assert!(run.confirm_loaded());
    assert_eq!(run.keys(), keys);
    assert!(keys.iter().all(|k| run.defeated_actor(*k)));
    assert!(week.walk(who, &d, &mut run, warp.to).is_err());
    assert_eq!(
        week.warp(who, &d, &mut run, follow)?.position,
        [610, 260, 0]
    );
    assert_eq!(d.rooms[run.room].cell, warp.to);
    assert!(run.confirm_loaded());
    assert!(run.keys().iter().all(|k| run.defeated_actor(*k)));
    assert!(week.settle(who, &d, &mut run).is_err());
    let plain = DungeonLoader::new(&mut archive, None, None).storm(
        &guide,
        &source(100003221, 0),
        0,
        &mut ItemCatalog::default(),
    )?;
    let mut other = Week::new(who.account, who.week)?;
    let (mut normal, _) = other.enter(who, &plain, entry(), 10, 0)?;
    let before = normal.clone();
    assert!(plain.storm().unwrap().warps.is_empty());
    assert!(
        other
            .warp(
                who,
                &plain,
                &mut normal,
                WarpTrigger {
                    map: before.current_map(),
                    ..first
                }
            )
            .is_err()
    );
    assert_eq!(normal, before);
    enter_second_room(&mut normal, &plain, Some((&other, who)))?;
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_retries_keep_character_and_week_isolated() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let dungeon = loader.storm(&guide, &source(100003221, 0), 1, &mut items)?;
    let one = Participant {
        account: AccountId(7),
        character: 1,
        week: 9,
    };
    let two = Participant {
        character: 2,
        ..one
    };
    let mut week = Week::new(one.account, one.week)?;
    let (mut old, _) = week.enter(one, &dungeon, entry(), 1, 0)?;
    let (mut other, _) = week.enter(two, &dungeon, entry(), 2, 0)?;
    let mut snapshot = serde_json::to_value(&old)?;
    let original: Run = serde_json::from_value(snapshot.clone())?;
    assert_eq!(original, old);
    assert!(
        snapshot
            .as_object_mut()
            .unwrap()
            .remove("weekly_owner")
            .is_some()
    );
    let mut unbound: Run = serde_json::from_value(snapshot)?;
    assert!(week.resume(one, &dungeon, &mut unbound, 1).is_err());
    // 另一个有效周记录中可以合法出现相同战局号、入口、房间和对象键。
    for player in [
        Participant {
            account: AccountId(8),
            ..one
        },
        two,
        Participant { week: 10, ..one },
    ] {
        let mut parallel = Week::new(player.account, player.week)?;
        let (mut own, _) = parallel.enter(player, &dungeon, entry(), old.id, old.started)?;
        assert_eq!(
            (own.current_map(), own.keys()),
            (old.current_map(), old.keys())
        );
        let before = parallel.clone();
        assert!(parallel.resume(player, &dungeon, &mut old, 1).is_err());
        assert!(parallel.abandon(player, &dungeon, &old).is_err());
        assert_eq!(parallel, before);
        assert_eq!(old, original);
        parallel.resume(player, &dungeon, &mut own, 1)?;
    }
    enter_second_room(&mut old, &dungeon, Some((&week, one)))?;
    let room = (old.room, old.current_map(), old.keys().to_vec());
    old = serde_json::from_slice(&serde_json::to_vec(&old)?)?;
    assert!(week.abandon(one, &dungeon, &other).is_err());
    assert!(week.resume(two, &dungeon, &mut old, 5).is_err());
    week.resume(one, &dungeon, &mut old, 5)?;
    assert_eq!(room, (old.room, old.current_map(), old.keys().to_vec()));
    assert!(old.confirm_loaded());
    assert_eq!(old.initialized_rooms(), 2);
    week.abandon(one, &dungeon, &old)?;
    assert!(week.resume(one, &dungeon, &mut old, 6).is_err());
    let (retry, due) = week.enter(one, &dungeon, entry(), 3, 6)?;
    assert_eq!(due, 0);
    assert_eq!(retry.room, 0);
    week.abandon(one, &dungeon, &retry)?;
    let saved = week.clone();
    for id in [0, 1, 2, 3] {
        assert!(week.enter(one, &dungeon, entry(), id, 7).is_err());
        assert_eq!(week, saved);
    }
    let (mut current, due) = week.enter(one, &dungeon, entry(), 4, 7)?;
    assert_eq!(due, 0);
    let saved = week.clone();
    let mut wrong_gate = source(100003221, 0);
    wrong_gate.town = 174;
    let other_gate = loader.storm(&guide, &wrong_gate, 1, &mut items)?;
    assert!(week.resume(one, &other_gate, &mut current, 8).is_err());
    assert!(
        week.resume(Participant { week: 10, ..one }, &dungeon, &mut current, 8)
            .is_err()
    );
    assert!(week.settle(two, &dungeon, &mut current).is_err());
    current.confirm_loaded();
    current.cleared = Some(8);
    assert!(week.settle(one, &dungeon, &mut current).is_err());
    assert!(!current.settled);
    assert_eq!(week, saved);
    week.resume(two, &dungeon, &mut other, 9)?;
    assert!(!other.loaded);
    Ok(())
}

fn item(template: u32, quantity: u32, slot: u16) -> Result<Item> {
    Ok(Item {
        id: i64::from(slot),
        origin_character: 1,
        template,
        quantity,
        position: Position::bag(slot)?,
        durability: None,
        metadata: serde_json::Value::Null,
        sort_locked: false,
        trade_lock_until: None,
    })
}

fn bag() -> Result<Assets> {
    Ok(Assets {
        revision: 0,
        gold: 0,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: vec![
            item(10327283, 10, 120)?,
            item(10334795, 19, 121)?,
            item(10348584, 1, 122)?,
            item(10338768, 1, 123)?,
            item(10338766, 1, 124)?,
        ],
        cooldowns: Default::default(),
        vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(),
        account_purchase_counts: Default::default(),
        shared_materials: false,
        character: 1,
        next_item_id: 125,
    })
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_daily_checks_stones_and_passes_before_play() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut assets = bag()?;
    let d = loader.storm(&guide, &source(100003295, 0), 1, &mut items)?;
    let start = |bag: &Assets, pass, fatigue| {
        prepare_daily(&d, bag, Entry { fatigue, ..entry() }, pass, 123, 1)
    };
    assert!(start(&assets, None, Some(6)).is_err());
    assets.items[1].quantity += 1;
    assets.items[1].trade_lock_until = Some(99);
    assert!(start(&assets, None, Some(6)).is_err());
    assets.items[1].trade_lock_until = None;
    assets.items[2].position = Position::bag(64)?;
    assert!(start(&assets, Some(10348584), Some(6)).is_err());
    assets.items[2].position = Position::bag(122)?;
    for id in [10338765, 10338766, 10338768, 10348513, 10348585] {
        assets.items[2].template = id;
        assert!(start(&assets, Some(id), Some(6)).is_err());
    }
    assets.items[2].template = 10348584;
    assets.items[2].quantity = u32::MAX;
    assert!(start(&assets, Some(10348584), Some(6)).is_err());
    assets.items[2].quantity = 1;
    let before = assets.clone();
    assert!(start(&assets, None, Some(0)).is_err());
    assert!(start(&assets, Some(10348584), Some(0)).is_err());
    assert!(start(&assets, Some(10327283), Some(6)).is_err());
    assert_eq!(
        start(&assets, Some(10348584), Some(1))?.1,
        DailyCost {
            fatigue: 6,
            stones: 0,
            consumed_pass: Some((10348584, 1))
        }
    );
    assert!(start(&assets, Some(10338766), Some(0)).is_err());
    assert!(start(&assets, Some(10338768), None).is_err());
    let challenge = Challenge {
        account: AccountId(7),
        assets: &assets,
        entry: Entry {
            fatigue: Some(1),
            ..entry()
        },
        pass: None,
    };
    for difficulty in 0..=2 {
        for maze in 0..24 {
            let dungeon = loader.storm(&guide, &source(100003295, maze), difficulty, &mut items)?;
            let (mut visit, cost) = Visit::prepare(&dungeon, challenge, 123, 1)?;
            assert_eq!(
                cost,
                Cost::Daily(DailyCost {
                    fatigue: 6,
                    stones: 30,
                    consumed_pass: None
                })
            );
            replay_from(&mut visit.run, &dungeon, dungeon.rooms.last().unwrap().map)?;
            assert_eq!(visit.run.initialized_rooms(), 4);
            visit.resume(&dungeon, AccountId(7), 1, 3)?;
            assert!(visit.run.confirm_loaded());
            visit.settle(&dungeon, AccountId(7), 1)?;
            assert!(visit.run.settled_in_last_room(&dungeon));
        }
    }
    assert_eq!(assets, before);
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_daily_retry_checks_the_original_visit_and_new_cost() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let account = AccountId(7);
    let mut assets = bag()?;
    let weekly = loader.storm(&guide, &source(100003221, 0), 1, &mut items)?;
    let with_pass = Challenge {
        account,
        assets: &assets,
        entry: entry(),
        pass: Some(10348584),
    };
    assert!(Visit::prepare(&weekly, with_pass, 1, 0).is_err());
    let d = loader.choose_storm(&guide, &source(100003295, 0), 1, &mut items, maze_draw(1))?;
    let (mut visit, _) = Visit::prepare(&d, with_pass, 1, 0)?;
    assert!(
        serde_json::to_value(&visit.run)?
            .get("weekly_owner")
            .is_none()
    );
    assert!(visit.retry(&d, &d, with_pass, 2, 1).is_err());
    replay_from(&mut visit.run, &d, d.rooms.last().unwrap().map)?;
    visit = serde_json::from_slice(&serde_json::to_vec(&visit)?)?;
    let before = visit.clone();
    let other = loader.storm(&guide, &source(d.id, (d.maze + 1) % 24), 1, &mut items)?;
    assert!(visit.resume(&other, account, 1, 2).is_err());
    assert!(visit.resume(&d, AccountId(8), 1, 2).is_err());
    assert!(visit.settle(&d, account, 2).is_err());
    assert_eq!(visit, before);
    visit.resume(&d, account, 1, 2)?;
    assert!(visit.settle(&d, account, 1).is_err());
    visit.run.confirm_loaded();
    visit.settle(&d, account, 1)?;
    let done = visit.clone();
    let mut returned = done.clone();
    assert!(returned.leave(&d, account, 2).is_err());
    assert_eq!(returned, done);
    returned.leave(&d, account, 1)?;
    assert!(returned.retry(&d, &other, with_pass, 2, 3).is_err());
    assert!(returned.resume(&d, account, 1, 3).is_err());
    let short = Challenge {
        pass: None,
        ..with_pass
    };
    assert!(visit.retry(&d, &other, short, 2, 3).is_err());
    assets.items[1].quantity += 1;
    let funded = Challenge {
        account,
        assets: &assets,
        entry: entry(),
        pass: None,
    };
    for invalid in [
        Entry {
            town: 174,
            ..entry()
        },
        Entry { area: 0, ..entry() },
        Entry {
            selection: 350,
            ..entry()
        },
        Entry {
            completed: &[],
            ..entry()
        },
        Entry {
            fame: d.minimum_fame - 1,
            ..entry()
        },
        Entry {
            fatigue: Some(0),
            ..entry()
        },
    ] {
        let attempt = Challenge {
            entry: invalid,
            ..funded
        };
        assert!(visit.retry(&d, &other, attempt, 2, 3).is_err());
    }
    let wrong = loader.storm(&guide, &source(100003295, 0), 0, &mut items)?;
    assert!(visit.retry(&d, &wrong, funded, 2, 3).is_err());
    assert!(visit.retry(&other, &d, funded, 2, 3).is_err());
    assert!(visit.retry(&d, &other, funded, 1, 3).is_err());
    assert!(visit.retry(&d, &other, funded, 2, 0).is_err());
    assert_eq!(visit, done);
    let due = visit.retry(&d, &other, funded, 2, 3)?;
    assert!(matches!(
        due,
        Cost::Daily(DailyCost {
            stones: 30,
            fatigue: 6,
            consumed_pass: None
        })
    ));
    assert_eq!(
        (visit.run.id, visit.run.maze(), visit.run.difficulty),
        (2, Some(other.maze), 1)
    );
    assert_eq!(visit.run.current_map(), other.rooms[0].map);
    assert!(visit.resume(&d, account, 1, 4).is_err());
    assert_eq!(visit.run.room, 0);
    assert!(!visit.run.loaded && !visit.run.settled);
    let reopened = visit.clone();
    assert!(visit.retry(&other, &d, funded, 3, 4).is_err());
    assert_eq!(visit, reopened);
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_castle_replays_each_maze_without_assuming_a_free_entry() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let assets = bag()?;
    let account = AccountId(7);
    let low = Challenge {
        account,
        assets: &assets,
        entry: Entry {
            fame: 42820,
            ..entry()
        },
        pass: None,
    };
    let qualified = Challenge {
        entry: Entry {
            fame: 42821,
            fatigue: Some(1),
            ..entry()
        },
        ..low
    };
    let expected = Cost::Castle {
        fatigue: FatigueRule::PerRoom(1),
        check: FatigueCheck::Sufficient,
    };
    for maze in 0..3 {
        let mut request = source(400002192, maze);
        let d = loader.storm(&guide, &request, 0, &mut items)?;
        let second = loader.storm(&guide, &request, 1, &mut items)?;
        let mut priced = d.clone();
        for invalid in [
            FatigueRule::Unknown,
            FatigueRule::Exempt,
            FatigueRule::PerRoom(0),
        ] {
            priced.fatigue = invalid;
            assert!(Visit::prepare(&priced, qualified, 9, 0).is_err());
        }
        for fatigue in [None, Some(0)] {
            let attempt = Challenge {
                entry: Entry {
                    fatigue,
                    ..qualified.entry
                },
                ..qualified
            };
            assert!(Visit::prepare(&d, attempt, 9, 0).is_err());
        }
        priced.fatigue = FatigueRule::PerRoom(2);
        assert!(Visit::prepare(&priced, qualified, 9, 0).is_err());
        let funded = Challenge {
            entry: Entry {
                fatigue: Some(2),
                ..qualified.entry
            },
            ..qualified
        };
        let (mut alternate, _) = Visit::prepare(&priced, funded, 9, 0)?;
        assert_eq!(alternate.load_castle_room(&priced, account, 1, 2)?, Some(2));
        let high = Challenge {
            entry: Entry {
                fame: u32::MAX,
                ..entry()
            },
            ..low
        };
        assert!(Visit::prepare(&second, high, 9, 0).is_err());
        assert!(Visit::prepare(&d, low, 9, 0).is_err());
        let with_pass = Challenge {
            pass: Some(10338768),
            ..qualified
        };
        assert!(Visit::prepare(&d, with_pass, 9, 0).is_err());
        let (mut v, cost) = Visit::prepare(&d, qualified, 9, 0)?;
        assert_eq!(cost, expected);
        assert!(v.settle(&d, account, 1).is_err());
        request.town = 174;
        let other = loader.storm(&guide, &request, 0, &mut items)?;
        assert!(Visit::prepare(&other, qualified, 9, 0).is_err());
        let before = v.clone();
        assert!(v.resume(&other, account, 1, 1).is_err());
        assert!(v.resume(&d, account, 2, 1).is_err());
        assert_eq!(v, before);
        assert!(v.load_castle_room(&d, account, 1, 0).is_err());
        assert!(v.load_castle_room(&d, account, 2, 1).is_err());
        assert_eq!(v, before);
        replay_castle(&mut v, &d, account, 1)?;
        v = serde_json::from_slice(&serde_json::to_vec(&v)?)?;
        v.resume(&d, account, 1, 2)?;
        assert_eq!(v.run.maze(), Some(maze));
        assert_eq!(v.load_castle_room(&d, account, 1, 30)?, Some(0));
        v.settle(&d, account, 1)?;
        assert!(v.settle(&d, account, 1).is_err());
        let next = loader.storm(&guide, &source(d.id, (maze + 1) % 3), 0, &mut items)?;
        let both = Challenge {
            entry: Entry {
                town: 174,
                selection: 350,
                completed: &[13488, 21115],
                ..qualified.entry
            },
            ..qualified
        };
        let saved = v.clone();
        assert!(Visit::prepare(&other, both, 10, 3).is_ok());
        assert!(v.retry(&d, &next, both, 10, 3).is_err());
        assert!(v.retry(&d, &other, both, 10, 3).is_err());
        assert!(v.retry(&d, &next, low, 10, 3).is_err());
        assert_eq!(v, saved);
        let due = v.retry(&d, &next, qualified, 10, 3)?;
        assert_eq!(due, expected);
        assert_eq!(v.load_castle_room(&next, account, 1, 1)?, Some(1));
        assert_eq!((v.run.room, v.run.maze()), (0, Some(next.maze)));
        assert_eq!(v.run.current_map(), next.rooms[0].map);
        assert!(v.retry(&next, &d, qualified, 11, 4).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_castle_expert_requires_the_current_dungeon_threshold_on_each_challenge() -> Result<()>
{
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let account = AccountId(7);
    let assets = bag()?;
    for maze in 0..3 {
        let request = source(400002192, maze);
        let normal = loader.storm(&guide, &request, 0, &mut items)?;
        let d = loader.storm(&guide, &request, 1, &mut items)?;
        // 仅模拟维护快照，三个迷宫使用不同测试值，不依赖某周榜单。
        let threshold = 51000 + u32::from(maze);
        let challenge = |variable_fame| Challenge {
            account,
            assets: &assets,
            entry: Entry {
                fame: threshold,
                variable_fame,
                ..entry()
            },
            pass: None,
        };
        for invalid in [
            None,
            Some((normal.id, threshold)),
            Some((d.id, 0)),
            Some((d.id, threshold + 1)),
        ] {
            assert!(Visit::prepare(&d, challenge(invalid), 9, 0).is_err());
        }
        assert!(Visit::prepare(&normal, challenge(Some((normal.id, 1))), 9, 0).is_err());
        let (mut v, _) = Visit::prepare(&d, challenge(Some((d.id, threshold))), 9, 0)?;
        replay_castle(&mut v, &d, account, 30)?;
        let mut broken = v.clone();
        broken.castle.as_mut().unwrap().variable_fame = None;
        assert!(broken.resume(&d, account, 1, 2).is_err());
        broken.castle.as_mut().unwrap().variable_fame = Some((normal.id, threshold));
        assert!(broken.resume(&d, account, 1, 2).is_err());
        v = serde_json::from_slice(&serde_json::to_vec(&v)?)?;
        v.resume(&d, account, 1, 2)?;
        assert_eq!(v.load_castle_room(&d, account, 1, 0)?, Some(0));
        v.settle(&d, account, 1)?;
        let before = v.clone();
        assert!(Visit::prepare(&normal, challenge(None), 10, 3).is_ok());
        assert!(v.retry(&d, &normal, challenge(None), 10, 3).is_err());
        assert_eq!(v, before);
        for latest in [None, Some((d.id, threshold + 1))] {
            assert!(v.retry(&d, &d, challenge(latest), 10, 3).is_err());
            assert_eq!(v, before);
        }
        let updated = Some((d.id, threshold - 1));
        v.retry(&d, &d, challenge(updated), 10, 3)?;
        assert_eq!(v.castle.as_ref().unwrap().variable_fame, updated);
        assert_eq!(v.load_castle_room(&d, account, 1, 1)?, Some(1));
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_castle_detours_restore_defeated_enemies_and_clear_only_at_the_boss() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let account = AccountId(7);
    let challenge = Challenge {
        account,
        assets: &bag()?,
        entry: Entry {
            fame: 42821,
            ..entry()
        },
        pass: None,
    };
    // 对每个布局走完各支路后进首领房。折返时先重新读档，再核对已清房中的原对象。
    let paths: [&[usize]; 3] = [
        &[0, 2, 1, 4, 7, 8, 5, 2, 3, 6, 9, 8, 10, 11],
        &[0, 1, 3, 5, 6, 8, 10, 9, 7, 5, 3, 2, 4, 11],
        &[0, 1, 4, 3, 2, 5, 8, 9, 6, 3, 4, 7, 10, 9, 10, 11],
    ];
    for (maze, path) in paths.into_iter().enumerate() {
        let d = loader.storm(&guide, &source(400002192, maze as u8), 0, &mut items)?;
        let (mut visit, _) = Visit::prepare(&d, challenge, 100 + maze as u64, 0)?;
        let mut seen = std::collections::BTreeSet::new();
        for (step, &index) in path.iter().enumerate() {
            let now = step as u64 + 1;
            let room = &d.rooms[index];
            if step > 0 {
                visit.run.walk(&d, room.cell)?;
            }
            let revisit = !seen.insert(index);
            if revisit {
                visit.run.mark_checkpoint(now);
                visit = serde_json::from_slice(&serde_json::to_vec(&visit)?)?;
                visit.resume(&d, account, 1, now)?;
            }
            assert_eq!(
                visit.load_castle_room(&d, account, 1, 30)?,
                Some(u16::from(!revisit))
            );
            let run = &mut visit.run;
            assert_eq!((run.room, run.initialized_rooms()), (index, seen.len()));
            if step == 0 {
                assert!(run.walk(&d, d.rooms.last().unwrap().cell).is_err());
            }
            for (key, actor) in run.keys().to_vec().into_iter().zip(&room.monsters) {
                if !actor.nonblocking && actor.deferred_parent.is_none() {
                    assert_eq!(run.defeated_actor(key), revisit);
                    assert_eq!(run.kill(&d, key, now, true, false)?.is_none(), revisit);
                }
            }
            assert_eq!(run.cleared.is_some(), step + 1 == path.len());
        }
        assert_eq!(seen.len(), 12);
        visit.settle(&d, account, 1)?;
        assert!(visit.settle(&d, account, 1).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_castle_reconnect_keeps_the_second_room_and_cleared_entrance() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let account = AccountId(7);
    let mut request = source(400002192, 0);
    request.town = 174;
    request.selection = 350;
    let d = loader.choose_storm(&guide, &request, 0, &mut items, maze_draw(17))?;
    let eligible = Entry {
        town: 174,
        selection: 350,
        fame: 42821,
        completed: &[21115],
        ..entry()
    };
    let challenge = Challenge {
        account,
        assets: &bag()?,
        entry: eligible,
        pass: None,
    };
    let (mut visit, _) = Visit::prepare(&d, challenge, 17, 0)?;
    assert_eq!(visit.load_castle_room(&d, account, 1, 3)?, Some(1));
    clear_loaded_room(&mut visit.run, &d)?;
    let exit = d
        .rooms
        .iter()
        .find(|room| d.destination(0, room.cell).is_some())
        .unwrap();
    visit.run.walk(&d, exit.cell)?;
    visit.resume(&d, account, 1, 1)?;
    // 当天耗尽时第二房仍记录为已加载。跨日恢复余额后只预扣尚未去过的新房。
    let mut next_day = visit.clone();
    assert_eq!(next_day.load_castle_room(&d, account, 1, 0)?, Some(0));
    next_day = serde_json::from_slice(&serde_json::to_vec(&next_day)?)?;
    next_day.resume(&d, account, 1, 86_401)?;
    assert_eq!(next_day.load_castle_room(&d, account, 1, 10)?, Some(0));
    clear_loaded_room(&mut next_day.run, &d)?;
    let next = d
        .rooms
        .iter()
        .skip(1)
        .find(|r| d.destination(next_day.run.room, r.cell).is_some())
        .unwrap();
    next_day.run.walk(&d, next.cell)?;
    assert_eq!(next_day.load_castle_room(&d, account, 1, 10)?, Some(1));
    assert_eq!(visit.load_castle_room(&d, account, 1, 2)?, Some(1));
    let mut invalid = visit.clone();
    invalid.castle.as_mut().unwrap().loads = 1;
    assert!(invalid.resume(&d, account, 1, 2).is_err());
    invalid.castle.as_mut().unwrap().loads = 3;
    assert!(invalid.resume(&d, account, 1, 2).is_err());
    let mut invalid = visit.clone();
    invalid.castle.as_mut().unwrap().run_id += 1;
    assert!(invalid.resume(&d, account, 1, 2).is_err());
    let run = &visit.run;
    let original = (run.id, run.room, run.current_map(), run.keys().to_vec());
    let mut restored: Visit = serde_json::from_slice(&serde_json::to_vec(&visit)?)?;
    let mut saved = source(restored.run.dungeon_id(), restored.run.maze().unwrap());
    (saved.town, saved.area) = restored.origin();
    let route = loader.storm(&guide, &saved, restored.run.difficulty, &mut items)?;
    assert!(route == d && route.matches_selection(350));
    restored.resume(&route, account, 1, 20)?;
    assert!(restored.settle(&route, account, 1).is_err());
    assert_eq!(restored.load_castle_room(&route, account, 1, 1)?, Some(0));
    let run = &mut restored.run;
    assert_eq!(
        original,
        (run.id, run.room, run.current_map(), run.keys().to_vec())
    );
    assert_eq!(run.initialized_rooms(), 2);
    assert!(run.die()?);
    let deadline = run.revival_deadline(&route, 21);
    assert!(run.revive(&route, 32, deadline).is_err());
    assert!(run.dead);
    restored.leave(&route, account, 1)?;
    let mut closed: Visit = serde_json::from_slice(&serde_json::to_vec(&restored)?)?;
    assert!(closed.leave(&route, account, 1).is_err());
    assert!(closed.resume(&route, account, 1, 33).is_err());
    assert!(closed.settle(&route, account, 1).is_err());
    assert_eq!(closed, restored);
    Ok(())
}

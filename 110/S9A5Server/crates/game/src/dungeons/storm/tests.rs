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
        level: 110,
        fame: 30998,
        fatigue: Some(30),
        completed: &[13488],
        active: &[],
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
        let empty = week.clone();
        for invalid in [
            free,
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
        let (old, due) = week.enter(who, &dungeon, entry(), 10, 0)?;
        assert_eq!(due, 30);
        assert!(week.enter(who, &dungeon, entry(), 11, 1).is_err());
        week.abandon(who, &dungeon, &old)?;
        assert!(week.enter(who, &dungeon, entry(), 10, 1).is_err());
        let (mut run, due) = week.enter(who, &dungeon, free, 11, 1)?;
        assert_eq!((run.difficulty, due), (difficulty, 0));
        let bound = week.clone();
        assert!(week.abandon(who, &dungeon, &old).is_err());
        assert!(week.settle(who, &dungeon, &mut run).is_err());
        assert_eq!(week, bound);
        assert!(!run.settled);
        replay_from(&mut run, &dungeon, dungeon.rooms.last().unwrap().map)?;
        let (mut week, mut run): (Week, Run) =
            serde_json::from_slice(&serde_json::to_vec(&(week, run))?)?;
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
        assert_eq!(week.members[&1].claims, 1);
        let claimed = week.clone();
        assert!(week.settle(who, &dungeon, &mut run).is_err());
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
    assert!(week.abandon(one, &dungeon, &other).is_err());
    assert!(week.resume(two, &dungeon, &mut old, 1).is_err());
    week.abandon(one, &dungeon, &old)?;
    let (retry, due) = week.enter(one, &dungeon, entry(), 3, 1)?;
    assert_eq!(due, 0);
    week.abandon(one, &dungeon, &retry)?;
    let saved = week.clone();
    for id in [0, 1, 2, 3] {
        assert!(week.enter(one, &dungeon, entry(), id, 2).is_err());
        assert_eq!(week, saved);
    }
    let (mut current, due) = week.enter(one, &dungeon, entry(), 4, 2)?;
    assert_eq!(due, 0);
    let saved = week.clone();
    let mut wrong_gate = source(100003221, 0);
    wrong_gate.town = 174;
    let other_gate = loader.storm(&guide, &wrong_gate, 1, &mut items)?;
    assert!(week.resume(one, &other_gate, &mut current, 3).is_err());
    assert!(
        week.resume(Participant { week: 10, ..one }, &dungeon, &mut current, 3)
            .is_err()
    );
    assert!(week.settle(two, &dungeon, &mut current).is_err());
    current.confirm_loaded();
    current.cleared = Some(3);
    assert!(week.settle(one, &dungeon, &mut current).is_err());
    assert!(!current.settled);
    assert_eq!(week, saved);
    week.resume(two, &dungeon, &mut other, 4)?;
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

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_daily_checks_stones_and_passes_before_play() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut assets = Assets {
        revision: 0,
        gold: 0,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: vec![
            item(10327283, 10, 120)?,
            item(10334795, 19, 121)?,
            item(10338765, 1, 122)?,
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
    };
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
    assert!(start(&assets, Some(10338765), Some(6)).is_err());
    assets.items[2].position = Position::bag(122)?;
    let before = assets.clone();
    assert!(start(&assets, None, Some(0)).is_err());
    assert!(start(&assets, Some(10338765), Some(0)).is_err());
    assert!(start(&assets, Some(10327283), Some(6)).is_err());
    assert_eq!(
        start(&assets, Some(10338765), Some(1))?.1,
        DailyCost {
            fatigue: 6,
            stones: 0,
            consumed_pass: Some((10338765, 1))
        }
    );
    assert_eq!(
        start(&assets, Some(10338766), Some(0))?.1,
        DailyCost {
            fatigue: 0,
            stones: 0,
            consumed_pass: Some((10338766, 1))
        }
    );
    assert_eq!(
        start(&assets, Some(10338768), None)?.1,
        DailyCost {
            fatigue: 0,
            stones: 0,
            consumed_pass: None
        }
    );
    for difficulty in 0..=2 {
        for maze in 0..24 {
            let dungeon = loader.storm(&guide, &source(100003295, maze), difficulty, &mut items)?;
            let (mut run, cost) = prepare_daily(
                &dungeon,
                &assets,
                Entry {
                    fatigue: Some(1),
                    ..entry()
                },
                None,
                123,
                1,
            )?;
            assert_eq!(
                cost,
                DailyCost {
                    fatigue: 6,
                    stones: 30,
                    consumed_pass: None
                }
            );
            replay_from(&mut run, &dungeon, dungeon.rooms.last().unwrap().map)?;
            run.resume(&dungeon, 3)?;
            assert!(run.confirm_loaded());
            run.settle(&dungeon)?;
            assert!(run.settled_in_last_room(&dungeon));
        }
    }
    assert_eq!(assets, before);
    Ok(())
}

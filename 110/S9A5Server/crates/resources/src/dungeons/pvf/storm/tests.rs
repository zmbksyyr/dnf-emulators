use super::*;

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

#[test]
fn storm_weekly_limits_preserve_inline_counts_and_reject_duplicates() -> Result<()> {
    let rows = "[dungeon index] 123 // [dungeon index] 456\n[max charac count]\n7\n/* ignored */ [max reward count] 2";
    assert_eq!(Guide::weekly_limits(rows)?, (123, 7, 2));
    assert_eq!(Guide::weekly_limits(&format!("{rows}\0"))?, (123, 7, 2));
    assert!(Guide::weekly_limits(&rows.replace("123", "1\u{0}23")).is_err());
    assert!(Guide::weekly_limits(&format!("{rows}\n[max reward count] 1")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("count] 2", "count] 0")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("count] 2", "count] 2 3")).is_err());
    assert!(Guide::weekly_limits(&rows.replace("*/", "")).is_err());
    Ok(())
}

#[test]
fn storm_rejects_disabled_and_ambiguous_difficulty_mappings() -> Result<()> {
    let numbers = |values: &[i32]| {
        values
            .iter()
            .map(|&value| Token {
                kind: 0,
                value,
                text: None,
            })
            .collect::<Vec<_>>()
    };
    let levels = numbers(&[1, 1, 0]);
    let mapping = numbers(&[10, 20, 0]);
    let table = [
        ("[difficulty level]", levels.as_slice()),
        ("[difficulty another dungeon]", mapping.as_slice()),
    ];
    assert_eq!(destination(&table, 10, 1)?, 20);
    assert!(destination(&table, 20, 1).is_err());
    assert!(destination(&table, 10, 2).is_err());
    assert!(destination(&table, 10, 3).is_err());
    for invalid in [&[10, 10, 0][..], &[10, 20, 30], &[10, 20]] {
        let row = numbers(invalid);
        assert!(destination(&[table[0], ("[difficulty another dungeon]", &row)], 10, 0).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要原始资源"]
fn v50_storm_routes_use_native_entrances_difficulty_and_tickets() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let guide = Guide::load(&mut archive)?;
    assert_eq!(
        (guide.weekly, guide.characters, guide.rewards),
        (100003221, 10, 1)
    );
    assert_eq!(guide.tickets.stones, BTreeSet::from([10327283, 10334795]));
    assert_eq!(guide.tickets.passes.len(), 23);
    let stackables = archive.shared_list("list/stackable.lst")?;
    for &id in guide
        .tickets
        .stones
        .iter()
        .chain(guide.tickets.passes.keys())
    {
        let tokens = archive.read_tokens(&resource_path("stackable", &stackables[&(id as i32)]))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        assert!(
            matches!(values(&fields, "[stackable type]")?, [name,sub] if word(name) == Some("[material]") && sub.kind == 0 && sub.value == 0),
            "风暴入场物品 {id}"
        );
    }
    assert_eq!(
        guide.tickets.passes[&10338768],
        Pass {
            quantity: 1,
            consumable: false,
            free_fatigue: true
        }
    );
    assert_eq!(
        guide.tickets.passes[&10338765],
        Pass {
            quantity: 1,
            consumable: true,
            free_fatigue: false
        }
    );
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for id in [100003294, 400002192, 400002193] {
        assert!(loader.configured(&source(id, 0), &mut items).is_err());
    }
    for (root, difficulty, id, mazes, rooms, fame) in [
        (100003221, 0, 100003221, 1, 9, Some(11914)),
        (100003221, 1, 100003220, 1, 9, Some(25407)),
        (100003221, 2, 100003294, 1, 9, Some(30998)),
        (100003295, 0, 100003295, 24, 4, Some(0)),
        (100003295, 1, 100003296, 24, 4, Some(25407)),
        (100003295, 2, 100003297, 24, 4, Some(30998)),
        (400002192, 0, 400002192, 3, 12, Some(42821)),
        (400002192, 1, 400002193, 3, 12, None),
    ] {
        for maze in 0..mazes {
            let d = loader
                .storm(&guide, &source(root, maze), difficulty, &mut items)
                .with_context(|| format!("风暴 {id}/{maze}"))?;
            assert_eq!(
                (d.id, d.maze, d.rooms.len(), d.minimum_level),
                (id, maze, rooms, 110)
            );
            let r = d.storm().unwrap();
            assert_eq!(
                (r.root, r.minimum_fame, d.designated_difficulty()),
                (root, fame, Some(difficulty))
            );
            assert!(d.allows_difficulty(difficulty));
            assert!(!d.allows_difficulty(difficulty + 1));
            assert!(!d.allows_entry_with_fame(110, &[], &[], u32::MAX));
            assert!(!d.allows_entry_with_fame(109, &[13488], &[], u32::MAX));
            assert_eq!(
                d.allows_entry_with_fame(110, &[13488], &[], fame.unwrap_or(u32::MAX)),
                fame.is_some()
            );
            if let Some(n @ 1..) = fame {
                assert!(!d.allows_entry_with_fame(110, &[13488], &[], n - 1));
            }
            if id == 100003294 {
                let i = d.rooms.iter().position(|r| r.cell == [6, 0]).unwrap();
                assert!(d.rooms[i].warps.contains(&[6, 1]) && d.destination(i, [6, 1]).is_some());
            }
            if let Mode::Daily { cost, .. } = &r.mode {
                assert_eq!(
                    (*cost, d.fatigue),
                    (
                        30,
                        FatigueRule::Start {
                            minimum: Some(1),
                            cost: 6
                        }
                    )
                );
            }
        }
    }
    let mut second_gate = source(100003220, 0);
    second_gate.town = 174;
    let d = loader.storm(&guide, &second_gate, 1, &mut items)?;
    assert!(d.allows_entry_with_fame(110, &[21115], &[], 25407));
    assert!(!d.allows_entry_with_fame(110, &[13488], &[], 25407));
    for (id, difficulty, maze) in [
        (100003220, 0, 0),
        (100003297, 1, 0),
        (100003221, 3, 0),
        (100003295, 1, 24),
        (400002193, 0, 0),
        (3, 0, 0),
    ] {
        assert!(
            loader
                .storm(&guide, &source(id, maze), difficulty, &mut items)
                .is_err()
        );
    }
    Ok(())
}

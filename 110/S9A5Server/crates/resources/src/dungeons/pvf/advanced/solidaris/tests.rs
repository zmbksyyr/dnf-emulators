use super::*;

#[test]
#[ignore = "需要本版原始资源"]
fn v50_solidaris_native_layout_keeps_nine_stages_and_original_targets() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (difficulty, sizes) in [
        (0, [1, 3, 1, 3, 1, 3, 1, 3, 1]),
        (1, [1, 3, 1, 2, 1, 3, 1, 2, 1]),
        (2, [1, 2, 1, 2, 1, 2, 1, 2, 1]),
    ] {
        let route = loader.solidaris(difficulty)?;
        assert_eq!(
            (route.entrance.dungeon, route.entrance.difficulty),
            (100003318, difficulty)
        );
        assert_eq!(
            (
                route.entrance.waiting.town,
                route.entrance.waiting.area,
                route.entrance.gate()
            ),
            (168, 7, 354)
        );
        assert_eq!(route.ships.len(), 27);
        assert_eq!(route.start, [0, 0]);
        assert_eq!(route.boss, [0, 3]);
        assert_eq!(route.boss_target, 109015804);
        assert_eq!(route.linked_clear_cell, [0, 2]);
        assert_eq!(route.ships[&route.boss].map, 100009748);
        assert_eq!(route.ships[&route.boss].monsters, [109015804]);
        assert_eq!(route.ships[&route.linked_clear_cell].map, 100008820);
        assert!(route.ships[&route.linked_clear_cell].monsters.is_empty());
        assert_eq!(route.ships[&route.start].map, 100009727);
        for x in 1..=5 {
            let start = [100009728, 100009732, 100009736, 100009740, 100009764][usize::from(x - 1)];
            for y in 0..4 {
                let ship = &route.ships[&[x, y]];
                assert_eq!(
                    (ship.map, ship.ship_type, ship.kind),
                    (start + u32::from(y), y + 1, ShipKind::Normal)
                );
                assert_eq!(ship.monsters.len(), ship.creation_triggers.len());
            }
        }
        for (y, ship_type) in [2, 2, 3, 4].into_iter().enumerate() {
            let ship = &route.ships[&[6, y as u8]];
            assert_eq!(
                (ship.map, ship.ship_type, ship.kind),
                (100009744 + y as u32, ship_type, ShipKind::Named)
            );
            assert_eq!(ship.monsters.len(), ship.creation_triggers.len());
        }
        assert!(
            route
                .stages
                .iter()
                .map(|stage| stage.candidate)
                .eq([200, 1, 101, 2, 101, 3, 101, 5, 201])
        );
        assert!(
            route
                .stages
                .iter()
                .map(|stage| stage.flag)
                .eq(['_', 'y', '_', 'y', '_', 'y', '_', '_', '_'])
        );
        assert!(route.stages.iter().map(|stage| stage.minimum).eq(sizes));
        assert!(route.stages.iter().map(|stage| stage.maximum).eq(sizes));
        assert!(
            route
                .stages
                .iter()
                .flat_map(|stage| &stage.cells)
                .all(|cell| cell[0] != 4 && *cell != route.linked_clear_cell)
        );
        let plan = route
            .stages
            .iter()
            .map(|stage| stage.cells[..stage.minimum].to_vec())
            .collect::<Vec<_>>();
        route.validate_candidates(&plan)?;
        // 第101组重复的实际采样规则未证，候选校验不擅自规定跨阶段无放回。
        assert_eq!(plan[2], plan[4]);
        let mut invalid = plan.clone();
        invalid.swap(1, 3);
        assert!(route.validate_candidates(&invalid).is_err());
        let mut invalid = plan.clone();
        invalid[1].pop();
        assert!(route.validate_candidates(&invalid).is_err());
        let mut invalid = plan.clone();
        invalid[1][0] = [4, 0];
        assert!(route.validate_candidates(&invalid).is_err());
        let mut invalid = plan.clone();
        invalid[1][1] = invalid[1][0];
        assert!(route.validate_candidates(&invalid).is_err());
        let mut invalid = plan.clone();
        invalid[8][0] = route.linked_clear_cell;
        assert!(route.validate_candidates(&invalid).is_err());
        assert!(route.validate_candidates(&plan[..8]).is_err());
        assert_eq!(
            route.timing,
            Timing {
                fatigue: 30,
                clear_limit: 1800,
                map_limit: 1000,
                start: 3,
                reward: 5,
                retry: [5, 10],
                disconnected: 300,
                revival_coins: 4
            }
        );
        let buffs = &route.buffs;
        assert_eq!((buffs.object, buffs.yujin), (109111617, 109015806));
        assert_eq!(
            (
                buffs.default_levelup,
                buffs.yujin_levelup,
                buffs.start_random_levelup,
                buffs.maximum_level
            ),
            (1, 3, 1, 3)
        );
        assert_eq!(buffs.jump, [100, 1000, 300]);
        assert_eq!(buffs.levels.len(), 12);
        for buff in &buffs.levels {
            let i = usize::from((buff.ship_type - 1) * 3 + buff.level - 1);
            let cooltimes = [
                90000, 90000, 90000, 40000, 40000, 40000, 60000, 60000, 60000, 60000, 60000, 90000,
            ];
            let server = [
                45000, 45000, 45000, 20000, 20000, 20000, 30000, 30000, 45000, 45000, 45000, 45000,
            ];
            assert_eq!(
                (buff.state_index, buff.cooltime, buff.server_cooltime),
                (i as u32, cooltimes[i], server[i])
            );
        }
    }
    for invalid in [3, 4, u8::MAX] {
        assert!(loader.solidaris(invalid).is_err());
    }
    Ok(())
}

#[test]
fn solidaris_layout_blocks_reject_mismatched_or_repeated_candidates() -> Result<()> {
    let mut sample = String::new();
    for ship_type in 1..=4 {
        sample.push_str(&format!(
            "[ship config]\n[type] {ship_type}\n[grid] 0 {ship_type} `_`\n[/grid]\n[/ship config]\n"
        ));
    }
    sample.push_str("[candidate grid]\n[id] 1\n[grid] 0 1 0 2\n[/grid]\n[/candidate grid]\n");
    for diff in 0..3 {
        sample.push_str(&format!(
            "[layout gen]\n[diff] {diff}\n[layout] 1 _ 2 2\n[/layout]\n[/layout gen]\n"
        ));
    }
    let (ships, stages) = layout(&text_fields(&sample)?, 0)?;
    assert_eq!(ships.len(), 4);
    assert_eq!(stages[0].cells, [[0, 1], [0, 2]]);
    for invalid in [
        sample.replace("[grid] 0 1 0 2", "[grid] 0 1 0 1"),
        sample.replace("[grid] 0 1 0 2", "[grid] 0 1 8 2"),
        sample.replace("[layout] 1 _ 2 2", "[layout] 1 _ 2 3"),
        sample.replace("[layout] 1 _ 2 2", "[layout] 1 x 2 2"),
        sample.replace("[diff] 2", "[diff] 1"),
    ] {
        assert!(layout(&text_fields(&invalid)?, 0).is_err());
    }
    assert!(
        blocks(
            &text_fields("[candidate grid]\n[id] 1")?,
            "[candidate grid]",
            "[/candidate grid]"
        )
        .is_err()
    );
    assert!(
        blocks(
            &text_fields("[candidate grid]\n[candidate grid]\n[/candidate grid]")?,
            "[candidate grid]",
            "[/candidate grid]"
        )
        .is_err()
    );
    Ok(())
}

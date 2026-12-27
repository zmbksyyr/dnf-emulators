#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_dark_thunderland_plans_original_object_food() {
    use resources::{
        dungeons::{PvfDungeon, SoloDungeon},
        items::{BagPage, ItemCatalog},
        pvf::Archive,
    };

    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path).unwrap();
    let mut items = ItemCatalog::parse(b"[]").unwrap();
    items.merge_from_pvf(&mut archive).unwrap();
    for id in [1000, 1004] {
        let food = items.get(id).unwrap();
        assert_eq!((food.client_material, food.max_stack), (Some(id), 1000));
        assert!(matches!(food.bag_page, Some(BagPage::Consumables)));
    }
    let dungeon = SoloDungeon::from_pvf(
        &mut archive,
        &PvfDungeon {
            id: 1000,
            town: 38,
            area: 2,
            selection: 0,
            maze: 1,
            drops: Default::default(),
            clear_experience: None,
        },
        &mut items,
        None,
        None,
    )
    .unwrap();
    assert!(dungeon.allows_entry(12, &[], &[3151]));
    assert!(!dungeon.allows_entry(12, &[3151], &[]));
    for (map, attempts) in [(76181, 3), (76182, 0), (76183, 2), (76185, 0), (76186, 0)] {
        let room = dungeon.rooms.iter().find(|room| room.map == map).unwrap();
        assert_eq!(
            room.object_rewards
                .iter()
                .map(|plan| u32::from(plan.attempts))
                .sum::<u32>(),
            attempts
        );
    }
    let plans = &dungeon.rooms[0].object_rewards;
    assert_eq!(
        plans
            .iter()
            .map(|plan| plan.association)
            .collect::<Vec<_>>(),
        [0, 1, 2]
    );
    assert_eq!(plans[0].pool, [(1000, 769), (1004, 1500)]);
    for (roll, template) in [
        (0, Some(1000)),
        (768, Some(1000)),
        (769, Some(1004)),
        (2268, Some(1004)),
        (2269, None),
        (9999, None),
    ] {
        assert_eq!(plans[0].select(roll), template);
    }
    let terminal = dungeon.rooms.last().unwrap();
    assert_eq!(terminal.map, 76186);
    assert_eq!(terminal.boss_retirements, [1, 2, 3, 5, 6, 7]);

    let mut run = (1..64)
        .map(|id| game::dungeons::Run::new(id, 1, &dungeon))
        .find(|run| run.object_drops().count() > 1)
        .unwrap();
    let first = run.object_drops().next().unwrap().1.key;
    run.loaded = true;
    run.pickup(first).unwrap();
    run.collected(first);
    let remaining: Vec<_> = run.object_drops().map(|(_, drop)| drop.key).collect();
    run = serde_json::from_str(&serde_json::to_string(&run).unwrap()).unwrap();
    run.resume(&dungeon, 2).unwrap();
    assert_eq!(
        run.object_drops()
            .map(|(_, drop)| drop.key)
            .collect::<Vec<_>>(),
        remaining
    );
    run.loaded = true;
    assert!(run.pickup(first).is_err());

    let followup = SoloDungeon::from_pvf(
        &mut archive,
        &PvfDungeon {
            id: 1000,
            town: 38,
            area: 2,
            selection: 0,
            maze: 2,
            drops: Default::default(),
            clear_experience: None,
        },
        &mut items,
        None,
        None,
    )
    .unwrap_or_else(|error| panic!("读取任务 3154 的原始资源: {error:#}"));
    assert!(followup.allows_entry(14, &[3151], &[3154]));
    assert!(!followup.allows_entry(14, &[], &[3151]));
    assert_eq!(followup.rooms[0].map, 76191);
    assert_eq!(followup.rooms[0].enemies().count(), 3);
    assert!(followup.rooms[0].object_rewards.is_empty());
    let mut room = 0;
    for (cell, map, associations) in [
        ([0, 1], 76192, &[(0, 1), (1, 1), (2, 1)][..]),
        ([1, 1], 76193, &[(0, 1), (1, 1), (2, 1), (3, 1), (4, 1)]),
        ([1, 0], 76194, &[]),
        ([2, 0], 76196, &[]),
    ] {
        room = followup.destination(room, cell).unwrap();
        let target = &followup.rooms[room];
        assert_eq!(target.map, map);
        assert_eq!(
            target
                .object_rewards
                .iter()
                .map(|row| (row.association, row.attempts))
                .collect::<Vec<_>>(),
            associations
        );
    }
    let terminal = &followup.rooms[room];
    assert!(terminal.boss_retirements.is_empty());
    assert_eq!(
        terminal
            .enemies()
            .map(|actor| actor.template)
            .collect::<Vec<_>>(),
        [109015885]
    );
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_granflores_story_matches_original_boss_retirements() {
    use resources::{
        dungeons::{PvfDungeon, SoloDungeon},
        items::ItemCatalog,
        pvf::Archive,
    };

    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path).unwrap();
    let mut items = ItemCatalog::parse(b"[]").unwrap();
    for (id, maze, quest, first, last, boss, retired) in [
        (5, 0, 3146, 76131, 76136, 109014850, 8),
        (6, 1, 3147, 76141, 76146, 107000905, 9),
        (9, 1, 3148, 76151, 76156, 107000930, 0),
        (7, 1, 3149, 76161, 76166, 109014852, 0),
        (8, 1, 3150, 76171, 76176, 109014853, 0),
    ] {
        let dungeon = SoloDungeon::from_pvf(
            &mut archive,
            &PvfDungeon {
                id,
                town: 38,
                area: 2,
                selection: 0,
                maze,
                drops: Default::default(),
                clear_experience: None,
            },
            &mut items,
            None,
            None,
        )
        .unwrap_or_else(|error| panic!("读取任务 {quest} 开头资源: {error:#}"));
        assert!(!dungeon.allows_entry(110, &[quest], &[]));
        assert!(dungeon.allows_entry(110, &[], &[quest]));
        assert_eq!(dungeon.rooms[0].map, first);
        let terminal = dungeon.rooms.last().unwrap();
        assert_eq!(terminal.map, last);
        assert_eq!(terminal.boss_retirements.len(), retired);
        assert_eq!(
            terminal
                .enemies()
                .find(|actor| actor.boss)
                .unwrap()
                .template,
            boss
        );
        assert!(
            terminal.monsters.iter().any(|actor| {
                actor.template == 75099 && actor.nonblocking && actor.cinematic_retirement
            }),
            "任务 {quest} 的展示演员应由原过场撤场"
        );
        if id == 5 {
            let midway = dungeon.rooms.iter().find(|room| room.map == 76135).unwrap();
            assert_eq!(midway.enemies().count(), 5);
            assert!(
                midway
                    .monsters
                    .iter()
                    .any(|actor| actor.template == 109015589 && actor.nonblocking)
            );
        } else if id == 9 {
            assert_eq!(terminal.cell, [2, 1]);
            assert_eq!(dungeon.destination(dungeon.rooms.len() - 1, [3, 1]), None);
        } else if id == 8 {
            assert_eq!(dungeon.minimum_level, 11);
            let midway = dungeon.rooms.iter().find(|room| room.map == 76174).unwrap();
            assert_eq!(midway.enemies().count(), 9);
            assert_eq!(terminal.enemies().count(), 1);
        }
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn v50_mirkwood_ordinary_preserves_deferred_bucket_monsters() {
    use resources::{
        dungeons::{MonsterExperience, PvfDungeon, SoloDungeon},
        items::ItemCatalog,
        pvf::Archive,
    };

    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path).unwrap();
    let mut items = ItemCatalog::parse(b"[]").unwrap();
    let experience = MonsterExperience::load(&mut archive).unwrap().unwrap();
    let dungeon = SoloDungeon::from_pvf(
        &mut archive,
        &PvfDungeon {
            id: 3,
            town: 38,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        },
        &mut items,
        None,
        Some(&experience),
    )
    .unwrap();
    assert!(dungeon.allows_entry(1, &[], &[]));
    assert_eq!(dungeon.rooms[0].map, 58548);
    assert_eq!(dungeon.rooms.last().unwrap().map, 58553);
    for (map, expected) in [
        (58550, [(0, 0, 1, 5, 123), (0, 1, 5, 5, 123)]),
        (58553, [(1, 0, 4, 5, 123), (2, 0, 3, 5, 123)]),
    ] {
        let room = dungeon.rooms.iter().find(|room| room.map == map).unwrap();
        let deferred: Vec<_> = room
            .monsters
            .iter()
            .filter_map(|actor| {
                actor.deferred_parent.map(|parent| {
                    (
                        parent,
                        actor.ordinal,
                        actor.template,
                        actor.level,
                        actor.experience,
                    )
                })
            })
            .collect();
        assert_eq!(deferred, expected);
    }
    let boss = dungeon
        .rooms
        .last()
        .unwrap()
        .enemies()
        .find(|actor| actor.boss)
        .unwrap();
    assert_eq!((boss.level, boss.experience), (3, 93));
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
fn pvf_story_rooms_keep_display_objects_out_of_combat() {
    use resources::{
        dungeons::{PvfDungeon, SoloDungeon},
        items::ItemCatalog,
        pvf::Archive,
    };
    let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&source).unwrap();
    let mut items = ItemCatalog::parse(b"[]").unwrap();
    for (id, quest, map, count) in [
        (100002925, 13480, 100005881, 5),
        (100002926, 13481, 100005889, 5),
        (100002928, 13483, 100005905, 4),
        (100002930, 13485, 100005921, 8),
        (100002932, 13487, 100005937, 7),
    ] {
        let dungeon = SoloDungeon::from_pvf(
            &mut archive,
            &PvfDungeon {
                id,
                town: 140,
                area: 1,
                selection: 327,
                maze: 0,
                drops: Default::default(),
                clear_experience: None,
            },
            &mut items,
            None,
            None,
        )
        .unwrap();
        assert!(dungeon.allows_entry(109, &[13436], &[quest]));
        assert!(!dungeon.allows_entry(108, &[13436], &[quest]));
        assert!(!dungeon.allows_entry(110, &[], &[quest]));
        assert!(!dungeon.allows_entry(110, &[13436, quest], &[]));
        assert_eq!(dungeon.rooms.len(), count);
        assert_eq!(dungeon.rooms.last().unwrap().map, map);
        assert_eq!(
            dungeon
                .rooms
                .last()
                .unwrap()
                .enemies()
                .filter(|actor| actor.boss)
                .count(),
            1
        );
        if quest >= 13483 {
            assert!(
                dungeon
                    .rooms
                    .iter()
                    .any(|room| room.monsters.iter().any(|actor| actor.nonblocking))
            );
        }
        if quest == 13483 {
            let room = dungeon
                .rooms
                .iter()
                .find(|room| room.map == 100005903)
                .unwrap();
            assert_eq!((room.monsters.len(), room.enemies().count()), (33, 8));
        }
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_ordinary_champion_belongs_to_the_room_until_defeated() -> anyhow::Result<()> {
    use resources::{
        dungeons::{MonsterExperience, PvfDungeon, SoloDungeon},
        items::ItemCatalog,
        pvf::Archive,
    };
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut items = ItemCatalog::parse(b"[]")?;
    let experience = MonsterExperience::load(&mut archive)?.unwrap();
    let dungeon = SoloDungeon::from_pvf(
        &mut archive,
        &PvfDungeon {
            id: 9,
            town: 38,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        },
        &mut items,
        None,
        Some(&experience),
    )?;
    assert!(dungeon.story_quest().is_none());
    assert!(!dungeon.allows_entry(7, &[], &[]));
    assert!(dungeon.allows_entry(8, &[], &[]));
    let mut run = game::dungeons::Run::new(81, 1, &dungeon);
    assert!(run.confirm_loaded());
    for key in run.keys().to_vec() {
        run.kill(&dungeon, key, 2, true, false)?;
    }
    let room = dungeon.rooms.iter().find(|r| r.map == 58570).unwrap();
    run.walk(&dungeon, room.cell)?;
    assert!(run.confirm_loaded());
    let packet = wire::solo::map_packet(&run, &dungeon, &items)?;
    assert_eq!(packet.body[36], 15);
    let rows = &packet.body[37..37 + 15 * 22];
    let champion = &rows[2 * 22..3 * 22];
    let key = run.keys()[2];
    assert_eq!(wire::u16at(champion, 6)?, key);
    assert_eq!(wire::u32at(champion, 8)?, 3);
    assert_eq!(champion[13], 1);
    assert_eq!(rows[13], 0);
    assert_eq!(rows[8 * 22 + 15..8 * 22 + 17], [1, 0]);

    let defeat = run.kill(&dungeon, key, 3, true, false)?.unwrap();
    assert!(!defeat.boss && !defeat.cleared);
    assert!(defeat.experience > 0);
    assert_eq!(defeat.experience, room.monsters[2].experience);
    run = serde_json::from_slice(&serde_json::to_vec(&run)?)?;
    run.resume(&dungeon, 4)?;
    run.confirm_loaded();
    assert!(run.defeated_actor(key));
    assert!(run.kill(&dungeon, key, 5, true, false)?.is_none());
    Ok(())
}

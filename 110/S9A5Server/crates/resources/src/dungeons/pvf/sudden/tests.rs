use super::*;

#[test]
fn sudden_declaration_requires_a_single_supported_source() {
    let tag = |name: &str| Token {
        kind: 3,
        value: 0,
        text: Some(name.into()),
    };
    let n = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let mut tokens = vec![
        tag("[dummy map index]"),
        n(22),
        tag("[appear dungeon index]"),
        n(7),
        n(1000),
        n(0),
        tag("[fixed object by dungeon index]"),
        n(7),
        n(4),
        n(2),
    ];
    assert_eq!(declaration(&tokens, 7).unwrap(), (22, [4, 2]));
    assert!(declaration(&tokens, 8).is_err());
    for (idx, value) in [(1, 0), (3, 8), (4, -1), (5, 1), (7, 8), (8, 256), (9, -1)] {
        let mut invalid = tokens.clone();
        invalid[idx] = n(value);
        assert!(declaration(&invalid, 7).is_err());
    }
    tokens.extend([n(7), n(2), n(4)]);
    assert!(declaration(&tokens, 7).is_err());
    tokens.pop();
    assert!(declaration(&tokens, 7).is_err());
}

fn route(id: u32, town: u32, area: u32) -> PvfDungeon {
    PvfDungeon {
        id,
        town,
        area,
        selection: 0,
        maze: 0,
        drops: Default::default(),
        clear_experience: None,
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_solo_sudden_mission() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut items = ItemCatalog::default();
    let experience = MonsterExperience::load(&mut archive)?;
    let mut loader = DungeonLoader::new(&mut archive, None, experience.as_ref());
    for (id, town, area, gate, quests, first, last, count) in [
        (
            100002950,
            143,
            0,
            324,
            [12885, 12911],
            100006084,
            100006098,
            15,
        ),
        (
            100002676,
            140,
            1,
            327,
            [13436, 13488],
            100004144,
            100004152,
            9,
        ),
        (
            400001565,
            140,
            1,
            327,
            [13436, 13488],
            400004459,
            400004464,
            11,
        ),
        (
            100002962,
            137,
            1,
            329,
            [13116, 13170],
            100006134,
            100006145,
            12,
        ),
        (
            100002705,
            137,
            1,
            329,
            [13116, 13170],
            100004214,
            100004225,
            12,
        ),
        (
            100002964,
            22,
            2,
            326,
            [3779, 12989],
            100006168,
            100006160,
            9,
        ),
        (
            100002965,
            22,
            2,
            326,
            [3779, 12989],
            100006171,
            100006181,
            11,
        ),
    ] {
        let dungeon = loader
            .configured(&route(id, town, area), &mut items)
            .with_context(|| format!("副本 {id}"))?;
        assert!(dungeon.matches_selection(gate));
        assert_eq!(dungeon.story_quest(), None);
        assert_eq!(
            (
                dungeon.minimum_level,
                dungeon.minimum_fame,
                dungeon.maximum_difficulty()
            ),
            (110, 4176, 0)
        );
        assert!(!dungeon.allows_entry(110, &quests, &[]));
        assert!(!dungeon.allows_entry_with_fame(109, &quests, &[], 4176));
        assert!(!dungeon.allows_entry_with_fame(110, &quests[..1], &[], 4176));
        assert!(!dungeon.allows_entry_with_fame(110, &quests, &[], 4175));
        assert!(dungeon.allows_entry_with_fame(110, &quests, &[], 4176));
        assert_eq!(
            (
                dungeon.rooms.len(),
                dungeon.rooms[0].map,
                dungeon.rooms.last().unwrap().map
            ),
            (count, first, last)
        );
        assert!(
            dungeon
                .rooms
                .iter()
                .all(|room| !(400004859..=400004865).contains(&room.map))
        );
        check_connections(&dungeon)?;
    }
    // 占位图剔除后仍须复核其它地图的原生归属、可达性和传送。
    for (mut source, maze, reason) in [
        (route(100002952, 143, 0), 0, "地图归属"),
        (route(400001565, 140, 1), 1, "不可达地图"),
        (route(100002705, 137, 1), 2, "需要传送"),
    ] {
        source.maze = maze;
        let error = loader
            .configured(&source, &mut items)
            .err()
            .context("误放行未支持的布局")?;
        assert!(format!("{error:#}").contains(reason), "{error:#}");
    }
    Ok(())
}

#[test]
fn sudden_dummy_ignores_only_doors_facing_outside_the_grid() {
    let mut grid = [0; 9];
    for (cell, outward, inward) in [
        ([2, 1], 1, 4), ([0, 1], 4, 1), ([1, 0], 2, 8), ([1, 2], 8, 2),
        ([2, 0], 3, 8), ([0, 2], 12, 2), ([1, 1], 0, 1),
    ] {
        let index = usize::from(cell[1]) * 3 + usize::from(cell[0]);
        grid[index] = outward;
        assert!(isolated(cell, 3, &grid));
        grid[index] |= inward;
        assert!(!isolated(cell, 3, &grid));
    }
}

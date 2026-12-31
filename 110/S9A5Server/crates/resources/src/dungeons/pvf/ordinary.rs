use super::*;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_crack_and_end_exclusive_entries_reject_ordinary_configuration() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut items = ItemCatalog::default();
    // 使用实际归档装配已核实的物品目录，拒绝原因必须来自专用入口。
    items.prepare_reward_items(&mut archive, BTreeSet::from([10312874, 490023038]), &mut None, false)?;
    for id in [10312874, 490023038] {
        assert_eq!(items.get(id)?.client_material, Some(id));
    }
    let dungeons = archive.shared_list("list/dungeon.lst")?;
    for (id, count) in [(100002511, 4), (100002512, 8)] {
        let raw = archive.read_tokens(&resource_path("dungeon", &dungeons[&id]))?;
        let fields: Vec<_> = sections(&raw).collect();
        let mut parts = fields.split(|(tag, _)| *tag == "[maze info]");
        let header = parts.next().unwrap();
        let mazes: Vec<_> = parts.collect();
        assert_eq!(mazes.len(), count);
        for maze in mazes {
            assert!(field(maze, "[quest connection]").is_empty());
            assert!(header.iter().chain(maze).any(|(tag, row)| {
                *tag == "[dungeon type]" && matches!(*row, [token] if word(token) == Some("guidance of wisdom"))
            }));
        }
    }
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let source = |id, maze, town, area| PvfDungeon {
        id, town, area, maze, selection: 0, drops: Default::default(), clear_experience: None,
    };
    for (id, count) in [(100002511, 4), (100002512, 8)] {
        for maze in 0..count {
            for (town, area) in [(78, 0), (174, 1)] {
                let config = source(id, maze, town, area);
                let Err(error) = loader.configured(&config, &mut items) else {
                    panic!("裂缝专用副本 {id} 迷宫 {maze} 城镇 {town} 被普通配置装配");
                };
                assert_eq!(error.to_string(), "裂缝副本需要专用入口", "副本 {id} 迷宫 {maze} 城镇 {town}");
            }
        }
    }
    let story = loader.configured(&source(100002576, 0, 78, 0), &mut items)?;
    assert_eq!(story.story_quest(), Some(12483));
    assert!(story.allows_entry(100, &[12122], &[12483]));
    assert!(!story.allows_entry(100, &[12122], &[]));
    let ordinary = loader.configured(&source(5, 1, 38, 2), &mut items)?;
    assert!(ordinary.story_quest().is_none());
    assert!(ordinary.allows_entry(5, &[], &[]));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_ordinary_after_story_is_selected_by_connection_and_keeps_trap_parameters() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let list = archive.shared_list("list/dungeon.lst")?;
    let tokens = archive.read_tokens(&resource_path("dungeon", &list[&5]))?;
    let fields: Vec<_> = sections(&tokens).collect();
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]").skip(1);
    let story = mazes.next().unwrap();
    let ordinary = mazes.next().unwrap();
    let later = mazes.next().unwrap();
    assert_eq!(positive(&field(story, "[quest connection]")[1]), Some(3146));
    assert_eq!(positive(&field(later, "[quest connection]")[1]), Some(7986));
    assert!(field(ordinary, "[quest connection]").is_empty());
    let maze = super::super::entrance::ordinary_after_story(&fields).unwrap();
    assert_eq!(maze, 1);
    let config = PvfDungeon {
        id: 5,
        town: 38,
        area: 2,
        selection: 0,
        maze,
        drops: Default::default(),
        clear_experience: None,
    };
    let rules = Rules::load(&mut archive, &config, &mut None)?;
    assert_eq!(rules.gate, 2);
    let mut items = ItemCatalog::parse(b"[]")?;
    let route = SoloDungeon::read_pvf(
        &mut archive,
        &config,
        &mut items,
        &mut Preparation::default(),
        None,
        rules,
        Some(&fields),
    )?;
    assert_eq!(
        (route.maze, route.story_quest(), route.maximum_difficulty()),
        (1, None, 0)
    );
    assert_eq!((route.rooms.len(), route.rooms[0].map), (8, 58554));
    assert!(route.rooms.iter().any(|room| room.map == 58559));
    assert!(!route.allows_entry(4, &[], &[]));
    assert!(route.allows_entry(5, &[], &[]));
    assert!(route.matches_selection(2) && !route.matches_selection(3));

    let maps = archive.shared_list("list/map.lst")?;
    let raw = archive.read_tokens(&crate::towns::map_path(&maps[&58559]))?;
    let at = raw
        .windows(6)
        .position(|row| {
            word(&row[0]) == Some("[trap]")
                && row[1..].iter().map(|t| t.value).eq([48023, 9, -1, -1, -1])
        })
        .unwrap();
    let monsters = archive.shared_list("list/monster.lst")?;
    let pools = objects::Pools::new(ordinary, &fields);
    for (offset, value) in [(1, -1), (2, 0), (3, 1), (4, 1), (5, 0)] {
        let mut invalid = raw.clone();
        invalid[at + offset].value = value;
        assert!(
            objects::read(
                &mut archive,
                &invalid,
                &pools,
                &mut items,
                &monsters,
                None,
                &mut Vec::new(),
                &mut objects::Preparation::default(),
                false,
            )
            .is_err(),
            "陷阱参数 {offset}"
        );
    }
    Ok(())
}

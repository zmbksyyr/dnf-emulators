use super::*;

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

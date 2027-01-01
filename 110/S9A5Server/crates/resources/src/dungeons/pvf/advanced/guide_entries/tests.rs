use super::*;

fn sample() -> &'static str {
    "[contents guide info]\n\
     [dungeon index] 100003322\n\
     [open window on click] `channel`\n\
     [move channel with town on click] 88 12 1 50 80\n\
     [focus channel type] 88\n\
     [open condition level] 10\n\
     [open condition quest] 7\n\
     [text info]\n\
     0 `level` 10 10\n\
     1 `party contents` 66 `sample`\n\
     2 `limit fame` 123\n\
     3 `enter fatigue` 1\n\
     [/text info]\n\
     [/contents guide info]"
}

#[test]
fn guide_entries_synthetic_navigation_and_displayed_requirements() -> Result<()> {
    let entry = read_entry(&text_fields(sample())?, GuideKind::GaeBolg)?;
    assert_eq!(entry.guide_dungeon, 100003322);
    assert_eq!(entry.window, GuideWindow::Channel);
    assert_eq!(
        entry.navigation,
        TownSpawn {
            town: 12,
            area: 1,
            x: 50,
            y: 80
        }
    );
    assert!(entry.matches_navigation(88, 12, 1));
    assert!(!entry.matches_navigation(11, 12, 1));
    assert!(!entry.matches_navigation(88, 12, 2));
    assert!(entry.guide_unlocked(10, &[7]));
    assert!(!entry.guide_unlocked(9, &[7]));
    assert!(!entry.guide_unlocked(10, &[8]));
    assert!(entry.meets_displayed_requirements(10, &[7], 123));
    assert!(!entry.meets_displayed_requirements(10, &[7], 122));
    assert!(read_entry(&text_fields(sample())?, GuideKind::Ispins).is_err());
    Ok(())
}

#[test]
fn guide_entries_reject_missing_duplicate_conflicting_fields() -> Result<()> {
    let raw = sample();
    for (from, to) in [
        (
            "[dungeon index] 100003322",
            "[dungeon index] 100003322 100003321",
        ),
        (
            "[dungeon index] 100003322",
            "[dungeon index] 100003322\n[dungeon index] 100003322",
        ),
        ("[open condition quest] 7", ""),
        ("[open condition level] 10", "[open condition level] 0"),
        ("[open condition level] 10", "[open condition level] 256"),
        ("[focus channel type] 88", "[focus channel type] 91"),
        (
            "[focus channel type] 88",
            "[focus channel type] 88\n[focus channel type] 88",
        ),
        (
            "[move channel with town on click] 88 12 1 50 80",
            "[move channel with town on click] 88 12 1 50",
        ),
        (
            "[move channel with town on click] 88 12 1 50 80",
            "[move channel with town on click] 88 12 1 65536 80",
        ),
        (
            "[open window on click] `channel`",
            "[open window on click] `legion channel`",
        ),
        ("2 `limit fame` 123", "2 `limit fame` 0"),
        ("2 `limit fame` 123", "2 `limit fame` 123 456"),
        ("2 `limit fame` 123", "2 `dungeon limit fame` 123"),
        (
            "2 `limit fame` 123",
            "2 `limit fame` 123\n2 `limit fame` 123",
        ),
        ("[/text info]", "[unrecognised section]"),
        ("[contents guide info]", "[contents guide info] 1"),
        ("[/contents guide info]", "[/contents guide info] 1"),
        ("[/contents guide info]", ""),
    ] {
        let modified = raw.replace(from, to);
        assert!(
            read_entry(&text_fields(&modified)?, GuideKind::GaeBolg).is_err(),
            "{from} => {to}"
        );
    }
    let duplicated = format!("{raw}\n{raw}");
    assert!(read_entry(&text_fields(&duplicated)?, GuideKind::GaeBolg).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_guide_entries_native_navigation_and_requirements() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (kind, dungeon, channel, town, position, quest, fame, window) in [
        (
            GuideKind::GaeBolg,
            100003322,
            88,
            170,
            [595, 290],
            21245,
            31489,
            GuideWindow::Channel,
        ),
        (
            GuideKind::Ispins,
            100003223,
            81,
            146,
            [1058, 342],
            13763,
            33043,
            GuideWindow::Legion,
        ),
        (
            GuideKind::PreBakal,
            100003219,
            83,
            161,
            [920, 248],
            21019,
            34308,
            GuideWindow::Raid,
        ),
        (
            GuideKind::DimensionCloister,
            100003213,
            84,
            160,
            [715, 250],
            21092,
            38095,
            GuideWindow::Legion,
        ),
        (
            GuideKind::BakalRaid,
            100003165,
            82,
            152,
            [879, 227],
            21019,
            40047,
            GuideWindow::Raid,
        ),
        (
            GuideKind::ForestOfAwakening,
            100003876,
            96,
            178,
            [569, 290],
            21284,
            55034,
            GuideWindow::Legion,
        ),
    ] {
        let entry = loader.guide_entry(kind)?;
        assert_eq!(
            (entry.kind, entry.guide_dungeon, entry.window),
            (kind, dungeon, window)
        );
        assert_eq!(
            (entry.channel, entry.navigation.town, entry.navigation.area),
            (channel, town, 1)
        );
        assert_eq!([entry.navigation.x, entry.navigation.y], position);
        assert_eq!(
            (
                entry.quest,
                entry.minimum_level,
                entry.displayed_minimum_fame
            ),
            (quest, 110, fame)
        );
        assert!(entry.matches_navigation(channel, town, 1));
        assert!(!entry.matches_navigation(11, town, 1));
        assert!(!entry.matches_navigation(channel, town + 1, 1));
        assert!(!entry.matches_navigation(channel, town, 2));
        assert!(entry.guide_unlocked(110, &[quest]));
        assert!(!entry.guide_unlocked(109, &[quest]));
        assert!(!entry.guide_unlocked(110, &[]));
        assert!(entry.meets_displayed_requirements(110, &[quest], fame));
        assert!(!entry.meets_displayed_requirements(110, &[quest], fame - 1));
        if kind == GuideKind::ForestOfAwakening {
            assert!(!entry.matches_navigation(channel, 198, 1));
        }
    }
    Ok(())
}

#[test]
fn handbook_channel_conditions_require_a_single_closed_matching_range() -> Result<()> {
    let row = "[channel]\n[type] 82\n[quest index] 5\n[limit level] 110\n[open event] 7\n[is follow channel enable]\n[/channel]";
    let other = row.replace("[type] 82", "[type] 83").replace("index] 5", "index] 6");
    let read = |s: &str| channel_requirements(&text_fields(s)?, 82);
    assert_eq!(read(&format!("{other}\n{row}"))?, (110, 5, Some(7)));
    assert_eq!(read(&row.replace("[open event] 7\n", ""))?, (110, 5, None));
    assert!(read(&other).is_err());
    assert!(read(&format!("{row}\n{row}")).is_err());
    for bad in [
        "[open event] 7\n[open event] 7",
        "[open event] 0",
        "[enter quest bit position] 1 2",
        "[quest index] 6",
        "[limit level] 109",
        "[unknown condition] 0",
    ] {
        assert!(read(&row.replace("[open event] 7", bad)).is_err());
    }
    assert!(read(&row.replace("[/channel]", "")).is_err());
    assert!(read(&row.replace("[channel]", "[channel] 0")).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn handbook_channel_conditions_match_the_six_native_entrances() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    for (channel, quest) in [
        (81, 13763),
        (82, 21019),
        (83, 21019),
        (84, 21092),
        (88, 21245),
        (96, 22735),
    ] {
        assert_eq!(entry_requirements(&mut archive, channel)?, (110, quest));
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn handbook_special_maps_are_never_ordinary_town_choices() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let paths = archive.shared_list("list/dungeon.lst")?;
    for id in (100003149..=100003165)
        .chain(100003877..=100003881)
        .chain([100004079, 100004080, 100003219])
    {
        let tokens = archive.read_tokens(&resource_path("dungeon", &paths[&id]))?;
        assert!(dedicated(&sections(&tokens).collect::<Vec<_>>()), "{id}");
    }
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (town, area, id) in [
        (161, 2, 100003219),
        (152, 2, 100003149),
        (152, 3, 100003150),
        (152, 4, 100003152),
        (198, 2, 100003878),
        (198, 3, 100003877),
    ] {
        let config = PvfDungeon {
            id,
            town,
            area,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let err = loader.configured(&config, &mut ItemCatalog::default()).err().unwrap();
        if town != 198 {
            assert!(format!("{err:#}").contains("高级图需要专用入口"), "{id} {err:#}");
        }
    }
    Ok(())
}

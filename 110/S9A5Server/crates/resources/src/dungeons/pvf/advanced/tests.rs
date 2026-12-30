use super::*;

#[test]
fn white_cloud_repeated_difficulty_must_agree_and_stay_local() -> Result<()> {
    let tag = "[difficulty level]";
    let flags = [1, 1, 1, 0, 0].map(|value| Token { kind: 0, value, text: None });
    let same: Fields<'_> = &[(tag, &flags), (tag, &flags)];
    check_difficulty(Kind::WhiteCloudValley, same, 2)?;
    assert!(check_difficulty(Kind::WhiteCloudValley, same, 3).is_err());
    assert!(check_difficulty(Kind::Solidaris, same, 2).is_err());
    assert!(check_difficulty(Kind::Dusk, same, 2).is_err());
    let mut other = flags.clone();
    other[2].value = 0;
    let conflict: Fields<'_> = &[(tag, &flags), (tag, &other)];
    assert!(check_difficulty(Kind::WhiteCloudValley, conflict, 0).is_err());
    Ok(())
}

#[test]
fn advanced_fields_keep_duplicated_identical_waiting_area_only() -> Result<()> {
    let tag = "[party waiting area]";
    let raw = "[party waiting area] 137 1 225 300\n[party waiting area]\n137 1 225 300\0";
    assert_eq!(integers(&text_fields(raw)?, tag)?, [137, 1, 225, 300]);
    assert!(integers(&text_fields(&raw.replacen("137", "138", 1))?, tag).is_err());
    assert!(
        integers(
            &text_fields("[dungeon index] 1\n[dungeon index] 1")?,
            "[dungeon index]"
        )
        .is_err()
    );
    assert!(integers(&text_fields("[dungeon index] 1x")?, "[dungeon index]").is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_advanced_entrances_check_gate_difficulty_and_requirements() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (kind, dungeon, town, area, gate, quest, other, levels) in [
        (
            Kind::Dusk,
            100003315,
            137,
            1,
            329,
            13488,
            13116,
            [12656, 22498, 28224],
        ),
        (
            Kind::Castle,
            100002627,
            22,
            2,
            326,
            13488,
            3779,
            [17612, 24472, 30267],
        ),
        (
            Kind::Meister,
            400001561,
            140,
            2,
            336,
            13734,
            13721,
            [26933, 31159, 33043],
        ),
        (
            Kind::WhiteCloudValley,
            100003312,
            168,
            5,
            352,
            21237,
            21194,
            [36132, 47624, 54098],
        ),
        (
            Kind::Solidaris,
            100003318,
            168,
            7,
            354,
            21237,
            21194,
            [36132, 47624, 54098],
        ),
    ] {
        for (index, fame) in levels.into_iter().enumerate() {
            let difficulty = index as u8;
            let entry = loader.advanced_entrance(kind, difficulty)?;
            assert_eq!(
                (entry.kind, entry.dungeon, entry.difficulty),
                (kind, dungeon, difficulty)
            );
            assert_eq!(
                (entry.waiting.town, entry.waiting.area, entry.gate()),
                (town, area, gate)
            );
            assert_eq!(
                (entry.minimum_level, entry.minimum_fame, entry.quest),
                (110, fame, quest)
            );
            assert!(entry.matches_selection(town, area, 0, dungeon));
            assert!(entry.matches_selection(town, area, gate, dungeon));
            assert!(!entry.matches_selection(town + 1, area, 0, dungeon));
            assert!(!entry.matches_selection(town, area - 1, gate, dungeon));
            assert!(!entry.matches_selection(town, area, gate + 1, dungeon));
            assert!(!entry.matches_selection(town, area, gate, 400001392));
            if matches!(kind, Kind::WhiteCloudValley | Kind::Solidaris) {
                for invalid in [100003306, 100003942, 100003943, 100003384] {
                    assert!(!entry.matches_selection(town, area, gate, invalid));
                }
                let (other_area, other_gate, other_dungeon, paired_gate) = if kind == Kind::WhiteCloudValley {
                    (7, 354, 100003318, 356)
                } else {
                    (5, 352, 100003312, 357)
                };
                assert!(!entry.matches_selection(town, other_area, 0, dungeon));
                assert!(!entry.matches_selection(town, area, other_gate, dungeon));
                assert!(!entry.matches_selection(town, area, gate, other_dungeon));
                assert!(!entry.matches_selection(town, area, paired_gate, dungeon));
            }
            let completed = [quest, other];
            assert!(entry.allows(110, &completed, &[], fame));
            assert!(!entry.allows(109, &completed, &[], fame));
            assert!(!entry.allows(110, &completed, &[], fame - 1));
            assert!(!entry.allows(110, &[other], &[quest], fame));
            for single in completed {
                assert!(!entry.allows(110, &[single], &[], fame));
            }
        }
        for invalid in [3, 4, 5, u8::MAX] {
            assert!(loader.advanced_entrance(kind, invalid).is_err());
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_advanced_entrances_reject_ordinary_loading() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut items = ItemCatalog::default();
    for (id, town, area) in [
        (100003315, 137, 1),
        (100002627, 22, 2),
        (400001561, 140, 2),
        (400001392, 140, 2),
        (100003312, 168, 5),
        (100003318, 168, 7),
    ] {
        let source = PvfDungeon {
            id,
            town,
            area,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let Err(error) = loader.configured(&source, &mut items) else {
            panic!("普通入口误开高级图 {id}")
        };
        assert_eq!(error.to_string(), "高级图需要专用入口，不能按普通迷宫装配");
    }
    Ok(())
}

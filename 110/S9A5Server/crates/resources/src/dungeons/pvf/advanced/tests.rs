use super::*;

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
            let completed = [quest, other];
            assert!(entry.allows(110, &completed, &[], fame));
            assert!(!entry.allows(109, &completed, &[], fame));
            assert!(!entry.allows(110, &completed, &[], fame - 1));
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

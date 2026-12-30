use super::*;

fn tag(name: &str) -> Token {
    Token {
        kind: 3,
        value: 0,
        text: Some(name.into()),
    }
}

fn label(name: &str) -> Token {
    Token {
        kind: 6,
        value: 0,
        text: Some(name.into()),
    }
}

fn int(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn fame_block(channel: i32, dungeon: i32, fame: i32) -> Vec<Token> {
    vec![
        tag("[specific info]"),
        tag("[dungeon index]"),
        int(dungeon),
        tag("[channel kind]"),
        int(channel),
        tag("[channel enter min fame]"),
        int(fame),
        tag("[difficult]"),
        label("all"),
        int(fame),
        tag("[/difficult]"),
        tag("[/specific info]"),
    ]
}

#[test]
fn bakal_channel_fame_requires_independent_unique_channel_rule() -> Result<()> {
    let valid = fame_block(82, 100003165, 40047);
    assert_eq!(channel_fame(&valid, GUIDE_DUNGEON)?, 40047);
    let other_channel = fame_block(83, 100003165, 34308);
    assert!(channel_fame(&other_channel, GUIDE_DUNGEON).is_err());
    assert!(channel_fame(&fame_block(82, 100003219, 34308), GUIDE_DUNGEON).is_err());

    // 世界及模式名望不能取代独立频道要求，也不会污染实际并存的独立规则。
    let scoped = vec![
        tag("[specific info]"),
        tag("[wolrdmap index]"),
        int(118),
        tag("[difficult]"),
        label("all"),
        int(50000),
        tag("[/difficult]"),
        tag("[channel kind]"),
        int(82),
        tag("[mode]"),
        int(0),
        int(50000),
        tag("[/mode]"),
        tag("[/specific info]"),
    ];
    assert!(channel_fame(&scoped, GUIDE_DUNGEON).is_err());
    let mut mixed = scoped;
    mixed.extend(other_channel);
    mixed.extend(valid.clone());
    assert_eq!(channel_fame(&mixed, GUIDE_DUNGEON)?, 40047);
    for key in ["[worldmap index]", "[wolrdmap index]", "[mode]"] {
        let mut invalid = valid.clone();
        invalid.splice(1..1, [tag(key), int(118)]);
        assert!(channel_fame(&invalid, GUIDE_DUNGEON).is_err());
    }
    let mut duplicate = valid.clone();
    duplicate.extend(valid.clone());
    assert!(channel_fame(&duplicate, GUIDE_DUNGEON).is_err());
    let mut conflict = valid.clone();
    conflict.extend(fame_block(82, 100003165, 40048));
    assert!(channel_fame(&conflict, GUIDE_DUNGEON).is_err());
    let mut mismatch = valid.clone();
    mismatch[9] = int(40048);
    assert!(channel_fame(&mismatch, GUIDE_DUNGEON).is_err());
    assert!(channel_fame(&valid[..valid.len() - 1], GUIDE_DUNGEON).is_err());
    Ok(())
}

#[test]
fn bakal_regions_and_world_rows_reject_ambiguous_native_fields() -> Result<()> {
    let arrival = vec![
        tag("[permission]"),
        tag("[need level]"),
        int(110),
        tag("[/permission]"),
    ];
    assert_eq!(area_rules(&arrival)?, (110, None));
    let mut portal = arrival.clone();
    portal.extend([
        tag("[use private store]"),
        int(0),
        label("[dungeon gate]"),
        int(198),
    ]);
    assert_eq!(area_rules(&portal)?, (110, Some(198)));
    portal.extend([tag("[dungeon gate]"), int(119)]);
    assert!(area_rules(&portal).is_err());
    let mut unknown = arrival;
    unknown.splice(3..3, [tag("[need quest]"), int(21019)]);
    assert!(area_rules(&unknown).is_err());
    let valid = vec![
        tag("[dungeon]"),
        int(1),
        int(-1),
        int(2),
        int(-1),
        tag("[/dungeon]"),
    ];
    assert_eq!(world_candidates(&valid)?, BTreeSet::from([1, 2]));
    let mut duplicate = valid.clone();
    duplicate[3] = int(1);
    assert!(world_candidates(&duplicate).is_err());
    let mut restricted = valid.clone();
    restricted[4] = int(21019);
    assert!(world_candidates(&restricted).is_err());
    assert!(world_candidates(&valid[..5]).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn bakal_entrance_reads_all_native_portals_and_channel_minimum() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut entry = loader.bakal_entrance()?;
    assert_eq!(
        (
            entry.guide.channel,
            entry.guide.navigation.town,
            entry.guide.navigation.area
        ),
        (82, 152, 1)
    );
    assert_eq!(
        (
            entry.guide.guide_dungeon,
            entry.guide.quest,
            entry.guide.minimum_level
        ),
        (100003165, 21019, 110)
    );
    assert_eq!(
        (
            entry.minimum_level,
            entry.channel_fame,
            entry.guide.displayed_minimum_fame
        ),
        (110, 40047, 40047)
    );
    assert_eq!(
        entry.candidates,
        (100003149..=100003164).collect::<BTreeSet<_>>()
    );
    for (area, identity) in [
        (0, Area::Arrival),
        (1, Area::Waiting),
        (2, Area::Portal(198)),
        (3, Area::Portal(118)),
        (4, Area::Portal(119)),
    ] {
        assert_eq!(entry.area(82, 152, area), Some(identity));
        assert_eq!(entry.area(83, 152, area), None);
        assert_eq!(entry.area(82, 161, area), None);
    }
    assert_eq!(entry.area(82, 152, 5), None);
    for (area, gate) in [(2, 198), (3, 118), (4, 119)] {
        for id in 100003149..=100003164 {
            assert!(entry.contains_portal_candidate(82, 152, area, gate, id));
        }
        for id in [100003165, 100003219, 100003694] {
            assert!(!entry.contains_portal_candidate(82, 152, area, gate, id));
        }
        assert!(!entry.contains_portal_candidate(82, 152, 1, gate, 100003149));
        assert!(!entry.contains_portal_candidate(83, 152, area, gate, 100003149));
        assert!(!entry.contains_portal_candidate(82, 152, area, 0, 100003149));
    }
    assert!(!entry.contains_portal_candidate(82, 152, 2, 118, 100003149));
    assert!(entry.meets_known_requirements(110, &[21019], 40047));
    assert!(!entry.meets_known_requirements(109, &[21019], 40047));
    assert!(!entry.meets_known_requirements(110, &[], 40047));
    assert!(!entry.meets_known_requirements(110, &[21019], 40046));
    entry.guide.displayed_minimum_fame = 40048;
    assert!(
        !entry
            .guide
            .meets_displayed_requirements(110, &[21019], 40047)
    );
    assert!(entry.meets_known_requirements(110, &[21019], 40047));
    Ok(())
}

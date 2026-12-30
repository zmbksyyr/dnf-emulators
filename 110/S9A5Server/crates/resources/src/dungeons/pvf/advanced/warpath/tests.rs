use super::*;

fn tag(value: &str) -> Token {
    Token {
        kind: 3,
        value: 0,
        text: Some(value.into()),
    }
}

fn name(value: &str) -> Token {
    Token {
        kind: 6,
        value: 0,
        text: Some(value.into()),
    }
}

fn num(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn fame_block(channel: i32, dungeon: i32, channel_fame: i32, dungeon_fame: i32) -> Vec<Token> {
    vec![
        tag("[specific info]"),
        tag("[dungeon index]"),
        num(dungeon),
        tag("[channel kind]"),
        num(channel),
        tag("[channel enter min fame]"),
        num(channel_fame),
        tag("[difficult]"),
        name("all"),
        num(dungeon_fame),
        tag("[/difficult]"),
        tag("[/specific info]"),
    ]
}

#[test]
fn warpath_fame_requires_the_exact_channel_and_dungeon_scope() -> Result<()> {
    let correct = fame_block(83, 100003219, 34308, 34308);
    assert_eq!(read_fame(&correct)?, (34308, 34308));
    let mut unrelated = fame_block(82, 100003219, 1, 2);
    unrelated.extend(fame_block(83, 100003165, 1, 2));
    assert!(read_fame(&unrelated).is_err());
    unrelated.extend(correct.clone());
    assert_eq!(read_fame(&unrelated)?, (34308, 34308));
    let mut duplicate = correct.clone();
    duplicate.extend(correct.clone());
    assert!(read_fame(&duplicate).is_err());
    let mut missing = correct.clone();
    missing.drain(5..7);
    assert!(read_fame(&missing).is_err());
    let mut incomplete = correct.clone();
    incomplete.pop();
    assert!(read_fame(&incomplete).is_err());
    let mut wrong = correct;
    wrong[8] = name("normal");
    assert!(read_fame(&wrong).is_err());
    assert!(read_fame(&fame_block(83, 100003219, 34309, 34308)).is_err());
    Ok(())
}

#[test]
fn warpath_town_marker_handles_native_inline_worldmap_marker() -> Result<()> {
    let recruiting = [
        tag("[use private store]"),
        num(0),
        name("[normal]"),
        num(339),
    ];
    assert_eq!(marker(&recruiting, "[normal]")?, 339);
    assert!(marker(&recruiting, "[dungeon gate]").is_err());
    let mut duplicate = recruiting.to_vec();
    duplicate.extend([name("[normal]"), num(339)]);
    assert!(marker(&duplicate, "[normal]").is_err());
    let waiting = [
        tag("[use private store]"),
        num(0),
        name("[dungeon gate]"),
        num(339),
    ];
    assert!(marker(&waiting, "[normal]").is_err());
    assert_eq!(marker(&waiting, "[dungeon gate]")?, 339);
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn warpath_native_entrance_keeps_recruiting_waiting_and_bakal_separate() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let entry = loader.warpath_entrance()?;
    assert_eq!(
        (entry.guide.channel, entry.guide.guide_dungeon),
        (83, 100003219)
    );
    assert_eq!(
        (entry.recruiting, entry.waiting, entry.worldmap),
        ((161, 1), (161, 2), 339)
    );
    assert_eq!(
        (
            entry.quest,
            entry.minimum_level,
            entry.channel_fame,
            entry.dungeon_fame
        ),
        (21019, 110, 34308, 34308)
    );
    assert_eq!(entry.area(83, 161, 1), Some(Area::Recruiting));
    assert_eq!(entry.area(83, 161, 2), Some(Area::Waiting));
    assert_eq!(entry.area(83, 161, 0), None);
    assert_eq!(entry.area(82, 161, 1), None);
    assert_eq!(entry.area(83, 152, 1), None);
    assert_eq!(entry.area(11, 161, 2), None);
    assert!(entry.matches_dungeon(83, 339, 100003219));
    assert!(!entry.matches_dungeon(82, 339, 100003219));
    assert!(!entry.matches_dungeon(83, 118, 100003219));
    assert!(!entry.matches_dungeon(83, 339, 100003165));
    assert!(!entry.matches_dungeon(83, 339, 100003657));
    assert!(entry.meets_known_requirements(110, &[21019], &[], 34308));
    assert!(!entry.meets_known_requirements(109, &[21019], &[], 34308));
    assert!(!entry.meets_known_requirements(110, &[], &[21019], 34308));
    assert!(!entry.meets_known_requirements(110, &[21019], &[], 34307));
    Ok(())
}

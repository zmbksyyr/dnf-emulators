use super::*;

fn tag(name: &str) -> Token {
    Token {
        kind: 3,
        value: 0,
        text: Some(name.into()),
    }
}

fn word_token(name: &str) -> Token {
    Token {
        kind: 6,
        value: 0,
        text: Some(name.into()),
    }
}

fn num(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn legion(mode: Mode) -> Vec<Token> {
    let waiting = if mode == Mode::Normal { 2 } else { 3 };
    let mut data = vec![
        tag("[legion data set]"),
        tag("[contents]"),
        word_token(mode.contents()),
        tag("[limit level]"),
        num(110),
        tag("[recruiting area info]"),
        num(198),
        num(1),
        num(568),
        num(311),
        tag("[waiting area info]"),
        num(198),
        num(waiting),
        num(644),
        num(163),
        tag("[quest index]"),
        num(22735),
        num(22763),
        tag("[/quest index]"),
        tag("[enter data]"),
    ];
    let other = if mode == Mode::Normal { 62172 } else { 63932 };
    for members in ["solo", "party"] {
        for difficulty in ["normal", "expert", "master"] {
            data.extend([
                word_token(difficulty),
                word_token(members),
                num(0),
                num(0),
                num(55034),
                num(other),
            ]);
        }
    }
    data.extend([tag("[/enter data]"), tag("[/legion data set]")]);
    data
}

#[test]
fn forest_modes_keep_entry_quest_and_waiting_areas_separate() -> Result<()> {
    let mut data = legion(Mode::Hard);
    data.extend(legion(Mode::Normal));
    let fields = sections(&data).collect::<Vec<_>>();
    let (normal, normal_clear) = entrance(&fields, Mode::Normal)?;
    let (hard, hard_clear) = entrance(&fields, Mode::Hard)?;
    assert_eq!((normal_clear, hard_clear), (22763, 22763));
    for entry in [normal, hard] {
        assert_eq!(
            (entry.quest, entry.minimum_level, entry.minimum_fame),
            (22735, 110, 55034)
        );
        assert!(entry.matches_recruiting(96, 198, 1));
        assert!(!entry.matches_recruiting(84, 198, 1));
        assert!(!entry.matches_recruiting(96, 178, 1));
        assert!(!entry.matches_recruiting(96, 198, entry.waiting.area));
        assert!(entry.meets_known_requirements(110, &[22735], 55034));
        assert!(!entry.meets_known_requirements(110, &[21284, 22763], 55034));
        assert!(!entry.meets_known_requirements(109, &[22735], 55034));
        assert!(!entry.meets_known_requirements(110, &[22735], 55033));
    }
    assert!(normal.matches_waiting(96, 198, 2));
    assert!(!normal.matches_waiting(96, 198, 3));
    assert!(hard.matches_waiting(96, 198, 3));
    assert!(!hard.matches_waiting(96, 198, 2));
    assert!(!normal.matches_waiting(91, 198, 2));
    assert!(!hard.matches_waiting(96, 178, 1));
    Ok(())
}

#[test]
fn forest_rejects_repeated_and_conflicting_native_requirements() {
    let read = |data: &[Token]| entrance(&sections(data).collect::<Vec<_>>(), Mode::Normal);
    assert!(read(&legion(Mode::Normal)).is_ok());
    assert!(read(&legion(Mode::Hard)).is_err());
    let mut data = legion(Mode::Normal);
    data.extend(legion(Mode::Normal));
    assert!(read(&data).is_err());
    let mut data = legion(Mode::Normal);
    data.pop();
    assert!(read(&data).is_err());
    let mut data = legion(Mode::Normal);
    data.retain(|token| token.text.as_deref() != Some("[/enter data]"));
    assert!(read(&data).is_err());
    let mut data = legion(Mode::Normal);
    let first_fame = data
        .iter()
        .position(|t| t.kind == 0 && t.value == 55034)
        .unwrap();
    data[first_fame].value = 55035;
    assert!(read(&data).is_err());
    let mut data = legion(Mode::Normal);
    let row = data.iter().position(|t| word(t) == Some("expert")).unwrap();
    data[row] = word_token("normal");
    assert!(read(&data).is_err());
}

#[test]
fn forest_channel_fame_rejects_scoped_duplicate_or_unsupported_values() -> Result<()> {
    let channel = vec![
        tag("[specific info]"),
        tag("[channel kind]"),
        num(96),
        tag("[difficult]"),
        word_token("all"),
        num(55034),
        tag("[/difficult]"),
        tag("[/specific info]"),
    ];
    assert_eq!(channel_fame(&channel)?, 55034);
    let mut duplicate = channel.clone();
    duplicate.extend(channel.clone());
    assert!(channel_fame(&duplicate).is_err());
    let mut wrong = channel.clone();
    wrong[4] = word_token("normal");
    assert!(channel_fame(&wrong).is_err());
    let mut wrong = channel.clone();
    wrong[5] = num(0);
    assert!(channel_fame(&wrong).is_err());
    let mut wrong = channel;
    wrong.splice(3..3, [tag("[dungeon index]"), num(100003878)]);
    assert!(channel_fame(&wrong).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_forest_native_recruiting_and_waiting_are_not_guide_navigation() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let [normal, hard] = loader.forest_entrances()?;
    assert_eq!((normal.mode, hard.mode), (Mode::Normal, Mode::Hard));
    for entry in [normal, hard] {
        assert_eq!(
            (
                entry.channel,
                entry.quest,
                entry.minimum_level,
                entry.minimum_fame
            ),
            (96, 22735, 110, 55034)
        );
        assert_eq!(
            entry.recruiting,
            TownSpawn {
                town: 198,
                area: 1,
                x: 568,
                y: 311
            }
        );
        assert!(entry.matches_recruiting(96, 198, 1));
        assert!(entry.meets_known_requirements(110, &[22735], 55034));
        assert!(!entry.meets_known_requirements(110, &[21284, 22763], 55034));
        assert!(!entry.meets_known_requirements(109, &[22735], 55034));
        assert!(!entry.meets_known_requirements(110, &[22735], 55033));
    }
    assert_eq!(
        normal.waiting,
        TownSpawn {
            town: 198,
            area: 2,
            x: 644,
            y: 163
        }
    );
    assert_eq!(
        hard.waiting,
        TownSpawn {
            town: 198,
            area: 3,
            x: 644,
            y: 163
        }
    );
    assert!(!normal.matches_waiting(96, 198, 3));
    assert!(!hard.matches_waiting(96, 198, 2));
    let guide = loader.guide_entry(guide_entries::GuideKind::ForestOfAwakening)?;
    assert_eq!(
        (
            guide.quest,
            guide.minimum_level,
            guide.displayed_minimum_fame
        ),
        (21284, 110, 55034)
    );
    assert!(guide.matches_navigation(96, 178, 1));
    assert!(!guide.matches_navigation(96, 198, 1));
    assert!(!normal.matches_recruiting(96, 178, 1));
    Ok(())
}

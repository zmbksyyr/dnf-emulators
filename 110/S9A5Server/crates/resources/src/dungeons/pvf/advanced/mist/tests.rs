use super::*;

fn tag(value: &str) -> Token {
    Token { kind: 3, value: 0, text: Some(value.into()) }
}

fn named(value: &str) -> Token {
    Token { kind: 6, value: 0, text: Some(value.into()) }
}

fn num(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

fn test_layout(boss_x: i32) -> Vec<Token> {
    vec![
        tag("[maze info]"), tag("[size]"), num(2), num(1),
        tag("[greed]"), named("BBEE"),
        tag("[map specification]"),
        named("map"), num(0), num(0), num(10),
        named("boss"), num(boss_x), num(0), num(11), num(12),
        tag("[/map specification]"),
        tag("[start map]"), num(0), num(0),
        tag("[boss map]"), num(1), num(0),
    ]
}

#[test]
fn mist_curtain_layout_preserves_all_candidates_and_rejects_invalid_cells() -> Result<()> {
    let tokens = test_layout(1);
    let layout = layout(&sections(&tokens).collect::<Vec<_>>())?;
    assert_eq!(layout.cells[&[0, 0]], [10]);
    assert_eq!(layout.cells[&[1, 0]], [11, 12]);
    assert_eq!(layout.doors, [1, 4]);
    for wrong in [0, 2, -1] {
        assert!(super::layout(&sections(&test_layout(wrong)).collect::<Vec<_>>()).is_err());
    }
    assert!(!verify_positions(&layout, &[[1, 0]], &BTreeSet::from([11, 12])));
    Ok(())
}

#[test]
fn mist_curtain_map_owner_requires_current_dungeon() -> Result<()> {
    verify_map_owner(&[tag("[dungeon]"), num(9)], 9)?;
    verify_map_owner(&[tag("[dungeon]"), num(8), num(9)], 9)?;
    for invalid in [
        vec![],
        vec![tag("[dungeon]")],
        vec![tag("[dungeon]"), num(8)],
        vec![tag("[dungeon]"), num(9), num(0)],
        vec![tag("[dungeon]"), num(9), named("9")],
        vec![tag("[dungeon]"), num(8), tag("[dungeon]"), num(9)],
    ] {
        assert!(verify_map_owner(&invalid, 9).is_err());
    }
    Ok(())
}

#[test]
fn mist_curtain_fame_requires_the_correct_channel_and_both_labels() -> Result<()> {
    let rows = |channel| vec![
        tag("[specific info]"), tag("[dungeon index]"), num(9),
        tag("[channel kind]"), num(channel),
        tag("[channel enter min fame]"), num(20),
        tag("[difficult]"), named("normal"), num(20), named("expert"), num(30),
        tag("[/difficult]"), tag("[/specific info]"),
    ];
    let valid = rows(92);
    assert_eq!(fame(&valid, 9)?, (20, 20, 30));
    assert!(fame(&rows(93), 9).is_err());
    let mut duplicate = valid.clone();
    duplicate.extend(valid.clone());
    assert!(fame(&duplicate, 9).is_err());
    let mut incomplete = valid;
    incomplete.pop();
    assert!(fame(&incomplete, 9).is_err());
    Ok(())
}

#[test]
fn mist_curtain_party_limit_requires_matching_native_declarations() -> Result<()> {
    let guide = text_fields("[member limit for client] 4")?;
    let tokens = [tag("[limit party count]"), num(4)];
    let dungeon = sections(&tokens).collect::<Vec<_>>();
    assert_eq!(party_limit(&guide, &dungeon)?, 4);
    for invalid in [0, 3, 5] {
        let tokens = [tag("[limit party count]"), num(invalid)];
        assert!(party_limit(&guide, &sections(&tokens).collect::<Vec<_>>()).is_err());
    }
    assert!(party_limit(&[], &dungeon).is_err());
    assert!(party_limit(&guide, &[]).is_err());
    Ok(())
}

#[test]
fn mist_curtain_weekly_limits_require_matching_native_dungeon() -> Result<()> {
    let guide = "[incount dungeon index] 9\n[weekly max dungeon incount] 3\n[weekly max reward count] 1";
    assert_eq!(weekly_limits(&text_fields(guide)?, 9)?, WeeklyLimits {
        maximum_entries: 3, maximum_rewards: 1,
    });
    assert!(weekly_limits(&text_fields(guide)?, 8).is_err());
    assert!(weekly_limits(&text_fields(&guide.replace("[weekly max reward count] 1", ""))?, 9).is_err());
    assert!(weekly_limits(&text_fields(&guide.replace("[weekly max dungeon incount] 3", "[weekly max dungeon incount] 0"))?, 9).is_err());
    assert!(weekly_limits(&text_fields(&format!("{guide}\n[weekly max reward count] 1"))?, 9).is_err());
    Ok(())
}

#[test]
fn mist_curtain_records_accept_native_whitespace_and_reject_bad_boundaries() -> Result<()> {
    for kind in ["natural beast info", "monster info"] {
        let open = format!("[{kind}]");
        let close = format!("[/{kind}]");
        let fields = |body| text_fields(&format!("{open}\n{body}\n{close}\n"));
        let valid = fields("[info]\n[id] 1\n[/info]\n[info]\n[id] 2\n[/info]")?;
        let parsed = records(&valid, &open, &close)?;
        assert_eq!(parsed.len(), 2);
        assert_eq!(scalar(parsed[0], "[id]")?, 1);
        assert_eq!(scalar(parsed[1], "[id]")?, 2);
        for invalid in [
            "[info] 3\n[id] 1\n[/info]",
            "[info]\n[id] 1\n[/info] 3",
            "[info]\n[id] 1",
            "[info]\n[info]\n[id] 1\n[/info]",
            "[info]\n[/info]",
        ] {
            assert!(records(&fields(invalid)?, &open, &close).is_err());
        }
    }
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_mist_curtain_entrance_and_all_weather_map_candidates_match() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut entry = loader.mist_curtain()?;
    assert_eq!((entry.recruiting.town, entry.recruiting.area, entry.recruiting.x, entry.recruiting.y),
        (185, 1, 700, 280));
    assert_eq!((entry.waiting.town, entry.waiting.area, entry.waiting.x, entry.waiting.y),
        (185, 2, 600, 200));
    assert_eq!((entry.channel, entry.gate(), entry.dungeon, entry.minimum_level, entry.guide_quest),
        (92, 361, 100003689, 110, 22603));
    assert_eq!((entry.channel_minimum_level, entry.channel_quest), (110, 22603));
    assert_eq!((entry.channel_fame, entry.normal_fame, entry.expert_fame), (51693, 51693, 55034));
    assert_eq!(entry.maximum_party_members, Some(4));
    assert_eq!(entry.weekly_limits, Some(WeeklyLimits { maximum_entries: 3, maximum_rewards: 1 }));
    assert_eq!(entry.open_event, Some(590));
    assert_eq!(entry.area(92, 185, 1), Some(Area::Recruiting));
    assert_eq!(entry.area(92, 185, 2), Some(Area::Waiting));
    for wrong in [(92, 185, 0), (93, 185, 2), (92, 186, 2), (93, 186, 2)] {
        assert_eq!(entry.area(wrong.0, wrong.1, wrong.2), None);
    }
    assert!(entry.matches_selection(92, 185, 2, 361, 100003689));
    assert!(entry.matches_selection(92, 185, 2, 0, 100003689));
    assert!(!entry.matches_selection(93, 185, 2, 361, 100003689));
    assert!(!entry.matches_selection(92, 185, 1, 361, 100003689));
    assert!(!entry.matches_selection(92, 186, 2, 361, 100003689));
    assert!(!entry.matches_selection(92, 185, 2, 363, 100003689));
    for wrong in [100003657, 100003667, 100004455, 100003899] {
        assert!(!entry.matches_selection(92, 185, 2, 361, wrong));
    }
    assert!(entry.meets_channel_conditions(110, &[], &[], 51693));
    assert!(!entry.meets_guide_conditions(110, &[], &[], 51693));
    assert!(entry.meets_guide_conditions(110, &[22603], &[], 51693));
    assert!(!entry.meets_guide_conditions(110, &[], &[22603], 51693));
    assert!(!entry.meets_guide_conditions(109, &[22603], &[], 51693));
    assert!(!entry.meets_guide_conditions(110, &[22603], &[], 51692));
    assert!(!entry.meets_known_requirements(110, &[], &[22603], 51693));
    assert!(!entry.meets_known_requirements(110, &[22581], &[], 51693));
    assert!(!entry.meets_known_requirements(109, &[22603], &[], 51693));
    assert!(!entry.meets_known_requirements(110, &[22603], &[], 51692));
    assert!(entry.meets_known_requirements(110, &[22603], &[], 51693));
    assert!(entry.meets_known_requirements(110, &[22603], &[], 55034));
    let normal = entry.role_qualification(Area::Recruiting, 110, &[22603], &[], 51693).unwrap();
    assert_eq!(normal.area, Area::Recruiting);
    assert!(normal.meets_difficulty(Difficulty::Normal));
    assert!(!normal.meets_difficulty(Difficulty::Expert));
    assert_eq!(normal.maximum_party_members, Some(4));
    assert_eq!(normal.weekly_limits, entry.weekly_limits);
    assert_eq!(normal.open_event, Some(590));
    let expert = entry.role_qualification(Area::Waiting, 110, &[22603], &[], 55034).unwrap();
    assert!(expert.meets_difficulty(Difficulty::Normal));
    assert!(expert.meets_difficulty(Difficulty::Expert));
    assert!(entry.role_qualification(Area::Waiting, 110, &[], &[22603], 55034).is_none());
    entry.maximum_party_members = None;
    let limits = entry.weekly_limits.take();
    let event = entry.open_event.take();
    let expert = entry.role_qualification(Area::Waiting, 110, &[22603], &[], 55034).unwrap();
    assert_eq!(expert.maximum_party_members, None);
    assert_eq!(expert.weekly_limits, None);
    assert_eq!(expert.open_event, None);
    assert!(expert.meets_difficulty(Difficulty::Expert));
    entry.maximum_party_members = Some(4);
    entry.weekly_limits = limits;
    entry.open_event = event;
    // 即使手册任务改为另一个编号，频道仍独立核对原生频道任务。
    entry.guide_quest = 22581;
    assert!(entry.meets_known_requirements(110, &[22603], &[], 51693));
    assert!(!entry.meets_known_requirements(110, &[22581], &[], 51693));
    assert!(entry.meets_guide_conditions(110, &[22581], &[], 51693));
    entry.minimum_level = 111;
    assert!(entry.meets_known_requirements(110, &[22603], &[], 51693));
    assert!(!entry.meets_guide_conditions(110, &[22581], &[], 51693));
    entry.minimum_level = 110;
    entry.guide_quest = 22603;
    let layout = &entry.layout;
    assert_eq!((layout.width, layout.height, layout.cells.len()), (5, 4, 15));
    assert_eq!((layout.start, layout.boss), ([2, 2], [2, 0]));
    assert_eq!(layout.cells[&layout.start], [100010729]);
    assert_eq!(layout.cells[&layout.boss], [100010738, 100010739, 100010740, 100010741, 100010742]);
    assert_eq!(
        layout.cells.values().flatten().copied().collect::<BTreeSet<_>>(),
        (100010729..=100010742).chain([100010747]).collect::<BTreeSet<_>>()
    );
    assert_eq!(entry.monster_positions.len(), 5);
    assert_eq!(entry.linked_positions.len(), 5);
    use Weather::*;
    assert_eq!(entry.weekly_order, [Wind, Sunny, Snow, Lightning, Rain]);
    for (kind, opposite, beast, bullet, target, main, linked) in [
        (Sunny, Snow, 101, 109119036, 201, 100010738, 100010730),
        (Snow, Rain, 102, 109119037, 202, 100010742, 100010737),
        (Lightning, Sunny, 103, 109119039, 203, 100010741, 100010735),
        (Rain, Wind, 104, 109119040, 204, 100010739, 100010731),
        (Wind, Lightning, 105, 109119038, 205, 100010740, 100010732),
    ] {
        let b = &entry.beasts[&kind];
        let t = &entry.targets[&kind];
        assert_eq!((b.id, b.bullet, t.id, t.opposition, t.map, t.linked_map),
            (beast, bullet, target, opposite, main, linked));
        assert!(layout.cells[&layout.boss].contains(&main));
    }
    let source = PvfDungeon {
        id: 100003689, town: 185, area: 2, selection: 0, maze: 0,
        drops: Default::default(), clear_experience: None,
    };
    let Err(error) = loader.configured(&source, &mut ItemCatalog::default()) else {
        panic!("普通入口误开雾之幕");
    };
    assert_eq!(error.to_string(), "高级图需要专用入口，不能按普通迷宫装配");
    Ok(())
}

use super::*;

fn n(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}
fn label(name: &str) -> Token {
    Token {
        kind: 6,
        value: 0,
        text: Some(name.into()),
    }
}

#[test]
fn arbitrator_requires_both_declared_stages_in_order() -> Result<()> {
    let row = [
        n(1),
        n(20),
        n(10),
        n(0),
        n(1),
        label("[hellparty]"),
        n(5),
        n(100),
        n(1),
        n(6),
        n(100),
        n(2),
        label("[/hellparty]"),
    ];
    assert_eq!(Pillar::phases(&row)?, (1, [5, 6]));
    assert!(Pillar::phases(&row[..9]).is_err());
    for (index, value) in [(4, 2), (6, 6), (7, 50), (8, 2), (9, 0), (10, 0), (11, 1)] {
        let mut invalid = row.clone();
        invalid[index] = n(value);
        assert!(Pillar::phases(&invalid).is_err());
    }
    Ok(())
}

#[test]
fn arbitrator_group_rejects_missing_repeated_or_misranked_target() -> Result<()> {
    let tag = |key: &str| Token {
        kind: 3,
        ..label(key)
    };
    let group = |id, actor, rank| {
        [
            tag("[group index]"),
            n(id),
            tag("[group]"),
            label("A"),
            n(actor),
            n(rank),
            tag("[/group]"),
        ]
    };
    let first = group(9, 42, 0);
    let last = group(4, 88, 3);
    let read = |a: &[Token], b: &[Token]| Pillar::actors(&[a, b].concat(), [9, 4]);
    assert_eq!(read(&last, &first)?, [42, 88]);
    assert!(read(&first, &[]).is_err());
    assert!(read(&first, &group(4, 88, 0)).is_err());
    assert!(read(&first, &[group(4, 0, 3), last.clone()].concat()).is_err());
    assert!(read(&first, &[last.clone(), last].concat()).is_err());
    Ok(())
}

#[test]
fn arbitrator_rejects_relative_period_on_passes_and_registered_material() -> Result<()> {
    assert!(permanent_pass(&[]));
    assert!(permanent_pass(&[("[usable period]", &[n(0)])]));
    assert!(!permanent_pass(&[("[expiration date]", &[n(0)])]));
    for period in [&[n(7)][..], &[], &[n(0), n(7)]] {
        assert!(!permanent_pass(&[("[usable period]", period)]));
    }
    let items = ItemCatalog::parse(br#"[
        {"template":11,"name":"permanent","max_stack":10,"client_material":11,"bag_page":"materials"},
        {"template":12,"name":"limited","max_stack":10,"client_material":12,"bag_page":"materials","epic_period_days":7}
    ]"#)?;
    assert!(bag_material(&items, 11));
    assert!(!bag_material(&items, 12));
    Ok(())
}

fn source(town: u32, area: u32, maze: u8) -> PvfDungeon {
    PvfDungeon {
        id: 100003305,
        town,
        area,
        selection: 0,
        maze,
        drops: Default::default(),
        clear_experience: None,
    }
}

#[test]
fn arbitrator_menu_rejects_noncontiguous_or_unknown_difficulty_flags() -> Result<()> {
    let maximum = |levels: &[Token]| menu_difficulty(&[("[difficulty level]", levels)]);
    assert_eq!(maximum(&[n(1), n(1), n(0), n(0), n(0)])?, 1);
    assert_eq!(maximum(&[n(1), n(0), n(0), n(0), n(0)])?, 0);
    for invalid in [[0, 1, 0, 0, 0], [1, 0, 1, 0, 0], [1, 2, 0, 0, 0], [1, 1, 0, 0, 1]] {
        assert!(maximum(&invalid.map(n)).is_err());
    }
    assert!(maximum(&[n(1), n(1), n(0), n(0)]).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原生资源"]
fn v50_arbitrator_menu_uses_native_entrance_and_fame() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut menu = DungeonLoader::new(&mut archive, None, None).arbitrator_menu()?;
    assert_eq!(menu.permission(110, &[12122, 21237], &[], 40047), Some((MENU_DUNGEON, 1)));
    assert_eq!(menu.permission(110, &[12122, 21237, 21116], &[21117], 40047), Some((MENU_DUNGEON, 1)));
    assert_eq!(menu.permission(109, &[12122, 21237], &[], u32::MAX), None);
    assert_eq!(menu.permission(110, &[12122, 21237], &[], 40046), None);
    assert_eq!(menu.permission(110, &[21237], &[12122], u32::MAX), None);
    assert_eq!(menu.permission(110, &[12122], &[21237], u32::MAX), None);
    assert_eq!(menu.permission(110, &[21115, 21237], &[], u32::MAX), None);
    assert!([12122, 21115, 21237].into_iter()
        .all(|quest| menu.completion_quest_ids().any(|id| id == quest)));
    for (region, own, other) in [(MENU_REGIONS[0], 12122, 21115), (MENU_REGIONS[1], 21115, 12122)] {
        assert!(menu.supports_region(region));
        assert_eq!(menu.permission_at(region, 110, &[own, 21237], &[], 40047), Some((MENU_DUNGEON, 1)));
        assert_eq!(menu.permission_at(region, 110, &[own, 21237, 21116], &[21117], 40047), Some((MENU_DUNGEON, 1)));
        assert_eq!(menu.permission_at(region, 109, &[own, 21237], &[], u32::MAX), None);
        assert_eq!(menu.permission_at(region, 110, &[own, 21237], &[], 40046), None);
        assert_eq!(menu.permission_at(region, 110, &[other, 21237], &[own], u32::MAX), None);
        assert_eq!(menu.permission_at(region, 110, &[own, other], &[21237], u32::MAX), None);
    }
    for region in [(174, 0), (78, 1), (168, 5)] {
        assert!(!menu.supports_region(region));
        assert_eq!(menu.permission_at(region, 110, &[12122, 21115, 21237], &[], u32::MAX), None);
    }
    let second = menu.entrances[1].take();
    assert!(menu.supports_region(MENU_REGIONS[0]));
    assert!(!menu.supports_region(MENU_REGIONS[1]));
    menu.entrances[1] = second;
    menu.entrances[0] = None;
    assert!(!menu.supports_region(MENU_REGIONS[0]));
    assert_eq!(menu.permission_at(MENU_REGIONS[1], 110, &[21115, 21237], &[], 40047), Some((MENU_DUNGEON, 1)));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地原生资源"]
fn v50_arbitrator_original_entrances_and_pillars() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let s = source(78, 0, 0);
    assert!(loader.configured(&s, &mut items).is_err());
    assert!(loader.arbitrator(&s, 2, &mut items).is_err());
    assert!(loader.arbitrator(&source(78, 0, 4), 0, &mut items).is_err());
    assert!(loader.arbitrator(&source(38, 2, 0), 0, &mut items).is_err());
    let mut wrong = source(78, 0, 0);
    wrong.id = 100003395;
    assert!(loader.arbitrator(&wrong, 0, &mut items).is_err());
    wrong = source(78, 0, 0);
    wrong.clear_experience = Some(1);
    assert!(loader.arbitrator(&wrong, 0, &mut items).is_err());
    for (town, area, quest) in [(78, 0, 12122), (174, 1, 21115)] {
        for (maze, leader) in [109015605, 109015606, 109015681, 109015791]
            .into_iter()
            .enumerate()
        {
            for difficulty in [0, 1] {
                let dungeon =
                    loader.arbitrator(&source(town, area, maze as u8), difficulty, &mut items)?;
                let rule = dungeon.arbitrator().unwrap();
                assert_eq!(dungeon.entrance.gate, 350);
                assert!(dungeon.allows_entry_with_fame(110, &[quest, 21237], &[], 40047));
                assert!(!dungeon.allows_entry_with_fame(110, &[21237], &[], 40047));
                assert!(!dungeon.allows_entry_with_fame(110, &[quest], &[], 40047));
                assert_eq!((dungeon.minimum_level, dungeon.minimum_fame), (110, 40047));
                assert_eq!(
                    dungeon.fatigue,
                    FatigueRule::Start {
                        minimum: Some(1),
                        cost: 12
                    }
                );
                assert_eq!(dungeon.designated_difficulty(), Some(difficulty));
                assert_eq!(rule.cost, 72);
                assert_eq!(
                    (
                        rule.gauge.quest,
                        rule.gauge.threshold,
                        rule.gauge.maximum,
                        rule.gauge.base
                    ),
                    (21237, 100, 200, 12)
                );
                assert_eq!(rule.gauge.steps(), [11, 12, 14, 17]);
                assert_eq!(rule.passes.len(), 47);
                assert_eq!(rule.passes.iter().filter(|p| p.fatigue_free).count(), 19);
                assert_eq!(rule.materials, [10345004, 10345005]);
                assert_eq!(
                    rule.passes
                        .iter()
                        .filter(|p| p.usable)
                        .map(|p| p.template)
                        .collect::<BTreeSet<_>>(),
                    BTreeSet::from([10343901, 10348515, 10349313, 10362221])
                );
                assert!(rule.passes.iter().all(|p| !p.fatigue_free || !p.usable));
                assert_eq!(dungeon.rooms.len(), 2);
                assert_eq!(dungeon.rooms[0].map, 100008761);
                let room = &dungeon.rooms[1];
                assert_eq!(room.map, 100008762 + maze as u32);
                assert_eq!(
                    (rule.pillar.map, rule.pillar.leader, rule.pillar.target),
                    (room.map, leader, 109016039)
                );
                assert_eq!(room.monsters.len(), 22);
                assert_eq!(room.monsters[20].template, leader);
                assert_eq!(room.monsters[21].template, 109016039);
                assert!(
                    room.monsters
                        .iter()
                        .all(|m| m.experience == 0 && m.drops.is_empty())
                );
                assert!(
                    dungeon.material_drops.is_none()
                        && dungeon.equipment_drops.is_none()
                        && dungeon.gold_drops.is_none()
                );
                assert_eq!(dungeon.clear_reward(difficulty), 0);
            }
        }
    }
    Ok(())
}

#[test]
fn arbitrator_gauge_checks_bounds_duplicate_and_invalid_rates() -> Result<()> {
    let sample = "[arbitrator guide line value] 30\n[arbitrator max value] 80\n\
                  [arbitrator quest index] 1\n[arbitrator base rising value] 3\n\
                  [arbitrator random rates]\n0.5 1 2\n[/arbitrator random rates]";
    let gauge = Gauge::parse(sample)?;
    assert_eq!(gauge.steps(), [2, 3, 6]);
    for invalid in [
        sample.replace("80", "20"),
        sample.replace("0.5", "0"),
        sample.replace("0.5", "NaN"),
        sample.replace("0.5 1 2", ""),
        sample.replace("[/arbitrator random rates]", ""),
        format!("{sample}\n[arbitrator base rising value] 6"),
    ] {
        assert!(Gauge::parse(&invalid).is_err());
    }
    Ok(())
}

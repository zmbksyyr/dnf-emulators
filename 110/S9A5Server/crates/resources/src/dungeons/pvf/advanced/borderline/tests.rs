use super::*;

#[test]
fn borderline_routes_refuse_partial_or_conflicting_rows() -> Result<()> {
    let s = "[warp object route]\n[id] 1\n[next grid]\n0 1 51\n0 2 52\n[/next grid]\n[/warp object route]\n[minimap preset]\n51 0 71\n52 1 72\n[/minimap preset]\n";
    let parse = |data: &str| stops(&text_fields(data)?, 1);
    assert_eq!(parse(s)?[1].maps, [72]);
    assert!(parse(&s.replace("0 2 52", "0 2")).is_err());
    assert!(parse(&s.replace("0 2 52", "0 2 51")).is_err());
    assert!(parse(&s.replace("52 1 72", "52 1")).is_err());
    assert!(parse(&s.replace("[/next grid]", "")).is_err());
    assert!(parse(&s.replace("[/warp object route]", "")).is_err());
    assert!(parse(&format!("{s}{s}")).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_borderline_six_routes_per_tier_keep_warps_and_targets() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut items = ItemCatalog::default();
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    for (tier, required) in [(0, 44872), (1, 51527), (2, 55034)] {
        let mut layouts = BTreeSet::new();
        for id in 1..=6 {
            let d = loader.borderline(tier, id, &mut items)?;
            let rules = d.borderline().unwrap();
            assert_eq!((d.id, d.town, d.area), (100003694, 199, 2));
            assert_eq!((rules.recruiting.town, rules.recruiting.area), (199, 1));
            assert_eq!((rules.channel, rules.channel_fame), (95, 44872));
            assert_eq!((rules.guide_level, rules.guide_quest), (110, 22599));
            assert!(rules.meets_guide_conditions(110, &[22599]));
            assert!(!rules.meets_guide_conditions(109, &[22599]));
            assert!(!rules.meets_guide_conditions(110, &[22600]));
            assert_eq!(
                (rules.join_quest, rules.fatigue, rules.limit_seconds),
                (22600, 30, 1800)
            );
            assert_eq!((rules.weekly_entries, rules.weekly_rewards), (3, 1));
            assert_eq!(
                (rules.route, d.designated_difficulty(), d.minimum_fame),
                (id, Some(tier), required)
            );
            assert!(
                d.matches_selection(0) && d.matches_selection(371) && !d.matches_selection(353)
            );
            assert!(d.allows_entry_with_fame(110, &[22599, 22600], &[], required));
            assert!(!d.allows_entry_with_fame(110, &[22599], &[22600], required));
            assert!(!d.allows_entry_with_fame(109, &[22599, 22600], &[], required));
            assert!(!d.allows_entry_with_fame(110, &[22599, 22600], &[], required - 1));
            assert_eq!(d.rooms.len(), 12);
            assert_eq!(d.rooms[0].map, 100010771);
            assert_eq!(d.rooms[1].map, 100010758);
            assert_eq!(d.rooms[11].map, 100010756);
            assert!(layouts.insert(d.rooms.iter().map(|r| r.map).collect::<Vec<_>>()));
            assert_eq!(d.clear_reward(tier), 0);
            assert!(
                d.gold_drops.is_none() && d.material_drops.is_none() && d.equipment_drops.is_none()
            );
            for i in 0..d.rooms.len() {
                for (j, target) in d.rooms.iter().enumerate() {
                    assert_eq!(d.destination(i, target.cell), (i + 1 == j).then_some(j));
                }
            }
        }
        assert_eq!(layouts.len(), 6);
    }
    for (tier, id) in [(3, 1), (u8::MAX, 1), (0, 0), (0, 7)] {
        assert!(loader.borderline(tier, id, &mut items).is_err());
    }
    let source = PvfDungeon {
        id: 100003694,
        town: 199,
        area: 2,
        maze: 0,
        selection: 0,
        drops: Default::default(),
        clear_experience: None,
    };
    assert_eq!(
        loader
            .configured(&source, &mut items)
            .err()
            .unwrap()
            .to_string(),
        "异面边界需要专用入口"
    );
    Ok(())
}

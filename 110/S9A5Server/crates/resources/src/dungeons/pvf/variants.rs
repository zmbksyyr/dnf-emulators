use super::super::entrance::ordinary_circulation;
use super::*;

#[test]
fn circulation_requires_the_normal_designation_and_no_other_selector() {
    let number = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let enabled = [number(1)];
    let normal = [number(0)];
    let fields: [(&str, &[Token]); 5] = [
        ("[circulation dungeon]", &enabled),
        ("[difficulty]", &normal),
        ("[designate dungeon difficulty]", &normal),
        ("[maze info]", &[]),
        ("[maze info]", &[]),
    ];
    assert!(ordinary_circulation(&fields));
    assert!(!ordinary_circulation(&fields[1..]));
    let mut changed = fields;
    changed[2].1 = &enabled;
    assert!(!ordinary_circulation(&changed));
    for tag in [
        "[difficulty]",
        "[difficulty level]",
        "[circulation dungeon]",
        "[designate dungeon difficulty]",
        "[difficulty maze]",
        "[difficulty random maze]",
        "[difficulty another dungeon]",
        "[quest connection]",
        "[tutorial dungeon]",
        "[enter limit anti evil]",
        "[required item]",
        "[tournament dungeon]",
    ] {
        let mut blocked = fields.to_vec();
        // 选择条件可能位于所有迷宫之后，不能只看头部。
        blocked.push((tag, &enabled));
        assert!(!ordinary_circulation(&blocked), "{tag}");
    }
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_circulation_discovers_each_ordinary_maze_and_preserves_its_gate() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut items = ItemCatalog::parse(b"[]")?;
    let mut prep = Preparation::default();
    let mut routes = BTreeMap::new();
    super::super::entrance::discover(
        &mut archive,
        &mut None,
        false,
        |arc, source, rules, fields, _| {
            if !matches!(
                (source.id, source.town, source.area),
                (7151, 9, 1) | (7153, 14, 2)
            ) {
                return;
            }
            let route = SoloDungeon::read_pvf(
                arc,
                &source,
                &mut items,
                &mut prep,
                None,
                rules,
                Some(fields),
            )
            .unwrap();
            assert!(routes.insert((route.id, route.maze), route).is_none());
        },
    )?;
    assert_eq!(routes.len(), 6);
    for maze in 0..3 {
        let gated = &routes[&(7151, maze)];
        assert!(gated.matches_selection(15));
        assert!(!gated.allows_entry(110, &[], &[]));
        assert!(!gated.allows_entry(110, &[3587], &[]));
        assert!(!gated.allows_entry(110, &[3554], &[]));
        assert!(gated.allows_entry(110, &[3554, 3587], &[]));
        let plain = &routes[&(7153, maze)];
        assert!(plain.matches_selection(19));
        assert!(!plain.allows_entry(110, &[], &[]));
        assert!(!plain.allows_entry(74, &[3697], &[]));
        assert!(plain.allows_entry(75, &[3697], &[]));
        assert_eq!(plain.maximum_difficulty(), 0);
        assert_eq!(plain.story_quest(), None);
        assert_eq!((plain.rooms.len(), plain.rooms[0].map), (9, 311260));
        assert!(plain.shares_circulation(&routes[&(7153, 0)]));
        assert!(!plain.shares_circulation(gated));
    }
    Ok(())
}

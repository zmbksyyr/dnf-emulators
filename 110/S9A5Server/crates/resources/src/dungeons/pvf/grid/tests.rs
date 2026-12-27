use super::*;

fn number(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn text(kind: u8, value: &str) -> Token {
    Token {
        kind,
        value: 0,
        text: Some(value.into()),
    }
}

#[test]
fn ordinary_candidates_require_enabled_normal_and_no_special_mode() {
    let levels = [1, 1, 1, 0, 0].map(number);
    let ordinary_levels = ("[difficulty level]", levels.as_slice());
    assert!(ordinary(&[ordinary_levels]));
    assert!(!ordinary(&[(
        "[difficulty level]",
        &[0, 1, 1, 0, 0].map(number)
    )]));
    for flag in [
        "[inferno dungeon]",
        "[curse of bloodyfruit dungeon]",
        "[linked dungeon]",
        "[difficulty another dungeon]",
        "[designate dungeon difficulty]",
        "[select dungeon normal disable]",
        "[enter limit anti evil]",
        "[required item]",
    ] {
        assert!(
            !ordinary(&[ordinary_levels, (flag, &[number(1)])]),
            "{flag}"
        );
    }
}

#[test]
fn ordinary_fame_requires_explicit_consistent_normal_zero() {
    let tag = |name: &str| text(3, name);
    let block = |id, fame| {
        vec![
            tag("[specific info]"),
            tag("[dungeon index]"),
            number(id),
            tag("[difficult]"),
            text(6, "normal"),
            number(fame),
            text(6, "expert"),
            number(300),
            tag("[/difficult]"),
            tag("[story mode difficult]"),
            text(6, "normal"),
            number(0),
            tag("[/story mode difficult]"),
            tag("[/specific info]"),
        ]
    };
    let mut rows = block(86, 0);
    rows.extend(block(87, 1));
    for scope in ["[mode]", "[channel kind]"] {
        let mut scoped = block(87, 0);
        scoped.insert(1, tag(scope));
        rows.extend(scoped);
    }
    let mut incomplete = block(92, 0);
    incomplete.pop();
    rows.extend(incomplete);
    assert_eq!(normal_without_fame(&rows), BTreeSet::from([86]));
    rows.extend(block(86, 1));
    assert!(normal_without_fame(&rows).is_empty());
    let mut conflict = block(86, 0);
    conflict.splice(6..6, [text(6, "normal"), number(1)]);
    assert!(normal_without_fame(&conflict).is_empty());
    conflict[6] = text(6, "all");
    assert!(normal_without_fame(&conflict).is_empty());
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_ordinary_candidates_reject_special_routes_and_invalid_first_choices() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let list = archive.shared_list("list/dungeon.lst")?;
    for id in [1, 2, 7527, 7530, 7533, 7539, 7542, 9700, 100000630] {
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&id]))?;
        assert!(
            !ordinary(&sections(&tokens).collect::<Vec<_>>()),
            "副本 {id}"
        );
    }

    let mut items = ItemCatalog::default();
    let mut preparation = Preparation::default();
    for (id, tag, offset, value) in [
        (86, "[map specification]", 3, i32::MAX),
        (86, "[map specification]", 4, -1),
        (92, "[start map]", 0, 250),
        (92, "[start map]", 2, -1),
    ] {
        let source = PvfDungeon {
            id,
            town: 9,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let rules = Rules::load(&mut archive, &source, &mut None)?;
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&(id as i32)]))?;
        let mut fields = sections(&tokens).collect::<Vec<_>>();
        let at = fields
            .iter()
            .position(|(key, row)| *key == tag && !row.is_empty())
            .unwrap();
        let mut row = fields[at].1.to_vec();
        row[offset].value = value;
        fields[at].1 = &row;
        assert!(
            SoloDungeon::read_pvf(
                &mut archive,
                &source,
                &mut items,
                &mut preparation,
                None,
                rules,
                Some(&fields),
            )
            .is_err(),
            "副本 {id} 的 {tag} 第 {offset} 项"
        );
    }
    Ok(())
}

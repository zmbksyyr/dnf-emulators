use super::*;

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_ordinary_actor_requirements() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let list = archive.shared_list("list/dungeon.lst")?;
    let mut cache = None;
    for id in [
        17, 21, 24, 34, 40, 42, 43, 53, 80, 81, 82, 83, 85, 89, 102, 141,
    ] {
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&(id as i32)]))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        require_normal(&mut archive, &mut cache, id, &fields)
            .with_context(|| format!("副本 {id} 普通档"))?;
        let marked = fields
            .iter()
            .any(|(tag, _)| *tag == "[enter limit anti evil]");
        let rule = cache.as_ref().unwrap().get(&id).copied();
        if matches!(id, 17 | 21 | 24) {
            assert_eq!((marked, rule), (false, None));
            assert!(field(&fields, "[difficulty level]").is_empty());
            assert_eq!(field(&fields, "[difficulty size]"), [number(1)]);
            assert_eq!(
                field(&fields, "[designate dungeon difficulty]"),
                [number(0)]
            );
        } else {
            assert_eq!((marked, rule), (true, Some(Some(0))), "副本 {id}");
        }
    }
    Ok(())
}

fn number(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

#[test]
fn ordinary_multiple_bosses_require_final_combat_targets() -> Result<()> {
    let items = ItemCatalog::default();
    let dungeon = SoloDungeon::parse(
        br#"{"id":991,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":1101,"monsters":[{"ordinal":1,"template":7,"level":1}]},
        {"cell":[1,0],"map":1102,"monsters":[
            {"ordinal":1,"template":8,"level":1,"boss":true},
            {"ordinal":2,"template":8,"level":1,"boss":true}]}]}"#,
        &items,
    )?;
    let mut early = dungeon.clone();
    Arc::make_mut(&mut early.rooms[0]).monsters[0].boss = true;
    assert!(early.validate(&items).is_err());
    let mut missing = dungeon.clone();
    for actor in &mut Arc::make_mut(&mut missing.rooms[1]).monsters {
        actor.boss = false;
    }
    assert!(missing.validate(&items).is_err());
    let mut display = dungeon.clone();
    for actor in &mut Arc::make_mut(&mut display.rooms[1]).monsters {
        actor.nonblocking = true;
    }
    assert!(display.validate(&items).is_err());
    let mut scripted = dungeon.clone();
    Arc::make_mut(&mut scripted.rooms[1]).monsters[1].cinematic_retirement = true;
    assert!(scripted.validate(&items).is_err());
    let mut retirements = dungeon;
    Arc::make_mut(&mut retirements.rooms[1])
        .boss_retirements
        .push(1);
    assert!(retirements.validate(&items).is_err());
    Ok(())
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
    let one = ("[difficulty size]", &[number(1)][..]);
    let two = ("[difficulty size]", &[number(2)][..]);
    assert!(ordinary(&[one]));
    assert!(!ordinary(&[]));
    assert!(!ordinary(&[two]));
    assert!(!ordinary(&[one, two]));
    assert!(!ordinary(&[
        one,
        ("[difficulty level]", &[0, 1, 1, 0, 0].map(number))
    ]));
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
fn ordinary_fame_requires_explicit_consistent_normal_value() {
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
    rows.extend(block(87, 1));
    for scope in ["[worldmap index]", "[wolrdmap index]"] {
        let mut world = block(100002950, 4176);
        world.splice(1..1, [tag(scope), number(324)]);
        assert_eq!(read_normal_fame(&world)[&100002950], Some(4176));
    }
    for scope in ["[mode]", "[channel kind]", "[channel enter min fame]"] {
        let mut scoped = block(87, 0);
        scoped.splice(1..1, [tag(scope), number(1)]);
        assert!(read_normal_fame(&scoped).is_empty(), "{scope}");
        rows.extend(scoped);
    }
    let mut incomplete = block(92, 0);
    incomplete.pop();
    rows.extend(incomplete);
    assert_eq!(
        read_normal_fame(&rows),
        BTreeMap::from([(86, Some(0)), (87, Some(1)), (92, None)])
    );
    rows.extend(block(86, 1));
    assert_eq!(read_normal_fame(&rows)[&86], None);
    let mut conflict = block(86, 0);
    conflict.splice(6..6, [text(6, "normal"), number(1)]);
    assert_eq!(read_normal_fame(&conflict)[&86], None);
    conflict[6] = text(6, "all");
    assert_eq!(read_normal_fame(&conflict)[&86], None);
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

    // 86 声明准入标记，154 没有。两图都不能越过已知非零或歧义的普通名望。
    for (id, marked) in [(86, true), (154, false)] {
        let tokens = archive.read_tokens(&resource_path("dungeon", &list[&(id as i32)]))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let mut cache = Some(BTreeMap::new());
        assert_eq!(
            require_normal(&mut archive, &mut cache, id, &fields).is_err(),
            marked
        );
        cache.as_mut().unwrap().insert(id, None);
        assert!(require_normal(&mut archive, &mut cache, id, &fields).is_err());
        cache.as_mut().unwrap().insert(id, Some(4176));
        assert!(require_normal(&mut archive, &mut cache, id, &fields).is_err());
        assert_eq!(
            normal_requirement(&mut archive, &mut cache, id, &fields)?,
            4176
        );
        cache.as_mut().unwrap().insert(id, Some(0));
        require_normal(&mut archive, &mut cache, id, &fields)?;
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

use super::*;

#[test]
fn ispins_channel_fame_rejects_other_scopes_and_conflicts() -> Result<()> {
    let tag = |key: &str| Token {
        kind: 3,
        value: 0,
        text: Some(key.into()),
    };
    let number = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let word = |key: &str| Token {
        kind: 6,
        value: 0,
        text: Some(key.into()),
    };
    let valid = vec![
        tag("[specific info]"),
        tag("[dungeon index]"),
        number(9),
        tag("[channel kind]"),
        number(81),
        tag("[channel enter min fame]"),
        number(20),
        tag("[difficult]"),
        word("all"),
        number(20),
        tag("[/difficult]"),
        tag("[/specific info]"),
    ];
    let candidates = BTreeSet::from([9]);
    assert_eq!(channel_fame(&valid, 81, &candidates)?, 20);
    assert!(channel_fame(&valid, 82, &candidates).is_err());
    assert!(channel_fame(&valid, 81, &BTreeSet::from([10])).is_err());
    assert!(channel_fame(&valid[..11], 81, &candidates).is_err());
    let mut wrong = valid.clone();
    wrong[9] = number(21);
    assert!(channel_fame(&wrong, 81, &candidates).is_err());
    for scope in ["[mode]", "[worldmap index]", "[wolrdmap index]"] {
        let mut scoped = valid.clone();
        scoped.splice(5..5, [tag(scope), number(15)]);
        assert!(channel_fame(&scoped, 81, &candidates).is_err());
    }
    let mut duplicate = valid.clone();
    duplicate.extend(valid);
    assert!(channel_fame(&duplicate, 81, &candidates).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn v50_ispins_entrance_links_actual_channel_areas_quest_and_four_dungeons() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let entry = loader.ispins_entrance()?.unwrap();
    assert_eq!(
        (
            entry.recruiting.town,
            entry.recruiting.area,
            entry.recruiting.x,
            entry.recruiting.y
        ),
        (146, 1, 815, 328)
    );
    assert_eq!(
        (
            entry.waiting.town,
            entry.waiting.area,
            entry.waiting.x,
            entry.waiting.y
        ),
        (146, 2, 587, 369)
    );
    assert_eq!(
        (entry.worldmap, entry.minimum_level, entry.minimum_fame),
        (330, 110, 33043)
    );
    assert_eq!(
        (
            entry.guide.channel,
            entry.guide.guide_dungeon,
            entry.guide.quest
        ),
        (81, 100003223, 13763)
    );
    assert_eq!(
        entry.candidates,
        BTreeSet::from([100002985, 100002986, 100002987, 100002988])
    );
    assert_eq!(entry.area(81, 146, 1), Some(Area::Recruiting));
    assert_eq!(entry.area(81, 146, 2), Some(Area::Waiting));
    for (channel, town, area) in [(81, 146, 0), (81, 146, 3), (84, 146, 1), (81, 160, 2)] {
        assert_eq!(entry.area(channel, town, area), None);
    }
    assert!(entry.meets_requirements(110, &[13763], 33043));
    assert!(entry.meets_requirements(110, &[13763], 38244));
    assert!(!entry.meets_requirements(110, &[13714], 33043));
    assert!(!entry.meets_requirements(110, &[13763], 33042));
    assert!(!entry.meets_requirements(109, &[13763], 33043));
    assert!(entry.guide.matches_navigation(81, 146, 1));
    assert!(!entry.guide.matches_navigation(81, 146, 2));

    for id in &entry.candidates {
        let paths = loader.archive.shared_list("list/dungeon.lst")?;
        let tokens = loader
            .archive
            .read_tokens(&resource_path("dungeon", &paths[&i32::try_from(*id)?]))?;
        assert!(super::super::dedicated(
            &sections(&tokens).collect::<Vec<_>>()
        ));
    }
    let ordinary = PvfDungeon {
        id: 100002985,
        town: 146,
        area: 2,
        selection: 0,
        maze: 0,
        drops: Default::default(),
        clear_experience: None,
    };
    assert!(
        loader
            .configured(&ordinary, &mut ItemCatalog::default())
            .is_err()
    );
    Ok(())
}

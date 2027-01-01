use super::*;

#[test]
fn gaebolg_channel_requirements_and_stage_directory_reject_conflicting_fields() -> Result<()> {
    let channel = "[channel]\n[type] 88\n[quest index] 9\n[limit level] 110\n[/channel]";
    assert_eq!(channel_requirements(&text_fields(channel)?, 88)?, (110, 9, None));
    assert!(channel_requirements(&text_fields(channel)?, 89).is_err());
    assert!(channel_requirements(&text_fields(&channel.replace("[/channel]", ""))?, 88).is_err());
    assert!(channel_requirements(&text_fields(&format!("{channel}\n{channel}"))?, 88).is_err());
    assert!(
        channel_requirements(
            &text_fields(
                &channel.replace("[limit level] 110", "[limit level] 110\n[limit level] 100")
            )?,
            88
        )
        .is_err()
    );

    let stage = "[stage dungeon]\n10 1 0 50 X Y\n11 1 0 51 X Y\n12 1 1 52 X Y\n13 0 0 0 X Y\n[/stage dungeon]";
    assert_eq!(
        stage_dungeons(&text_fields(stage)?, 10, 13)?,
        BTreeSet::from([10, 11, 12, 13])
    );
    assert!(stage_dungeons(&text_fields(stage)?, 11, 13).is_err());
    assert!(stage_dungeons(&text_fields(stage)?, 10, 12).is_err());
    assert!(stage_dungeons(&text_fields(&stage.replace("11 1", "10 1"))?, 10, 13).is_err());
    assert!(
        stage_dungeons(
            &text_fields(&stage.replace("12 1 1 52 X Y", "12 1 1 52 X"))?,
            10,
            13
        )
        .is_err()
    );
    Ok(())
}

#[test]
fn gaebolg_channel_fame_requires_the_same_dungeon_and_scope() -> Result<()> {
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
        number(88),
        tag("[channel enter min fame]"),
        number(20),
        tag("[difficult]"),
        word("all"),
        number(20),
        tag("[/difficult]"),
        tag("[/specific info]"),
    ];
    assert_eq!(channel_fame(&valid, 88, 9)?, 20);
    assert!(channel_fame(&valid, 87, 9).is_err());
    assert!(channel_fame(&valid, 88, 10).is_err());
    let mut wrong = valid.clone();
    wrong[9] = number(21);
    assert!(channel_fame(&wrong, 88, 9).is_err());
    for scope in ["[mode]", "[worldmap index]", "[wolrdmap index]"] {
        let mut scoped = valid.clone();
        scoped.splice(5..5, [tag(scope), number(15)]);
        assert!(channel_fame(&scoped, 88, 9).is_err());
    }
    let mut duplicate = valid.clone();
    duplicate.extend(valid);
    assert!(channel_fame(&duplicate, 88, 9).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn v50_gaebolg_entrance_links_native_channel_areas_tasks_and_special_dungeons() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let entry = loader.gaebolg_entrance()?.unwrap();
    assert_eq!(
        (
            entry.channel,
            entry.quest,
            entry.minimum_level,
            entry.minimum_fame
        ),
        (88, 21245, 110, 31489)
    );
    assert_eq!(
        (
            entry.recruiting.town,
            entry.recruiting.area,
            entry.recruiting.x,
            entry.recruiting.y
        ),
        (170, 1, 700, 280)
    );
    assert_eq!(
        (
            entry.waiting.town,
            entry.waiting.area,
            entry.waiting.x,
            entry.waiting.y
        ),
        (170, 2, 600, 200)
    );
    assert_eq!(
        (entry.worldmap, entry.count_dungeon, entry.reward_dungeon),
        (355, 100003322, 100003325)
    );
    assert_eq!(
        entry.stage_dungeons,
        BTreeSet::from([100003322, 100003323, 100003324, 100003325])
    );
    assert_eq!(
        entry.world_dungeons,
        BTreeSet::from([100003321, 100003322, 100003323, 100003324, 100003325])
    );
    assert_eq!(entry.area(88, 170, 1), Some(Area::Recruiting));
    assert_eq!(entry.area(88, 170, 2), Some(Area::Waiting));
    for (channel, town, area) in [(88, 170, 0), (91, 170, 1), (88, 146, 2), (88, 170, 3)] {
        assert_eq!(entry.area(channel, town, area), None);
    }
    assert!(entry.meets_requirements(110, &[21245], 31489));
    assert!(!entry.meets_requirements(109, &[21245], 31489));
    assert!(!entry.meets_requirements(110, &[21245], 31488));
    assert!(!entry.meets_requirements(110, &[21244, 21246], 31489));
    assert!(entry.guide.matches_navigation(88, 170, 1));
    assert!(!entry.guide.matches_navigation(88, 170, 2));

    let paths = loader.archive.shared_list("list/dungeon.lst")?;
    for id in &entry.world_dungeons {
        let tokens = loader
            .archive
            .read_tokens(&resource_path("dungeon", &paths[&i32::try_from(*id)?]))?;
        assert!(super::super::dedicated(
            &sections(&tokens).collect::<Vec<_>>()
        ));
    }
    let ordinary = PvfDungeon {
        id: 100003322,
        town: 170,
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

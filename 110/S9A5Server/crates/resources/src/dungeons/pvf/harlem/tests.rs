use super::*;

fn source(id: u32) -> PvfDungeon {
    PvfDungeon {
        id,
        town: 54,
        area: 2,
        selection: 0,
        maze: 0,
        drops: Default::default(),
        clear_experience: None,
    }
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_harlem_gate_daily_schedule_and_free_card() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let schedule = AssaultSchedule::load(&mut archive)?;
    for (day, mission) in [7326, 7320, 7321, 7323, 7324, 7325, 7326]
        .into_iter()
        .enumerate()
    {
        assert_eq!(schedule.missions(7327, day as u8), [mission]);
        assert_eq!(
            schedule.missions(7300, day as u8),
            [7328, 7330, 7332, 7334, 7336]
        );
    }
    assert!(schedule.missions(7304, 1).is_empty() && schedule.missions(7327, 7).is_empty());
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let mut items = ItemCatalog::default();
    for id in [530, 7300, 7327, 7328] {
        assert!(
            loader.configured(&source(id), &mut items).is_err(),
            "副本 {id} 不可直接按普通图发布"
        );
    }
    let dawn = loader
        .daybreak(&source(530), &mut items)
        .context("黎明裂缝")?;
    let rule = dawn.harlem().unwrap();
    assert_eq!((rule.difficulty, rule.minimum_fame), (3, 3748));
    assert_eq!(rule.mode, Mode::Daybreak { daily_limit: 2 });
    assert_eq!((rule.ticket.template, rule.ticket.quantity), (10161610, 20));
    assert!(dawn.matches_selection(49));
    assert!(!dawn.allows_entry(95, &[6082], &[]));
    assert!(!dawn.allows_entry(95, &[5935], &[]));
    assert!(!dawn.allows_entry(94, &[5935, 6082], &[]));
    assert!(dawn.allows_entry(95, &[5935, 6082], &[]));
    assert!(dawn.allows_difficulty(3) && !dawn.allows_difficulty(0));
    assert!(loader.daybreak(&source(7328), &mut items).is_err());
    let mut invalid = source(530);
    invalid.clear_experience = Some(1);
    assert!(loader.daybreak(&invalid, &mut items).is_err());
    invalid = source(530);
    invalid.area = 1;
    assert!(loader.daybreak(&invalid, &mut items).is_err());

    for (id, parent, day) in [
        (7320, 7300, 1),
        (7320, 7327, 2),
        (7300, 7300, 1),
        (7328, 7327, 0),
    ] {
        assert!(
            loader
                .assault(&source(id), parent, day, &mut items)
                .is_err()
        );
    }
    let mission = loader
        .assault(&source(7328), 7300, 1, &mut items)
        .context("突击任务")?;
    assert!(!mission.allows_entry(95, &[], &[]));
    assert!(mission.allows_entry(95, &[5935], &[]));
    let rule = mission.harlem().unwrap();
    assert_eq!((rule.difficulty, rule.minimum_fame), (0, 3748));
    assert_eq!((rule.ticket.template, rule.ticket.quantity), (10161610, 10));
    let Mode::Assault {
        parent: 7300,
        weekday: 1,
        hidden: false,
        card,
    } = &rule.mode
    else {
        panic!("突击父图错误")
    };
    for (roll, quantity) in [
        (0, 25),
        (49_999, 25),
        (50_000, 35),
        (249_999, 35),
        (250_000, 45),
        (749_999, 45),
        (750_000, 55),
        (989_999, 55),
        (990_000, 100),
        (999_999, 100),
    ] {
        assert_eq!(
            card.reward(roll)?,
            RewardItem {
                template: 10305786,
                quantity
            }
        );
    }
    assert!(card.reward(1_000_000).is_err());
    Ok(())
}

#[test]
fn harlem_free_card_rejects_mixed_or_invalid_award_tables() -> Result<()> {
    let num = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let keys = [1, 0, 1, 1, 1, 1, 0, 0, 2, 0, 1, 2].map(num);
    let first = [1, 5, 1_000_000, 7].map(num);
    let parse = |second: &[Token]| {
        FreeCard::parse(
            5,
            10,
            &keys,
            &[
                ("[static table]", &[]),
                ("[table]", &first),
                ("[table]", second),
                ("[/static table]", &[]),
            ],
        )
    };
    assert_eq!(
        parse(&[2, 5, 1_000_000, 7].map(num))?.reward(0)?.quantity,
        7
    );
    for row in [
        [2, 5, 1_000_000, 6],
        [2, 5, 1_000_000, 11],
        [2, 6, 1_000_000, 7],
        [2, 5, 999_999, 7],
        [1, 5, 1_000_000, 7],
    ] {
        assert!(parse(&row.map(num)).is_err());
    }
    Ok(())
}

#[test]
#[ignore = "需要 V50 S9A5_PVF_INPUT"]
fn v50_harlem_storm_lane_table_has_no_registered_destination() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let list = archive.shared_list("list/dungeon.lst")?;
    let raw = archive.read_tokens("etc/dungeonetc/stormlane.etc")?;
    let fields = sections(&raw).collect::<Vec<_>>();
    for (tag, count) in [("[dungeon info]", 132), ("[hidden dungeon info]", 12)] {
        let (rows, tail) = values(&fields, tag)?.as_chunks::<2>();
        assert!(tail.is_empty());
        assert_eq!(rows.len(), count);
        assert!(rows.iter().all(|[d, id]| d.value == 4
            && positive(id).is_some()
            && !list.contains_key(&id.value)));
    }
    assert!(!archive.shared_list("list/quest.lst")?.contains_key(&12172));
    Ok(())
}

use super::*;

#[test]
fn adventure_experience_uses_only_the_account_level_at_clear() -> anyhow::Result<()> {
    use crate::AccountId;
    use game::dungeons::benefits::{Grant, Schedule};
    use resources::dungeons::ExperienceTables;
    use serde_json::json;

    let mut tables = ExperienceTables::default();
    tables.adventure.extend([(2, 1000), (3, 1500)]);
    let mut grants = json!([
        {"account_id":801,"kind":"adventure","tier":2,"starts_at":5,"expires_at":10},
        {"account_id":801,"kind":"adventure","tier":3,"starts_at":10,"expires_at":20}
    ]);
    let load = |entries| {
        let grants: Vec<Grant> = serde_json::from_value(entries)?;
        Schedule::new(&grants, &tables)
    };
    let schedule = load(grants.clone())?;
    let level = |account, role, at| schedule.at(AccountId(account), role, at).adventure_level;
    assert_eq!(level(801, 1, 10), Some(3));
    assert_eq!(level(801, 2, 9), Some(2));
    assert_eq!(level(801, 1, 9), Some(2));
    assert_eq!(level(802, 1, 9), None);
    assert_eq!(level(801, 1, 20), None);
    grants[0]["tier"] = json!(4);
    assert!(load(grants.clone()).is_err());
    grants[0]["tier"] = json!(2);
    grants[0]["character_id"] = json!(1);
    assert!(load(grants).is_err());
    Ok(())
}

#[test]
fn dungeon_benefit_windows_use_event_time_and_roll_back_failed_settlement() -> anyhow::Result<()> {
    use game::{
        Repository,
        dungeons::benefits::{Grant, Schedule},
    };

    let dungeon =
        std::env::temp_dir().join(format!("s9a5-benefit-window-{}.json", std::process::id()));
    let database = dungeon.with_extension("sqlite");
    std::fs::write(
        &dungeon,
        br#"{"id":997,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":1101,"monsters":[
            {"ordinal":1,"template":7301,"level":1},
            {"ordinal":2,"template":7302,"level":1,"boss":true}]}]}"#,
    )?;
    let mut app = App::fixture_from_config(&Config {
        database: database.clone(),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Default::default()
    })?;
    std::fs::remove_file(dungeon)?;
    app.resources.catalog.experience = (0..110).map(|level| level * 1000).collect();
    let route = &mut app.resources.solo_dungeons.get_mut(&997).unwrap()[0];
    route.clear_experience = 500;
    let monsters = &mut std::sync::Arc::make_mut(&mut route.rooms[0]).monsters;
    monsters[0].experience = 100;
    monsters[1].experience = 200;
    app.resources.experience.growth.insert(84, 2000);
    app.resources.experience.adventure.insert(2, 1000);
    app.resources
        .experience
        .premium
        .extend([(7, 1750), (56, 500)]);
    let account = app.db.account_id().0;
    let grants: Vec<Grant> = serde_json::from_value(serde_json::json!([
        {"account_id":account,"kind":"growth_contract","tier":84,"starts_at":101,"expires_at":102},
        {"account_id":account,"character_id":2,"kind":"growth_contract","tier":84,"starts_at":102,"expires_at":103},
        {"account_id":account+1,"kind":"growth_contract","tier":84,"starts_at":102,"expires_at":103},
        {"account_id":account,"character_id":1,"kind":"pc_room","tier":7,"starts_at":101,"expires_at":103},
        {"account_id":account,"kind":"adventure","tier":2,"starts_at":102,"expires_at":103},
        {"account_id":account,"kind":"black_diamond","tier":56,"starts_at":102,"expires_at":103}
    ]))?;
    let schedule = Schedule::new(&grants, &app.resources.experience)?;
    app.set_dungeon_benefits(move |account, character, at| schedule.at(account, character, at));

    let (mut session, _) = login(&app, 11, 0);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&997u32.to_le_bytes());
    app.dispatch(&mut session, 15, &[0; 4], 100)?;
    app.dispatch(&mut session, 16, &entry, 100)?;
    app.dispatch(&mut session, 37, &[], 100)?;
    for (index, at) in [(0, 101), (1, 102)] {
        let key = session.solo.as_ref().unwrap().keys()[index];
        let mut death = u32::from(key).to_le_bytes().to_vec();
        death.extend(1u16.to_le_bytes());
        app.dispatch(&mut session, 39, &death, at)?;
        app.dispatch(&mut session, 39, &death, at)?;
    }
    // 成长契约只覆盖首击，网吧奖励只取清场一击。
    let checkpoint = session.solo.clone();
    assert_eq!(app.db.get(1)?.experience, Some(355));
    let sql = rusqlite::Connection::open(&database)?;
    sql.execute_batch(
        "CREATE TRIGGER fail_benefit AFTER UPDATE OF state ON solo_runs
         BEGIN SELECT RAISE(ABORT,'benefit rollback'); END;",
    )?;
    let error = app.dispatch(&mut session, 46, &[], 103).unwrap_err();
    assert!(format!("{error:#}").contains("benefit rollback"));
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.solo_run(1, 997)?, checkpoint);
    assert_eq!(app.db.get(1)?.experience, Some(355));
    sql.execute_batch("DROP TRIGGER fail_benefit")?;
    let paid = app.dispatch(&mut session, 46, &[], 104)?;
    let result = &paid.iter().find(|packet| packet.id == 35).unwrap().body;
    assert_eq!(
        (u32at(result, 85)?, u32at(result, 29)?, u32at(result, 25)?),
        (20, 35, 25)
    );
    assert_eq!((u32at(result, 41)?, u32at(result, 189)?), (50, 50));
    assert_eq!(app.db.get(1)?.experience, Some(930));
    app.set_dungeon_benefits(|_, _, _| panic!("结算重发不能重取权益"));
    assert_eq!(app.dispatch(&mut session, 46, &[], 105)?, paid);
    assert_eq!(app.db.get(1)?.experience, Some(930));
    drop(sql);
    drop(app);
    std::fs::remove_file(database)?;
    Ok(())
}

#[test]
fn solo_kill_awards_experience_and_quest_progress_in_one_checkpoint() {
    use game::Repository;

    const ID: u32 = 998;
    let dir = std::env::temp_dir().join(format!("s9a5-kill-exp-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let database = dir.join("kill.sqlite");
    let catalog_file = dir.join("catalog.json");
    let dungeon = dir.join("dungeon.json");
    let milestones = dir.join("milestones.json");
    let mut catalog: resources::Catalog =
        serde_json::from_slice(include_bytes!("../../../../../resources/catalog.json")).unwrap();
    catalog.experience = (0..110).map(|step| step * 100).collect();
    std::fs::write(&catalog_file, serde_json::to_vec(&catalog).unwrap()).unwrap();
    std::fs::write(
        &dungeon,
        br#"{"id":998,"town":39,"area":0,"rooms":[
        {"cell":[0,0],"map":1100,"monsters":[{"ordinal":1,"template":7300,"level":1},
            {"ordinal":2,"template":7301,"level":1,"boss":true}]}]}"#,
    )
    .unwrap();
    std::fs::write(
        &milestones,
        br#"[{"id":15,"name":"Boss","target":1,"client_quest":35015,"gold":1,
        "solo":{"kind":"kill","dungeon":998,"monster":7301}}]"#,
    )
    .unwrap();
    let mut app = App::fixture_from_config(&Config {
        database: database.clone(),
        catalog: Some(catalog_file.clone()),
        milestones: Some(milestones.clone()),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Config::default()
    })
    .unwrap();
    let room = &mut app.resources.solo_dungeons.get_mut(&ID).unwrap()[0].rooms[0];
    for actor in &mut std::sync::Arc::make_mut(room).monsters {
        actor.experience = 250;
    }
    let (mut session, _) = login(&app, 11, 0);
    let mut quest = 31u16.to_le_bytes().to_vec();
    quest.extend(35015u16.to_le_bytes());
    app.dispatch(&mut session, 31, &quest, 100).unwrap();
    app.dispatch(&mut session, 15, &[0; 4], 100).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&ID.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 100).unwrap();
    app.dispatch(&mut session, 37, &[], 101).unwrap();
    let report = |index, owner: u16| {
        let mut body = u32::from(session.solo.as_ref().unwrap().keys()[index])
            .to_le_bytes()
            .to_vec();
        body.extend(owner.to_le_bytes());
        body
    };
    // 只有明确标为 7 的撤场回执不发奖励，普通匿名死亡仍计入击杀。
    let mut retirement = report(0, u16::MAX);
    retirement.resize(70, 0);
    retirement[68] = 7;
    let kill = report(1, u16::MAX);
    let before = app.db.get(1).unwrap();
    let packets = app.dispatch(&mut session, 39, &retirement, 102).unwrap();
    assert!(
        !packets
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 37)
    );
    assert_eq!(app.db.get(1).unwrap().experience, before.experience);

    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_growth AFTER UPDATE OF state ON characters
        BEGIN SELECT RAISE(ABORT,'experience rollback'); END;",
    )
    .unwrap();
    let checkpoint = session.solo.clone();
    let error = app
        .dispatch(&mut session, 39, &kill, 103)
        .unwrap_err();
    assert!(format!("{error:#}").contains("experience rollback"));
    assert_eq!(session.solo, checkpoint);
    assert_eq!(app.db.solo_run(1, ID).unwrap(), checkpoint);
    assert_eq!(app.db.get(1).unwrap().experience, before.experience);
    assert_eq!(app.db.progress(1, 15).unwrap().completed, 0);
    sql.execute_batch("DROP TRIGGER fail_growth").unwrap();

    let packets = app.dispatch(&mut session, 39, &kill, 104).unwrap();
    let notice = &packets
        .iter()
        .find(|packet| packet.kind == 0 && packet.id == 37)
        .unwrap()
        .body;
    assert_eq!(notice[0], 3);
    assert_eq!(notice[1..9], 250u64.to_le_bytes());
    assert_eq!(session.level(), Some(3));
    assert_eq!(app.db.progress(1, 15).unwrap().completed, 1);
    let packets = app.dispatch(&mut session, 39, &kill, 105).unwrap();
    assert!(
        !packets
            .iter()
            .any(|packet| packet.kind == 0 && packet.id == 37)
    );
    assert_eq!(app.db.get(1).unwrap().experience, Some(250));
    let ledger = &session.solo.as_ref().unwrap().experience;
    assert_eq!((ledger.boss, ledger.kill_total()), (250, 250));
    drop(app);
    drop(sql);
    for file in [catalog_file, dungeon, milestones, database] {
        std::fs::remove_file(file).unwrap();
    }
    std::fs::remove_dir(dir).unwrap();
}

#[test]
fn dungeon_benefits_credit_only_available_experience() {
    use game::{
        Repository,
        dungeons::experience::{Benefits, ClearPotion, Experience, Reward, Rules},
    };
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        ..Default::default()
    })
    .unwrap();
    app.resources.catalog.experience = (0..110).map(|n| n * 1000).collect();
    let mut role = app.db.get(1).unwrap();
    let rules = || Rules {
        catalog: &app.resources.catalog,
        items: &app.resources.items,
        tables: &app.resources.experience,
    };
    let benefits = Benefits {
        guild_clear_bp: 500,
        guild_npc_bp: 1000,
        returning_bp: 1000,
        avatar_bp: 1000,
        creature_bp: 1000,
        pc_room: Some(7),
        lucky_clear_bp: 1000,
        lucky_party_bp: 1000,
        event_clear_bp: 1000,
        ..Default::default()
    };
    role.clear_potion = Some(ClearPotion {
        basis_points: 10000,
        expires_at: 100,
    });
    let reward = Reward::Clear {
        base: 101,
        dungeon: 1,
        difficulty: 0,
        elapsed_ms: 1000,
        members: 1,
    };
    let mut ledger = Experience::default();
    assert_eq!(
        ledger
            .credit(&mut role, rules(), reward, benefits, &[], 100)
            .unwrap(),
        141
    );
    assert_eq!(ledger.clear_total(), 141);
    assert_eq!(
        (
            ledger.potion,
            ledger.guild,
            ledger.lucky_party,
            ledger.avatar,
            ledger.creature
        ),
        (0, 10, 0, 0, 0)
    );
    let cap = *app.resources.catalog.experience.last().unwrap();
    role.experience = Some(cap - 104);
    let mut last = Experience::default();
    assert_eq!(
        last.credit(&mut role, rules(), reward, benefits, &[], 101)
            .unwrap(),
        104
    );
    assert_eq!((last.clear, last.guild, last.clear_total()), (101, 3, 104));
    assert_eq!(role.experience, Some(cap));
    assert_eq!(
        last.credit(
            &mut role,
            rules(),
            Reward::Kill {
                base: 101,
                boss: true,
                clears_dungeon: true
            },
            benefits,
            &[],
            102
        )
        .unwrap(),
        0
    );
    assert_eq!(last.kill_total(), 0);
}

#[test]
fn pc_room_uses_only_the_finishing_kill_and_premium_table() {
    use game::{
        Repository,
        dungeons::experience::{Benefits, Experience, Reward, Rules},
    };
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        ..Default::default()
    })
    .unwrap();
    app.resources.catalog.experience = (0..110).map(|n| n * 1000).collect();
    app.resources.experience.premium.insert(7, 1750);
    let mut role = app.db.get(1).unwrap();
    let mut ledger = Experience::default();
    let benefits = Benefits {
        pc_room: Some(7),
        ..Default::default()
    };
    for (reward, expected) in [
        (
            Reward::Kill {
                base: 900,
                boss: true,
                clears_dungeon: false,
            },
            900,
        ),
        (
            Reward::Kill {
                base: 101,
                boss: false,
                clears_dungeon: true,
            },
            118,
        ),
        (
            Reward::Clear {
                base: 500,
                dungeon: 1,
                difficulty: 0,
                elapsed_ms: 1000,
                members: 1,
            },
            500,
        ),
    ] {
        let rules = Rules {
            catalog: &app.resources.catalog,
            items: &app.resources.items,
            tables: &app.resources.experience,
        };
        assert_eq!(
            ledger
                .credit(&mut role, rules, reward, benefits, &[], 100)
                .unwrap(),
            expected
        );
    }
    assert_eq!(
        (ledger.pc_room, ledger.kill_total(), ledger.clear_total()),
        (17, 1018, 500)
    );
}

#[test]
fn dungeon_benefits_use_clear_time_and_character_after_reconnect() -> anyhow::Result<()> {
    use game::Repository;

    const ID: u32 = 998;
    const EXPIRES: u64 = 100;
    let dungeon = std::env::temp_dir().join(format!("s9a5-benefits-{}.json", std::process::id()));
    std::fs::write(
        &dungeon,
        br#"{"id":998,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":1100,
        "monsters":[{"ordinal":1,"template":7301,"level":1,"boss":true}]}]}"#,
    )?;
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        solo_dungeon: Some(SoloConfig::File(dungeon.clone())),
        ..Default::default()
    })?;
    std::fs::remove_file(dungeon)?;
    app.resources.catalog.experience = (0..110).map(|n| n * 1000).collect();
    app.resources
        .experience
        .premium
        .extend([(7, 1750), (8, 1000)]);
    let route = &mut app.resources.solo_dungeons.get_mut(&ID).unwrap()[0];
    route.clear_experience = 200;
    std::sync::Arc::make_mut(&mut route.rooms[0]).monsters[0].experience = 100;
    app.db.change(2, |role| {
        role.level = 108;
        role.skills.clear();
        role.refresh(&app.resources.catalog, false)
    })?;
    let (record, calls) = std::sync::mpsc::channel();
    app.set_dungeon_benefits(move |account, character, at| {
        record.send((account, character, at)).unwrap();
        crate::DungeonBenefits {
            pc_room: (at < EXPIRES).then_some(7),
            black_diamond: (at < EXPIRES).then_some(8),
            ..Default::default()
        }
    });
    let enter = |character: u16, now| -> anyhow::Result<_> {
        let (mut session, _) = login(&app, 11, character - 1);
        app.dispatch(&mut session, 15, &[0; 4], now)?;
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&ID.to_le_bytes());
        app.dispatch(&mut session, 16, &entry, now)?;
        app.dispatch(&mut session, 37, &[], now)?;
        Ok(session)
    };
    for (character, cleared, pc_room, diamond) in [(1, EXPIRES - 1, 17, 20), (2, EXPIRES, 0, 0)] {
        let before = app
            .db
            .get(character)?
            .cumulative_experience(&app.resources.catalog)?;
        let lookup = [(app.db.account_id(), character, cleared)];
        let mut session = enter(character, cleared - 1)?;
        let key = session.solo.as_ref().unwrap().keys()[0];
        let mut kill = u32::from(key).to_le_bytes().to_vec();
        kill.extend(character.to_le_bytes());
        app.dispatch(&mut session, 39, &kill, cleared)?;
        app.dispatch(&mut session, 39, &kill, cleared + 1)?;
        assert_eq!(calls.try_iter().collect::<Vec<_>>(), lookup);
        app.dispatch(&mut session, 3, &[1], cleared + 1)?;

        let mut session = enter(character, cleared + 2)?;
        let result = app.dispatch(&mut session, 46, &[], cleared + 3)?;
        assert_eq!(result[2].id, 35);
        assert_eq!(u32at(&result[2].body, 29)?, pc_room);
        assert_eq!(u32at(&result[2].body, 25)?, diamond);
        let retry = app.dispatch(&mut session, 46, &[], cleared + 4)?;
        assert_eq!(retry[..3], result[..3]);
        assert_eq!(calls.try_iter().collect::<Vec<_>>(), lookup);
        let run = app.db.solo_run(character, ID)?.unwrap();
        assert_eq!(run.cleared, Some(cleared));
        assert_eq!(run.experience.pc_room, u64::from(pc_room));
        assert_eq!(run.experience.black_diamond, u64::from(diamond));
        let total = before + 300 + u64::from(pc_room + diamond);
        assert_eq!(app.db.get(character)?.experience, Some(total));
    }
    Ok(())
}

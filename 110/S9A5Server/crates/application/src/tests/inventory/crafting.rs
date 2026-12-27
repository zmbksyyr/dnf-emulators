use super::*;
#[test]
fn fixed_reinforcement_ticket_updates_the_same_gear_and_is_atomic() {
    use crate::{Config, replay::RecentRequests, tests::login};
    use game::inventory::Position;
    use wire::{reinforcement::USE_TICKET, u16at, u32at};

    let database =
        std::env::temp_dir().join(format!("s9a5-reinforce-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
        {"template":400,"name":"Workshop blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811400,"durability":48,"fixed_growth":[1,2,3,4]}},
        {"template":401,"name":"Workshop ticket","max_stack":5,"client_material":811401,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":11}},
        {"template":402,"name":"Workshop chance ticket","max_stack":5,"client_material":811402,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":12,"success_chance":40}}
    ]"#,
    )
    .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (template, quantity) in [(400, 1), (401, 2), (402, 2)] {
        let revision = app.db.assets(1).unwrap().revision;
        request(
            &app,
            1,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let (mut session, _) = login(&app, 11, 0);
    let mut move_gear = charm_move(9, 811400, 3, 12, 0);
    move_gear[7] = 1;
    app.dispatch(&mut session, 19, &move_gear, 0).unwrap();
    let mut body = [0; 21];
    body[1] = 3;
    body[2..4].copy_from_slice(&12u16.to_le_bytes());
    body[4..8].copy_from_slice(&811400u32.to_le_bytes());
    body[8..10].copy_from_slice(&65u16.to_le_bytes());
    body[10..12].fill(255);
    body[16..20].fill(255);
    let before = app.db.assets(1).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_reinforce AFTER UPDATE ON character_assets
        BEGIN SELECT RAISE(ABORT,'reinforcement rollback'); END;",
    )
    .unwrap();
    let mut recent = RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, USE_TICKET, 10, &body, 1)
        .unwrap_err();
    assert!(format!("{error:#}").contains("reinforcement rollback"));
    assert_eq!(app.db.assets(1).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_reinforce").unwrap();
    let result = recent
        .dispatch(&app, &mut session, USE_TICKET, 10, &body, 1)
        .unwrap();
    assert_eq!(result[0].body.len(), 37);
    assert_eq!(u16at(&result[0].body, 2).unwrap(), 65);
    assert_eq!(u32at(&result[0].body, 4).unwrap(), 1);
    assert_eq!(&result[0].body[10..15], &[1, 0, 0, 11, 3]);
    let actor = result.iter().find(|p| p.id == 2 && p.body[0] == 1).unwrap();
    assert_eq!(actor.body[347 + 9], 11);
    let after = app.db.assets(1).unwrap();
    let gear = after
        .items
        .iter()
        .find(|item| item.template == 400)
        .unwrap();
    assert_eq!(
        gear.identity(),
        before
            .items
            .iter()
            .find(|item| item.template == 400)
            .unwrap()
            .identity()
    );
    assert_eq!(gear.fixed_growth(), Some([1, 2, 3, 4]));
    assert_eq!(gear.reinforcement(), 11);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, USE_TICKET, 10, &body, 2)
            .unwrap()[0],
        wire::a(80, [0, 0, 0])
    );
    assert!(app.dispatch(&mut session, USE_TICKET, &body, 2).is_err());
    assert_eq!(app.db.assets(1).unwrap(), after);

    let mut chance_request = body;
    chance_request[8..10].copy_from_slice(&66u16.to_le_bytes());
    sql.execute_batch(
        "CREATE TRIGGER reject_chance AFTER UPDATE ON character_assets
        BEGIN SELECT RAISE(ABORT,'chance ticket rollback'); END;",
    )
    .unwrap();
    let error = app
        .reinforce(&session, &chance_request, 2, |_| Ok(40))
        .unwrap_err();
    assert!(format!("{error:#}").contains("chance ticket rollback"));
    assert_eq!(app.db.assets(1).unwrap(), after);
    sql.execute_batch("DROP TRIGGER reject_chance").unwrap();
    let failed = app
        .reinforce(&session, &chance_request, 2, |_| Ok(40))
        .unwrap();
    assert_eq!(u32at(&failed[0].body, 4).unwrap(), 1);
    assert_eq!(&failed[0].body[10..15], &[1, 11, 1, 11, 3]);
    let after_failure = app.db.assets(1).unwrap();
    assert_eq!(
        after_failure.items.iter().find(|item| item.template == 400),
        Some(gear)
    );
    let upgraded = app
        .reinforce(&session, &chance_request, 2, |_| Ok(39))
        .unwrap();
    assert_eq!(u32at(&upgraded[0].body, 4).unwrap(), 0);
    assert_eq!(&upgraded[0].body[10..15], &[1, 11, 0, 12, 3]);
    assert!(
        !app.db
            .assets(1)
            .unwrap()
            .items
            .iter()
            .any(|item| item.template == 402)
    );

    move_gear[3..7].fill(0);
    move_gear[14..18].copy_from_slice(&811400u32.to_le_bytes());
    app.dispatch(&mut session, 19, &move_gear, 2).unwrap();
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (_, entered) = login(&app, 11, 0);
    let bag = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let row = bag[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|r| u32at(*r, 2).unwrap() == 811400)
        .unwrap();
    assert_eq!(row[10], 12);
    let saved = app.db.assets(1).unwrap();
    let gear = saved
        .items
        .iter()
        .find(|item| item.template == 400)
        .unwrap();
    assert_eq!(gear.position, Position::bag(0).unwrap());
    assert_eq!(gear.fixed_growth(), Some([1, 2, 3, 4]));
    assert_eq!(gear.reinforcement(), 12);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn fixed_forging_ticket_preserves_weapon_and_consumes_once() {
    use crate::{Config, replay::RecentRequests, tests::login};
    use wire::{forging::FORGE, u32at};

    let database =
        std::env::temp_dir().join(format!("s9a5-forge-ticket-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":400,"name":"Workshop blade","max_stack":1,"equipment_slot":0,"minimum_level":5,
         "client_equipment":{"template":811400,"durability":48,"fixed_growth":[1,2,3,4]}},
        {"template":401,"name":"Workshop forge ticket","max_stack":5,"client_material":811401,
         "bag_page":"consumables","forging_ticket":{"target_level":5,"success_chance":40,"equipment_levels":[5,6]}},
        {"template":402,"name":"Workshop reinforcement ticket","max_stack":5,"client_material":811402,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":8}},
        {"template":403,"name":"Workshop forge ticket","max_stack":5,"client_material":811403,
         "bag_page":"consumables","forging_ticket":{"target_level":8}}
    ]"#).unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (template, quantity) in [(400, 1), (401, 2), (402, 1), (403, 1)] {
        let revision = app.db.assets(1).unwrap().revision;
        request(
            &app,
            1,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let (mut session, _) = login(&app, 11, 0);
    let before = app.db.assets(1).unwrap();
    let gear = before
        .items
        .iter()
        .find(|item| item.template == 400)
        .unwrap();
    let mut body = [0; 14];
    body[1..3].copy_from_slice(&(gear.position.slot + 9).to_le_bytes());
    body[3..7].copy_from_slice(&811400u32.to_le_bytes());
    let with_source = |mut body: [u8; 14], template, mode| {
        let slot = before
            .items
            .iter()
            .find(|item| item.template == template)
            .unwrap()
            .position
            .slot
            + 1;
        body[7..9].copy_from_slice(&slot.to_le_bytes());
        body[13] = mode;
        body
    };
    assert!(
        app.dispatch(&mut session, FORGE, &with_source(body, 402, 2), 1)
            .is_err()
    );
    assert!(
        app.dispatch(&mut session, FORGE, &with_source(body, 401, 3), 1)
            .is_err()
    );
    let chance = with_source(body, 401, 2);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_forge_ticket AFTER UPDATE ON character_assets
        BEGIN SELECT RAISE(ABORT,'forge ticket rollback'); END;",
    )
    .unwrap();
    let error = app.forge(&session, &chance, 1, || Ok(3999)).unwrap_err();
    assert!(format!("{error:#}").contains("forge ticket rollback"));
    assert_eq!(app.db.assets(1).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_forge_ticket")
        .unwrap();
    let failure = app.forge(&session, &chance, 1, || Ok(4000)).unwrap();
    assert_eq!(u32at(&failure[0].body, 3).unwrap(), 1);
    assert_eq!(&failure[0].body[7..10], &[0, 1, 0]);
    let applied = app.forge(&session, &chance, 1, || Ok(3999)).unwrap();
    assert_eq!(u32at(&applied[0].body, 3).unwrap(), 0);
    assert_eq!(&applied[0].body[7..10], &[0, 0, 5]);
    let mut recent = RecentRequests::default();
    let guaranteed = with_source(body, 403, 1);
    let applied = recent
        .dispatch(&app, &mut session, FORGE, 10, &guaranteed, 2)
        .unwrap();
    assert_eq!(&applied[0].body[7..10], &[5, 0, 8]);
    let after = app.db.assets(1).unwrap();
    assert_eq!(after.gold, before.gold);
    assert_eq!(
        recent
            .dispatch(&app, &mut session, FORGE, 10, &guaranteed, 3)
            .unwrap()[0],
        wire::a(FORGE, [0, 0, 0])
    );
    assert_eq!(app.db.assets(1).unwrap(), after);
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let saved = app.db.assets(1).unwrap();
    let forged = saved
        .items
        .iter()
        .find(|item| item.template == 400)
        .unwrap();
    assert_eq!(forged.identity(), gear.identity());
    assert_eq!(forged.fixed_growth(), gear.fixed_growth());
    assert_eq!((forged.forging(), forged.reinforcement()), (8, 0));
    assert!(
        saved
            .items
            .iter()
            .all(|item| !matches!(item.template, 401 | 403))
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn fixed_tickets_reject_worn_avatar_and_apply_to_weapon_once() {
    use crate::{Config, replay::RecentRequests, tests::login};
    use wire::{forging::FORGE, reinforcement::USE_TICKET};

    let path = std::env::temp_dir().join(format!("s9a5-ticket-target-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"[
        {"template":400,"name":"Blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811400,"durability":48}},
        {"template":401,"name":"Hat","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811401,"avatar_ability":0}},
        {"template":402,"name":"Reinforcement ticket","max_stack":5,"client_material":811402,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":11}},
        {"template":403,"name":"Forging ticket","max_stack":5,"client_material":811403,
         "bag_page":"consumables","forging_ticket":{"target_level":8}}
    ]"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        items: Some(path.clone()),
        ..Config::default()
    })
    .unwrap();
    std::fs::remove_file(path).unwrap();
    app.db
        .edit_assets(1, 0, |assets, _| {
            for template in 400..=403 {
                assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
            }
            Ok(())
        })
        .unwrap();
    let (mut session, _) = login(&app, 11, 0);
    for (list, from, template, slot) in [(1, 0, 811401, 0), (0, 9, 811400, 12)] {
        let mut equip = charm_move(from, template, 3, slot, 0);
        equip[0] = list;
        equip[7] = 1;
        app.dispatch(&mut session, 19, &equip, 0).unwrap();
    }

    let mut reinforce = [0; 21];
    reinforce[8..10].copy_from_slice(&65u16.to_le_bytes());
    reinforce[10..12].fill(255);
    reinforce[16..20].fill(255);
    let mut forge = [0; 14];
    forge[7..9].copy_from_slice(&66u16.to_le_bytes());
    forge[13] = 1;
    let mut recent = RecentRequests::default();
    let mut expected = app.db.assets(1).unwrap();
    for (op, seq, offset, body) in [
        (USE_TICKET, 10, 1, &mut reinforce[..]),
        (FORGE, 11, 0, &mut forge[..]),
    ] {
        // 帽子和武器的资源部位都是 0，穿戴列表分别使用槽 0 和 12。
        body[offset] = 3;
        body[offset + 3..offset + 7].copy_from_slice(&811401u32.to_le_bytes());
        assert!(
            recent
                .dispatch(&app, &mut session, op, seq, body, 1)
                .is_err()
        );
        assert_eq!(app.db.assets(1).unwrap(), expected);

        body[offset + 1] = 12;
        body[offset + 3..offset + 7].copy_from_slice(&811400u32.to_le_bytes());
        let applied = recent
            .dispatch(&app, &mut session, op, seq, body, 2)
            .unwrap();
        assert_eq!(applied[0].body[0], 1);
        let (ticket, field, level) = if op == USE_TICKET {
            (402, "reinforcement", 11)
        } else {
            (403, "forging", 8)
        };
        expected.revision += 1;
        expected.items.retain(|item| item.template != ticket);
        let blade = expected
            .items
            .iter_mut()
            .find(|item| item.template == 400)
            .unwrap();
        blade.metadata[field] = level.into();
        assert_eq!(app.db.assets(1).unwrap(), expected);
        let retry = recent
            .dispatch(&app, &mut session, op, seq, body, 3)
            .unwrap();
        assert_eq!(retry[0], wire::a(op, [0, 0, 0]));
        assert_eq!(app.db.assets(1).unwrap(), expected);
    }
}

#[test]
fn dimensional_book_invests_into_the_owned_gear_once() {
    use crate::{Config, replay::RecentRequests, tests::login};
    use game::inventory::Position;
    use wire::{dimensional::INVEST, u32at};

    let database =
        std::env::temp_dir().join(format!("s9a5-dimension-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":400,"name":"Workshop blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811400,"durability":48,"fixed_growth":[1,2,3,4]}},
        {"template":401,"name":"Workshop book","max_stack":5,"client_material":811401,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":0,"cooldown_seconds":2}},
        {"template":402,"name":"Workshop book","max_stack":5,"client_material":811402,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":3}},
        {"template":403,"name":"Workshop change book","max_stack":5,"client_material":811403,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":0,"maximum_rank":4,"cooldown_seconds":2}},
        {"template":404,"name":"Workshop fixed change book","max_stack":5,"client_material":811404,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":1,"maximum_rank":3}}
    ]"#).unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (template, quantity) in [
        (400, 1),
        (400, 1),
        (400, 1),
        (401, 2),
        (402, 1),
        (403, 2),
        (404, 1),
    ] {
        let revision = app.db.assets(1).unwrap().revision;
        request(
            &app,
            1,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let (mut session, _) = login(&app, 11, 0);
    let initial = app.db.assets(1).unwrap();
    app.db
        .edit_assets(1, initial.revision, |assets, _| {
            let gear = assets
                .items
                .iter_mut()
                .find(|item| item.position == Position::bag(0).unwrap())
                .unwrap();
            gear.metadata["reinforcement"] = 4.into();
            gear.metadata["forging"] = 2.into();
            Ok(())
        })
        .unwrap();
    let before = app.db.assets(1).unwrap();
    let identity = before
        .items
        .iter()
        .find(|item| item.position == Position::bag(0).unwrap())
        .unwrap()
        .identity();
    let body = |target: u16, source: u16, book: u32, selected| {
        let mut body = [0; 18];
        body[5..7].copy_from_slice(&target.to_le_bytes());
        body[7..11].copy_from_slice(&811400u32.to_le_bytes());
        body[11..13].copy_from_slice(&source.to_le_bytes());
        body[13..17].copy_from_slice(&book.to_le_bytes());
        body[17] = selected;
        body
    };
    let first = body(9, 65, 811401, 4);
    assert!(
        app.dispatch(&mut session, INVEST, &body(9, 65, 811402, 4), 10)
            .is_err()
    );
    assert!(
        app.dispatch(&mut session, INVEST, &body(9, 66, 811402, 4), 10)
            .is_err()
    );
    let change = |target, source, book, selected| {
        let mut request = body(target, source, book, selected);
        request[4] = 1;
        request
    };
    assert!(
        app.dispatch(&mut session, INVEST, &change(9, 67, 811403, 3), 10)
            .is_err()
    );
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_dimensional AFTER UPDATE ON character_assets
        BEGIN SELECT RAISE(ABORT,'dimensional rollback'); END;",
    )
    .unwrap();
    let mut recent = RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, INVEST, 1, &first, 10)
        .unwrap_err();
    assert!(format!("{error:#}").contains("dimensional rollback"));
    assert_eq!(app.db.assets(1).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_dimensional")
        .unwrap();
    let reply = recent
        .dispatch(&app, &mut session, INVEST, 1, &first, 10)
        .unwrap();
    assert_eq!(
        reply[0],
        wire::a(INVEST, [1, 0, 65, 0, 1, 0, 0, 0, 0, 0, 0, 0, 9, 0, 4, 0, 0])
    );
    let applied = app.db.assets(1).unwrap();
    assert_eq!(applied.cooldowns.get(&401), Some(&12));
    let gear = applied
        .items
        .iter()
        .find(|item| item.identity() == identity)
        .unwrap();
    assert_eq!(
        (
            gear.reinforcement(),
            gear.forging(),
            gear.dimensional_attribute()
        ),
        (4, 2, 4)
    );
    assert_eq!(gear.fixed_growth(), Some([1, 2, 3, 4]));
    assert_eq!(
        recent
            .dispatch(&app, &mut session, INVEST, 1, &first, 11)
            .unwrap()[0],
        wire::a(INVEST, [0, 19, 0])
    );
    assert!(
        app.dispatch(&mut session, INVEST, &body(10, 65, 811401, 1), 11)
            .is_err()
    );
    assert_eq!(app.db.assets(1).unwrap(), applied);
    let updated = app
        .dispatch(&mut session, INVEST, &body(10, 65, 811401, 1), 12)
        .unwrap();
    assert_eq!(u32at(&updated[0].body, 4).unwrap(), 0);
    let fixed = app
        .dispatch(&mut session, INVEST, &body(11, 66, 811402, 0), 12)
        .unwrap();
    assert_eq!(fixed[0].body[14], 3);
    let before_change = app.db.assets(1).unwrap();
    assert!(
        app.dispatch(&mut session, INVEST, &body(9, 67, 811403, 3), 12)
            .is_err()
    );
    assert!(
        app.dispatch(&mut session, INVEST, &change(9, 68, 811404, 0), 12)
            .is_err()
    );
    let twist = change(9, 67, 811403, 3);
    sql.execute_batch(
        "CREATE TRIGGER reject_dimensional AFTER UPDATE ON character_assets
        BEGIN SELECT RAISE(ABORT,'dimensional rollback'); END;",
    )
    .unwrap();
    assert!(
        recent
            .dispatch(&app, &mut session, INVEST, 2, &twist, 12)
            .is_err()
    );
    assert_eq!(app.db.assets(1).unwrap(), before_change);
    sql.execute_batch("DROP TRIGGER reject_dimensional")
        .unwrap();
    let changed = recent
        .dispatch(&app, &mut session, INVEST, 2, &twist, 12)
        .unwrap();
    assert_eq!(
        changed[0],
        wire::a(INVEST, [1, 1, 67, 0, 1, 0, 0, 0, 0, 0, 0, 0, 9, 0, 3, 0, 0])
    );
    let after_change = app.db.assets(1).unwrap();
    assert_eq!(after_change.cooldowns.get(&403), Some(&14));
    assert_eq!(
        recent
            .dispatch(&app, &mut session, INVEST, 2, &twist, 13)
            .unwrap()[0],
        wire::a(INVEST, [0, 19, 0])
    );
    assert!(
        app.dispatch(&mut session, INVEST, &change(9, 67, 811403, 2), 13)
            .is_err()
    );
    assert_eq!(
        app.dispatch(&mut session, INVEST, &twist, 13).unwrap()[0],
        changed[0]
    );
    assert_eq!(app.db.assets(1).unwrap(), after_change);
    let fixed = app
        .dispatch(&mut session, INVEST, &change(11, 68, 811404, 0), 13)
        .unwrap();
    assert_eq!((fixed[0].body[1], fixed[0].body[14]), (1, 1));
    let mut wear = charm_move(9, 811400, 3, 12, 0);
    wear[7] = 1;
    let equipped = app.dispatch(&mut session, 19, &wear, 12).unwrap();
    let actor = equipped
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap();
    assert_eq!(actor.body[347 + 37], 3);
    let mut remove = charm_move(9, 0, 3, 12, 811400);
    remove[7] = 1;
    app.dispatch(&mut session, 19, &remove, 12).unwrap();
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (_, entered) = login(&app, 11, 0);
    let bag = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let gear = bag[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| wire::u16at(*row, 0).unwrap() == 9)
        .unwrap();
    assert_eq!([gear[10], gear[19], gear[0x57]], [4, 3, 2]);
    let saved = app.db.assets(1).unwrap();
    assert!(saved.items.iter().any(|item| item.identity() == identity));
    assert!(
        !saved
            .items
            .iter()
            .any(|item| matches!(item.template, 401 | 402))
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

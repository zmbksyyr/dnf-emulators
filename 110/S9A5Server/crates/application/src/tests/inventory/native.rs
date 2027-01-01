use super::*;
#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn v50_pvf_loads_role_resources_and_drives_native_wear() {
    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("PVF 配置");
    let mut config = crate::Config::load(Path::new(&path)).unwrap();
    let database =
        std::env::temp_dir().join(format!("s9a5-v50-native-{}.sqlite", std::process::id()));
    config.database = database.clone();
    config.solo_dungeon = Some(
        serde_json::from_value(json!([
            {"id":100003220,"town":162,"area":1},
            {"id":100003221,"town":162,"area":1}
        ]))
        .unwrap(),
    );
    assert!(config.pvf.is_some() && config.catalog.is_none());
    let mut app = App::fixture_from_config(&config).unwrap();
    let cbow = app.resources.items.get(117020001).unwrap();
    assert_eq!(cbow.fame, 1);
    let growth_gear = app.resources.items.get(117020204).unwrap();
    let growth = growth_gear.client_equipment.unwrap();
    assert_eq!(
        (growth.fixed_growth, growth.initial_growth_exp),
        (Some([1268, 1269, 40002, 40011]), 13)
    );
    assert_eq!(app.resources.items.option_growth_fame(growth_gear, 13), 283);
    assert_eq!(app.resources.items.option_growth_fame(growth_gear, 12), 164);
    let growth_gear_60 = app
        .resources
        .items
        .get(117020201)
        .unwrap()
        .client_equipment
        .unwrap();
    assert_eq!(growth_gear_60.initial_growth_exp, 23603);
    let mut growth_state = app.db.assets(5).unwrap();
    growth_state.grant(growth_gear, 1, Value::Null).unwrap();
    let granted = growth_state
        .items
        .iter()
        .find(|entry| entry.template == growth_gear.template)
        .unwrap();
    assert_eq!(granted.growth_exp(), 13);
    let row = wire::inventory::bag_slot_update(
        granted.position.slot + 9,
        granted.position,
        &growth_state,
        &app.resources.items,
    )
    .unwrap();
    assert_eq!(&row.body[3 + 0xa7..3 + 0xaf], &13u64.to_le_bytes());
    verify_custom_equipment_options(&app);
    assert!(app.resources.items.get(400330105).unwrap().fame > 0);
    let ticket = app.resources.items.get(10000168).unwrap();
    assert_eq!(
        ticket.reinforcement_ticket.as_ref().unwrap().target_level,
        12
    );
    let chance_ticket = app
        .resources
        .items
        .get(10000160)
        .unwrap()
        .reinforcement_ticket
        .as_ref()
        .unwrap();
    assert_eq!(
        (chance_ticket.target_level, chance_ticket.success_chance),
        (5, 50)
    );
    assert!(matches!(
        ticket.bag_page,
        Some(resources::items::BagPage::Consumables)
    ));
    let (mut smith, _) = crate::tests::login(&app, 11, 4);
    let before = app.db.assets(5).unwrap();
    request(
        &app,
        5,
        before.revision,
        json!({"action":"grant","template":10000168,"quantity":1}),
    )
    .unwrap();
    let target = before
        .items
        .iter()
        .find(|item| item.position == game::inventory::Position::worn(0).unwrap())
        .unwrap();
    let target_client = app
        .resources
        .items
        .get(target.template)
        .unwrap()
        .client_equipment
        .unwrap()
        .template;
    let mut enhancement = [0; 21];
    enhancement[1..4].copy_from_slice(&[3, 12, 0]);
    enhancement[4..8].copy_from_slice(&target_client.to_le_bytes());
    enhancement[8..12].copy_from_slice(&[65, 0, 255, 255]);
    enhancement[16..20].fill(255);
    let reinforced = app
        .dispatch(&mut smith, wire::reinforcement::USE_TICKET, &enhancement, 1)
        .unwrap();
    assert_eq!(&reinforced[0].body[10..15], &[1, 0, 0, 12, 3]);
    let saved = app.db.assets(5).unwrap();
    assert_eq!(
        saved
            .items
            .iter()
            .find(|item| item.identity() == target.identity())
            .unwrap()
            .reinforcement(),
        12
    );
    assert!(!saved.items.iter().any(|item| item.template == 10000168));
    let quote = cbow.repair.unwrap();
    assert_eq!((quote.grade, quote.price), (1, 640));
    assert_eq!(quote.rate, 0.08415);
    let quote = app
        .resources
        .equipment
        .npc_reinforcement
        .as_ref()
        .unwrap()
        .quote(cbow, 0, [0.0, 0.0])
        .unwrap();
    assert_eq!(
        (quote.gold, quote.material, quote.count, quote.success),
        (18, 3037, 10, 100_000)
    );
    assert!(
        app.resources
            .town_shops
            .offers_enhancement((2, 2), 110, &[], &[], false)
    );
    let (mut smith, _) = crate::tests::login(&app, 11, 2);
    let before = app.db.assets(3).unwrap();
    app.db
        .edit_assets(3, before.revision, |assets, _| {
            assets.grant(cbow, 1, serde_json::Value::Null)?;
            assets.grant(app.resources.items.get(3037)?, 60, serde_json::Value::Null)?;
            assets.credit(5000)
        })
        .unwrap();
    let seeded = app.db.assets(3).unwrap();
    let blade = seeded
        .items
        .iter()
        .find(|item| item.template == cbow.template)
        .unwrap();
    let material = seeded
        .items
        .iter()
        .find(|item| item.template == 3037)
        .unwrap();
    let mut paid = [0; 21];
    paid[2..4].copy_from_slice(&(blade.position.slot + 9).to_le_bytes());
    paid[4..8].copy_from_slice(&cbow.template.to_le_bytes());
    let material_slot = wire::inventory::client_bag_slot(material).unwrap();
    paid[8..10].copy_from_slice(&material_slot.to_le_bytes());
    paid[10..12].fill(255);
    paid[16..20].fill(255);
    app.dispatch(&mut smith, 36, &[0; 13], 1).unwrap();
    assert!(app.dispatch(&mut smith, 80, &paid, 1).is_err());
    let mut location = [0; 13];
    location[0] = 2;
    location[4] = 2;
    app.dispatch(&mut smith, 36, &location, 1).unwrap();
    let sql = rusqlite::Connection::open(&config.database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_npc_reinforce AFTER UPDATE ON character_assets
         WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'npc reinforcement rollback'); END;",
    )
    .unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    let failed = recent
        .dispatch(&app, &mut smith, 80, 100, &paid, 1)
        .unwrap_err();
    assert!(
        format!("{failed:#}").contains("npc reinforcement rollback"),
        "{failed:#}"
    );
    assert_eq!(app.db.assets(3).unwrap(), seeded);
    sql.execute_batch("DROP TRIGGER reject_npc_reinforce")
        .unwrap();
    let accepted = recent
        .dispatch(&app, &mut smith, 80, 100, &paid, 1)
        .unwrap();
    assert_eq!(&accepted[0].body[10..15], &[0, 0, 0, 1, 0]);
    let upgraded = app.db.assets(3).unwrap();
    assert_eq!(upgraded.gold, seeded.gold - i64::from(quote.gold));
    assert!(accepted.contains(&wire::inventory::gold_update(&upgraded)));
    assert_eq!(
        upgraded
            .items
            .iter()
            .find(|item| item.identity() == material.identity())
            .unwrap()
            .quantity,
        50
    );
    assert_eq!(
        upgraded
            .items
            .iter()
            .find(|item| item.identity() == blade.identity())
            .unwrap()
            .reinforcement(),
        1
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 80, 100, &paid, 2)
            .unwrap()[0],
        wire::a(80, [0, 0, 0])
    );
    assert_eq!(app.db.assets(3).unwrap(), upgraded);
    app.db
        .edit_assets(3, upgraded.revision, |assets, _| {
            let gear = assets
                .items
                .iter_mut()
                .find(|item| item.identity() == blade.identity())
                .unwrap();
            gear.metadata["reinforcement"] = 4.into();
            Ok(())
        })
        .unwrap();
    let current = app.db.assets(3).unwrap();
    let quote = app
        .resources
        .equipment
        .npc_reinforcement
        .as_ref()
        .unwrap()
        .quote(cbow, 4, [0.0, 0.0])
        .unwrap();
    assert_eq!((quote.count, quote.success), (50, 80_000));
    let failed = app
        .reinforce(&smith, &paid, 2, |limit| {
            assert_eq!(limit, 100_000);
            Ok(80_000)
        })
        .unwrap();
    assert_eq!(&failed[0].body[10..15], &[0, 4, 1, 4, 0]);
    let after_failure = app.db.assets(3).unwrap();
    assert_eq!(after_failure.gold, current.gold - i64::from(quote.gold));
    assert!(
        !after_failure
            .items
            .iter()
            .any(|item| item.identity() == material.identity())
    );
    assert_eq!(
        after_failure
            .items
            .iter()
            .find(|item| item.identity() == blade.identity())
            .unwrap()
            .reinforcement(),
        4
    );
    let forge = app
        .resources
        .equipment
        .npc_forging
        .as_ref()
        .unwrap()
        .quote(cbow, 0)
        .unwrap();
    assert_eq!(
        (forge.material, forge.count, forge.success),
        (3326, 1, 10_000)
    );
    assert_eq!(
        app.resources
            .equipment
            .npc_forging
            .as_ref()
            .unwrap()
            .quote(cbow, 1)
            .unwrap()
            .success,
        5_000
    );
    assert!(
        app.resources
            .town_shops
            .offers_forging((2, 2), 110, &[], &[])
    );
    app.db
        .edit_assets(3, after_failure.revision, |assets, _| {
            assets.grant(
                app.resources.items.get(forge.material)?,
                3,
                serde_json::Value::Null,
            )
        })
        .unwrap();
    let pre_forge = app.db.assets(3).unwrap();
    let forge_material = pre_forge
        .items
        .iter()
        .find(|item| item.template == forge.material)
        .unwrap();
    let mut forged_request = [0; 14];
    forged_request[1..3].copy_from_slice(&paid[2..4]);
    forged_request[3..7].copy_from_slice(&cbow.template.to_le_bytes());
    let forge_slot = if forge_material.position.slot < game::inventory::BAG_EQUIPMENT_PAGE {
        forge_material.position.slot + 9
    } else {
        forge_material.position.slot + 1
    };
    forged_request[7..9].copy_from_slice(&forge_slot.to_le_bytes());
    let first = recent
        .dispatch(&app, &mut smith, 430, 101, &forged_request, 2)
        .unwrap();
    assert_eq!(&first[0].body[7..11], &[0, 0, 1, 0]);
    let first_state = app.db.assets(3).unwrap();
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 430, 101, &forged_request, 2)
            .unwrap()[0],
        wire::a(430, [0, 0, 0])
    );
    assert_eq!(app.db.assets(3).unwrap(), first_state);
    let failed = app.forge(&smith, &forged_request, 2, || Ok(5_000)).unwrap();
    assert_eq!(&failed[0].body[7..11], &[1, 1, 1, 0]);
    let forged = app.forge(&smith, &forged_request, 2, || Ok(4_999)).unwrap();
    assert_eq!(&forged[0].body[7..11], &[1, 0, 2, 0]);
    let after_forge = app.db.assets(3).unwrap();
    assert_eq!(after_forge.gold, pre_forge.gold);
    assert!(
        !after_forge
            .items
            .iter()
            .any(|item| item.identity() == forge_material.identity())
    );
    let gear = after_forge
        .items
        .iter()
        .find(|item| item.identity() == blade.identity())
        .unwrap();
    assert_eq!((gear.forging(), gear.reinforcement()), (2, 4));
    let inventory = &forged.iter().find(|packet| packet.id == 13).unwrap().body;
    let blade_row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| wire::u16at(*row, 0).unwrap() == blade.position.slot + 9)
        .unwrap();
    assert_eq!(blade_row[0x57], 2);
    let (_, reselected) = crate::tests::login(&app, 11, 2);
    let inventory = &reselected
        .iter()
        .find(|packet| packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap()
        .body;
    let blade_row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| wire::u16at(*row, 0).unwrap() == blade.position.slot + 9)
        .unwrap();
    assert_eq!((blade_row[10], blade_row[0x57]), (4, 2));
    let fixed_forge = app.resources.items.get(10163997).unwrap();
    let fixed_rules = fixed_forge.forging_ticket.as_ref().unwrap();
    assert_eq!(
        (fixed_rules.target_level, fixed_rules.success_chance),
        (8, 100)
    );
    app.db
        .edit_assets(3, after_forge.revision, |assets, _| {
            assets.grant(fixed_forge, 1, serde_json::Value::Null)
        })
        .unwrap();
    let assets = app.db.assets(3).unwrap();
    let coupon = assets
        .items
        .iter()
        .find(|item| item.template == fixed_forge.template)
        .unwrap();
    forged_request[7..9].copy_from_slice(&(coupon.position.slot + 1).to_le_bytes());
    forged_request[13] = 2;
    app.dispatch(&mut smith, 36, &[0; 13], 3).unwrap();
    let applied = recent
        .dispatch(&app, &mut smith, 430, 102, &forged_request, 3)
        .unwrap();
    assert_eq!(&applied[0].body[7..11], &[2, 0, 8, 0]);
    let assets = app.db.assets(3).unwrap();
    assert!(
        !assets
            .items
            .iter()
            .any(|item| item.identity() == coupon.identity())
    );
    let gear = assets
        .items
        .iter()
        .find(|item| item.identity() == blade.identity())
        .unwrap();
    assert_eq!((gear.reinforcement(), gear.forging()), (4, 8));
    const BOOK: u32 = 10354248;
    let definition = app.resources.items.get(BOOK).unwrap();
    let invest = definition.dimensional_book.as_ref().unwrap();
    assert_eq!((invest.count, invest.fixed_attribute), (1, 0));
    app.db
        .edit_assets(3, assets.revision, |assets, _| {
            assets.grant(definition, 1, serde_json::Value::Null)
        })
        .unwrap();
    let initial = app.db.assets(3).unwrap();
    let book = initial
        .items
        .iter()
        .find(|item| item.template == BOOK)
        .unwrap();
    let mut invest_request = [0; 18];
    invest_request[5..7].copy_from_slice(&paid[2..4]);
    invest_request[7..11].copy_from_slice(&cbow.template.to_le_bytes());
    invest_request[11..13].copy_from_slice(&(book.position.slot + 1).to_le_bytes());
    invest_request[13..17].copy_from_slice(&BOOK.to_le_bytes());
    invest_request[17] = 3;
    let result = recent
        .dispatch(&app, &mut smith, 205, 103, &invest_request, 3)
        .unwrap();
    assert_eq!(result[0].body[14], 3);
    let saved = app.db.assets(3).unwrap();
    assert_eq!(saved.gold, initial.gold);
    assert!(
        !saved
            .items
            .iter()
            .any(|item| item.identity() == book.identity())
    );
    let gear = saved
        .items
        .iter()
        .find(|item| item.identity() == blade.identity())
        .unwrap();
    assert_eq!(
        (
            gear.reinforcement(),
            gear.forging(),
            gear.dimensional_attribute()
        ),
        (4, 8, 3)
    );
    let twist = app.resources.items.get(1284).unwrap();
    let change = twist.dimensional_book.as_ref().unwrap();
    assert_eq!(
        (change.count, change.fixed_attribute, change.maximum_rank),
        (1, 0, Some(99))
    );
    app.db
        .edit_assets(3, saved.revision, |assets, _| {
            assets.grant(twist, 1, serde_json::Value::Null)
        })
        .unwrap();
    let initial = app.db.assets(3).unwrap();
    let book = initial
        .items
        .iter()
        .find(|item| item.template == twist.template)
        .unwrap();
    invest_request[4] = 1;
    invest_request[11..13].copy_from_slice(&(book.position.slot + 1).to_le_bytes());
    invest_request[13..17].copy_from_slice(&twist.template.to_le_bytes());
    invest_request[17] = 2;
    let result = recent
        .dispatch(&app, &mut smith, 205, 104, &invest_request, 4)
        .unwrap();
    assert_eq!((result[0].body[1], result[0].body[14]), (1, 2));
    let saved = app.db.assets(3).unwrap();
    assert_eq!(saved.gold, initial.gold);
    assert!(
        !saved
            .items
            .iter()
            .any(|item| item.identity() == book.identity())
    );
    let gear = saved
        .items
        .iter()
        .find(|item| item.identity() == blade.identity())
        .unwrap();
    assert_eq!(
        (
            gear.reinforcement(),
            gear.forging(),
            gear.dimensional_attribute()
        ),
        (4, 8, 2)
    );
    let amplification = app.resources.equipment.npc_amplification.as_ref().unwrap();
    let quote = amplification
        .quote_enhancement(cbow, 4, [0.0, 0.0])
        .unwrap();
    assert_eq!(
        (quote.material, quote.count, quote.success),
        (3242, 5, 80_000)
    );
    assert!(quote.gold > 0);
    app.db
        .edit_assets(3, saved.revision, |assets, _| {
            assets.grant(app.resources.items.get(3242)?, 40, serde_json::Value::Null)?;
            assets.credit(100_000)
        })
        .unwrap();
    let initial = app.db.assets(3).unwrap();
    let material = initial
        .items
        .iter()
        .find(|item| item.template == 3242)
        .unwrap();
    let mut amplify = paid;
    amplify[0] = 1;
    amplify[8..10].copy_from_slice(&(material.position.slot + 1).to_le_bytes());
    assert!(app.dispatch(&mut smith, 80, &amplify, 4).is_err());
    app.dispatch(&mut smith, 36, &[2, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0, 0], 4)
        .unwrap();
    assert!(
        app.resources
            .town_shops
            .offers_enhancement((2, 6), 110, &[], &[], true)
    );
    sql.execute_batch(
        "CREATE TRIGGER reject_npc_amplify AFTER UPDATE ON character_assets
        WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'npc amplification rollback'); END;",
    )
    .unwrap();
    let error = app.reinforce(&smith, &amplify, 4, |_| Ok(0)).unwrap_err();
    assert!(
        format!("{error:#}").contains("npc amplification rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(3).unwrap(), initial);
    sql.execute_batch("DROP TRIGGER reject_npc_amplify")
        .unwrap();
    let upgraded = app.reinforce(&smith, &amplify, 4, |_| Ok(79_999)).unwrap();
    assert_eq!((upgraded[0].body.len(), upgraded[0].body[1]), (37, 1));
    assert_eq!(&upgraded[0].body[10..15], &[0, 4, 0, 5, 0]);
    let assets = app.db.assets(3).unwrap();
    let gear = assets
        .items
        .iter()
        .find(|item| item.identity() == blade.identity())
        .unwrap();
    assert_eq!(
        (
            gear.reinforcement(),
            gear.forging(),
            gear.dimensional_attribute()
        ),
        (5, 8, 2)
    );
    assert_eq!(assets.gold, initial.gold - i64::from(quote.gold));
    let materials = assets
        .items
        .iter()
        .find(|item| item.identity() == material.identity())
        .unwrap();
    assert_eq!(materials.quantity, material.quantity - 5);
    let downgraded = app.reinforce(&smith, &amplify, 5, |_| Ok(70_000)).unwrap();
    assert_eq!(&downgraded[0].body[10..15], &[0, 5, 2, 4, 0]);
    let assets = app.db.assets(3).unwrap();
    assert_eq!(
        assets
            .items
            .iter()
            .find(|item| item.identity() == blade.identity())
            .unwrap()
            .reinforcement(),
        4
    );
    app.db
        .edit_assets(3, assets.revision, |assets, _| {
            let gear = assets
                .items
                .iter_mut()
                .find(|item| item.identity() == blade.identity())
                .unwrap();
            gear.metadata["reinforcement"] = 10.into();
            Ok(())
        })
        .unwrap();
    let before_loss = app.db.assets(3).unwrap();
    let destructive_quote = amplification
        .quote_enhancement(cbow, 10, [0.0, 0.0])
        .unwrap();
    let destroyed = app.reinforce(&smith, &amplify, 5, |_| Ok(99_999)).unwrap();
    assert_eq!(destroyed[0].body.len(), 38);
    assert_eq!(&destroyed[0].body[10..15], &[0, 10, 3, 0, 0]);
    assert_eq!(&destroyed[0].body[17..22], &[255, 255, 0, 255, 255]);
    let after_loss = app.db.assets(3).unwrap();
    assert_eq!(
        after_loss.gold,
        before_loss.gold - i64::from(destructive_quote.gold)
    );
    assert!(
        !after_loss
            .items
            .iter()
            .any(|item| item.identity() == blade.identity())
    );
    assert_eq!(
        after_loss
            .items
            .iter()
            .find(|item| item.identity() == material.identity())
            .unwrap()
            .quantity,
        18
    );
    assert!(app.dispatch(&mut smith, 80, &amplify, 5).is_err());
    assert_eq!(app.db.assets(3).unwrap(), after_loss);
    let guard_definition = app.resources.items.get(10014791).unwrap();
    assert!(guard_definition.amplification_protection.is_some());
    assert!(guard_definition.transferable_stack());
    assert!(!app.resources.items.get(10094722).unwrap().transferable_stack());
    assert!(app.resources.items.get(10099318).is_err());
    app.db
        .edit_assets(3, after_loss.revision, |assets, _| {
            assets.grant(cbow, 1, serde_json::Value::Null)?;
            assets.grant(guard_definition, 1, serde_json::Value::Null)?;
            let gear = assets
                .items
                .iter_mut()
                .find(|item| item.position == blade.position)
                .unwrap();
            gear.metadata["reinforcement"] = 10.into();
            gear.metadata["dimensional"] = 2.into();
            Ok(())
        })
        .unwrap();
    let before_protection = app.db.assets(3).unwrap();
    let guard = before_protection
        .items
        .iter()
        .find(|item| item.template == 10014791)
        .unwrap();
    let gear = before_protection
        .items
        .iter()
        .find(|item| item.position == blade.position)
        .unwrap();
    let protected = app.reinforce(&smith, &amplify, 6, |_| Ok(99_999)).unwrap();
    assert_eq!(protected[0].body.len(), 37);
    assert_eq!(
        wire::u16at(&protected[0].body, 8).unwrap(),
        guard.position.slot + 1
    );
    assert_eq!(&protected[0].body[10..15], &[0, 10, 2, 0, 0]);
    let protected = app.db.assets(3).unwrap();
    assert_eq!(
        protected.gold,
        before_protection.gold - i64::from(destructive_quote.gold)
    );
    assert!(
        !protected
            .items
            .iter()
            .any(|item| item.identity() == guard.identity())
    );
    assert_eq!(
        protected
            .items
            .iter()
            .find(|item| item.identity() == gear.identity())
            .unwrap()
            .dimensional_attribute(),
        2
    );
    let certain_ticket = app.resources.items.get(10000909).unwrap();
    let chance_ticket = app.resources.items.get(10012108).unwrap();
    assert_eq!(
        certain_ticket
            .amplification_ticket
            .as_ref()
            .unwrap()
            .target_level,
        10
    );
    assert_eq!(
        chance_ticket
            .amplification_ticket
            .as_ref()
            .unwrap()
            .success_chance,
        90
    );
    assert!(app.resources.items.get(10089968).is_err());
    app.db
        .edit_assets(3, protected.revision, |assets, _| {
            assets.grant(certain_ticket, 1, serde_json::Value::Null)?;
            assets.grant(chance_ticket, 1, serde_json::Value::Null)
        })
        .unwrap();
    let original = app.db.assets(3).unwrap();
    app.dispatch(&mut smith, 36, &[0; 13], 7).unwrap();
    let mut coupon = amplify;
    let source = original
        .items
        .iter()
        .find(|item| item.template == chance_ticket.template)
        .unwrap();
    coupon[8..10].copy_from_slice(&(source.position.slot + 1).to_le_bytes());
    let missed = app.reinforce(&smith, &coupon, 7, |_| Ok(90)).unwrap();
    assert_eq!(&missed[0].body[10..15], &[1, 0, 1, 0, 0]);
    let missed = app.db.assets(3).unwrap();
    assert_eq!(missed.gold, original.gold);
    assert!(
        !missed
            .items
            .iter()
            .any(|item| item.identity() == source.identity())
    );
    let source = missed
        .items
        .iter()
        .find(|item| item.template == certain_ticket.template)
        .unwrap();
    coupon[8..10].copy_from_slice(&(source.position.slot + 1).to_le_bytes());
    sql.execute_batch(
        "CREATE TRIGGER reject_amplification_ticket AFTER UPDATE ON character_assets
        WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'amplification ticket rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut smith, 80, 105, &coupon, 7)
        .unwrap_err();
    assert!(format!("{error:#}").contains("amplification ticket rollback"));
    assert_eq!(app.db.assets(3).unwrap(), missed);
    sql.execute_batch("DROP TRIGGER reject_amplification_ticket")
        .unwrap();
    let applied = recent
        .dispatch(&app, &mut smith, 80, 105, &coupon, 7)
        .unwrap();
    assert_eq!(&applied[0].body[10..15], &[1, 0, 0, 10, 0]);
    assert_eq!(applied[0].body[1], 1);
    let upgraded = app.db.assets(3).unwrap();
    assert_eq!(upgraded.gold, missed.gold);
    assert!(
        !upgraded
            .items
            .iter()
            .any(|item| item.identity() == source.identity())
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 80, 105, &coupon, 7)
            .unwrap()[0],
        wire::a(80, [0, 0, 0])
    );
    assert_eq!(app.db.assets(3).unwrap(), upgraded);
    let (_, town) = crate::tests::login(&app, 11, 2);
    let inventory = &town
        .iter()
        .find(|packet| packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap()
        .body;
    let row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| row[..2] == coupon[2..4])
        .unwrap();
    assert_eq!([row[10], row[19]], [10, 2]);
    let bead = app.resources.items.get(10012666).unwrap();
    let rules = bead.enchant_bead.as_ref().unwrap();
    assert_eq!(
        (rules.card, rules.slots.as_slice(), rules.cooldown_seconds),
        (3600, &[0][..], 10)
    );
    assert_eq!(app.resources.items.enchantment_fame(3600), 69);
    app.db
        .edit_assets(3, upgraded.revision, |assets, _| {
            assets.grant(bead, 2, serde_json::Value::Null)
        })
        .unwrap();
    let original = app.db.assets(3).unwrap();
    let source = original
        .items
        .iter()
        .find(|item| item.template == bead.template)
        .unwrap();
    let mut enchant = [0; 10];
    enchant[1..3].copy_from_slice(&(source.position.slot + 1).to_le_bytes());
    enchant[4..6].copy_from_slice(&coupon[2..4]);
    let mut wrong = enchant;
    wrong[6] = 1;
    assert!(app.dispatch(&mut smith, 272, &wrong, 8).is_err());
    sql.execute_batch(
        "CREATE TRIGGER reject_enchant AFTER UPDATE ON character_assets
        WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'bead rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut smith, 272, 106, &enchant, 8)
        .unwrap_err();
    assert!(format!("{error:#}").contains("bead rollback"));
    assert_eq!(app.db.assets(3).unwrap(), original);
    sql.execute_batch("DROP TRIGGER reject_enchant").unwrap();
    let applied = recent
        .dispatch(&app, &mut smith, 272, 106, &enchant, 8)
        .unwrap();
    assert_eq!(applied[2], wire::a(272, [1, 0, enchant[4], enchant[5]]));
    assert_eq!(wire::u32at(&applied[0].body, 3 + 14).unwrap(), 3600);
    assert_eq!(wire::u32at(&applied[1].body, 3 + 6).unwrap(), 1);
    let enchanted = app.db.assets(3).unwrap();
    assert_eq!(enchanted.cooldowns.get(&bead.template), Some(&18));
    assert_eq!(enchanted.gold, original.gold);
    let item = enchanted
        .items
        .iter()
        .find(|item| item.position == blade.position)
        .unwrap();
    assert_eq!(
        (
            item.reinforcement(),
            item.dimensional_attribute(),
            item.enchant_card()
        ),
        (10, 2, 3600)
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 272, 106, &enchant, 9)
            .unwrap()[0],
        wire::a(272, [0, 19, 0])
    );
    assert!(app.dispatch(&mut smith, 272, &enchant, 18).is_err());
    assert_eq!(app.db.assets(3).unwrap(), enchanted);
    let (_, town) = crate::tests::login(&app, 11, 2);
    let inventory = &town
        .iter()
        .find(|packet| packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap()
        .body;
    let row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| row[..2] == enchant[4..6])
        .unwrap();
    assert_eq!(wire::u32at(row, 14).unwrap(), 3600);
    let hunter = app.db.get(4).unwrap();
    assert!(
        cbow.can_wear(hunter.level, hunter.job, hunter.grow, |skill| hunter
            .skills
            .iter()
            .any(|row| row.id == skill && row.level > 0))
    );
    let hunter_assets = app.db.assets(4).unwrap();
    app.db
        .edit_assets(4, hunter_assets.revision, |assets, _| {
            assets.grant(cbow, 1, item.metadata.clone())
        })
        .unwrap();
    let hunter_assets = app.db.assets(4).unwrap();
    let hunter_weapon = hunter_assets
        .items
        .iter()
        .find(|item| item.position == game::inventory::Position::worn(0).unwrap())
        .unwrap();
    let old_weapon = app
        .resources
        .items
        .get(hunter_weapon.template)
        .unwrap()
        .client_equipment
        .unwrap()
        .template;
    let enchanted_weapon = hunter_assets
        .items
        .iter()
        .find(|item| {
            item.position.container == game::inventory::Container::Bag
                && item.enchant_card() == 3600
        })
        .unwrap();
    let mut wear = charm_move(
        u8::try_from(enchanted_weapon.position.slot + 9).unwrap(),
        cbow.template,
        3,
        12,
        old_weapon,
    );
    wear[7] = 1;
    let (mut hunter_session, _) = crate::tests::login(&app, 11, 3);
    let packets = app.dispatch(&mut hunter_session, 19, &wear, 18).unwrap();
    let appearance = packets
        .iter()
        .find(|packet| packet.id == 2 && packet.body.first() == Some(&0))
        .unwrap();
    let start = 227 + wire::u32at(&appearance.body, 217).unwrap() as usize;
    assert_eq!(wire::u32at(&appearance.body, start + 30).unwrap(), 3600);
    let state = packets
        .iter()
        .find(|packet| packet.id == 2 && packet.body.first() == Some(&1))
        .unwrap();
    assert_eq!(wire::u32at(&state.body, 347 + 32).unwrap(), 3600);
    let donor = app.resources.items.get(100050897).unwrap();
    let target = app.resources.items.get(100050898).unwrap();
    let material = app.resources.items.get(10312876).unwrap();
    let rules = app.resources.equipment.npc_inheritance.as_ref().unwrap();
    rules.check(donor, target).unwrap();
    assert_eq!(rules.cost(0).unwrap(), 25_000);
    assert_eq!(rules.cost(material.template).unwrap(), 5);
    let before_inheritance = app.db.assets(3).unwrap();
    app.db
        .edit_assets(3, before_inheritance.revision, |assets, _| {
            assets.grant(
                donor,
                1,
                json!({"reinforcement":10,"dimensional":3,"enchant_card":3754}),
            )?;
            assets.grant(target, 1, json!({"reinforcement":2}))?;
            assets.grant(material, 5, serde_json::Value::Null)?;
            assets.credit(25_000)
        })
        .unwrap();
    let initial = app.db.assets(3).unwrap();
    let source = initial
        .items
        .iter()
        .find(|item| item.template == donor.template)
        .unwrap();
    let recipient = initial
        .items
        .iter()
        .find(|item| item.template == target.template)
        .unwrap();
    let gold = initial.gold;
    let mut transfer = [0; 23];
    transfer[..2].copy_from_slice(&(source.position.slot + 9).to_le_bytes());
    transfer[2..6].copy_from_slice(&donor.template.to_le_bytes());
    transfer[6..8].copy_from_slice(&(recipient.position.slot + 9).to_le_bytes());
    transfer[8..12].copy_from_slice(&target.template.to_le_bytes());
    transfer[12..16].fill(255);
    assert!(app.dispatch(&mut smith, 1722, &transfer, 19).is_err());
    app.dispatch(
        &mut smith,
        36,
        &[21, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0],
        19,
    )
    .unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_inheritance AFTER UPDATE ON character_assets
        WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'inheritance rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut smith, 1722, 107, &transfer, 19)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("inheritance rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(3).unwrap(), initial);
    sql.execute_batch("DROP TRIGGER reject_inheritance")
        .unwrap();
    let applied = recent
        .dispatch(&app, &mut smith, 1722, 107, &transfer, 19)
        .unwrap();
    assert_eq!(applied[0].body.len(), 15);
    assert_eq!(&applied[0].body[1..7], &transfer[..6]);
    assert_eq!(&applied[0].body[8..14], &transfer[6..12]);
    let saved = app.db.assets(3).unwrap();
    let bare = saved
        .items
        .iter()
        .find(|item| item.identity() == source.identity())
        .unwrap();
    let inherited = saved
        .items
        .iter()
        .find(|item| item.identity() == recipient.identity())
        .unwrap();
    assert_eq!(
        (
            bare.reinforcement(),
            bare.dimensional_attribute(),
            bare.enchant_card()
        ),
        (0, 0, 0)
    );
    assert_eq!(
        (
            inherited.reinforcement(),
            inherited.dimensional_attribute(),
            inherited.enchant_card()
        ),
        (10, 3, 3754)
    );
    assert!(bare.inherited() && inherited.inherited());
    assert_eq!(saved.gold, gold - 25_000);
    assert_eq!(
        wire::inventory::visible_bag_quantity(&saved, &app.resources.items, material.template),
        5
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 1722, 107, &transfer, 19)
            .unwrap()[0],
        wire::a(1722, [0, 19, 0])
    );
    assert_eq!(app.db.assets(3).unwrap(), saved);
    let original_request = transfer;
    transfer[..6].copy_from_slice(&original_request[6..12]);
    transfer[6..12].copy_from_slice(&original_request[..6]);
    transfer[16..20].copy_from_slice(&material.template.to_le_bytes());
    app.dispatch(&mut smith, 1722, &transfer, 20).unwrap();
    let returned = app.db.assets(3).unwrap();
    assert_eq!(returned.gold, saved.gold);
    assert_eq!(
        wire::inventory::visible_bag_quantity(&returned, &app.resources.items, material.template),
        0
    );
    let (_, town) = crate::tests::login(&app, 11, 2);
    let inventory = &town
        .iter()
        .find(|packet| packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap()
        .body;
    let row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| row[..2] == transfer[6..8])
        .unwrap();
    assert_eq!(
        (row[10], row[19], row[0x7b], wire::u32at(row, 14).unwrap()),
        (10, 3, 2, 3754)
    );
    let device = app.resources.items.get(490013850).unwrap();
    let emblem = app.resources.items.get(10312690).unwrap();
    assert_eq!(donor.socket_colors, [4, 4]);
    assert_eq!(device.socket_material.as_ref().unwrap().mask, 0);
    assert_eq!(emblem.socket_material.as_ref().unwrap().mask, 4);
    assert_eq!(emblem.fame, 46);
    app.db
        .edit_assets(3, returned.revision, |assets, _| {
            assets.grant(device, 1, serde_json::Value::Null)?;
            assets.grant(emblem, 2, serde_json::Value::Null)
        })
        .unwrap();
    let before = app.db.assets(3).unwrap();
    let tool = before
        .items
        .iter()
        .find(|item| item.template == device.template)
        .unwrap();
    let emblem_stack = before
        .items
        .iter()
        .find(|item| item.template == emblem.template)
        .unwrap();
    assert_eq!(emblem_stack.position.slot + 1, 289);
    let mut open = [0; 8];
    open[..6].copy_from_slice(&transfer[6..12]);
    open[6..].copy_from_slice(&(tool.position.slot + 1).to_le_bytes());
    let opened = recent
        .dispatch(&app, &mut smith, 908, 108, &open, 21)
        .unwrap();
    assert_eq!(
        opened[1],
        wire::a(908, [1, open[0], open[1], open[6], open[7]])
    );
    assert_eq!(opened[0].body[3 + 0x3c], 2);
    assert_eq!(&opened[0].body[3 + 0x3d..3 + 0x45], &[255; 8]);
    assert_eq!(
        recent
            .dispatch(&app, &mut smith, 908, 108, &open, 21)
            .unwrap()[0],
        wire::a(908, [0, 19, 0])
    );
    let opened = app.db.assets(3).unwrap();
    assert!(
        !opened
            .items
            .iter()
            .any(|item| item.identity() == tool.identity())
    );
    let mut inlay = open[..6].to_vec();
    inlay.push(2);
    for socket in [0, 1] {
        inlay.extend(289u16.to_le_bytes());
        inlay.extend(emblem.template.to_le_bytes());
        inlay.push(socket);
    }
    inlay.push(1);
    sql.execute_batch(
        "CREATE TRIGGER reject_inlay AFTER UPDATE ON character_assets
        WHEN NEW.character_id=3 BEGIN SELECT RAISE(ABORT,'emblem rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut smith, 907, 109, &inlay, 21)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("emblem rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(3).unwrap(), opened);
    sql.execute_batch("DROP TRIGGER reject_inlay").unwrap();
    let inlaid = recent
        .dispatch(&app, &mut smith, 907, 109, &inlay, 21)
        .unwrap();
    assert_eq!(inlaid[2], wire::a(907, [1, 1, 33, 1, 0, 0, 0, 0]));
    let inlaid = app.db.assets(3).unwrap();
    assert!(
        !inlaid
            .items
            .iter()
            .any(|item| item.identity() == emblem_stack.identity())
    );
    assert_eq!(
        inlaid
            .items
            .iter()
            .find(|item| item.template == donor.template)
            .unwrap()
            .sockets(),
        [10312690; 2]
    );
    let (_, town) = crate::tests::login(&app, 11, 2);
    let inventory = &town
        .iter()
        .find(|packet| packet.id == 13 && packet.body.first() == Some(&0))
        .unwrap()
        .body;
    let row = inventory[5..]
        .as_chunks::<203>()
        .0
        .iter()
        .find(|row| row[..2] == open[..2])
        .unwrap();
    assert_eq!(row[0x3c], 2);
    assert_eq!(
        (
            wire::u32at(row, 0x3d).unwrap(),
            wire::u32at(row, 0x41).unwrap()
        ),
        (10312690, 10312690)
    );

    let avatar = [117500005, 417500026, 117500004]
        .into_iter()
        .find_map(|id| {
            let gear = app.resources.items.get(id).ok()?;
            (!gear.avatar_requires_source
                && gear.avatar_drill_required
                && gear.socket_colors == [16, 4, 4])
            .then_some(gear)
        })
        .expect("原始弓箭手稀有上衣缺少白金和绿色孔位");
    let drill = app.resources.items.get(7421).unwrap();
    assert!(drill.socket_material.as_ref().unwrap().avatar_drill);
    let initial = app.db.assets(4).unwrap();
    app.db
        .edit_assets(4, initial.revision, |assets, _| {
            assets.grant(avatar, 1, Value::Null)?;
            assets.grant(drill, 1, Value::Null)?;
            assets.grant(emblem, 3, Value::Null)
        })
        .unwrap();
    let before = app.db.assets(4).unwrap();
    let costume = before
        .items
        .iter()
        .find(|item| item.template == avatar.template)
        .unwrap();
    let tool = before
        .items
        .iter()
        .find(|item| item.template == drill.template)
        .unwrap();
    let badges = before
        .items
        .iter()
        .find(|item| item.template == emblem.template)
        .unwrap();
    assert_eq!(costume.avatar_sockets(avatar), ([0; 5], [0; 5]));
    let mut open_avatar = costume.position.slot.to_le_bytes().to_vec();
    open_avatar.extend(avatar.template.to_le_bytes());
    open_avatar.extend((tool.position.slot + 1).to_le_bytes());
    let mut lay = vec![1];
    lay.extend(costume.position.slot.to_le_bytes());
    lay.extend(avatar.template.to_le_bytes());
    lay.push(1);
    lay.extend((badges.position.slot + 1).to_le_bytes());
    lay.extend(emblem.template.to_le_bytes());
    lay.extend([1, 1]);
    use wire::sockets::{AVATAR_INLAY, AVATAR_OPEN};
    assert!(
        app.dispatch(&mut hunter_session, AVATAR_INLAY, &lay, 22)
            .is_err()
    );
    let opened = recent
        .dispatch(
            &app,
            &mut hunter_session,
            AVATAR_OPEN,
            110,
            &open_avatar,
            22,
        )
        .unwrap();
    assert_eq!(
        (opened[0].id, opened[1].id, opened[2].id),
        (13, AVATAR_OPEN, 14)
    );
    let row_len = 203 + 42 + 4;
    let row = opened[0].body[5..]
        .chunks_exact(row_len)
        .find(|row| wire::u16at(row, 0).unwrap() == costume.position.slot)
        .unwrap();
    assert_eq!(wire::u32at(row, 203).unwrap(), 30);
    assert_eq!(wire::u16at(row, 207).unwrap(), 16);
    assert_eq!(wire::u16at(row, 213).unwrap(), 4);
    let offset = 3 + 203;
    assert_eq!(
        recent
            .dispatch(
                &app,
                &mut hunter_session,
                AVATAR_OPEN,
                110,
                &open_avatar,
                22
            )
            .unwrap()[0],
        wire::a(AVATAR_OPEN, [0; 3])
    );
    let opened = app.db.assets(4).unwrap();
    assert!(
        !opened
            .items
            .iter()
            .any(|item| item.identity() == tool.identity())
    );
    let mut wrong_color = lay.clone();
    wrong_color[14] = 0;
    assert!(
        app.dispatch(&mut hunter_session, AVATAR_INLAY, &wrong_color, 22)
            .is_err()
    );
    sql.execute_batch(
        "CREATE TRIGGER reject_avatar_inlay AFTER UPDATE ON character_assets
        WHEN NEW.character_id=4 BEGIN SELECT RAISE(ABORT,'avatar emblem rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut hunter_session, AVATAR_INLAY, 111, &lay, 22)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("avatar emblem rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(4).unwrap(), opened);
    sql.execute_batch("DROP TRIGGER reject_avatar_inlay")
        .unwrap();
    let inlaid = recent
        .dispatch(&app, &mut hunter_session, AVATAR_INLAY, 111, &lay, 22)
        .unwrap();
    assert_eq!(
        wire::u32at(&inlaid[1].body, offset + 12).unwrap(),
        emblem.template
    );
    let saved = app.db.assets(4).unwrap();
    app.dispatch(&mut hunter_session, AVATAR_INLAY, &lay, 22)
        .unwrap();
    assert_eq!(app.db.assets(4).unwrap(), saved);

    let mut wear = charm_move(
        u8::try_from(costume.position.slot).unwrap(),
        avatar.template,
        3,
        3,
        0,
    );
    wear[0] = 1;
    wear[7] = 1;
    app.dispatch(&mut hunter_session, 19, &wear, 22).unwrap();
    lay[0] = 3;
    lay[1..3].copy_from_slice(&3u16.to_le_bytes());
    lay[14..].copy_from_slice(&[2, 0]);
    let inlaid = app
        .dispatch(&mut hunter_session, AVATAR_INLAY, &lay, 22)
        .unwrap();
    let worn = inlaid
        .iter()
        .find(|p| p.id == 2 && p.body.first() == Some(&1))
        .unwrap();
    assert_eq!(wire::u32at(&worn.body, 348).unwrap(), avatar.template);
    assert_eq!(
        (
            wire::u32at(&worn.body, 347 + 52).unwrap(),
            wire::u32at(&worn.body, 347 + 58).unwrap()
        ),
        (emblem.template, emblem.template)
    );
    let (_, town) = crate::tests::login(&app, 11, 3);
    let worn = town
        .iter()
        .find(|p| p.id == 2 && p.body.first() == Some(&1))
        .unwrap();
    assert_eq!(wire::u32at(&worn.body, 347 + 58).unwrap(), emblem.template);
    assert_eq!(
        app.db
            .assets(4)
            .unwrap()
            .items
            .iter()
            .find(|item| item.identity() == badges.identity())
            .unwrap()
            .quantity,
        1
    );
    wear[3..7].fill(0);
    wear[14..18].copy_from_slice(&avatar.template.to_le_bytes());
    app.dispatch(&mut hunter_session, 19, &wear, 22).unwrap();
    let unmounted = app.db.assets(4).unwrap();
    assert_eq!(
        unmounted
            .items
            .iter()
            .find(|item| item.identity() == costume.identity())
            .unwrap()
            .position,
        costume.position
    );
    drop(sql);
    let material = app.resources.items.get(3260).unwrap();
    assert!(matches!(
        material.bag_page,
        Some(resources::items::BagPage::Materials)
    ));
    assert!(material.max_stack > 0 && material.client_material == Some(3260));
    let quest_item = app.resources.items.get(10335387).unwrap();
    assert!(matches!(
        quest_item.bag_page,
        Some(resources::items::BagPage::Quest)
    ));
    assert!(quest_item.personal_warehouse_blocked && !quest_item.account_warehouse_allowed);
    assert!(quest_item.buy_price.is_none() && quest_item.sell_price.is_none());
    let revision = app.db.assets(4).unwrap().revision;
    request(
        &app,
        4,
        revision,
        json!({"action":"grant","template":3260,"quantity":3}),
    )
    .unwrap();
    let (mut material_session, material_town) = crate::tests::login(&app, 11, 3);
    let material_bag = &material_town
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let row = material_bag[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == 121)
        .unwrap();
    assert_eq!(wire::u32at(row, 2).unwrap(), 3260);
    assert_eq!(wire::u32at(row, 6).unwrap(), 3);
    let discard = [
        15, 0, 0, 0, 16, 0, 26, 9, 8, 1, 16, 121, 24, 188, 25, 32, 1, 32, 0, 0,
    ];
    let replies = app
        .dispatch(&mut material_session, 18, &discard, 0)
        .unwrap();
    let row = replies[1].body[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == 121)
        .unwrap();
    assert_eq!(wire::u32at(row, 2).unwrap(), 3260);
    assert_eq!(wire::u32at(row, 6).unwrap(), 2);
    let warehouse_ticket = app.resources.items.get(2660237).unwrap();
    assert!(warehouse_ticket.warehouse_ticket.is_some());
    let revision = app.db.assets(4).unwrap().revision;
    request(
        &app,
        4,
        revision,
        json!({"action":"grant","template":2660237,"quantity":1}),
    )
    .unwrap();
    let packets = app
        .dispatch(&mut material_session, 400, &65u16.to_le_bytes(), 0)
        .unwrap();
    assert_eq!(packets[2], wire::n(66, [1, 0, 24, 0]));
    assert_eq!(wire::u32at(&packets[1].body, 5).unwrap(), u32::MAX);
    assert_eq!(app.db.assets(4).unwrap().warehouse_capacity, 24);
    let revision = app.db.assets(4).unwrap().revision;
    app.db
        .edit_assets(4, revision, |assets, _| assets.credit(3_000_000))
        .unwrap();
    let opened = app.dispatch(&mut material_session, 305, &[], 0).unwrap();
    assert_eq!(wire::u16at(&opened[2].body, 1).unwrap(), 1);
    assert_eq!(app.db.assets(4).unwrap().gold, 2_900_000);
    let upgraded = app.dispatch(&mut material_session, 306, &[], 0).unwrap();
    assert_eq!(wire::u16at(&upgraded[2].body, 1).unwrap(), 8);
    assert_eq!(app.db.assets(4).unwrap().gold, 900_000);
    assert!(app.dispatch(&mut material_session, 306, &[], 0).is_err());
    let deposit = app
        .dispatch(&mut material_session, 307, &600_000u32.to_le_bytes(), 0)
        .unwrap();
    let (_, other_role) = crate::tests::login(&app, 11, 4);
    assert!(other_role.contains(&deposit[2]));
    let shared_material = app
        .resources
        .items
        .definitions()
        .find(|item| {
            item.template != 3260
                && item.account_warehouse_allowed
                && matches!(item.bag_page, Some(resources::items::BagPage::Materials))
        })
        .unwrap();
    let revision = app.db.assets(4).unwrap().revision;
    request(
        &app,
        4,
        revision,
        json!({
            "action":"grant", "template":shared_material.template, "quantity":1
        }),
    )
    .unwrap();
    let source = app
        .db
        .assets(4)
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.template == shared_material.template)
        .unwrap();
    let client_slot = u8::try_from(source.position.slot + 1).unwrap();
    let template = shared_material.client_material.unwrap();
    let stored = app
        .dispatch(
            &mut material_session,
            19,
            &charm_move(client_slot, template, 12, 0, 0),
            0,
        )
        .unwrap();
    let (mut other_role, entered) = crate::tests::login(&app, 11, 4);
    assert!(entered.contains(&stored[2]));
    let mut withdrawal = charm_move(0, template, 0, 121, 0);
    withdrawal[0] = 12;
    app.dispatch(&mut other_role, 19, &withdrawal, 0).unwrap();
    let recovered = app
        .db
        .assets(5)
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.identity() == source.identity())
        .unwrap();
    assert_eq!(recovered.template, source.template);
    assert_eq!(recovered.position.slot, 120);
    let mut buy = 3164u32.to_le_bytes().to_vec();
    for value in [1u32, 4, 11] {
        buy.extend(value.to_le_bytes());
    }
    buy.push(0);
    assert!(app.dispatch(&mut material_session, 21, &buy, 0).is_err());
    app.dispatch(
        &mut material_session,
        36,
        &[40, 0, 0, 0, 1, 0, 0, 0, 21, 6, 157, 0, 0],
        0,
    )
    .unwrap();
    assert!(
        app.resources
            .town_shops
            .shelf((40, 1), 110, &[3156], &[], 11, 4)
            .unwrap()
            .sells(16, 3164)
    );
    assert!(
        app.resources
            .town_shops
            .shelf((40, 1), 110, &[], &[], 11, 4)
            .is_none()
    );
    let revision = app.db.assets(4).unwrap().revision;
    let mut recent = crate::replay::RecentRequests::default();
    let bought = recent
        .dispatch(&app, &mut material_session, 21, 40, &buy, 0)
        .unwrap();
    assert_eq!(wire::u32at(&bought[0].body, 1).unwrap(), 200_000);
    assert_eq!(wire::u32at(&bought[0].body, 23).unwrap(), 3164);
    assert_eq!(app.db.assets(4).unwrap().revision, revision + 1);
    assert_eq!(
        recent
            .dispatch(&app, &mut material_session, 21, 40, &buy, 0)
            .unwrap()[0]
            .body[0],
        0
    );
    let slot = wire::u16at(&bought[0].body, 21).unwrap();
    let mut sale = 11u32.to_le_bytes().to_vec();
    sale.extend(4u32.to_le_bytes());
    sale.extend([1, 0]);
    sale.extend(slot.to_le_bytes());
    sale.extend(1u32.to_le_bytes());
    sale.extend(((u32::from(slot) + 1) * 2).to_le_bytes());
    let sold = app.dispatch(&mut material_session, 22, &sale, 0).unwrap();
    assert_eq!(wire::u32at(&sold[0].body, 1).unwrap(), 200_001);
    let hunter = app.db.get(4).unwrap();
    let shelf = app
        .resources
        .town_shops
        .shelf((40, 1), hunter.level, &[3156], &[], 11, 4)
        .unwrap();
    let weapon = app
        .resources
        .items
        .definitions()
        .find(|item| {
            item.equipment_slot == Some(0)
                && item.buy_price.is_some_and(|price| price < 200_001)
                && item.equipment_sale.is_some()
                && shelf.sells(hunter.job, item.template)
                && item.can_wear(hunter.level, hunter.job, hunter.grow, |skill| {
                    hunter
                        .skills
                        .iter()
                        .any(|entry| entry.id == skill && entry.level > 0)
                })
        })
        .expect("雾神版本卡坤货架缺少猎人可穿戴的普通金币武器");
    let price = weapon.buy_price.unwrap();
    let gear = weapon.client_equipment.unwrap();
    let mut buy_gear = buy.clone();
    buy_gear[..4].copy_from_slice(&gear.template.to_le_bytes());
    let purchase = app
        .dispatch(&mut material_session, 21, &buy_gear, 0)
        .unwrap();
    let gear_slot = wire::u16at(&purchase[0].body, 21).unwrap();
    assert_eq!(wire::u32at(&purchase[0].body, 23).unwrap(), gear.template);
    assert_eq!(wire::u16at(&purchase[0].body, 32).unwrap(), gear.durability);
    assert_eq!(app.db.assets(4).unwrap().gold, 200_001 - price);
    let worn = app
        .db
        .assets(4)
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.position == game::inventory::Position::worn(0).unwrap())
        .unwrap();
    let old_template = app
        .resources
        .items
        .get(worn.template)
        .unwrap()
        .client_equipment
        .unwrap()
        .template;
    let movement = charm_move(
        gear_slot.try_into().unwrap(),
        gear.template,
        3,
        12,
        old_template,
    );
    let equipped_packets = app
        .dispatch(&mut material_session, 19, &movement, 0)
        .unwrap();
    let equipped = app
        .db
        .assets(4)
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.position == game::inventory::Position::worn(0).unwrap())
        .unwrap();
    assert_eq!(equipped.template, weapon.template);
    let movement = charm_move(
        gear_slot.try_into().unwrap(),
        old_template,
        3,
        12,
        gear.template,
    );
    let restored_packets = app
        .dispatch(&mut material_session, 19, &movement, 0)
        .unwrap();
    let revision = app.db.assets(4).unwrap().revision;
    app.db
        .edit_assets(4, revision, |assets, _| {
            assets.credit(100_000)?;
            let item = assets
                .items
                .iter_mut()
                .find(|item| item.identity() == equipped.identity())
                .unwrap();
            item.durability = Some(0);
            Ok(())
        })
        .unwrap();
    let paper = app.dispatch(&mut material_session, 21, &buy, 0).unwrap();
    let paper_slot = wire::u16at(&paper[0].body, 21).unwrap();
    sale.truncate(8);
    sale.push(2);
    for slot in [gear_slot, paper_slot] {
        sale.push(0);
        sale.extend(slot.to_le_bytes());
        sale.extend(1u32.to_le_bytes());
        sale.extend(((u32::from(slot) + 1) * 2).to_le_bytes());
    }
    let mut bad_sale = sale.clone();
    bad_sale[23..27].copy_from_slice(&2u32.to_le_bytes());
    bad_sale[27..31].copy_from_slice(&((u32::from(paper_slot) + 2) * 2).to_le_bytes());
    let before_sale = app.db.assets(4).unwrap();
    assert!(
        recent
            .dispatch(&app, &mut material_session, 22, 42, &bad_sale, 0)
            .is_err()
    );
    assert_eq!(app.db.assets(4).unwrap(), before_sale);
    let sold = recent
        .dispatch(&app, &mut material_session, 22, 42, &sale, 0)
        .unwrap();
    assert_eq!(wire::u32at(&sold[0].body, 5).unwrap(), 2);
    assert_eq!(app.db.assets(4).unwrap().gold, before_sale.gold + 1);
    assert_eq!(
        recent
            .dispatch(&app, &mut material_session, 22, 42, &sale, 0)
            .unwrap()[0]
            .body[0],
        0
    );
    let leave = app.dispatch(&mut material_session, 3, &[1], 0).unwrap();
    assert_eq!(leave, [wire::a(3, [1, 0, 0, 0, 0])]);
    app.db.record_progress(4, resources::quests::quest_progress_id(21284), |progress| {
        progress.accepted = true;
        progress.claimed = true;
        Ok(())
    }).unwrap();
    let (mut island_session, island_town) = crate::tests::login(&app, 91, 3);
    let mut fame = 4u32.to_le_bytes().to_vec();
    fame.extend(57_067u32.to_le_bytes().repeat(2));
    let fame = wire::n(2265, fame);
    for packets in [
        &material_town,
        &equipped_packets,
        &restored_packets,
        &island_town,
    ] {
        let fame_index = packets.iter().position(|packet| *packet == fame).unwrap();
        for (subtype, offset) in [(0, 151), (1, 26)] {
            let actor = packets[..fame_index]
                .iter()
                .find(|p| p.id == 2 && p.body[0] == subtype)
                .unwrap();
            assert_eq!(wire::u32at(&actor.body, offset).unwrap(), 57_067);
        }
    }
    crate::tests::enter_dusky_island_on_highest_tier(&app, &mut island_session);
    let legacy = App::fixture(Path::new(":memory:"), None).unwrap();
    let mut baseline = app.resources.catalog.clone();
    baseline
        .jobs
        .retain(|job, _| legacy.resources.catalog.jobs.contains_key(job));
    for (&job, career) in &mut baseline.jobs {
        // 旧目录保留了各阶减免额，但未保存任务号。先核对任务与金额的对应关系，再仅去除新字段。
        for (&id, skill) in &mut career.skills {
            let old = &legacy.resources.catalog.jobs[&job].skills[&id];
            assert_eq!(skill.discounts, old.discounts, "职业 {job} 技能 {id} 的 SP 减免额变化");
            assert_eq!(
                skill.discount_quest.is_some(), !skill.discounts.is_empty(),
                "职业 {job} 技能 {id} 的 SP 条件不完整"
            );
            assert!(old.discount_quest.is_none(), "旧目录已包含 SP 任务号，请直接对比");
            skill.discount_quest = None;
        }
        career.branches.clear();
        career.fame_profiles.clear();
    }
    baseline.experience.clear();
    baseline.island_fame = None;
    baseline.starting_town = None;
    baseline.forging_fame_ranks.clear();
    // The legacy fixture predates native entrance coordinates and level rules.
    assert_eq!(
        serde_json::to_value(&baseline.island_entrance).unwrap(),
        json!({
            "recruit": {"town":178, "area":1, "x":891, "y":327},
            "camp": {"town":178, "area":2, "x":632, "y":146},
            "gate":330, "minimum":100, "quests":[],
            "channel_requirement":{"status":"known","minimum_level":110,"quest":21284}
        }),
        "幽暗岛原生入口与资源样本不符"
    );
    baseline.island_entrance = Default::default();
    for dungeon in &mut baseline.dungeons {
        dungeon.room_exits.clear();
    }
    assert!(
        serde_json::to_vec(&baseline).unwrap()
            == serde_json::to_vec(&legacy.resources.catalog).unwrap(),
        "旧职业、点数和副本的基础配置与 PVF 有差异"
    );
    let role = app.db.roles().unwrap().remove(1);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    for (list, slot, bag_slot) in [
        (0u8, 12u8, 9u8),
        (0, 14, 9),
        (0, 19, 9),
        (0, 13, 9),
        (1, 3, 0),
        (7, 26, 0),
        (7, 27, 160),
        (7, 28, 160),
        (7, 29, 160),
        (46, 34, 0),
    ] {
        let item = app
            .resources
            .items
            .definitions()
            .find(|item| {
                let Some(gear) = item.client_equipment else {
                    return false;
                };
                let local_slot = match list {
                    0 if !gear.creature && gear.avatar_ability.is_none() => slot - 12,
                    1 if gear.avatar_ability.is_some() => slot,
                    7 if gear.creature => slot,
                    46 if item.is_talisman() => slot,
                    _ => return false,
                };
                gear.template == item.template
                    && !item.avatar_requires_source
                    && item.equipment_slot == Some(local_slot)
                    && item.can_wear(role.level, role.job, role.grow, |skill| {
                        role.skills
                            .iter()
                            .any(|row| row.id == skill && row.level > 0)
                    })
            })
            .unwrap_or_else(|| panic!("PVF 缺少角色可穿戴列表 {list} 槽 {slot}"));
        let revision = app.db.assets(role.id).unwrap().revision;
        request(
            &app,
            role.id,
            revision,
            json!({
                "action":"grant", "template":item.template, "quantity":1
            }),
        )
        .unwrap();
        let assets = app.db.assets(role.id).unwrap();
        let granted = assets
            .items
            .iter()
            .find(|entry| entry.template == item.template)
            .unwrap();
        let occupied = assets.items.iter().find(|entry| {
            entry.position.container == game::inventory::Container::Worn
                && Some(entry.position.slot) == item.worn_slot().map(u16::from)
        });
        // A weapon exchange occupies the old main inventory slot.
        let source_slot = if list == 0 {
            u8::try_from(granted.position.slot + 9).unwrap()
        } else {
            bag_slot
        };
        let mut movement = [0u8; 28];
        movement[0] = list;
        movement[1] = source_slot;
        movement[3..7].copy_from_slice(&item.template.to_le_bytes());
        movement[7] = 1;
        movement[11] = 3;
        movement[12] = slot;
        if let Some(occupied) = occupied {
            let template = app
                .resources
                .items
                .get(occupied.template)
                .unwrap()
                .client_equipment
                .unwrap()
                .template;
            movement[14..18].copy_from_slice(&template.to_le_bytes());
        }
        movement[22..26].fill(255);
        if slot == 26 {
            (session, _) = crate::tests::login(&app, 11, 1);
        }
        let packets = app.dispatch(&mut session, 19, &movement, 0).unwrap();
        assert_eq!(packets[0].body[0], 1);
        assert!(packets.iter().any(|p| p.id == 2 && p.body[0] == 1));
        let equipped = app.db.assets(role.id).unwrap();
        assert_eq!(
            equipped
                .items
                .iter()
                .find(|entry| entry.id == granted.id)
                .unwrap()
                .position,
            game::inventory::Position::worn(item.worn_slot().unwrap().into()).unwrap()
        );
    }
    let rune = app.resources.items.get(10355242).unwrap();
    assert_eq!(rune.rune_color, Some(1));
    assert!(!rune.can_wear(110, 16, 1, |_| false));
    assert!(rune.can_wear(110, 16, 3, |_| false));
    let hunter = 4;
    for template in [100400000, rune.template] {
        let revision = app.db.assets(hunter).unwrap().revision;
        request(
            &app,
            hunter,
            revision,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, _) = crate::tests::login(&app, 11, 3);
    let mut talisman = [0; 28];
    talisman[0] = 46;
    talisman[3..7].copy_from_slice(&100400000u32.to_le_bytes());
    talisman[7] = 1;
    talisman[11] = 3;
    talisman[12] = 34;
    talisman[22..26].fill(255);
    app.dispatch(&mut session, 19, &talisman, 0).unwrap();
    let mut mount = [0; 8];
    mount[..2].copy_from_slice(&320u16.to_le_bytes());
    mount[2..4].copy_from_slice(&80u16.to_le_bytes());
    mount[4..].copy_from_slice(&rune.template.to_le_bytes());
    let mounted = app
        .dispatch(&mut session, wire::runes::MOUNT, &mount, 0)
        .unwrap();
    assert_eq!(mounted.last().unwrap().id, wire::runes::MOUNT);
    assert_eq!(wire::u32at(&mounted[0].body, 5).unwrap(), rune.template);

    let real = 400410171u32;
    let red = 400410000u32;
    let green = 400410001u32;
    for template in [real, red, green] {
        let revision = app.db.assets(hunter).unwrap().revision;
        request(
            &app,
            hunter,
            revision,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let loaded = app.db.assets(hunter).unwrap();
    let signed = loaded
        .items
        .iter()
        .find(|item| item.template == real)
        .unwrap();
    let mut options = signed.jade_options(&app.resources.items).unwrap();
    options[4] = (-7i8) as u8;
    let revision = loaded.revision;
    request(
        &app,
        hunter,
        revision,
        json!({"action":"grant","template":real,"quantity":1,"metadata":{"jade_options":options}}),
    )
    .unwrap();
    let move_jade = |target: u16, slot: u16, template: u32| {
        let mut request = [0; 28];
        request[0] = 47;
        request[1..3].copy_from_slice(&target.to_le_bytes());
        request[11] = 47;
        request[12..14].copy_from_slice(&slot.to_le_bytes());
        request[14..18].copy_from_slice(&template.to_le_bytes());
        request[22..26].fill(255);
        request
    };
    let expected = app.db.assets(hunter).unwrap();
    let wrong = move_jade(204, 100, red);
    assert!(app.dispatch(&mut session, 19, &wrong, 0).is_err());
    assert_eq!(app.db.assets(hunter).unwrap(), expected);
    let move_red = move_jade(202, 100, red);
    app.dispatch(&mut session, 19, &move_red, 0).unwrap();
    let move_green = move_jade(208, 101, green);
    app.dispatch(&mut session, 19, &move_green, 0).unwrap();
    let move_real = move_jade(200, 1, real);
    let sent = app.dispatch(&mut session, 19, &move_real, 0).unwrap();
    assert_eq!(sent[0].body[0], 1);
    assert_eq!(&sent[1].body[..3], &[47, 2, 0]);
    assert_eq!(wire::u16at(&sent[1].body, 3).unwrap(), 200);
    assert_eq!(&sent[1].body[3 + 0x80..3 + 0x90], &options);
    assert_eq!(wire::u32at(&sent[1].body, 208).unwrap(), u32::MAX);
    let typed = &sent
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap()
        .body;
    let footer = 347 + 2 * 131;
    assert_eq!(typed[footer + 4], 1);
    assert_eq!(wire::u32at(typed, footer + 5).unwrap(), rune.template);
    assert_eq!(typed[footer + 17], 3);
    assert_eq!(typed[footer + 18], 200);
    assert_eq!(&typed[footer + 23..footer + 39], &options);
    let (_, reentered) = crate::tests::login(&app, 11, 3);
    let list = reentered
        .iter()
        .position(|p| p.id == 13 && p.body[0] == 47)
        .unwrap();
    let actor = reentered
        .iter()
        .position(|p| p.id == 2 && p.body == *typed)
        .unwrap();
    assert!(list < actor);
    assert_eq!(&reentered[list].body[..3], &[47, 4, 0]);
    let saved = app.db.assets(hunter).unwrap();
    let retry = app
        .restore_inventory_retry(&session, 19, &move_real, 0, &[])
        .unwrap();
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(&retry[1..], &sent[1..]);
    assert_eq!(app.db.assets(hunter).unwrap(), saved);

    let medal = 100380000u32;
    let gem = 90000u32;
    assert!(app.resources.items.get(medal).unwrap().is_medal());
    assert!(app.resources.items.get(gem).unwrap().guardian_gem);
    for (template, quantity) in [(medal, 1), (gem, 3)] {
        let revision = app.db.assets(hunter).unwrap().revision;
        request(
            &app,
            hunter,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let (mut session, entered) = crate::tests::login(&app, 11, 3);
    let list = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 38)
        .unwrap()
        .body;
    assert_eq!(&list[..3], &[38, 2, 0]);
    assert_eq!(wire::u32at(list, 5).unwrap(), medal);
    assert_eq!(wire::u16at(list, 206).unwrap(), 56);
    assert_eq!(wire::u32at(list, 212).unwrap(), 3);
    let mut wear = [0; 28];
    wear[0] = 38;
    wear[3..7].copy_from_slice(&medal.to_le_bytes());
    wear[7] = 1;
    wear[11] = 3;
    wear[12] = 32;
    wear[22..26].fill(255);
    let mut gem_to_medal = wear;
    gem_to_medal[1] = 56;
    gem_to_medal[3..7].copy_from_slice(&gem.to_le_bytes());
    assert!(app.dispatch(&mut session, 19, &gem_to_medal, 0).is_err());
    let mut recent = crate::replay::RecentRequests::default();
    let equipped = recent
        .dispatch(&app, &mut session, 19, 42, &wear, 0)
        .unwrap();
    assert_eq!(&equipped[1].body[..3], &[38, 1, 0]);
    assert_eq!(wire::u32at(&equipped[1].body, 5).unwrap(), u32::MAX);
    assert_eq!(wire::u16at(&equipped[2].body, 3).unwrap(), 32);
    assert_eq!(wire::u32at(&equipped[2].body, 5).unwrap(), medal);
    let actor = &equipped
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap()
        .body;
    assert_eq!(actor[478], 32);
    assert_eq!(wire::u32at(actor, 479).unwrap(), medal);
    let (_, refreshed) = crate::tests::login(&app, 11, 3);
    assert!(
        refreshed
            .iter()
            .any(|packet| packet.id == 2 && packet.body == *actor)
    );
    let replay = recent
        .dispatch(&app, &mut session, 19, 42, &wear, 0)
        .unwrap();
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(&replay[1..], &equipped[1..]);
    let opcode = wire::inventory::MOUNT_GUARDIAN_GEM;
    let mut mount_gem = medal.to_le_bytes().to_vec();
    mount_gem.extend(56u16.to_le_bytes());
    mount_gem.extend(gem.to_le_bytes());
    mount_gem.push(0);
    let before = app.db.assets(hunter).unwrap();
    let db = rusqlite::Connection::open(&database).unwrap();
    db.execute_batch(
        "CREATE TRIGGER reject_guardian_gem AFTER UPDATE ON character_assets
        WHEN NEW.character_id=4 BEGIN SELECT RAISE(ABORT,'guardian gem rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, opcode, 43, &mount_gem, 0)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("guardian gem rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(hunter).unwrap(), before);
    db.execute_batch("DROP TRIGGER reject_guardian_gem")
        .unwrap();
    let mounted = recent
        .dispatch(&app, &mut session, opcode, 43, &mount_gem, 0)
        .unwrap();
    assert_eq!(mounted[2], wire::a(opcode, [1]));
    assert_eq!(wire::u32at(&mounted[0].body, 9).unwrap(), 2);
    assert_eq!(wire::u16at(&mounted[1].body, 3 + 0x65).unwrap(), 1);
    let mounted_actor = mounted
        .iter()
        .find(|p| p.id == 2 && p.body.first() == Some(&1))
        .unwrap();
    assert_eq!(wire::u32at(&mounted_actor.body, 478 + 63).unwrap(), 8);
    assert_eq!(wire::u16at(&mounted_actor.body, 478 + 67).unwrap(), 1);
    let after = app.db.assets(hunter).unwrap();
    assert_eq!(
        recent
            .dispatch(&app, &mut session, opcode, 43, &mount_gem, 0)
            .unwrap(),
        &mounted[..3]
    );
    assert_eq!(app.db.assets(hunter).unwrap(), after);
    mount_gem[10] = 1;
    assert!(app.dispatch(&mut session, opcode, &mount_gem, 0).is_err());
    assert_eq!(app.db.assets(hunter).unwrap(), after);
    let (_, refreshed) = crate::tests::login(&app, 11, 3);
    assert!(refreshed.contains(mounted_actor));
    drop(db);
    wear[3..7].fill(0);
    wear[14..18].copy_from_slice(&medal.to_le_bytes());
    let removed = app.dispatch(&mut session, 19, &wear, 0).unwrap();
    assert_eq!(wire::u32at(&removed[2].body, 5).unwrap(), u32::MAX);
    let mut split = wear;
    split[1] = 57;
    split[11] = 38;
    split[12] = 56;
    split[14..18].copy_from_slice(&gem.to_le_bytes());
    // Storage moves with an empty first endpoint use a zero quantity for a full stack.
    split[7] = 0;
    app.dispatch(&mut session, 19, &split, 0).unwrap();
    assert!(
        app.db
            .assets(hunter)
            .unwrap()
            .items
            .iter()
            .any(|item| item.template == gem
                && item.quantity == 2
                && item.position == game::inventory::Position::medal(57).unwrap())
    );
    let charm = app.resources.items.get(400360003).unwrap();
    assert!(charm.charm && charm.worn_slot().is_none());
    assert_eq!(charm.client_equipment.unwrap().durability, 100);
    let revision = app.db.assets(hunter).unwrap().revision;
    request(
        &app,
        hunter,
        revision,
        json!({"action":"grant","template":charm.template,"quantity":1}),
    )
    .unwrap();
    let snapshot = app.db.assets(hunter).unwrap();
    let entry = snapshot
        .items
        .iter()
        .find(|item| item.template == charm.template)
        .unwrap();
    let change = charm_move(
        (entry.position.slot + 9).try_into().unwrap(),
        charm.template,
        0,
        3,
        0,
    );
    let moved = app.dispatch(&mut session, 19, &change, 0).unwrap();
    assert_eq!((moved[1].kind, moved[1].id), (0, 14));
    assert_eq!(wire::u32at(&moved[1].body, 208).unwrap(), charm.template);
    assert_eq!(wire::u16at(&moved[1].body, 217).unwrap(), 100);

    let (mut traveler, town) = crate::tests::login(&app, 11, 2);
    let initial = app.db.assets(3).unwrap().gold;
    let available = town.iter().find(|packet| packet.id == 21).unwrap();
    assert!(available.body.windows(2).any(|bytes| bytes == [0xdf, 0x45])); // 8927
    let visit = |session: &mut crate::session::Session, town: u32, area: u32| {
        let mut request = town.to_le_bytes().to_vec();
        request.extend(area.to_le_bytes());
        request.extend([1, 0, 1, 0, 0]);
        app.dispatch(session, 36, &request, 0).unwrap();
    };
    let quest = |session: &mut crate::session::Session, op: u16, id: u16, size| {
        let mut request = op.to_le_bytes().to_vec();
        request.extend(id.to_le_bytes());
        request.resize(size, 0);
        app.dispatch(session, op, &request, 0)
    };
    // The dojo has no NPC 2. The quest book can accept here, but meeting still requires the NPC.
    assert!(quest(&mut traveler, 31, 8927, 4).is_ok());
    assert!(quest(&mut traveler, 33, 8927, 9).is_err());
    visit(&mut traveler, 123, 1);
    assert!(quest(&mut traveler, 31, 8928, 4).is_err());
    for (id, start, target, gold) in [
        (8927, (123, 1), (123, 1), 13_968),
        (8928, (123, 1), (117, 2), 13_968),
        (8929, (117, 2), (117, 2), 13_968),
        (8930, (117, 2), (117, 2), 13_968),
        (8702, (121, 0), (121, 0), 100),
        (8703, (121, 0), (121, 0), 100),
        (8704, (121, 0), (122, 0), 100),
        (8705, (122, 0), (122, 0), 100),
        (8706, (122, 0), (122, 0), 100),
    ] {
        visit(&mut traveler, start.0, start.1);
        let started = quest(&mut traveler, 31, id, 4).unwrap();
        assert_eq!(wire::u32at(&started[0].body, 3).unwrap(), 1);
        assert!(quest(&mut traveler, 34, id, 10).is_err());
        if start != target {
            assert!(quest(&mut traveler, 33, id, 9).is_err());
            visit(&mut traveler, target.0, target.1);
        }
        let met = quest(&mut traveler, 33, id, 9).unwrap();
        assert_eq!(wire::u32at(&met[0].body, 3).unwrap(), 0);
        let before = app.db.assets(3).unwrap();
        let mut finished = quest(&mut traveler, 34, id, 10).unwrap();
        assert_eq!(wire::u16at(&finished[0].body, 1).unwrap(), id);
        let after = app.db.assets(3).unwrap();
        assert_eq!(after.gold, before.gold + gold);
        // 首次交付同步金币槽，重交只恢复快照。
        assert_eq!(finished.remove(2), wire::inventory::gold_update(&after));
        assert!(!finished.iter().any(|p| p.kind == 0 && p.id == 14));
        assert_eq!(quest(&mut traveler, 34, id, 10).unwrap(), finished);
        assert_eq!(app.db.assets(3).unwrap(), after);
    }
    assert_eq!(app.db.assets(3).unwrap().gold, initial + 56_372);
    let (_, town) = crate::tests::login(&app, 11, 2);
    let saved = town.iter().find(|packet| packet.id == 342).unwrap();
    let completed = wire::quests::known_completed(&saved.body).unwrap();
    assert!(
        (8927..=8930)
            .chain(8702..=8706)
            .all(|id| completed.contains(&id))
    );
    let first = app.resources.quests.native_quests.get(8927).unwrap();
    assert_eq!(
        app.resources.quests.native_quests.experience(first, 17),
        Some(965)
    );
    assert_eq!(
        app.resources.quests.native_quests.experience(first, 30),
        Some(4385)
    );
    let next = app.resources.quests.native_quests.get(8702).unwrap();
    assert_eq!(
        app.resources.quests.native_quests.experience(next, 17),
        Some(2896)
    );
    assert_eq!(
        app.resources.quests.native_quests.experience(next, 30),
        Some(13156)
    );
    crate::tests::dungeons::native_route_from_v50_pvf(&mut app, &database);
    drop(app);
    std::fs::remove_file(database).unwrap();
}

#[test]
#[ignore = "需要通过 S9A5_PVF_ACCEPTANCE_CONFIG 指定本地 雾神版本原始资源"]
fn shared_reinforcement_charges_one_stack_and_commits_both_revisions() -> anyhow::Result<()> {
    use game::inventory::{BAG_MATERIAL_SLOTS, Position};
    use wire::{
        reinforcement::USE_TICKET,
        trade_locks::{LOCK, REQUEST_UNLOCK},
        u16at, u32at,
    };

    let path = std::env::var_os("S9A5_PVF_ACCEPTANCE_CONFIG").expect("PVF 配置");
    let mut config = crate::Config::load(Path::new(&path))?;
    let database = std::env::temp_dir().join(format!(
        "s9a5-shared-reinforce-{}.sqlite",
        std::process::id()
    ));
    config.database = database.clone();
    config.solo_dungeon = Some(crate::SoloConfig::Routes(Vec::new()));
    config.shared_materials = true;
    let app = App::fixture_from_config(&config)?;
    let items = &app.resources.items;
    let crystal = items.get(3037)?;
    let shared = Position::shared_material(367)?;
    let private = Position::bag(BAG_MATERIAL_SLOTS.start)?;
    let weapon = Position::bag(0)?;
    app.db
        .edit_assets(2, 0, |assets, _| assets.grant(crystal, 19, Value::Null))?;
    let short = app.db.edit_assets(3, 0, |assets, _| {
        assets.grant(items.get(117020001)?, 1, Value::Null)?;
        assets.transfer(items, shared, private, 10)?;
        assets.credit(18)
    })?;
    let (mut smith, _) = crate::tests::login(&app, 11, 2);
    let mut location = [0; 13];
    location[0] = 2;
    location[4] = 2;
    app.dispatch(&mut smith, 36, &location, 1)?;
    let mut paid = [0; 21];
    paid[2..4].copy_from_slice(&9u16.to_le_bytes());
    paid[4..8].copy_from_slice(&117020001u32.to_le_bytes());
    paid[8..10].copy_from_slice(&shared.slot.to_le_bytes());
    paid[10..12].fill(255);
    paid[16..20].fill(255);
    // 指定堆只有九个，即使私人背包另有十个也不能补扣。
    assert!(app.dispatch(&mut smith, USE_TICKET, &paid, 1).is_err());
    assert_eq!(app.db.assets(3)?, short);
    app.db.edit_assets(3, short.revision, |assets, _| {
        assets.grant(crystal, 51, Value::Null)
    })?;
    app.dispatch(&mut smith, LOCK, &[0, 9, 0], 1)?;
    let unlock = app.dispatch(&mut smith, REQUEST_UNLOCK, &[0, 9, 0], 2)?;
    let deadline = 2 + u64::from(u32at(&unlock[0].body, 4)?);
    let mut expected = app.db.assets(3)?;
    assert!(
        app.dispatch(&mut smith, USE_TICKET, &paid, deadline - 1)
            .is_err()
    );
    assert_eq!(app.db.assets(3)?, expected);
    let sql = rusqlite::Connection::open(&database)?;
    sql.execute_batch(
        "CREATE TRIGGER reject_shared_cost AFTER UPDATE ON account_warehouse
         BEGIN SELECT RAISE(ABORT,'shared cost rollback'); END;",
    )?;
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut smith, USE_TICKET, 1, &paid, deadline)
        .unwrap_err();
    assert!(
        format!("{error:#}").contains("shared cost rollback"),
        "{error:#}"
    );
    assert_eq!(app.db.assets(3)?, expected);
    sql.execute_batch("DROP TRIGGER reject_shared_cost")?;
    let applied = recent.dispatch(&app, &mut smith, USE_TICKET, 1, &paid, deadline)?;
    assert_eq!(
        (u16at(&applied[0].body, 2)?, u32at(&applied[0].body, 4)?),
        (367, 50)
    );
    assert_eq!(&applied[0].body[10..15], &[0, 0, 0, 1, 0]);
    expected.gold -= 18;
    expected.revision += 1;
    expected.account_warehouse.revision += 1;
    for item in &mut expected.items {
        if item.position == shared {
            item.quantity -= 10;
        } else if item.position == weapon {
            item.trade_lock_until = None;
            item.metadata["reinforcement"] = 1.into();
        }
    }
    assert_eq!(app.db.assets(3)?, expected);
    let retry = recent.dispatch(&app, &mut smith, USE_TICKET, 1, &paid, deadline + 1)?;
    assert_eq!(retry[0], wire::a(USE_TICKET, [0, 0, 0]));
    assert_eq!(retry[1..], applied[1..]);
    assert_eq!(app.db.assets(3)?, expected);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    let bag = entered
        .iter()
        .find(|packet| packet.id == 13 && packet.body[0] == 0)
        .unwrap();
    let row = bag.body[5..]
        .chunks_exact(203)
        .find(|row| u16at(row, 0).unwrap() == 367)
        .unwrap();
    assert_eq!((u32at(row, 2)?, u32at(row, 6)?), (3037, 50));
    drop(sql);
    drop(app);
    std::fs::remove_file(database)?;
    Ok(())
}

fn verify_custom_equipment_options(app: &App) {
    let template = 100051121;
    let definition = app.resources.items.get(template).unwrap();
    let pool = definition.custom_options.as_ref().unwrap();
    let subject = 4;
    let (mut session, _) = crate::tests::login(app, 11, subject - 1);
    let before = app.db.assets(subject).unwrap();
    request(
        app,
        subject,
        before.revision,
        json!({"action":"grant","template":template,"quantity":1,
        "metadata":{"fixed_growth":[40001,40001,40001,40001]}}),
    )
    .expect_err("重复词条须拒绝");
    assert_eq!(app.db.assets(subject).unwrap(), before);
    request(
        app,
        subject,
        before.revision,
        json!({"action":"grant","template":template,"quantity":1}),
    )
    .unwrap();
    let prepared = app.db.assets(subject).unwrap();
    let item = prepared
        .items
        .iter()
        .find(|item| item.template == template)
        .unwrap();
    let options = item.fixed_growth().unwrap();
    assert!(pool.allows(options));
    let key = item.identity();
    let slot = (item.position.slot + 9) as u8;
    let move_request = charm_move(slot, template, 3, 14, 0);
    let worn = app.dispatch(&mut session, 19, &move_request, 0).unwrap();
    let expected: Vec<_> = options.into_iter().flat_map(u16::to_le_bytes).collect();
    assert!(
        worn.iter()
            .any(|packet| packet.id == 2 && packet.body.windows(8).any(|bytes| bytes == expected))
    );
    let (mut again, town) = crate::tests::login(app, 11, subject - 1);
    assert!(
        town.iter()
            .any(|packet| packet.id == 2 && packet.body.windows(8).any(|bytes| bytes == expected))
    );
    let mut remove = charm_move(14, template, 0, slot, 0);
    remove[0] = 3;
    app.dispatch(&mut again, 19, &remove, 0).unwrap();
    let latest = app.db.assets(subject).unwrap();
    let item = latest
        .items
        .iter()
        .find(|item| item.identity() == key)
        .unwrap();
    assert_eq!(
        (item.position, item.fixed_growth()),
        (
            game::inventory::Position::bag(u16::from(slot) - 9).unwrap(),
            Some(options)
        )
    );
}

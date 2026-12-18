use super::*;
#[test]
fn player_vendor_transactions_follow_matching_scene_and_refresh_retries() {
    let app = native_asset_app(Some(game::shops::Vendor {
        town: 39,
        area: 0,
        npc: 9001,
        shop: 9010,
        material_prices: Default::default(),
        purchase_limits: Default::default(),
    }));
    trade(&app, 0, json!({"action":"deposit","amount":100})).unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let counts = app
        .dispatch(&mut session, 707, &9001u32.to_le_bytes(), 0)
        .unwrap();
    assert_eq!(
        (counts[0].kind, counts[0].id, counts[0].body.len()),
        (1, 707, 25)
    );
    assert_eq!(counts[0].body[0], 1);
    assert_eq!(counts[0].body[1..], [0; 24]);
    assert!(app.dispatch(&mut session, 707, &[0; 3], 0).is_err());
    let mut requests = crate::replay::RecentRequests::default();
    let mut buy = vec![];
    for field in [810010u32, 3, 9010, 9001] {
        buy.extend(field.to_le_bytes());
    }
    buy.push(0);
    let mut wrong_vendor = buy.clone();
    wrong_vendor[12] ^= 1;
    assert!(
        requests
            .dispatch(&app, &mut session, 21, 1, &wrong_vendor, 0)
            .is_err()
    );
    let paid = requests
        .dispatch(&app, &mut session, 21, 2, &buy, 0)
        .unwrap();
    assert_eq!(
        (paid[0].body.len(), wire::u32at(&paid[0].body, 1).unwrap()),
        (231, 76)
    );
    assert_eq!(wire::u16at(&paid[0].body, 21).unwrap(), 9);
    assert_eq!(wire::u32at(&paid[0].body, 23).unwrap(), 810010);
    assert_eq!(wire::u32at(&paid[0].body, 27).unwrap(), 3);
    assert_eq!(&paid[0].body[224..], &[0; 7]);
    let repeated = requests
        .dispatch(&app, &mut session, 21, 2, &buy, 0)
        .unwrap();
    assert_eq!(repeated[0], wire::a(21, [0, 19, 0]));
    assert_eq!(repeated[1], paid[1]);

    let mut sell = vec![];
    sell.extend(9001u32.to_le_bytes());
    sell.extend(9010u32.to_le_bytes());
    sell.extend([1, 0, 9, 0]);
    sell.extend(2u32.to_le_bytes());
    sell.extend(22u32.to_le_bytes());
    let sold = requests
        .dispatch(&app, &mut session, 22, 3, &sell, 0)
        .unwrap();
    assert_eq!(
        &sold[0].body,
        &[1, 80, 0, 0, 0, 1, 0, 0, 0, 0, 9, 0, 2, 0, 0, 0]
    );
    let late = requests
        .dispatch(&app, &mut session, 22, 3, &sell, 0)
        .unwrap();
    assert_eq!(late[0], wire::a(22, [0, 19, 0]));
    assert_eq!(late[1], sold[1]);
    let assets = app.db.assets(2).unwrap();
    assert_eq!(
        (assets.gold, assets.items[0].quantity, assets.revision),
        (80, 1, 3)
    );
}

#[test]
fn player_vendor_exchange_rolls_back_material_and_goods_together() {
    let base = std::env::temp_dir().join(format!("s9a5-exchange-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
            {"template":90,"name":"Glass token","max_stack":2,"bag_page":"materials","client_material":810090},
            {"template":91,"name":"Salve","max_stack":20,"bag_page":"consumables","client_material":810091}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(game::shops::Vendor {
            town: 39,
            area: 0,
            npc: 9001,
            shop: 9010,
            material_prices: [(
                810091,
                resources::quests::milestones::RewardItem {
                    template: 90,
                    quantity: 3,
                },
            )]
            .into(),
            purchase_limits: [(810091, game::shops::VendorLimit::Cumulative(1))].into(),
        }),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":90,"quantity":4}),
    )
    .unwrap();
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_exchange AFTER INSERT ON character_items
         WHEN NEW.template=91 BEGIN SELECT RAISE(ABORT,'exchange rollback'); END;",
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut buy = [810091u32, 1, 9010, 9001]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    buy.push(0);
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 21, 1, &buy, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("exchange rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_exchange").unwrap();
    let reply = recent.dispatch(&app, &mut session, 21, 1, &buy, 0).unwrap();
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, before.gold);
    assert_eq!(saved.vendor_purchases.get(&810091), Some(&1));
    assert_eq!(saved.items.len(), 3);
    for template in [90, 91] {
        let item = saved
            .items
            .iter()
            .find(|item| item.template == template)
            .unwrap();
        assert_eq!(item.quantity, 1);
    }
    let replay = recent.dispatch(&app, &mut session, 21, 1, &buy, 0).unwrap();
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[1], reply[1]);
    assert_eq!(reply[2].id, 1569);
    assert_eq!(wire::u32at(&reply[2].body, 0).unwrap(), 1);
    assert_eq!(wire::u32at(&reply[2].body, 4).unwrap(), 810091);
    assert_eq!(wire::u32at(&reply[2].body, 8).unwrap(), 1);
    assert_eq!(replay[2], reply[2]);
    let error = recent
        .dispatch(&app, &mut session, 21, 2, &buy, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("角色限购"));
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    drop(sql);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let counts = app.dispatch(&mut session, 707, &[0; 4], 1).unwrap();
    assert_eq!(counts[0].body.len(), 33);
    assert_eq!(wire::u32at(&counts[0].body, 1).unwrap(), 1);
    assert_eq!(wire::u32at(&counts[0].body, 5).unwrap(), 810091);
    assert_eq!(wire::u32at(&counts[0].body, 9).unwrap(), 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    assert_eq!(
        app.dispatch(&mut other, 707, &[0; 4], 1).unwrap()[0]
            .body
            .len(),
        25
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn player_vendor_account_daily_limits_share_usage_and_reset_at_business_day() {
    let now = 86_400 - 7_200;
    let base = std::env::temp_dir().join(format!("s9a5-daily-vendor-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[{"template":10,"name":"Glass beads","max_stack":20,"client_material":810010,"buy_price":8}]"#,
    ).unwrap();
    let vendor: game::shops::Vendor = serde_json::from_str(
        r#"{"town":39,"area":0,"npc":9001,"shop":9010,
        "purchase_limits":{"810010":{"owner":"account","period":"daily","limit":2}}}"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(vendor),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for role in [2, 3] {
        app.db
            .edit_assets(role, 0, |assets, _| assets.credit(100))
            .unwrap();
    }
    let order = |quantity| {
        let mut request: Vec<u8> = [810010, quantity, 9010, 9001]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect();
        request.push(0);
        request
    };
    let (mut buyer, _) = crate::tests::login(&app, 11, 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_account_bill AFTER UPDATE ON account_warehouse
         BEGIN SELECT RAISE(ABORT,'account purchase rollback'); END;",
    )
    .unwrap();
    let before = app.db.assets(2).unwrap();
    let error = app
        .dispatch(&mut buyer, 21, &order(2), now - 1)
        .unwrap_err();
    assert!(format!("{error:#}").contains("account purchase rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    assert!(app.db.assets(3).unwrap().account_purchase_counts.is_empty());
    sql.execute_batch("DROP TRIGGER fail_account_bill").unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), now - 1)
        .unwrap();
    assert!(app.dispatch(&mut other, 21, &order(1), now - 1).is_err());
    let counts = app.dispatch(&mut other, 707, &[0; 4], now - 1).unwrap();
    assert_eq!(wire::u32at(&counts[0].body, 1).unwrap(), 0);
    assert_eq!(wire::u32at(&counts[0].body, 9).unwrap(), 1);
    assert_eq!(wire::u32at(&counts[0].body, 13).unwrap(), 810010);
    assert_eq!(wire::u32at(&counts[0].body, 17).unwrap(), 2);
    assert_eq!(app.db.assets(3).unwrap().gold, 100);
    let replay = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), now)
        .unwrap();
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[2].body, [0; 16]);
    assert_eq!(app.db.assets(2).unwrap().gold, 84);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    assert_eq!(
        app.dispatch(&mut other, 707, &[0; 4], now).unwrap()[0]
            .body
            .len(),
        25
    );
    app.dispatch(&mut other, 21, &order(1), now).unwrap();
    assert!(app.dispatch(&mut other, 21, &order(2), now).is_err());
    assert!(app.dispatch(&mut other, 21, &order(2), now - 1).is_err());
    assert_eq!(app.db.assets(3).unwrap().gold, 92);
    use game::shops::PurchasePeriod::Weekly;
    assert_eq!(Weekly.starts_at(7 * 86_400 - 7_201), 0);
    assert_eq!(Weekly.starts_at(7 * 86_400 - 7_200), 1);
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

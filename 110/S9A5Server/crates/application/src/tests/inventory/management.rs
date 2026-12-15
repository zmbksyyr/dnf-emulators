use super::*;
#[test]
fn shop_uses_catalog_price_and_commits_money_and_goods_together() {
    let app = App::fixture(Path::new(":memory:"), None).unwrap();
    let shop = |revision, operation| trade(&app, revision, operation);
    let buy = json!({"action":"buy","template":3,"quantity":3});
    assert!(shop(0, buy.clone()).is_err());
    assert_eq!(app.db.assets(2).unwrap().revision, 0);
    shop(0, json!({"action":"deposit","amount":1_000})).unwrap();
    assert!(
        shop(
            1,
            json!({"action":"buy","template":1,"quantity":3,"price":1})
        )
        .is_err()
    );
    let after = shop(1, buy).unwrap();
    assert_eq!(after["gold"], 976);
    assert_eq!(after["items"][0]["quantity"], 3);
    let sell = json!({"action":"sell","from":0,"quantity":2});
    let after = shop(2, sell.clone()).unwrap();
    assert_eq!(after["gold"], 980);
    assert_eq!(after["items"][0]["quantity"], 1);
    let (_, town) = crate::tests::login(&app, 11, 1);
    let bag = &town
        .iter()
        .find(|p| p.id == 13 && p.body.first() == Some(&0))
        .unwrap()
        .body;
    assert_eq!(wire::u16at(bag, 5).unwrap(), 0);
    assert_eq!(wire::u32at(bag, 7).unwrap(), 0);
    assert_eq!(wire::u32at(bag, 11).unwrap(), 980);
    assert!(shop(2, sell).is_err());
    request(
        &app,
        2,
        3,
        json!({"action":"grant","template":4,"quantity":6237}),
    )
    .unwrap();
    let full = app.db.assets(2).unwrap();
    assert!(shop(4, json!({"action":"buy","template":1,"quantity":1})).is_err());
    assert_eq!(app.db.assets(2).unwrap(), full);
    assert!(shop(4, json!({"action":"deposit","amount":i64::MAX})).is_err());
    assert!(shop(4, json!({"action":"deposit","amount":u32::MAX})).is_err());
    assert_eq!(app.db.assets(2).unwrap(), full);
}

#[test]
fn inventory_move_merge_equipment_and_revision() {
    let app = App::fixture(Path::new(":memory:"), None).unwrap();
    let property = json!({"bound": true, "custom": {"grade": 4}});
    let other_character = app.db.assets(3).unwrap();
    let grant = request(
        &app,
        2,
        0,
        json!({"action":"grant", "template":3, "quantity":25, "metadata":property}),
    )
    .unwrap();
    assert_eq!(grant["items"][0]["quantity"], 20);
    assert_eq!(grant["items"][1]["quantity"], 5);
    assert!(request(&app, 2, 0, json!({"action":"move","from":0,"to":4})).is_err());
    request(
        &app,
        2,
        1,
        json!({"action":"consume","from":0,"quantity":6}),
    )
    .unwrap();
    let merge = request(&app, 2, 2, json!({"action":"move","from":1,"to":0})).unwrap();
    assert_eq!(merge["items"].as_array().unwrap().len(), 2);
    assert_eq!(merge["items"][0]["id"], grant["items"][0]["id"]);
    assert_eq!(merge["items"][0]["quantity"], 19);
    assert_eq!(merge["items"][0]["metadata"], property);
    let noop = request(&app, 2, 3, json!({"action":"move","from":0,"to":0})).unwrap();
    assert_eq!(noop, merge);

    let weapons = request(
        &app,
        2,
        3,
        json!({"action":"grant","template":1,"quantity":2}),
    )
    .unwrap();
    request(&app, 2, 4, json!({"action":"equip","from":1})).unwrap();
    let swap = request(&app, 2, 5, json!({"action":"equip","from":2})).unwrap();
    assert_eq!(swap["items"][2]["id"], weapons["items"][1]["id"]);
    assert_eq!(swap["items"][3]["id"], weapons["items"][2]["id"]);
    assert_eq!(swap["items"][3]["position"]["container"], "worn");
    assert!(request(&app, 2, 6, json!({"action":"unequip","from":0,"to":2})).is_err());
    let unequip = request(&app, 2, 6, json!({"action":"unequip","from":0,"to":3})).unwrap();
    assert_eq!(unequip["items"][3]["id"], weapons["items"][2]["id"]);
    assert_eq!(unequip["items"][3]["position"]["container"], "bag");

    request(
        &app,
        1,
        0,
        json!({"action":"grant","template":2,"quantity":1}),
    )
    .unwrap();
    assert!(request(&app, 1, 1, json!({"action":"equip","from":0})).is_err());
    assert!(
        request(
            &app,
            1,
            1,
            json!({"action":"grant","template":4,"quantity":10000})
        )
        .is_err()
    );
    let untouched = app.db.assets(1).unwrap();
    assert_eq!(
        (
            untouched.revision,
            untouched.items.len(),
            untouched.next_item_id
        ),
        (1, 1, 2)
    );
    assert_eq!(app.db.assets(3).unwrap(), other_character);
}

#[test]
fn v2_character_upgrade_and_late_asset_failure_are_atomic() {
    let directory = std::env::temp_dir();
    let path = directory.join(format!("s9a5-assets-{}.sqlite", std::process::id()));
    let app = App::fixture(&path, None).unwrap();
    app.db
        .change(2, |role| role.edit(&app.resources.catalog, 1, 321, 17))
        .unwrap();
    let original = serde_json::to_value(app.db.get(2).unwrap()).unwrap();
    app.db
        .checkpoint(2, &{
            let mut run = game::legions::Island::default();
            run.recruit().unwrap();
            run
        })
        .unwrap();
    let checkpoint = app.db.resume(2).unwrap();
    drop(app);

    let sql = rusqlite::Connection::open(&path).unwrap();
    sql.execute_batch(
        "DROP TABLE character_progress; DROP TABLE character_items; DROP TABLE vendor_purchases;
         DROP TABLE character_assets; DROP TABLE solo_drop_receipts; DROP TABLE character_options;
         DROP TABLE account_options; DROP TABLE account_quick_chat; DROP TABLE character_quick_chat;
         DROP TABLE account_warehouse_items; DROP TABLE account_warehouse; DROP TABLE solo_runs;
         PRAGMA user_version=2;",
    )
    .unwrap();
    let app = App::fixture(&path, None).unwrap();
    assert_eq!(
        serde_json::to_value(app.db.get(2).unwrap()).unwrap(),
        original
    );
    assert_eq!(app.db.resume(2).unwrap(), checkpoint);
    let before = app.db.assets(2).unwrap();
    sql.execute_batch("CREATE TRIGGER fail_asset AFTER UPDATE ON character_assets BEGIN SELECT RAISE(ABORT, 'late asset write'); END;").unwrap();
    let grant = json!({"action":"grant","template":4,"quantity":3,"metadata":{"origin":"test"}});
    assert!(
        request(&app, 2, 0, grant.clone())
            .unwrap_err()
            .to_string()
            .contains("late asset write")
    );
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_asset;").unwrap();
    request(&app, 2, 0, grant).unwrap();
    let after = app.db.assets(2).unwrap();
    drop(sql);
    drop(app);
    let app = App::fixture(&path, None).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), after);
    assert_eq!(
        serde_json::to_value(app.db.get(2).unwrap()).unwrap(),
        original
    );
    drop(app);
    std::fs::remove_file(path).unwrap();
}

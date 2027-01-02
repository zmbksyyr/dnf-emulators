use super::*;
#[test]
fn account_warehouse_moves_sorts_and_preserves_both_roles_item_identities() {
    use game::inventory::{Container, Position};
    let database =
        std::env::temp_dir().join(format!("s9a5-shared-items-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":11,"name":"Free material","max_stack":10,"client_material":810011,
         "bag_page":"materials","account_warehouse_allowed":true},
        {"template":12,"name":"Bound material","max_stack":10,"client_material":810012,"bag_page":"materials"},
        {"template":13,"name":"Free sword","max_stack":1,"equipment_slot":0,
         "account_warehouse_allowed":true,"client_equipment":{"template":810013,"durability":50}}
    ]"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let mut app = App::fixture_from_config(&config).unwrap();
    app.resources.account_warehouse_rules = Some(
        resources::items::account_warehouse::Catalog::parse(
            "[required level]\n60\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n110 10000",
        )
        .unwrap(),
    );
    for role in [2, 3] {
        request(
            &app,
            role,
            0,
            json!({"action":"grant","template":13,"quantity":1}),
        )
        .unwrap();
    }
    for (revision, template, quantity) in [(1, 11, 10), (2, 12, 2)] {
        request(
            &app,
            2,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let sword = app
        .db
        .edit_assets(2, 3, |assets, _| {
            assets.credit(100)?;
            assets
                .items
                .iter_mut()
                .find(|item| item.template == 13)
                .unwrap()
                .durability = Some(17);
            Ok(())
        })
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.template == 13)
        .unwrap();
    let second_sword = app
        .db
        .assets(3)
        .unwrap()
        .items
        .into_iter()
        .find(|item| item.template == 13)
        .unwrap();
    assert_eq!(sword.id, second_sword.id);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let whole = charm_move(9, 810013, 12, 0, 0);
    assert!(app.dispatch(&mut session, 19, &whole, 0).is_err());
    app.dispatch(&mut session, 305, &[], 0).unwrap();
    app.dispatch(&mut session, wire::sorting::LOCK, &[0, 9, 0], 0)
        .unwrap();
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_shared_item AFTER UPDATE ON account_warehouse
         BEGIN SELECT RAISE(ABORT, 'shared warehouse rollback'); END;",
    )
    .unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 19, 40, &whole, 0)
        .unwrap_err();
    assert!(error.to_string().contains("shared warehouse rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_shared_item;").unwrap();
    let moved = recent
        .dispatch(&app, &mut session, 19, 40, &whole, 0)
        .unwrap();
    assert_eq!(wire::u16at(&moved[2].body, 7).unwrap(), 1);
    assert_eq!(wire::u32at(&moved[2].body, 11).unwrap(), 810013);
    assert_eq!(wire::u16at(&moved[2].body, 20).unwrap(), 17);
    assert_eq!(moved[2].body[9 + 0x60], 1);
    assert!(
        app.dispatch(&mut session, 19, &charm_move(122, 810012, 12, 1, 0), 0)
            .is_err()
    );
    let mut split = charm_move(121, 810011, 12, 1, 0);
    split[7] = 4;
    app.dispatch(&mut session, 19, &split, 0).unwrap();
    let mut merge = split;
    merge[7] = 3;
    // The quantity dialog may supply the source list's empty same-index hint.
    let receipt = app.dispatch(&mut session, 19, &merge, 0).unwrap();
    assert_eq!(wire::u32at(&receipt[0].body, 4).unwrap(), 3);
    assert_eq!(wire::u32at(&receipt[2].body, 9 + 203 + 6).unwrap(), 7);
    assert!(
        app.dispatch(&mut session, 19, &charm_move(122, 810012, 12, 1, 810011), 0)
            .is_err()
    );

    let mut sorted = vec![12, 24, 240, 0];
    sorted.extend((0..240u16).flat_map(|slot| {
        (match slot {
            0 => 2,
            2 => 0,
            _ => slot,
        })
        .to_le_bytes()
    }));
    let before_sort = app.db.assets(2).unwrap();
    assert!(
        recent
            .dispatch(&app, &mut session, 20, 41, &sorted, 0)
            .is_err()
    );
    assert_eq!(app.db.assets(2).unwrap(), before_sort);
    app.dispatch(&mut session, wire::sorting::UNLOCK, &[12, 0, 0], 0)
        .unwrap();
    let before_sort = app.db.assets(2).unwrap();
    let result = recent
        .dispatch(&app, &mut session, 20, 41, &sorted, 0)
        .unwrap();
    assert_eq!(wire::u16at(&result[1].body, 9 + 203).unwrap(), 2);
    let after_sort = app.db.assets(2).unwrap();
    assert_eq!(after_sort.revision, before_sort.revision);
    assert_eq!(
        after_sort.account_warehouse.revision,
        before_sort.account_warehouse.revision + 1
    );
    assert_eq!(
        recent
            .dispatch(&app, &mut session, 20, 41, &sorted, 0)
            .unwrap()[0]
            .body[0],
        0
    );
    assert_eq!(app.db.assets(2).unwrap(), after_sort);
    recent.dispatch(&app, &mut session, 7, 42, &[], 0).unwrap();
    let (mut second, entered) = crate::tests::login(&app, 11, 2);
    assert!(entered.contains(&result[1]));
    let repeated = recent
        .dispatch(&app, &mut second, 19, 40, &whole, 0)
        .unwrap();
    assert_eq!(repeated[0].body[0], 0);
    // 另一角色看得见共享实物，档位不可用时仍不能更改两种锁。
    for (seq, op) in (43..).zip([
        wire::sorting::LOCK,
        wire::sorting::UNLOCK,
        wire::trade_locks::LOCK,
        wire::trade_locks::REQUEST_UNLOCK,
        wire::trade_locks::CANCEL_UNLOCK,
        wire::sorting::LOCK,
    ]) {
        let before = app.db.assets(3).unwrap();
        let rules = app.resources.account_warehouse_rules.take();
        let error = recent
            .dispatch(&app, &mut second, op, seq, &[12, 2, 0], 0)
            .unwrap_err();
        assert!(error.to_string().contains("账号金库未开通或档位不可用"));
        assert_eq!(app.db.assets(3).unwrap(), before);
        app.resources.account_warehouse_rules = rules;
        recent
            .dispatch(&app, &mut second, op, seq, &[12, 2, 0], 0)
            .unwrap();
        let after = app.db.assets(3).unwrap();
        assert_eq!(after.revision, before.revision);
        assert_eq!(
            after.account_warehouse.revision,
            before.account_warehouse.revision + 1
        );
        assert_eq!(
            app.db.assets(2).unwrap().account_warehouse,
            after.account_warehouse
        );
    }
    let mut withdrawn = charm_move(2, 810013, 0, 10, 0);
    withdrawn[0] = 12;
    let moved = recent
        .dispatch(&app, &mut second, 19, 49, &withdrawn, 0)
        .unwrap();
    assert!(moved.contains(&wire::n(252, [12, 2, 0])));
    assert!(moved.contains(&wire::n(251, [1, 0, 0, 10, 0, 1])));
    let saved = app.db.assets(3).unwrap();
    let replay = recent
        .dispatch(&app, &mut second, 19, 49, &withdrawn, 1)
        .unwrap();
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1..], moved[1..]);
    assert_eq!(app.db.assets(3).unwrap(), saved);
    assert!(saved.items.contains(&second_sword));
    let entry = saved
        .items
        .iter()
        .find(|item| item.identity() == sword.identity())
        .unwrap();
    assert_eq!(entry.position, Position::bag(1).unwrap());
    assert_eq!(entry.durability, sword.durability);
    assert!(entry.sort_locked);
    assert_eq!(entry.trade_lock_until, Some(0));
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.position.container == Container::AccountWarehouse)
            .count(),
        1
    );
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(3).unwrap(), saved);
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn account_warehouse_preserves_timed_story_book_across_roles() -> anyhow::Result<()> {
    use game::inventory::Position;

    let database =
        std::env::temp_dir().join(format!("s9a5-timed-book-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
        {"template":11,"name":"Story book","max_stack":1,"client_material":810011,
         "bag_page":"consumables","epic_period_days":14,"account_warehouse_allowed":true},
        {"template":12,"name":"Restricted book","max_stack":1,"client_material":810012,
         "bag_page":"consumables","epic_period_days":14,"account_warehouse_allowed":false}
    ]"#,
    )?;
    let mut app = App::fixture_from_config(&crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    app.resources.account_warehouse_rules =
        Some(resources::items::account_warehouse::Catalog::parse(
            "[required level]\n60\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n110 10000",
        )?);
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_secs();
    let expiry = json!({"quest_expires_at": now + 14 * 86_400});
    app.db.edit_assets(2, 0, |assets, _| {
        assets.credit(100)?;
        for template in [11, 12] {
            assets.grant(app.resources.items.get(template)?, 1, expiry.clone())?;
        }
        Ok(())
    })?;
    let (mut first, _) = crate::tests::login(&app, 11, 1);
    app.dispatch(&mut first, 305, &[], now)?;
    app.dispatch(&mut first, wire::sorting::LOCK, &[0, 65, 0], now)?;
    let before = app.db.assets(2)?;
    let mut book = before
        .items
        .iter()
        .find(|item| item.template == 11)
        .unwrap()
        .clone();
    assert!(book.sort_locked);
    assert_eq!(book.metadata, expiry);
    let blocked = charm_move(66, 810012, 12, 0, 0);
    let denied = app.dispatch(&mut first, 19, &blocked, now).unwrap_err();
    assert!(denied.to_string().contains("该实例无法存入账号金库"));
    assert_eq!(app.db.assets(2)?, before);

    let deposit = charm_move(65, 810011, 12, 0, 0);
    let moved = app.dispatch(&mut first, 19, &deposit, now)?;
    assert_eq!(wire::u32at(&moved[2].body, 11)?, 810011);
    let (mut second, entered) = crate::tests::login(&app, 11, 2);
    assert!(entered.contains(&moved[2]));
    book.position = Position::account_warehouse(0)?;
    assert!(app.db.assets(3)?.items.contains(&book));
    let mut withdraw = charm_move(0, 810011, 0, 65, 0);
    withdraw[0] = 12;
    app.dispatch(&mut second, 19, &withdraw, now + 1)?;
    book.position = Position::bag(64)?;
    assert!(app.db.assets(3)?.items.contains(&book));
    assert!(
        !app.db
            .assets(2)?
            .items
            .iter()
            .any(|item| item.identity() == book.identity())
    );

    // 仓储按事务的真实 UTC 秒过滤已到期实物。
    app.dispatch(&mut second, 19, &deposit, now + 2)?;
    let sql = rusqlite::Connection::open(&database)?;
    let changed = sql.execute(
        "UPDATE account_warehouse_items SET metadata=? WHERE account_id=? AND slot=0",
        rusqlite::params![
            json!({"quest_expires_at": now - 1}).to_string(),
            app.db.account_id().0
        ],
    )?;
    assert_eq!(changed, 1);
    let expired = app.db.assets(2)?;
    assert!(
        !expired
            .items
            .iter()
            .any(|item| item.identity() == book.identity())
    );
    let denied = app
        .dispatch(&mut first, 19, &withdraw, now + 3)
        .unwrap_err();
    assert!(denied.to_string().contains("源槽为空"));
    assert_eq!(app.db.assets(2)?, expired);
    drop(sql);
    drop(app);
    std::fs::remove_file(database)?;
    Ok(())
}

#[test]
fn account_warehouse_open_upgrade_and_gold_are_atomic_across_roles() {
    let database = std::env::temp_dir().join(format!(
        "s9a5-account-warehouse-{}.sqlite",
        std::process::id()
    ));
    let rules = || {
        resources::items::account_warehouse::Catalog::parse(
            "[required level]\n60\n[upgrade info]\n1 150 -1 0 100 -1\n8 500 3260 3 25 -1\n16 500 -1 0 0 100534",
            "[gold limit from level]\n1 50 110 250 500 800",
        ).unwrap()
    };
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[{"template":3260,"name":"Upgrade materials","max_stack":2,
              "client_material":3260,"bag_page":"materials"}]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let mut app = App::fixture_from_config(&config).unwrap();
    app.resources.account_warehouse_rules = Some(rules());
    for (role, gold) in [(1, 500), (2, 500), (3, 235)] {
        app.db
            .edit_assets(role, 0, |assets, _| assets.credit(gold))
            .unwrap();
    }
    request(
        &app,
        2,
        1,
        json!({"action":"grant","template":3260,"quantity":4}),
    )
    .unwrap();
    let original_role = app.db.assets(2).unwrap();
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    let mut app = App::fixture_from_config(&config).unwrap();
    app.resources.account_warehouse_rules = Some(rules());
    assert_eq!(app.db.assets(2).unwrap(), original_role);
    let (mut low_level, _) = crate::tests::login(&app, 11, 0);
    assert!(app.dispatch(&mut low_level, 305, &[], 0).is_err());
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let (mut second, _) = crate::tests::login(&app, 11, 2);
    let mut recent = crate::replay::RecentRequests::default();
    assert!(app.dispatch(&mut session, 306, &[], 0).is_err());
    assert!(
        app.dispatch(&mut session, 307, &25u32.to_le_bytes(), 0)
            .is_err()
    );
    let opened = recent
        .dispatch(&app, &mut session, 305, 11, &[], 0)
        .unwrap();
    assert_eq!(opened[0], wire::a(305, [1]));
    assert_eq!(opened[2], wire::n(13, [12, 1, 0, 0, 0, 0, 0, 0, 0]));
    assert_eq!(app.db.assets(2).unwrap().gold, 400);
    assert!(app.dispatch(&mut second, 305, &[], 0).is_err());

    let deposit = 130u32.to_le_bytes();
    let before = app.db.assets(2).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_account_warehouse AFTER UPDATE ON account_warehouse
         BEGIN SELECT RAISE(ABORT, 'account warehouse rollback'); END;",
    )
    .unwrap();
    let error = recent
        .dispatch(&app, &mut session, 307, 12, &deposit, 0)
        .unwrap_err();
    assert!(error.to_string().contains("account warehouse rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_account_warehouse;")
        .unwrap();
    let deposited = recent
        .dispatch(&app, &mut session, 307, 12, &deposit, 0)
        .unwrap();
    assert_eq!(deposited[0], wire::a(307, [1, 130, 0, 0, 0]));
    assert_eq!(wire::u32at(&deposited[1].body, 9).unwrap(), 270);
    assert_eq!(wire::u32at(&deposited[2].body, 3).unwrap(), 130);
    let repeated = recent
        .dispatch(&app, &mut session, 307, 12, &deposit, 0)
        .unwrap();
    assert_eq!(repeated[0], wire::a(307, [0, 19, 0]));
    assert_eq!(repeated[1..], deposited[1..]);
    assert!(
        app.dispatch(&mut session, 307, &21u32.to_le_bytes(), 0)
            .is_err()
    );
    assert!(
        app.dispatch(&mut second, 308, &16u32.to_le_bytes(), 0)
            .is_err()
    );
    let withdrawn = app
        .dispatch(&mut second, 308, &15u32.to_le_bytes(), 0)
        .unwrap();
    assert_eq!(withdrawn[0], wire::a(308, [1, 15, 0, 0, 0]));
    assert_eq!(wire::u32at(&withdrawn[1].body, 9).unwrap(), 250);
    assert_eq!(wire::u32at(&withdrawn[2].body, 3).unwrap(), 115);

    let upgraded = app.dispatch(&mut session, 306, &[], 0).unwrap();
    assert_eq!(upgraded[0], wire::a(306, [1]));
    assert_eq!(upgraded[2], wire::n(13, [12, 8, 0, 115, 0, 0, 0, 0, 0]));
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, 245);
    assert_eq!(saved.account_warehouse.revision, 4);
    assert_eq!(
        saved
            .items
            .iter()
            .filter(|item| item.template == 3260)
            .map(|item| item.quantity)
            .collect::<Vec<_>>(),
        [1]
    );
    assert_eq!(
        app.db.assets(3).unwrap().account_warehouse,
        saved.account_warehouse
    );
    assert!(app.dispatch(&mut session, 306, &[], 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (_, entered) = crate::tests::login(&app, 91, 2);
    assert!(entered.contains(&upgraded[2]));
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn account_warehouse_shared_fee_retry_restores_original_slot_current_quantity() -> anyhow::Result<()> {
    let items = std::env::temp_dir().join(format!(
        "s9a5-warehouse-shared-fee-{}.json", std::process::id()
    ));
    std::fs::write(&items, br#"[
        {"template":3033,"name":"Crystal A","client_material":3033,"max_stack":10,"bag_page":"materials"},
        {"template":3034,"name":"Crystal B","client_material":3034,"max_stack":10,"bag_page":"materials"}
    ]"#)?;
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        shared_materials: true,
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    app.resources.account_warehouse_rules = Some(resources::items::account_warehouse::Catalog::parse(
        "[required level]\n60\n[upgrade info]\n1 150 3033 4 10 -1\n8 500 3034 3 25 -1\n16 500 3033 2 30 -1",
        "[gold limit from level]\n110 1000",
    )?);
    let catalog = &app.resources.items;
    let crystal_a = catalog.get(3033)?;
    let crystal_b = catalog.get(3034)?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.credit(100)?;
        assets.grant(crystal_a, 3, Value::Null)?;
        assets.grant(crystal_b, 3, Value::Null)
    })?;
    app.db.edit_assets(3, 0, |assets, _| assets.credit(100))?;
    let update = |packets: &[wire::Packet], slot, quantity| {
        let rows: Vec<_> = packets.iter().filter(|p| p.kind == 0 && p.id == 14).collect();
        assert_eq!(rows.len(), 1);
        assert_eq!(&rows[0].body[..3], &[0, 1, 0]);
        assert_eq!(wire::u16at(&rows[0].body, 3).unwrap(), slot);
        assert_eq!(wire::u32at(&rows[0].body, 9).unwrap(), quantity);
    };
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    let mut recent = crate::replay::RecentRequests::default();
    let before = app.db.assets(2)?;
    let failure = recent.dispatch(&app, &mut session, 305, 1, &[], 0).unwrap_err();
    assert!(format!("{failure:#}").contains("材料不足"));
    assert_eq!(app.db.assets(2)?, before);
    app.db.edit_assets(2, before.revision, |assets, _| assets.grant(crystal_a, 1, Value::Null))?;
    let opened = recent.dispatch(&app, &mut session, 305, 1, &[], 1)?;
    assert_eq!(opened[0], wire::a(305, [1]));
    assert_eq!(app.db.assets(2)?.gold, 90);
    update(&opened, 363, 0);
    let upgraded = recent.dispatch(&app, &mut session, 306, 2, &[], 2)?;
    assert_eq!(upgraded[0], wire::a(306, [1]));
    assert_eq!(app.db.assets(2)?.gold, 65);
    update(&upgraded, 364, 0);
    let saved = app.db.assets(2)?;
    let retry = recent.dispatch(&app, &mut session, 305, 1, &[], 3)?;
    assert_eq!(retry[0], wire::a(305, [0, 19, 0]));
    assert_eq!(retry[2], upgraded[2]);
    update(&retry, 363, 0);
    assert_eq!(app.db.assets(2)?, saved);

    app.db.edit_assets(3, app.db.assets(3)?.revision, |assets, _| {
        assets.grant(crystal_a, 5, Value::Null)?;
        assets.grant(crystal_b, 2, Value::Null)
    })?;
    let later = app.dispatch(&mut other, 306, &[], 4)?;
    assert_eq!(later[0], wire::a(306, [1]));
    update(&later, 363, 3);
    let current = [app.db.assets(2)?, app.db.assets(3)?];
    assert_eq!(current[0].account_warehouse, current[1].account_warehouse);
    assert_eq!((current[0].gold, current[1].gold), (65, 70));
    assert_eq!(current[1].account_warehouse.capacity, 16);
    recent.dispatch(&app, &mut session, 7, 3, &[], 4)?;
    recent.dispatch(&app, &mut session, 8, 4, &[], 4)?;
    recent.dispatch(&app, &mut session, 4, 5, &2u16.to_le_bytes(), 4)?;
    let gated = recent.dispatch(&app, &mut session, 305, 1, &[], 4)?;
    assert_eq!(gated, [wire::a(305, [0, 19, 0])]);
    let entered = recent.dispatch(&app, &mut session, 666, 6, &[], 4)?;
    for (op, seq, slot, quantity) in [(305, 1, 363, 3), (306, 2, 364, 2)] {
        let replay = recent.dispatch(&app, &mut session, op, seq, &[], 5)?;
        assert_eq!(replay[0], wire::a(op, [0, 19, 0]));
        assert!(entered.contains(&replay[1]));
        assert_eq!(replay[2], later[2]);
        update(&replay, slot, quantity);
    }
    assert_eq!([app.db.assets(2)?, app.db.assets(3)?], current);
    Ok(())
}

#[test]
fn personal_warehouse_restriction_applies_to_shared_and_private_materials() {
    let database =
        std::env::temp_dir().join(format!("warehouse-material-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    let open = |blocked: bool| {
        let material = json!([{
            "template":3033, "name":"Crystal", "client_material":3033, "max_stack":10,
            "bag_page":"materials", "personal_warehouse_blocked":blocked
        }]);
        std::fs::write(&items, material.to_string()).unwrap();
        App::fixture_from_config(&crate::Config {
            database: database.clone(),
            items: Some(items.clone()),
            shared_materials: true,
            ..Default::default()
        })
        .unwrap()
    };
    let app = open(false);
    let initial = app
        .db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(app.resources.items.get(3033)?, 12, Value::Null)
        })
        .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut deposit = charm_move(0, 3033, 2, 0, 0);
    deposit[1..3].copy_from_slice(&363u16.to_le_bytes());
    deposit[7] = 3;
    let mut recent = crate::replay::RecentRequests::default();
    let reply = recent
        .dispatch(&app, &mut session, 19, 1, &deposit, 1)
        .unwrap();
    assert_eq!(wire::u32at(&reply[2].body, 11).unwrap(), 3);
    let stored = app.db.assets(2).unwrap();
    assert_eq!(stored.revision, initial.revision + 1);
    assert_eq!(
        stored.account_warehouse.revision,
        initial.account_warehouse.revision + 1
    );
    let retry = recent
        .dispatch(&app, &mut session, 19, 1, &deposit, 2)
        .unwrap();
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(app.db.assets(2).unwrap(), stored);
    drop(app);

    // 禁存规则生效后，普通栏和共享槽都不能新存入，已有库存仍可取回。
    let app = open(true);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let other = app.db.assets(3).unwrap();
    for (source, slot, target) in [(121u16, 1, 0), (363, 1, 0), (363, 0, 3033)] {
        let mut blocked = charm_move(0, 3033, 2, slot, target);
        blocked[1..3].copy_from_slice(&source.to_le_bytes());
        blocked[7] = 1;
        let error = app.dispatch(&mut session, 19, &blocked, 3).unwrap_err();
        assert!(error.to_string().contains("该物品无法存入个人仓库"));
        assert_eq!(app.db.assets(2).unwrap(), stored);
        assert_eq!(app.db.assets(3).unwrap(), other);
    }
    let mut withdraw = charm_move(0, 3033, 0, 0, 3033);
    withdraw[0] = 2;
    withdraw[12..14].copy_from_slice(&363u16.to_le_bytes());
    app.dispatch(&mut session, 19, &withdraw, 4).unwrap();
    let restored = app.db.assets(2).unwrap();
    assert_eq!(restored.items, initial.items);
    assert_eq!(restored.revision, stored.revision + 1);
    assert_eq!(
        restored.account_warehouse.revision,
        stored.account_warehouse.revision + 1
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn personal_warehouse_ticket_commits_and_reopens_high_slots() {
    let database =
        std::env::temp_dir().join(format!("s9a5-warehouse-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
          {"template":11,"name":"Warehouse ticket","max_stack":10,"client_material":810011,
           "bag_page":"consumables","minimum_level":110,"warehouse_ticket":{"maximum_level":110}},
          {"template":12,"name":"Maximum shelf ticket","max_stack":10,"client_material":810012,
           "bag_page":"consumables","warehouse_ticket":{"maximum_level":255,"target_capacity":264}}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, template) in [11, 12].into_iter().enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":2}),
        )
        .unwrap();
    }
    let before = app.db.assets(2).unwrap();
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), before);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut movement = charm_move(65, 810011, 2, 0, 0);
    movement[12..14].copy_from_slice(&263u16.to_le_bytes());
    assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    let ticket = 65u16.to_le_bytes();
    let mut recent = crate::replay::RecentRequests::default();
    sql.execute_batch(
        "CREATE TRIGGER fail_capacity AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT, 'warehouse rollback'); END;",
    )
    .unwrap();
    assert!(
        recent
            .dispatch(&app, &mut session, 400, 50, &ticket, 0)
            .unwrap_err()
            .to_string()
            .contains("warehouse rollback")
    );
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_capacity;").unwrap();
    let replies = recent
        .dispatch(&app, &mut session, 400, 50, &ticket, 0)
        .unwrap();
    assert_eq!(
        replies.iter().map(|p| p.id).collect::<Vec<_>>(),
        [400, 14, 66, 13]
    );
    assert_eq!(replies[0].body, [1]);
    assert_eq!(wire::u32at(&replies[1].body, 9).unwrap(), 1);
    assert_eq!(replies[2].body, [1, 0, 24, 0]);
    assert_eq!(replies[3].body, [2, 24, 0, 0, 0, 0]);
    let replay = recent
        .dispatch(&app, &mut session, 400, 50, &ticket, 0)
        .unwrap();
    assert_eq!(replay[0].body, [0, 19, 0]);
    assert_eq!(replay[1..], replies[1..]);
    let replies = recent
        .dispatch(&app, &mut session, 400, 51, &66u16.to_le_bytes(), 0)
        .unwrap();
    assert_eq!(replies[2].body, [1, 0, 8, 1]);
    assert!(app.dispatch(&mut session, 400, &ticket, 0).is_err());
    assert!(
        app.dispatch(&mut session, 400, &66u16.to_le_bytes(), 0)
            .is_err()
    );
    app.dispatch(&mut session, 19, &movement, 0).unwrap();
    let mut sort = vec![2, 22, 8, 1];
    sort.extend((0..264u16).flat_map(|slot| {
        (match slot {
            262 => 263,
            263 => 262,
            _ => slot,
        })
        .to_le_bytes()
    }));
    app.dispatch(&mut session, 20, &sort, 0).unwrap();
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.warehouse_capacity, 264);
    assert_eq!(saved.gold, before.gold);
    assert_eq!(app.db.assets(3).unwrap().warehouse_capacity, 8);
    let stored = saved.items.iter().find(|item| item.template == 11).unwrap();
    assert_eq!(
        stored.position,
        game::inventory::Position::warehouse(262).unwrap()
    );
    assert_eq!(
        stored.id,
        before
            .items
            .iter()
            .find(|item| item.template == 11)
            .unwrap()
            .id
    );
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (_, packets) = crate::tests::login(&app, 11, 1);
    let warehouse = &packets
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 2)
        .unwrap()
        .body;
    assert_eq!(wire::u16at(warehouse, 1).unwrap(), 264);
    assert_eq!(wire::u16at(warehouse, 5).unwrap(), 262);
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn full_personal_warehouse_keeps_locked_stack_and_rejects_closed_slots() -> anyhow::Result<()> {
    use game::inventory::Position;

    let database =
        std::env::temp_dir().join(format!("warehouse-full-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[{"template":11,"name":"Ore","max_stack":10,"client_material":810011,"bag_page":"materials"}]"#,
    )?;
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config)?;
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":11,"quantity":87}),
    )?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    for slot in 0..8 {
        let deposit = charm_move(121 + slot, 810011, 2, slot, 0);
        app.dispatch(&mut session, 19, &deposit, 0)?;
    }
    app.dispatch(&mut session, wire::sorting::LOCK, &[2, 7, 0], 0)?;
    let before = app.db.assets(2)?;
    for (slot, target) in [(6, 810011), (7, 810011), (8, 0)] {
        let mut split = charm_move(129, 810011, 2, slot, target);
        split[7] = 1;
        assert!(app.dispatch(&mut session, 19, &split, 0).is_err());
        assert_eq!(app.db.assets(2)?, before);
    }

    let swap = |left, right| {
        let mut slots: Vec<_> = (0..resources::items::MAX_WAREHOUSE_CAPACITY).collect();
        slots.swap(left, right);
        let mut body = vec![2, 22];
        body.extend(resources::items::MAX_WAREHOUSE_CAPACITY.to_le_bytes());
        body.extend(slots.into_iter().flat_map(u16::to_le_bytes));
        body
    };
    let mut recent = crate::replay::RecentRequests::default();
    for rejected in [swap(6, 7), swap(6, 8)] {
        assert!(
            recent
                .dispatch(&app, &mut session, 20, 1, &rejected, 0)
                .is_err()
        );
        assert_eq!(app.db.assets(2)?, before);
    }
    let valid = swap(0, 1);
    let sorted = recent.dispatch(&app, &mut session, 20, 1, &valid, 0)?;
    let mut expected = before;
    expected.revision += 1;
    for item in &mut expected.items {
        if item.position == Position::warehouse(0)? {
            item.position = Position::warehouse(1)?;
        } else if item.position == Position::warehouse(1)? {
            item.position = Position::warehouse(0)?;
        }
    }
    expected.items.sort_by_key(|item| item.position);
    let retry = recent.dispatch(&app, &mut session, 20, 1, &valid, 0)?;
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(retry[1], sorted[1]);
    assert_eq!(app.db.assets(2)?, expected);
    drop(app);

    let app = App::fixture_from_config(&config)?;
    assert_eq!(app.db.assets(2)?, expected);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(&sorted[1]));
    let warehouse = &sorted[1].body;
    assert_eq!(&warehouse[..5], &[2, 8, 0, 8, 0]);
    let last = 5 + 7 * 203;
    assert_eq!(wire::u16at(warehouse, last)?, 7);
    assert_eq!(wire::u32at(warehouse, last + 6)?, 10);
    assert_eq!(warehouse[last + 0x60], 1);
    drop(app);
    std::fs::remove_file(database)?;
    std::fs::remove_file(items)?;
    Ok(())
}

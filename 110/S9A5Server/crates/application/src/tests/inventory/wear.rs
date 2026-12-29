use super::*;

#[test]
fn ordinary_gear_swap_and_retry_refresh_both_slots() -> anyhow::Result<()> {
    let mut app = native_asset_app(None);
    app.resources.items.append_debug_items(
        br#"[
        {"template":71,"name":"Coat A","max_stack":1,"equipment_slot":2,"fame":20,
         "client_equipment":{"template":810071,"durability":36}},
        {"template":72,"name":"Coat B","max_stack":1,"equipment_slot":2,"fame":35,
         "client_equipment":{"template":810072,"durability":42}}
    ]"#,
    )?;
    app.db.edit_assets(1, 0, |assets, _| {
        for template in [71, 72] {
            assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let check = |packets: &[wire::Packet], expected: [(u8, u16, u32, u16); 2]| {
        let ids = packets.iter().map(|p| p.id).collect::<Vec<_>>();
        assert_eq!(ids, [19, 13, 14, 14, 2, 2, 2265]);
        for (packet, (list, slot, template, durability)) in packets[2..4].iter().zip(expected) {
            let row = &packet.body;
            assert_eq!(row.len(), 206);
            assert_eq!(&row[..3], &[list, 1, 0]);
            assert_eq!(wire::u16at(row, 3).unwrap(), slot);
            assert_eq!(wire::u32at(row, 5).unwrap(), template);
            assert_eq!(wire::u16at(row, 14).unwrap(), durability);
        }
    };
    let equip = charm_move(9, 810071, 3, 14, 0);
    let first = recent.dispatch(&app, &mut session, 19, 1, &equip, 0)?;
    check(&first, [(0, 9, u32::MAX, 0), (3, 14, 810071, 36)]);
    assert!(first.contains(&wire::character::fame(1, 20)));
    let swap = charm_move(10, 810072, 3, 14, 810071);
    let moved = recent.dispatch(&app, &mut session, 19, 2, &swap, 1)?;
    check(&moved, [(0, 10, 810071, 36), (3, 14, 810072, 42)]);
    assert!(moved.contains(&wire::character::fame(1, 35)));
    let saved = app.db.assets(1)?;
    let repeat = recent.dispatch(&app, &mut session, 19, 2, &swap, 2)?;
    assert_eq!(repeat[1..], moved[1..]);
    assert_eq!(app.db.assets(1)?, saved);
    let mut remove = charm_move(14, 810072, 0, 9, 0);
    remove[0] = 3;
    let removed = recent.dispatch(&app, &mut session, 19, 3, &remove, 3)?;
    check(&removed, [(3, 14, u32::MAX, 0), (0, 9, 810072, 42)]);
    let saved = app.db.assets(1)?;
    let stale = recent.dispatch(&app, &mut session, 19, 2, &swap, 4)?;
    check(&stale, [(0, 10, 810071, 36), (3, 14, u32::MAX, 0)]);
    assert!(stale.contains(&wire::character::fame(1, 0)));
    assert_eq!(app.db.assets(1)?, saved);
    Ok(())
}

#[test]
fn gear_retry_preserves_other_updates_for_a_hidden_bag_item() -> anyhow::Result<()> {
    let mut app = native_asset_app(None);
    app.resources.items.append_debug_items(
        br#"[{"template":71,"name":"Coat","max_stack":1,"equipment_slot":2,"fame":20,
            "client_equipment":{"template":810071,"durability":36}}]"#,
    )?;
    app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(app.resources.items.get(71)?, 1, Value::Null)?;
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let equip = charm_move(9, 810071, 3, 14, 0);
    let first = recent.dispatch(&app, &mut session, 19, 1, &equip, 0)?;
    let revision = app.db.asset_revision(1)?;
    let saved = app.db.edit_assets(1, revision, |assets, _| {
        assets.grant(app.resources.items.get(10)?, 1, json!({"custom": 1}))?;
        Ok(())
    })?;
    let item = saved.items.iter().find(|item| item.template == 10).unwrap();
    assert_eq!(wire::inventory::client_bag_slot(item), Some(9));
    assert_eq!(wire::inventory::client_id(&app.resources.items, item), None);
    let retry = recent.dispatch(&app, &mut session, 19, 1, &equip, 1)?;
    assert_eq!(retry[1], first[1]);
    assert_eq!(retry[2..], first[3..]);
    assert!(retry.contains(&wire::character::fame(1, 20)));
    assert_eq!(app.db.assets(1)?, saved);
    Ok(())
}

#[test]
fn player_title_move_projects_actors_and_restores_retry() {
    let items = std::env::temp_dir().join(format!("s9a5-gear-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[
            {"template":12,"name":"First title","max_stack":1,"equipment_slot":1,
             "minimum_level":110,"client_equipment":{"template":812000,"durability":25}},
            {"template":13,"name":"Second title","max_stack":1,"equipment_slot":1,
             "client_equipment":{"template":813000}}
        ]"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&crate::Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: ":memory:".into(),
        run_directory: std::env::temp_dir(),
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: None,
        vendor: None,
        solo_dungeon: None,
        ..Default::default()
    })
    .unwrap();
    std::fs::remove_file(items).unwrap();
    for character in [1, 2] {
        request(
            &app,
            character,
            0,
            json!({"action":"grant","template":12,"quantity":1}),
        )
        .unwrap();
    }
    request(
        &app,
        2,
        1,
        json!({"action":"grant","template":13,"quantity":1}),
    )
    .unwrap();

    let mut equip = [0; 28];
    equip[1] = 9;
    equip[3..7].copy_from_slice(&812000u32.to_le_bytes());
    equip[11] = 3;
    equip[12] = 13;
    equip[22..26].fill(255);
    let (mut lower_level, _) = crate::tests::login(&app, 11, 0);
    assert!(app.dispatch(&mut lower_level, 19, &equip, 0).is_err());
    assert_eq!(app.db.assets(1).unwrap().revision, 1);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let appearance = entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 0)
        .unwrap();
    let statistics = entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap();
    let main = entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap();
    let row = &main.body[5 + 7 * 203..5 + 8 * 203];
    assert_eq!(wire::u16at(row, 0).unwrap(), 9);
    assert_eq!(wire::u32at(row, 2).unwrap(), 812000);
    assert_eq!(wire::u16at(row, 11).unwrap(), 25);
    let check_title_in_bag = |packet: &wire::Packet, slot| {
        assert_eq!((packet.id, packet.body[0]), (13, 0));
        let row = packet.body[5..]
            .chunks_exact(203)
            .find(|row| wire::u16at(row, 0).unwrap() == slot)
            .unwrap();
        assert_eq!(wire::u32at(row, 2).unwrap(), 813000);
        assert_eq!(wire::u16at(row, 11).unwrap(), 0);
    };
    check_title_in_bag(main, 10);

    let mut requests = crate::replay::RecentRequests::default();
    let worn = requests
        .dispatch(&app, &mut session, 19, 2, &equip, 0)
        .unwrap();
    assert_eq!(
        worn[0],
        wire::a(19, [1, 0, 9, 0, 0, 0, 0, 0, 3, 13, 0, 0, 0, 0, 0])
    );
    let count = 226 + wire::u32at(&appearance.body, 217).unwrap() as usize;
    let title = count + 1 + 35;
    assert_eq!(worn[4].body[count], 2);
    assert_eq!(worn[4].body[title], 13);
    assert_eq!(wire::u32at(&worn[4].body, title + 1).unwrap(), 812000);
    assert_eq!(&worn[4].body[title + 35..], &appearance.body[title..]);
    let typed = &worn[5].body[478..609];
    let mut expected = statistics.body[347..478].to_vec();
    expected[0] = 13;
    expected[1..5].copy_from_slice(&812000u32.to_le_bytes());
    expected[10..12].copy_from_slice(&25u16.to_le_bytes());
    assert_eq!(typed, expected);
    assert_eq!(&worn[5].body[609..], &statistics.body[478..]);
    let saved = app.db.assets(2).unwrap();
    let repeat = requests
        .dispatch(&app, &mut session, 19, 2, &equip, 0)
        .unwrap();
    assert_eq!(repeat[0].body[0], 0);
    assert_eq!(repeat[1..], worn[1..]);
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (_, reentered) = crate::tests::login(&app, 11, 1);
    assert!(reentered.contains(&worn[1]));
    assert!(worn[4..].iter().all(|packet| reentered.contains(packet)));

    let mut exchange = equip;
    exchange[0] = 3;
    exchange[1] = 13;
    exchange[11] = 0;
    exchange[12] = 10;
    exchange[14..18].copy_from_slice(&813000u32.to_le_bytes());
    let swapped = requests
        .dispatch(&app, &mut session, 19, 3, &exchange, 0)
        .unwrap();
    assert_eq!(wire::u32at(&swapped[4].body, title + 1).unwrap(), 813000);
    expected[1..5].copy_from_slice(&813000u32.to_le_bytes());
    expected[10..12].fill(0);
    assert_eq!(&swapped[5].body[478..609], expected);
    let before_repair = app.db.assets(2).unwrap();
    assert!(
        app.dispatch(&mut session, 23, &[3, 13, 0, 255, 255, 0, 0, 0], 0)
            .is_err()
    );
    assert_eq!(app.db.assets(2).unwrap(), before_repair);
    exchange[3..7].copy_from_slice(&813000u32.to_le_bytes());
    exchange[12] = 9;
    exchange[14..18].fill(0);
    let removed = requests
        .dispatch(&app, &mut session, 19, 4, &exchange, 0)
        .unwrap();
    check_title_in_bag(&removed[1], 9);
    assert_eq!(&removed[4], appearance);
    assert_eq!(&removed[5], statistics);
    let mut expected_assets = saved;
    expected_assets.revision += 2;
    for (template, slot) in [(12, 1), (13, 0)] {
        expected_assets
            .items
            .iter_mut()
            .find(|item| item.template == template)
            .unwrap()
            .position = game::inventory::Position::bag(slot).unwrap();
    }
    expected_assets.items.sort_by_key(|item| item.position);
    assert_eq!(app.db.assets(2).unwrap(), expected_assets);
}

#[test]
fn player_replaces_and_removes_native_weapon_across_reopen() {
    let dir = std::env::temp_dir();
    let stem = format!("s9a5-weapon-{}", std::process::id());
    let database = dir.join(format!("{stem}.sqlite"));
    let items = dir.join(format!("{stem}.json"));
    std::fs::write(
        &items,
        br#"[
      {"template":71,"name":"Weapon","max_stack":1,"equipment_slot":0,"wear_job":16,"wear_grow":1,
       "bind_on_equip":true,"sell_price":30,"account_warehouse_allowed":true,
       "client_equipment":{"template":117000888,"durability":36}}
    ]"#,
    )
    .unwrap();
    let config = crate::Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: database.clone(),
        run_directory: dir,
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: None,
        vendor: None,
        solo_dungeon: None,
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for character in [2, 3] {
        request(
            &app,
            character,
            0,
            json!({"action":"grant","template":71,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let starter = app.resources.catalog.jobs[&16].weapons[1];
    let state = &entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap()
        .body;
    assert_eq!(
        &state[347..478],
        &app.wire.characters[1]
            .town
            .iter()
            .find(|p| p.id == 2 && p.body[0] == 1)
            .unwrap()
            .body[347..478]
    );

    let mut swap = [0; 28];
    swap[1] = 9;
    swap[3..7].copy_from_slice(&117000888u32.to_le_bytes());
    swap[11] = 3;
    swap[12] = 12;
    swap[22..26].fill(255);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    swap[14..18].copy_from_slice(&app.resources.catalog.jobs[&16].weapons[2].to_le_bytes());
    assert!(app.dispatch(&mut other, 19, &swap, 0).is_err());
    assert!(
        !app.db
            .assets(3)
            .unwrap()
            .items
            .iter()
            .find(|item| item.template == 71)
            .unwrap()
            .bound()
    );
    swap[14..18].copy_from_slice(&starter.to_le_bytes());
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_bind_after_save AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'binding rollback'); END;",
    )
    .unwrap();
    let error = app.dispatch(&mut session, 19, &swap, 0).unwrap_err();
    assert!(format!("{error:#}").contains("binding rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_bind_after_save")
        .unwrap();
    let swapped = app.dispatch(&mut session, 19, &swap, 0).unwrap();
    assert_eq!(swapped[5].body[346], 1);
    assert_eq!(wire::u32at(&swapped[5].body, 348).unwrap(), 117000888);
    assert_eq!(
        wire::u32at(&swapped[1].body, 5 + 7 * 203 + 2).unwrap(),
        starter
    );
    let mut take_off = swap;
    take_off[0] = 0;
    take_off[1] = 10;
    take_off[3..7].fill(0);
    take_off[11] = 3;
    take_off[12] = 12;
    take_off[14..18].copy_from_slice(&117000888u32.to_le_bytes());
    let removed = app.dispatch(&mut session, 19, &take_off, 0).unwrap();
    assert_eq!(removed[5].body[346], 0);
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.next_item_id, before.next_item_id);
    let weapon = saved.items.iter().find(|item| item.template == 71).unwrap();
    assert!(weapon.bound());
    assert_eq!(
        weapon.identity(),
        before
            .items
            .iter()
            .find(|item| item.template == 71)
            .unwrap()
            .identity()
    );
    let main = &removed[1].body;
    let row = main[5..]
        .chunks_exact(203)
        .find(|row| row[..2] == [10, 0])
        .unwrap();
    assert_eq!(row[0x59], 1);
    let mut rejected = saved.clone();
    assert!(
        rejected
            .trade(
                &app.resources.items,
                game::shops::Trade::Sell {
                    from: 1,
                    quantity: 1
                }
            )
            .is_err()
    );
    rejected.account_warehouse.capacity = 8;
    assert!(
        rejected
            .transfer(
                &app.resources.items,
                weapon.position,
                game::inventory::Position::account_warehouse(0).unwrap(),
                1
            )
            .is_err()
    );
    rejected
        .transfer(
            &app.resources.items,
            weapon.position,
            game::inventory::Position::warehouse(0).unwrap(),
            1,
        )
        .unwrap();
    assert!(
        rejected
            .items
            .iter()
            .find(|item| item.template == 71)
            .unwrap()
            .bound()
    );
    drop(app);
    drop(sql);

    let app = App::fixture_from_config(&config).unwrap();
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(app.db.assets(2).unwrap(), saved);
    assert!(entered.contains(&removed[5]));
    assert!(entered.contains(&removed[1]));
    drop(app);
    for path in [items, database] {
        std::fs::remove_file(path).unwrap();
    }
}

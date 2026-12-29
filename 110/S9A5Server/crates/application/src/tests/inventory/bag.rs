use super::*;

#[test]
fn level_ticket_shortcut_preserves_stack_without_enabling_generic_use() -> anyhow::Result<()> {
    use game::inventory::Position;
    let mut app = native_asset_app(None);
    app.resources.items.append_debug_items(br#"[{"template":61,"name":"Ticket","max_stack":20,
        "client_material":810061,"bag_page":"consumables","level_up_ticket_maximum":46,"fame":500}]"#)?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(61)?, 7, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let before = app.db.assets(2)?;
    let moved = app.dispatch(&mut session, 19, &charm_move(65, 810061, 0, 3, 0), 1)?;
    assert!(!moved.iter().any(|p| p.id == 2265));
    let saved = app.db.assets(2)?;
    let ticket = saved.items.iter().find(|item| item.template == 61).unwrap();
    assert_eq!(ticket.position, Position::shortcut(0)?);
    assert_eq!(ticket.quantity, 7);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    assert_eq!(app.db.assets(2)?, saved);
    let mut use_item = [0; 15];
    use_item[0] = 3;
    use_item[7..11].copy_from_slice(&810061u32.to_le_bytes());
    assert!(app.dispatch(&mut session, wire::consumables::USE, &use_item, 2).is_err());
    assert!(app.dispatch(&mut session, 19, &charm_move(3, 810061, 0, 121, 0), 2).is_err());
    assert_eq!(app.db.assets(2)?, saved);
    app.dispatch(&mut session, 19, &charm_move(3, 810061, 0, 65, 0), 3)?;
    assert_eq!(app.db.assets(2)?.items, before.items);
    Ok(())
}

#[test]
fn roster_and_selection_resolve_character_by_persisted_slot() {
    let database =
        std::env::temp_dir().join(format!("s9a5-roster-slot-{}.sqlite", std::process::id()));
    let app = App::fixture(&database, None).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "BEGIN;
        UPDATE characters SET slot=90 WHERE id=2;
        UPDATE characters SET slot=1 WHERE id=3;
        UPDATE characters SET slot=2 WHERE id=2;
        UPDATE characters SET slot=12 WHERE id=5;
        COMMIT;",
    )
    .unwrap();
    drop(app);
    let app = App::fixture(&database, None).unwrap();
    let slots = app
        .db
        .roster()
        .unwrap()
        .into_iter()
        .map(|(slot, role)| (slot, role.id))
        .collect::<Vec<_>>();
    assert_eq!(slots, [(0, 1), (1, 3), (2, 2), (3, 4), (12, 5)]);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    assert_eq!(session.selected, Some(3));
    app.dispatch(&mut session, 7, &[], 1).unwrap();
    let roster = app.dispatch(&mut session, 8, &[], 1).unwrap();
    let body = &roster[0].body;
    assert_eq!(wire::u16at(body, 13).unwrap(), 5);
    let mut start = 15;
    for (slot, id) in slots {
        let end = start + 6 + wire::u32at(body, start + 2).unwrap() as usize;
        assert_eq!(wire::u16at(body, start).unwrap(), slot);
        assert_eq!(
            &body[start + 6..end],
            app.db.get(id).unwrap().name.as_bytes()
        );
        assert_eq!(wire::u32at(body, end + 8).unwrap(), u32::from(id));
        start = end + 99;
    }
    assert!(
        app.dispatch(&mut session, 4, &4u16.to_le_bytes(), 1)
            .is_err()
    );
    app.dispatch(&mut session, 4, &12u16.to_le_bytes(), 1)
        .unwrap();
    assert_eq!(session.selected, Some(5));
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
}

#[test]
fn player_bag_projection_moves_items_and_recovers_on_reselect() {
    let app = native_asset_app(None);
    let grant = json!({"action":"grant","template":10,"quantity":25});
    request(&app, 2, 0, grant).unwrap();
    let (mut session, packets) = crate::tests::login(&app, 11, 1);
    let main = packets
        .iter()
        .find(|p| p.kind == 0 && p.id == 13 && p.body[0] == 0)
        .unwrap();
    let reading = |body: &[u8], slot: u16| -> Option<(u32, u32)> {
        assert_eq!(
            body.len(),
            5 + usize::from(wire::u16at(body, 3).unwrap()) * 203
        );
        body[5..]
            .as_chunks::<203>()
            .0
            .iter()
            .find(|row| wire::u16at(*row, 0).unwrap() == slot)
            .map(|row| (wire::u32at(row, 2).unwrap(), wire::u32at(row, 6).unwrap()))
    };
    assert_eq!(reading(&main.body, 9), Some((810010, 20)));
    assert_eq!(reading(&main.body, 10), Some((810010, 5)));
    assert_eq!(reading(&main.body, 363), Some((3033, 10000)));

    let mut movement = [0; 28];
    movement[1] = 10;
    movement[3..7].copy_from_slice(&810010u32.to_le_bytes());
    movement[7] = 5;
    movement[12] = 11;
    movement[22..26].fill(255);
    let after = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(
        after[0],
        wire::a(19, [1, 0, 10, 0, 5, 0, 0, 0, 0, 11, 0, 0, 0, 0, 0])
    );
    assert_eq!(reading(&after[1].body, 10), None);
    assert_eq!(reading(&after[1].body, 11), Some((810010, 5)));
    let original = app.db.assets(2).unwrap();
    assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), original);
    let (_, packets) = crate::tests::login(&app, 11, 1);
    assert!(packets.iter().any(|packet| packet == &after[1]));
    assert_eq!(
        wire::rejected(19, &movement)[0],
        wire::a(19, [0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])
    );

    movement[1] = 11;
    movement[7] = 2;
    movement[11] = 2;
    movement[12] = 3;
    let stored = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(
        stored[0],
        wire::a(19, [1, 0, 11, 0, 2, 0, 0, 0, 2, 3, 0, 0, 0, 0, 0])
    );
    assert_eq!(reading(&stored[1].body, 11), Some((810010, 3)));
    let warehouse = &stored[2].body;
    assert_eq!(&warehouse[..5], &[2, 8, 0, 1, 0]);
    assert_eq!(warehouse.len(), 5 + 203 + 1);
    assert_eq!(wire::u16at(warehouse, 5).unwrap(), 3);
    assert_eq!(wire::u32at(warehouse, 7).unwrap(), 810010);
    assert_eq!(wire::u32at(warehouse, 11).unwrap(), 2);
    let (_, fresh) = crate::tests::login(&app, 11, 1);
    assert!(fresh.iter().any(|packet| packet == &stored[2]));
    let stored_state = app.db.assets(2).unwrap();

    movement[0] = 2;
    movement[1] = 3;
    movement[7] = 0;
    movement[11] = 0;
    movement[12] = 11;
    movement[14..18].copy_from_slice(&810010u32.to_le_bytes());
    let withdrawn = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(withdrawn[1].body, [2, 8, 0, 0, 0, 0]);
    assert_eq!(reading(&withdrawn[2].body, 11), Some((810010, 5)));
    assert_eq!(
        app.db.assets(2).unwrap().next_item_id,
        stored_state.next_item_id
    );
}

#[test]
fn protected_gear_moves_replay_lock_changes_in_bag_and_personal_warehouse() -> anyhow::Result<()> {
    use wire::{inventory, n, trade_locks::LOCK};

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[{"template":120,"name":"Blade","max_stack":1,"equipment_slot":0,
              "client_equipment":{"template":810120,"durability":20}}]"#,
    )?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(120)?, 2, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    app.dispatch(&mut session, LOCK, &[0, 9, 0], 0)?;
    let mut expected = app.db.assets(2)?;
    let mut recent = crate::replay::RecentRequests::default();
    for (seq, list, from, dest, to) in [
        (1, 0, 9, 0, 11),
        (2, 0, 11, 2, 0),
        (3, 2, 0, 2, 1),
        (4, 2, 1, 0, 9),
    ] {
        let mut body = charm_move(from, 810120, dest, to, 0);
        body[0] = list;
        body[7] = 1;
        let moved = recent.dispatch(&app, &mut session, 19, seq, &body, 0)?;
        assert_eq!(moved[0].body[0], 1);
        assert_eq!(
            moved[moved.len() - 2..],
            [n(252, [list, from, 0]), n(251, [1, 0, dest, to, 0, 1])]
        );
        let source = inventory::position(list, from.into())?;
        let blade = expected
            .items
            .iter_mut()
            .find(|i| i.position == source)
            .unwrap();
        blade.position = inventory::position(dest, to.into())?;
        expected.items.sort_by_key(|i| i.position);
        expected.revision += 1;
        assert_eq!(app.db.assets(2)?, expected);
        let replay = recent.dispatch(&app, &mut session, 19, seq, &body, 1)?;
        assert_eq!(replay[0], inventory::move_rejected(&body));
        assert_eq!(replay[1..], moved[1..]);
        assert_eq!(app.db.assets(2)?, expected);
    }

    // 两把武器均有交易保护，交换后两个槽的标记都应保留。
    app.dispatch(&mut session, LOCK, &[0, 10, 0], 2)?;
    let swap = charm_move(9, 810120, 0, 10, 810120);
    let moved = recent.dispatch(&app, &mut session, 19, 5, &swap, 2)?;
    let saved = app.db.assets(2)?;
    let replay = recent.dispatch(&app, &mut session, 19, 5, &swap, 3)?;
    assert_eq!(moved[0].body[0], 1);
    assert_eq!(moved[2..], [n(251, [2, 0, 0, 9, 0, 1, 0, 10, 0, 1])]);
    assert_eq!(replay[0], inventory::move_rejected(&swap));
    assert_eq!(replay[1..], moved[1..]);
    assert_eq!(app.db.assets(2)?, saved);

    // 移动后恰逢等待期满，定时清锁还未写回。原格和到期格都只清一次。
    let waiting = app.dispatch(
        &mut session,
        wire::trade_locks::REQUEST_UNLOCK,
        &[0, 9, 0],
        4,
    )?;
    let deadline = 4 + u64::from(wire::u32at(&waiting[0].body, 4)?);
    let pending = charm_move(9, 810120, 0, 11, 0);
    recent.dispatch(&app, &mut session, 19, 6, &pending, 5)?;
    let saved = app.db.assets(2)?;
    let due = recent.dispatch(&app, &mut session, 19, 6, &pending, deadline)?;
    assert_eq!(
        due[2..],
        [
            n(252, [0, 11, 0]),
            n(252, [0, 9, 0]),
            n(251, [1, 0, 0, 10, 0, 1])
        ]
    );
    assert_eq!(app.db.assets(2)?, saved);
    Ok(())
}

#[test]
fn partial_stack_merge_reports_only_the_quantity_received() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::{inventory, u16at, u32at};

    let path = std::env::temp_dir().join(format!("s9a5-partial-merge-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"[
          {"template":101,"name":"Packet","max_stack":10,"client_material":810101,
           "bag_page":"consumables","consumable":true,
           "use_recipe":{"reward":{"template":103,"quantity":1},"cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
          {"template":103,"name":"Ore","max_stack":10,"client_material":810103,"bag_page":"materials"}
        ]"#,
    )?;
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(path.clone()),
        ..Default::default()
    })?;
    std::fs::remove_file(path)?;
    let stack = |packet: &wire::Packet, slot: u16| {
        let header = if packet.id == 14 { 3 } else { 5 };
        let row = packet.body[header..]
            .chunks_exact(203)
            .find(|row| u16at(row, 0).unwrap() == slot)
            .unwrap();
        (u32at(row, 2).unwrap(), u32at(row, 6).unwrap())
    };
    for (slot, list, to) in [(0u16, 0, 3), (1, 2, 7), (2, 0, 67)] {
        let id = slot + 1;
        app.db.edit_assets(id, 0, |assets, _| {
            assets.credit(50)?;
            assets.grant(app.resources.items.get(101)?, 15, Value::Null)
        })?;
        let (mut session, _) = crate::tests::login(&app, 11, slot);
        let mut split = charm_move(65, 810101, list, to, 0);
        split[7] = 9;
        let moved = app.dispatch(&mut session, 19, &split, 0)?;
        assert_eq!(u32at(&moved[0].body, 4)?, 9);

        let mut expected = app.db.assets(id)?;
        let mut merge = charm_move(66, 810101, list, to, 810101);
        merge[7] = 3;
        let mut stale = merge;
        stale[14..18].fill(0);
        assert!(app.dispatch(&mut session, 19, &stale, 0).is_err());
        assert_eq!(app.db.assets(id)?, expected);

        let mut recent = crate::replay::RecentRequests::default();
        let result = recent.dispatch(&app, &mut session, 19, 1, &merge, 0)?;
        assert_eq!(u32at(&result[0].body, 4)?, 1);
        let ids = result.iter().map(|p| p.id).collect::<Vec<_>>();
        match (list, to) {
            (0, 3) => assert_eq!(ids, [19, 14]),
            (2, _) => assert_eq!(ids, [19, 13, 13]),
            _ => assert_eq!(ids, [19, 13]),
        }
        assert_eq!(stack(&result[1], 66), (810101, 4));
        let target = result.last().unwrap();
        assert_eq!(target.body[0], list);
        assert_eq!(stack(target, to.into()), (810101, 10));
        expected.revision += 1;
        for (position, before, after) in [
            (Position::bag(64)?, 1, 1),
            (Position::bag(65)?, 5, 4),
            (inventory::position(list, to.into())?, 9, 10),
        ] {
            let item = expected
                .items
                .iter_mut()
                .find(|i| i.position == position)
                .unwrap();
            assert_eq!((item.template, item.quantity), (101, before));
            item.quantity = after;
        }
        assert_eq!(app.db.assets(id)?, expected);
        let replay = recent.dispatch(&app, &mut session, 19, 1, &merge, 1)?;
        assert_eq!(replay[0], inventory::move_rejected(&merge));
        assert_eq!(replay[1..result.len()], result[1..]);
        assert_eq!(app.db.assets(id)?, expected);
        assert!(
            recent
                .dispatch(&app, &mut session, 19, 2, &merge, 2)
                .is_err()
        );
        assert_eq!(app.db.assets(id)?, expected);
    }
    Ok(())
}

#[test]
fn player_sorts_unlocked_slots_without_moving_assets_twice() {
    let app = native_asset_app(None);
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":10,"quantity":25}),
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut recent = crate::replay::RecentRequests::default();
    let permutation = |list, scope, count: u16, a: u16, b: u16| {
        let mut body = vec![list, scope];
        body.extend(count.to_le_bytes());
        for source in 0..count {
            body.extend(
                (if source == a {
                    b
                } else if source == b {
                    a
                } else {
                    source
                })
                .to_le_bytes(),
            );
        }
        body
    };
    let outside = permutation(0, 1, 367, 9, 65);
    assert!(
        recent
            .dispatch(&app, &mut session, 20, 1, &outside, 0)
            .is_err()
    );
    let sorted = permutation(0, 1, 367, 9, 10);
    let result = recent
        .dispatch(&app, &mut session, 20, 1, &sorted, 0)
        .unwrap();
    assert_eq!(result[0], wire::a(20, [1, 2, 0, 0, 0, 8, 0]));
    let saved = app.db.assets(2).unwrap();
    assert_eq!(
        (
            saved.items[0].quantity,
            saved.items[1].quantity,
            saved.revision
        ),
        (5, 20, 2)
    );
    let retry = recent
        .dispatch(&app, &mut session, 20, 1, &sorted, 0)
        .unwrap();
    assert_eq!(retry[0], wire::a(20, [0, 4, 0, 2, 0, 0, 0, 8, 0]));
    assert_eq!(retry[1], result[1]);
    assert_eq!(app.db.assets(2).unwrap(), saved);

    let mut transfer = [0; 28];
    transfer[1] = 9;
    transfer[3..7].copy_from_slice(&810010u32.to_le_bytes());
    transfer[11] = 2;
    transfer[12] = 7;
    transfer[22..26].fill(255);
    app.dispatch(&mut session, 19, &transfer, 0).unwrap();
    let locked = permutation(2, 22, 264, 7, 8);
    assert!(
        recent
            .dispatch(&app, &mut session, 20, 2, &locked, 0)
            .is_err()
    );
    let warehouse = permutation(2, 22, 264, 7, 0);
    let result = recent
        .dispatch(&app, &mut session, 20, 2, &warehouse, 0)
        .unwrap();
    assert_eq!(result[0], wire::a(20, [1, 2, 0, 0, 0, 8, 2]));
    assert_eq!(wire::u16at(&result[1].body, 5).unwrap(), 0);
    assert_eq!(wire::u32at(&result[1].body, 11).unwrap(), 5);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(&result[1]));
}

#[test]
fn player_sort_lock_survives_reopen_and_keeps_stacks_out_of_sorting() {
    use game::inventory::{Container, InventoryAction, Position};
    use wire::{
        a,
        sorting::{LOCK, UNLOCK},
    };

    let stem = std::env::temp_dir().join(format!("s9a5-sort-lock-{}", std::process::id()));
    let database = stem.with_extension("sqlite");
    let items = stem.with_extension("json");
    std::fs::write(
        &items,
        br#"[{"template":109,"name":"Amber chips","max_stack":20,"client_material":810109,
            "bag_page":"materials"}]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    app.db
        .edit_assets(2, 0, |assets, role| {
            assets.apply(
                &app.resources.items,
                role,
                InventoryAction::Grant {
                    template: 109,
                    quantity: 12,
                    metadata: Value::Null,
                },
            )?;
            assets.transfer(
                &app.resources.items,
                Position::bag(120)?,
                Position::bag(121)?,
                5,
            )
        })
        .unwrap();
    let before = app.db.assets(2).unwrap();
    drop(app);

    let sql = rusqlite::Connection::open(&database).unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), before);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut requests = crate::replay::RecentRequests::default();
    sql.execute_batch(
        "CREATE TRIGGER fail_sort_lock AFTER INSERT ON character_items WHEN NEW.sort_locked=1
         BEGIN SELECT RAISE(ABORT,'late sort lock failure'); END;",
    )
    .unwrap();
    let lock = [0, 121, 0];
    let error = requests
        .dispatch(&app, &mut session, LOCK, 1, &lock, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("late sort lock failure"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_sort_lock").unwrap();
    assert_eq!(
        requests
            .dispatch(&app, &mut session, LOCK, 1, &lock, 0)
            .unwrap(),
        [a(LOCK, [1, 0, 121, 0])]
    );
    let locked = app.db.assets(2).unwrap();
    let mut sort = vec![0, 3, 177, 0];
    sort.extend((0u16..177).flat_map(u16::to_le_bytes));
    let mut swap = sort.clone();
    swap[246..248].copy_from_slice(&122u16.to_le_bytes());
    swap[248..250].copy_from_slice(&121u16.to_le_bytes());
    assert!(
        requests
            .dispatch(&app, &mut session, 20, 2, &swap, 0)
            .is_err()
    );
    assert_eq!(app.db.assets(2).unwrap(), locked);
    requests
        .dispatch(&app, &mut session, 20, 2, &sort, 0)
        .unwrap();
    assert_eq!(app.db.assets(2).unwrap(), locked);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), locked);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let main = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 0)
        .unwrap()
        .body;
    let row = main[5..]
        .chunks_exact(203)
        .find(|row| row[..2] == [121, 0])
        .unwrap();
    assert_eq!(row[0x60], 1);
    requests
        .dispatch(&app, &mut session, UNLOCK, 3, &lock, 1)
        .unwrap();
    assert_eq!(
        requests
            .dispatch(&app, &mut session, LOCK, 1, &lock, 1)
            .unwrap(),
        [a(LOCK, [0, 19]), a(UNLOCK, [1, 0, 121, 0])]
    );
    requests
        .dispatch(&app, &mut session, 20, 4, &sort, 1)
        .unwrap();
    let saved = app.db.assets(2).unwrap();
    let material = saved
        .items
        .iter()
        .filter(|item| item.template == 109)
        .collect::<Vec<_>>();
    assert_eq!(material.len(), 1);
    assert_eq!(
        (
            material[0].position.container,
            material[0].quantity,
            material[0].sort_locked
        ),
        (Container::Bag, 12, false)
    );

    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

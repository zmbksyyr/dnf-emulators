use super::*;
#[test]
fn player_avatar_uses_separate_bag_and_variable_worn_row() {
    let path = std::env::temp_dir().join(format!("s9a5-avatar-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"[
       {"template":81,"name":"Avatar","max_stack":1,"equipment_slot":3,"wear_job":16,
        "client_equipment":{"template":812081,"avatar_ability":24}}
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
        items: Some(path.clone()),
        milestones: None,
        vendor: None,
        solo_dungeon: None,
        ..Default::default()
    })
    .unwrap();
    std::fs::remove_file(path).unwrap();
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":81,"quantity":1}),
    )
    .unwrap();
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let bag = &entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 1)
        .unwrap()
        .body;
    assert_eq!(&bag[..7], &[1, 0, 0, 1, 0, 0, 0]);
    assert_eq!(bag.len(), 254);
    assert_eq!(wire::u32at(bag, 7).unwrap(), 812081);
    assert_eq!(wire::u32at(bag, 11).unwrap(), 0);
    assert_eq!(wire::u16at(bag, 16).unwrap(), 24);
    assert_eq!(wire::u32at(bag, 208).unwrap(), 30);
    assert_eq!(wire::u32at(bag, 242).unwrap(), 4);
    let old = &entered
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap()
        .body;

    let mut movement = [0; 28];
    movement[0] = 1;
    movement[3..7].copy_from_slice(&812081u32.to_le_bytes());
    movement[7] = 1;
    movement[11] = 3;
    movement[12] = 4;
    movement[22..26].fill(255);
    assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    movement[12] = 3;
    let equipped = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(equipped[1].body, [1, 0, 0, 0, 0]);
    let count = 226 + wire::u32at(&equipped[2].body, 217).unwrap() as usize;
    assert_eq!(equipped[2].body[count], 2);
    assert_eq!(equipped[2].body[count + 1], 3);
    assert_eq!(equipped[3].body[346], 2);
    let body = &equipped[3].body;
    assert_eq!(body[347], 3);
    assert_eq!(wire::u32at(body, 348).unwrap(), 812081);
    assert_eq!(wire::u16at(body, 357).unwrap(), 24);
    assert_eq!(wire::u32at(body, 387).unwrap(), 30);
    assert_eq!(wire::u32at(body, 421).unwrap(), 4);
    assert_eq!(&body[520..], &old[347..]);
    let (_, reentered) = crate::tests::login(&app, 11, 1);
    assert!(
        equipped[1..]
            .iter()
            .all(|packet| reentered.contains(packet))
    );

    movement[0] = 3;
    movement[1] = 3;
    movement[11] = 0;
    movement[12] = 9;
    assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    // The client sends the receiving empty avatar bag slot first, with moveNumber(1).
    movement[0] = 1;
    movement[1] = 0;
    movement[3..7].fill(0);
    movement[11] = 3;
    movement[12] = 3;
    movement[14..18].copy_from_slice(&812081u32.to_le_bytes());
    let removed = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(&removed[1].body, bag);
    assert_eq!(&removed[3].body, old);
    for packets in [&equipped, &removed] {
        assert_eq!(wire::u32at(&packets[2].body, 151).unwrap(), 57067);
        assert_eq!(wire::u32at(&packets[3].body, 26).unwrap(), 57067);
    }
    let fame = removed.last().unwrap();
    assert_eq!((fame.kind, fame.id), (0, 2265));
    assert_eq!(wire::u32at(&fame.body, 0).unwrap(), 2);
    assert_eq!(wire::u32at(&fame.body, 4).unwrap(), 57067);
    assert_eq!(wire::u32at(&fame.body, 8).unwrap(), 57067);
}

#[test]
fn custom_avatar_appearance_retains_instance_across_equip_and_reopen() {
    let base = std::env::temp_dir().join(format!("s9a5-appearance-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
          {"template":85,"name":"Travelling coat","max_stack":1,"equipment_slot":3,
           "avatar_requires_source":true,"client_equipment":{"template":812085,"avatar_ability":24}},
          {"template":86,"name":"Green coat","max_stack":1,"equipment_slot":3,
           "client_equipment":{"template":812086,"avatar_ability":0}},
          {"template":87,"name":"Canvas cap","max_stack":1,"equipment_slot":0,
           "client_equipment":{"template":812087,"avatar_ability":0}}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for template in 85..=87 {
        let revision = app.db.assets(2).unwrap().revision;
        request(
            &app,
            2,
            revision,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let before = app.db.assets(2).unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut equip = [0; 28];
    equip[0] = 1;
    equip[3..7].copy_from_slice(&812085u32.to_le_bytes());
    equip[7] = 1;
    equip[11] = 3;
    equip[12] = 3;
    equip[22..26].fill(255);
    assert!(app.dispatch(&mut session, 19, &equip, 0).is_err());
    let bind = |source| json!({"action":"set_avatar_appearance","target":0,"source":source});
    assert!(request(&app, 2, before.revision, bind(2)).is_err());
    assert_eq!(app.db.assets(2).unwrap(), before);

    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_appearance AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'appearance rollback'); END;",
    )
    .unwrap();
    assert!(request(&app, 2, before.revision, bind(1)).is_err());
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_appearance").unwrap();
    request(&app, 2, before.revision, bind(1)).unwrap();

    let check_worn = |packets: &[wire::Packet]| {
        let actor = |variant| {
            &packets
                .iter()
                .find(|p| p.id == 2 && p.body[0] == variant)
                .unwrap()
                .body
        };
        let template = 228 + wire::u32at(actor(0), 217).unwrap() as usize;
        assert_eq!(wire::u32at(actor(0), template).unwrap(), 812086);
        assert_eq!(wire::u32at(actor(1), 348).unwrap(), 812085);
        assert_eq!(wire::u16at(actor(1), 357).unwrap(), 24);
    };
    let equipped = app.dispatch(&mut session, 19, &equip, 1).unwrap();
    check_worn(&equipped);
    let worn = app.db.assets(2).unwrap();
    drop(app);
    drop(sql);

    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), worn);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    check_worn(&entered);
    let mut unequip = equip;
    unequip[3..7].fill(0);
    unequip[14..18].copy_from_slice(&812085u32.to_le_bytes());
    let removed = app.dispatch(&mut session, 19, &unequip, 2).unwrap();
    let bag = &removed
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 1)
        .unwrap()
        .body;
    assert_eq!(wire::u32at(bag, 7).unwrap(), 812085);
    let restored = app.db.assets(2).unwrap();
    let item = restored
        .items
        .iter()
        .find(|item| item.template == 85)
        .unwrap();
    assert_eq!(item.metadata, json!({"avatar_appearance":86}));
    assert_eq!(
        item.identity(),
        before
            .items
            .iter()
            .find(|item| item.template == 85)
            .unwrap()
            .identity()
    );
    check_worn(&app.dispatch(&mut session, 19, &equip, 3).unwrap());
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn empty_first_slot_moves_avatar_within_its_bag() -> anyhow::Result<()> {
    use wire::{n, trade_locks::LOCK};

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[{"template":81,"name":"Coat","max_stack":1,"equipment_slot":3,
              "client_equipment":{"template":812081,"avatar_ability":24}}]"#,
    )?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(81)?, 1, Value::Null)
    })?;
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let locked = app.dispatch(&mut session, LOCK, &[1, 0, 0], 0)?;
    assert!(locked.contains(&n(251, [1, 0, 1, 0, 0, 1])));
    let mut expected = app.db.assets(2)?;
    let mut movement = charm_move(1, 0, 1, 0, 812081);
    movement[0] = 1;
    movement[7] = 1;
    let mut wrong_template = movement;
    wrong_template[14..18].copy_from_slice(&81u32.to_le_bytes());
    let mut excess = movement;
    excess[7] = 2;
    for invalid in [wrong_template, excess] {
        assert!(app.dispatch(&mut session, 19, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2)?, expected);
    }
    let mut recent = crate::replay::RecentRequests::default();
    let moved = recent.dispatch(&app, &mut session, 19, 1, &movement, 0)?;
    assert_eq!(&moved[0].body[..11], &[1, 1, 1, 0, 1, 0, 0, 0, 1, 0, 0]);
    let mut bag = entered
        .into_iter()
        .find(|p| p.id == 13 && p.body[0] == 1)
        .unwrap();
    bag.body[5] = 1;
    assert_eq!(moved[1], bag);
    let snapshot = n(251, [1, 0, 1, 1, 0, 1]);
    assert_eq!(moved[2..], [n(252, [1, 0, 0]), snapshot.clone()]);
    let coat = expected
        .items
        .iter_mut()
        .find(|i| i.template == 81)
        .unwrap();
    assert_eq!(coat.trade_lock_until, Some(0));
    coat.position = game::inventory::Position::avatar(1)?;
    expected.revision += 1;
    assert_eq!(app.db.assets(2)?, expected);
    let retry = recent.dispatch(&app, &mut session, 19, 1, &movement, 1)?;
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(retry[1..], moved[1..]);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(&bag) && entered.contains(&snapshot));
    assert_eq!(app.db.assets(2)?, expected);
    Ok(())
}

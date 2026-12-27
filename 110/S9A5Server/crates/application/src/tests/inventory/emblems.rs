use super::*;
#[test]
fn avatar_emblems_update_inventory_wearing_and_appearance() {
    use game::inventory::Position;
    use wire::{
        sockets::{AVATAR_INLAY, AVATAR_OPEN},
        u16at, u32at,
    };
    let database =
        std::env::temp_dir().join(format!("s9a5-avatar-sockets-{}.sqlite", std::process::id()));
    let path = database.with_extension("json");
    std::fs::write(&path, br#"[
        {"template":506,"name":"Workshop coat","max_stack":1,"equipment_slot":3,"socket_colors":[16,4,4],
         "avatar_drill_required":true,"client_equipment":{"template":811506,"avatar_ability":9}},
        {"template":507,"name":"Avatar drill","max_stack":10,"client_material":811507,"bag_page":"consumables",
         "socket_material":{"mask":0,"avatar_drill":true}},
        {"template":508,"name":"Green emblem","max_stack":10,"client_material":811508,"bag_page":"emblems",
         "socket_material":{"mask":4}}
    ]"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(path.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (template, quantity) in [(506, 1), (507, 1), (508, 2)] {
        let revision = app.db.assets(1).unwrap().revision;
        request(
            &app,
            1,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let open: Vec<u8> = [
        0u16.to_le_bytes().as_slice(),
        &811506u32.to_le_bytes(),
        &65u16.to_le_bytes(),
    ]
    .concat();
    let mut inlay = vec![1, 0, 0];
    inlay.extend(811506u32.to_le_bytes());
    inlay.push(1);
    inlay.extend(289u16.to_le_bytes());
    inlay.extend(811508u32.to_le_bytes());
    inlay.extend([1, 1]);
    assert!(app.dispatch(&mut session, AVATAR_INLAY, &inlay, 0).is_err());
    let mut recent = crate::replay::RecentRequests::default();
    let opened = recent
        .dispatch(&app, &mut session, AVATAR_OPEN, 7, &open, 0)
        .unwrap();
    assert_eq!(
        (opened[0].id, opened[1].id, opened[2].id),
        (13, AVATAR_OPEN, 14)
    );
    assert_eq!(u16at(&opened[0].body, 5 + 203 + 4).unwrap(), 16);
    let applied = recent
        .dispatch(&app, &mut session, AVATAR_INLAY, 8, &inlay, 0)
        .unwrap();
    assert_eq!(u32at(&applied[1].body, 3 + 203 + 12).unwrap(), 811508);
    let mut move_avatar = charm_move(0, 811506, 3, 3, 0);
    move_avatar[0] = 1;
    move_avatar[7] = 1;
    app.dispatch(&mut session, 19, &move_avatar, 0).unwrap();
    inlay[0] = 3;
    inlay[1] = 3;
    inlay[14..].copy_from_slice(&[2, 0]);
    let applied = app.dispatch(&mut session, AVATAR_INLAY, &inlay, 0).unwrap();
    let state = applied
        .iter()
        .find(|p| p.id == 2 && p.body.first() == Some(&1))
        .unwrap();
    assert_eq!(
        (state.body[347], u32at(&state.body, 348).unwrap()),
        (3, 811506)
    );
    assert_eq!(
        (
            u32at(&state.body, 399).unwrap(),
            u32at(&state.body, 405).unwrap()
        ),
        (811508, 811508)
    );
    let equipped = app.db.assets(1).unwrap();
    assert!(
        equipped
            .items
            .iter()
            .any(|item| item.position == Position::worn(19).unwrap())
    );
    assert!(!equipped.items.iter().any(|item| item.template == 508));
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(1).unwrap(), equipped);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(path).unwrap();
}

#[test]
fn equipment_emblems_sort_only_the_emblem_page() {
    use game::inventory::Position;

    let database =
        std::env::temp_dir().join(format!("s9a5-emblem-sort-{}.sqlite", std::process::id()));
    let path = database.with_extension("json");
    std::fs::write(&path, br#"[
        {"template":501,"name":"Socket tool","max_stack":10,"client_material":811501,"bag_page":"consumables",
         "socket_material":{"mask":0}},
        {"template":502,"name":"Green emblem","max_stack":10,"client_material":811502,"bag_page":"emblems",
         "socket_material":{"mask":4}},
        {"template":503,"name":"Red emblem","max_stack":10,"client_material":811503,"bag_page":"emblems",
         "socket_material":{"mask":1}}
    ]"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(path.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    app.db
        .edit_assets(1, 0, |assets, _| {
            assets.grant(app.resources.items.get(501)?, 2, Value::Null)?;
            assets.grant(app.resources.items.get(502)?, 15, Value::Null)?;
            assets.grant(app.resources.items.get(503)?, 4, Value::Null)?;
            let locked = Position::bag(291)?;
            assets.transfer(&app.resources.items, Position::bag(288)?, locked, 3)?;
            assets.set_sort_lock(locked, true)
        })
        .unwrap();
    let before = app.db.assets(1).unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut table = [0, 9].to_vec();
    table.extend(361u16.to_le_bytes());
    table.extend((0u16..361).flat_map(u16::to_le_bytes));
    let exchange = |body: &mut [u8], first: usize, last: usize| {
        body[4 + 2 * first..6 + 2 * first].copy_from_slice(&(last as u16).to_le_bytes());
        body[4 + 2 * last..6 + 2 * last].copy_from_slice(&(first as u16).to_le_bytes());
    };
    let mut cross = table.clone();
    exchange(&mut cross, 288, 289);
    assert!(app.dispatch(&mut session, 20, &cross, 0).is_err());
    let mut locked = table.clone();
    exchange(&mut locked, 292, 360);
    assert!(app.dispatch(&mut session, 20, &locked, 0).is_err());
    assert_eq!(app.db.assets(1).unwrap(), before);
    exchange(&mut table, 289, 360);
    exchange(&mut table, 290, 291);
    let mut recent = crate::replay::RecentRequests::default();
    let result = recent
        .dispatch(&app, &mut session, 20, 9, &table, 0)
        .unwrap();
    assert_eq!(result[0], wire::sorting::acknowledgment(0, true));
    assert_eq!(result[1].id, 13);
    let mut expected = before;
    expected.revision += 1;
    for item in &mut expected.items {
        if item.position == Position::bag(288).unwrap() {
            assert_eq!(item.quantity, 7);
            item.position = Position::bag(359).unwrap();
            item.quantity = 2;
        } else if item.position == Position::bag(289).unwrap() {
            assert_eq!(item.quantity, 5);
            item.position = Position::bag(290).unwrap();
            item.quantity = 10;
        } else if item.position == Position::bag(290).unwrap() {
            item.position = Position::bag(289).unwrap();
        }
    }
    expected.items.sort_by_key(|item| item.position);
    assert_eq!(app.db.assets(1).unwrap(), expected);
    let replay = recent
        .dispatch(&app, &mut session, 20, 9, &table, 0)
        .unwrap();
    assert_eq!(replay[0], wire::sorting::acknowledgment(0, false));
    assert_eq!(replay[1..], result[1..]);
    assert_eq!(app.db.assets(1).unwrap(), expected);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(1).unwrap(), expected);
    let (_, entered) = crate::tests::login(&app, 11, 0);
    assert!(entered.contains(&result[1]));
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(path).unwrap();
}

#[test]
fn equipment_emblems_preserve_instances_and_refresh_worn_rows() {
    use game::inventory::Position;
    use wire::{sockets, u32at};

    let database = std::env::temp_dir().join(format!(
        "s9a5-equipment-emblems-{}.sqlite",
        std::process::id()
    ));
    let path = database.with_extension("json");
    std::fs::write(&path, br#"[
        {"template":500,"name":"Workshop coat","max_stack":1,"equipment_slot":2,"socket_colors":[4,4],
         "client_equipment":{"template":811500,"durability":48}},
        {"template":501,"name":"Socket tool","max_stack":10,"client_material":811501,"bag_page":"consumables",
         "socket_material":{"mask":0}},
        {"template":502,"name":"Green emblem","max_stack":10,"client_material":811502,"bag_page":"emblems",
         "socket_material":{"mask":4},"fame":46}
    ]"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(path.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (template, quantity) in [(500, 1), (501, 2)] {
        let revision = app.db.assets(1).unwrap().revision;
        request(
            &app,
            1,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "UPDATE character_items SET sort_locked=1,durability=27 WHERE template=500;
         UPDATE character_items SET trade_lock_until=1 WHERE template=501;",
    )
    .unwrap();
    let mut app = App::fixture_from_config(&config).unwrap();
    let saved = app.db.assets(1).unwrap();
    let original = saved
        .items
        .iter()
        .find(|item| item.template == 500)
        .unwrap();
    assert_eq!(
        (original.sort_locked, original.durability),
        (true, Some(27))
    );
    assert_eq!(
        saved
            .items
            .iter()
            .find(|item| item.template == 501)
            .unwrap()
            .trade_lock_until,
        Some(1)
    );
    request(
        &app,
        1,
        saved.revision,
        json!({"action":"grant","template":502,"quantity":2}),
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut open = 9u16.to_le_bytes().to_vec();
    open.extend(811500u32.to_le_bytes());
    open.extend(65u16.to_le_bytes());
    app.dispatch(&mut session, sockets::OPEN, &open, 2).unwrap();
    let mut wear = charm_move(9, 811500, 3, 14, 0);
    wear[7] = 1;
    app.dispatch(&mut session, 19, &wear, 2).unwrap();

    let mut inlay = 14u16.to_le_bytes().to_vec();
    inlay.extend(811500u32.to_le_bytes());
    inlay.push(1);
    inlay.extend(289u16.to_le_bytes());
    inlay.extend(811502u32.to_le_bytes());
    inlay.extend([0, 0]);
    // 第一枚未跨门槛，缺失的任务定义不应影响镶嵌。
    app.resources
        .quests
        .fame_requirements
        .insert((1, 92, false));
    app.resources.quests.client_quests.push(u32::MAX);
    let applied = app
        .dispatch(&mut session, sockets::INLAY, &inlay, 2)
        .unwrap();
    assert!(applied.contains(&wire::character::fame(1, 46)));
    assert!(!applied.iter().any(|p| p.kind == 0 && p.id == 21));
    let worn = applied
        .iter()
        .find(|packet| packet.id == 14 && packet.body.first() == Some(&3))
        .unwrap();
    assert_eq!(worn.body[3 + 0x3c], 2);
    assert_eq!(u32at(&worn.body, 3 + 0x3d).unwrap(), 811502);
    let state = applied
        .iter()
        .find(|packet| packet.id == 2 && packet.body.first() == Some(&1))
        .unwrap();
    let start = 347 + usize::from(state.body[346] - 1) * 131;
    let row = &state.body[start..];
    assert_eq!((row[0], u32at(row, 1).unwrap()), (14, 811500));
    assert_eq!(
        (row[45], u32at(row, 46).unwrap(), u32at(row, 50).unwrap()),
        (2, 811502, u32::MAX)
    );

    // 第二枚恰好达到门槛。回包预检失败后，同序重试只应消耗一次。
    inlay[13] = 1;
    let before = app.db.assets(1).unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    assert!(
        recent
            .dispatch(&app, &mut session, sockets::INLAY, 3, &inlay, 3)
            .is_err()
    );
    assert_eq!(app.db.assets(1).unwrap(), before);
    assert_eq!(app.resources.quests.client_quests.pop(), Some(u32::MAX));
    let applied = recent
        .dispatch(&app, &mut session, sockets::INLAY, 3, &inlay, 4)
        .unwrap();
    assert!(applied.contains(&wire::character::fame(1, 92)));
    let committed = app.db.assets(1).unwrap();
    assert_eq!(committed.revision, before.revision + 1);
    recent
        .dispatch(&app, &mut session, sockets::INLAY, 3, &inlay, 5)
        .unwrap();
    assert_eq!(app.db.assets(1).unwrap(), committed);
    drop(app);
    drop(sql);
    let app = App::fixture_from_config(&config).unwrap();
    let assets = app.db.assets(1).unwrap();
    assert_eq!(assets, committed);
    let reloaded = assets
        .items
        .iter()
        .find(|item| item.position == Position::worn(2).unwrap())
        .unwrap();
    assert_eq!(reloaded.identity(), original.identity());
    assert_eq!(
        (reloaded.sockets(), reloaded.durability),
        (vec![811502, 811502], Some(27))
    );
    assert!(!assets.items.iter().any(|item| item.template == 502));
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(path).unwrap();
}

use super::*;
#[test]
fn talismans_use_three_worn_slots_with_atomic_exchange_and_reopen() {
    let base = std::env::temp_dir().join(format!("s9a5-talismans-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
        {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400000}},
        {"template":562,"name":"Talisman B","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400002}},
        {"template":563,"name":"Talisman C","max_stack":1,"equipment_slot":34,"minimum_level":95,
         "client_equipment":{"template":100400003}}
    ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, id) in (561..=563).enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":id,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, initial) = crate::tests::login(&app, 11, 1);
    let inv = initial
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 46)
        .unwrap();
    assert_eq!(inv.body.len(), 3 + 3 * 203);
    assert_eq!(&inv.body[..3], &[46, 3, 0]);
    assert_eq!(wire::u32at(&inv.body, 9).unwrap(), 0);
    assert_eq!(&inv.body[3 + 0x72..3 + 0x75], &[1, 2, 3]);
    let mut move_item = [0; 28];
    move_item[0] = 46;
    move_item[7] = 1;
    move_item[11] = 3;
    move_item[22..26].fill(255);
    for (i, template) in [100400000u32, 100400002, 100400003].into_iter().enumerate() {
        move_item[1] = i as u8;
        move_item[3..7].copy_from_slice(&template.to_le_bytes());
        move_item[12] = 34 + i as u8;
        let packets = app.dispatch(&mut session, 19, &move_item, 0).unwrap();
        assert_eq!(packets[0].body[0], 1);
        assert_eq!(&packets[1].body[..3], &[46, 1, 0]);
        assert_eq!(wire::u32at(&packets[1].body, 5).unwrap(), u32::MAX);
        assert_eq!(wire::u32at(&packets[2].body, 5).unwrap(), template);
        let actor = &packets
            .iter()
            .find(|p| p.id == 2 && p.body[0] == 1)
            .unwrap()
            .body;
        let start = 347 + (i + 1) * 131;
        assert_eq!(actor[start], move_item[12]);
        assert_eq!(wire::u32at(actor, start + 5).unwrap(), 0);
        assert_eq!(&actor[start + 72..start + 77], &[1, 2, 3, 0, 0]);
    }
    let saved = app.db.assets(2).unwrap();
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.iter().any(|p| p.id == 13 && p.body == [46, 0, 0]));
    assert_eq!(
        entered
            .iter()
            .find(|p| p.id == 2 && p.body[0] == 1)
            .unwrap()
            .body[346],
        4
    );

    // Native unequip may put the empty receiving slot first and retain quantity one.
    move_item[3..7].fill(0);
    move_item[14..18].copy_from_slice(&100400003u32.to_le_bytes());
    let before = app.db.assets(2).unwrap();
    let control = rusqlite::Connection::open(&database).unwrap();
    control.execute_batch("CREATE TRIGGER block_talisman BEFORE UPDATE ON character_assets BEGIN SELECT RAISE(FAIL, 'blocked'); END;").unwrap();
    assert!(app.dispatch(&mut session, 19, &move_item, 0).is_err());
    assert_eq!(app.db.assets(2).unwrap(), before);
    control
        .execute_batch("DROP TRIGGER block_talisman;")
        .unwrap();
    let packets = app.dispatch(&mut session, 19, &move_item, 0).unwrap();
    assert_eq!(&packets[0].body[..4], &[1, 46, 2, 0]);
    assert_eq!(wire::u32at(&packets[2].body, 5).unwrap(), u32::MAX);
    let after = app.db.assets(2).unwrap();
    let retry = app
        .restore_inventory_retry(&session, 19, &move_item, 0, &[])
        .unwrap();
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(&retry[1..], &packets[1..]);
    assert_eq!(app.db.assets(2).unwrap(), after);
    assert_eq!(
        after
            .items
            .iter()
            .find(|item| item.template == 563)
            .unwrap()
            .position,
        game::inventory::Position::talisman(2).unwrap()
    );
    drop(control);
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn rune_mount_replay_cold_read_and_return_on_talisman_exchange() {
    let base = std::env::temp_dir().join(format!("s9a5-runes-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    let dungeon = base.with_extension("dungeon.json");
    std::fs::write(&items, br#"[
        {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,"client_equipment":{"template":100400000}},
        {"template":562,"name":"Replacement","max_stack":1,"equipment_slot":34,"client_equipment":{"template":100400002}},
        {"template":571,"name":"Rune","max_stack":1,"rune_color":3,"client_material":10355244},
        {"template":572,"name":"Other Rune","max_stack":1,"rune_color":1,"client_material":10355242}
    ]"#).unwrap();
    std::fs::write(&dungeon, br#"{"id":990,"town":39,"area":0,"rooms":[{"cell":[0,0],"map":991,
        "monsters":[{"ordinal":1,"template":993,"level":12,"boss":true}]}]}"#).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        solo_dungeon: Some(crate::SoloConfig::File(dungeon.clone())),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let grant = |app: &App, template, quantity| {
        let revision = app.db.assets(2).unwrap().revision;
        request(
            app,
            2,
            revision,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    };
    for template in [561, 562, 571] {
        grant(&app, template, 1);
    }
    let rune_id = app
        .db
        .assets(2)
        .unwrap()
        .items
        .iter()
        .find(|item| item.template == 571)
        .unwrap()
        .id;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut talisman = [0; 28];
    talisman[0] = 46;
    talisman[3..7].copy_from_slice(&100400000u32.to_le_bytes());
    talisman[7] = 1;
    talisman[11] = 3;
    talisman[12] = 36;
    talisman[22..26].fill(255);
    app.dispatch(&mut session, 19, &talisman, 0).unwrap();
    let mut mount = [0; 8];
    mount[..2].copy_from_slice(&327u16.to_le_bytes());
    mount[2..4].copy_from_slice(&80u16.to_le_bytes());
    mount[4..].copy_from_slice(&10355244u32.to_le_bytes());
    assert!(
        app.dispatch(&mut session, wire::runes::MOUNT, &mount, 0)
            .is_err()
    );
    mount[..2].copy_from_slice(&328u16.to_le_bytes());
    let mut recent = crate::replay::RecentRequests::default();
    let packets = recent
        .dispatch(&app, &mut session, wire::runes::MOUNT, 25, &mount, 0)
        .unwrap();
    let list = &packets[0].body;
    assert_eq!(&list[..3], &[46, 2, 0]);
    assert_eq!(wire::u16at(list, 206).unwrap(), 328);
    let actor = &packets[2].body;
    let rune_vector = 347 + 2 * 131 + 4;
    assert_eq!(actor[rune_vector], 9);
    assert!(
        actor[rune_vector + 1..rune_vector + 33]
            .iter()
            .all(|&value| value == 0)
    );
    assert_eq!(wire::u32at(actor, rune_vector + 33).unwrap(), 10355244);
    assert_eq!(packets[3].id, 2265);
    assert_eq!(packets[4].id, wire::runes::MOUNT);
    assert_eq!(&packets[4].body[..3], &[1, 72, 1]);
    let mounted = app.db.assets(2).unwrap();
    assert_eq!(
        mounted
            .items
            .iter()
            .find(|item| item.id == rune_id)
            .unwrap()
            .position,
        game::inventory::Position::mounted_rune(8).unwrap()
    );
    let retry = recent
        .dispatch(&app, &mut session, wire::runes::MOUNT, 25, &mount, 0)
        .unwrap();
    assert_eq!(retry[0].body, [0, 0, 0]);
    assert_eq!(&retry[1..], &packets[..4]);
    assert_eq!(app.db.assets(2).unwrap(), mounted);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(app.db.assets(2).unwrap(), mounted);
    assert!(entered.contains(&packets[0]) && entered.contains(&packets[2]));
    let remove = app
        .dispatch(&mut session, wire::runes::REMOVE, &mount[..2], 0)
        .unwrap();
    assert_eq!(remove.last().unwrap().body, [1, 72, 1]);
    app.dispatch(&mut session, wire::runes::MOUNT, &mount, 0)
        .unwrap();

    app.dispatch(&mut session, 15, &[0; 4], 1).unwrap();
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&990u32.to_le_bytes());
    app.dispatch(&mut session, 16, &entry, 2).unwrap();
    app.dispatch(&mut session, 37, &[], 3).unwrap();
    let run = session.solo.clone();
    grant(&app, 572, 240);
    let full = app.db.assets(2).unwrap();
    talisman[1] = 1;
    talisman[3..7].copy_from_slice(&100400002u32.to_le_bytes());
    talisman[14..18].copy_from_slice(&100400000u32.to_le_bytes());
    let mut exchange = crate::replay::RecentRequests::default();
    assert!(exchange.dispatch(&app, &mut session, 19, 1, &talisman, 4).is_err());
    assert_eq!(app.db.assets(2).unwrap(), full);
    assert_eq!(session.solo, run);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), run);
    app.db
        .edit_assets(2, full.revision, |assets, _| {
            let index = assets
                .items
                .iter()
                .position(|item| item.template == 572)
                .unwrap();
            assets.take(index, 1)
        })
        .unwrap();
    let swapped = exchange.dispatch(&app, &mut session, 19, 1, &talisman, 5).unwrap();
    assert_eq!(swapped[0].body[0], 1);
    let final_assets = app.db.assets(2).unwrap();
    assert_eq!(
        final_assets
            .items
            .iter()
            .find(|item| item.id == rune_id)
            .unwrap()
            .position,
        game::inventory::Position::rune(0).unwrap()
    );
    assert!(final_assets.items.iter().any(|item| item.template == 562
        && item.position == game::inventory::Position::worn(34).unwrap()));
    assert!(swapped.iter().any(|p| p.kind == 0 && p.id == 13 && p.body.first() == Some(&46)));
    let retry = exchange.dispatch(&app, &mut session, 19, 1, &talisman, 6).unwrap();
    assert_eq!(retry[0], wire::rejected(19, &talisman)[0]);
    assert_eq!(retry[1..], swapped[1..]);
    assert_eq!(app.db.assets(2).unwrap(), final_assets);
    assert_eq!(session.solo, run);
    assert_eq!(app.db.solo_run(2, 990).unwrap(), run);
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(dungeon).unwrap();
}

fn stacked_rune_app(count: u32, singles: u32) -> anyhow::Result<(App, crate::session::Session)> {
    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(br#"[
          {"template":561,"name":"Talisman","max_stack":1,"equipment_slot":34,"client_equipment":{"template":100400000}},
          {"template":571,"name":"Stack","max_stack":10,"rune_color":1,"client_material":10355242},
          {"template":572,"name":"Single","max_stack":1,"rune_color":3,"client_material":10355244}
        ]"#)?;
    app.db.edit_assets(2, 0, |assets, _| {
        for (template, count) in [(561, 1), (571, count), (572, singles)] {
            assets.grant(app.resources.items.get(template)?, count, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut wear = charm_move(0, 100400000, 3, 36, 0);
    wear[0] = 46;
    wear[7] = 1;
    app.dispatch(&mut session, 19, &wear, 0)?;
    Ok((app, session))
}

fn quantity(packet: &wire::Packet, slot: u16) -> u32 {
    let row = packet.body[3..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == slot)
        .unwrap();
    assert_eq!(wire::u32at(row, 2).unwrap(), 10355242);
    wire::u32at(row, 6).unwrap()
}

#[test]
fn empty_first_rune_split_preserves_both_stacks_across_mount_and_replay() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::{runes, u16at, u32at};

    let (app, mut session) = stacked_rune_app(6, 1)?;
    let before = app.db.assets(2)?;
    let split = |slot: u16, hint, template, count| {
        let mut body = charm_move(0, hint, 46, 80, template);
        body[0] = 46;
        body[1..3].copy_from_slice(&slot.to_le_bytes());
        body[7] = count;
        body
    };
    for invalid in [
        split(79, 0, 10355242, 2),
        split(81, 0, 10355242, 2),
        split(320, 0, 10355242, 2),
        split(319, 1, 10355242, 2),
        split(319, 0, 10355244, 2),
        split(319, 0, 10355242, 7),
    ] {
        assert!(app.dispatch(&mut session, 19, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2)?, before);
    }
    let mut recent = crate::replay::RecentRequests::default();
    let stacks = |packet: &wire::Packet| [80, 319].map(|slot| quantity(packet, slot));
    let move_two = split(319, u32::MAX, 10355242, 2);
    let moved = recent.dispatch(&app, &mut session, 19, 1, &move_two, 0)?;
    let ack = &moved[0].body;
    assert_eq!((moved[0].id, ack[0], u32at(ack, 4)?), (19, 1, 2));
    assert_eq!((u16at(ack, 2)?, u16at(ack, 9)?), (319, 80));
    assert_eq!((moved[1].id, moved[1].body[0]), (14, 46));
    assert_eq!(stacks(&moved[1]), [4, 2]);
    let mut expected = before;
    let source = expected
        .items
        .iter_mut()
        .find(|i| i.template == 571)
        .unwrap();
    source.quantity = 4;
    let mut part = source.clone();
    part.position = Position::rune(239)?;
    part.quantity = 2;
    part.id = expected.next_item_id;
    expected.items.push(part);
    expected.items.sort_by_key(|item| item.position);
    expected.next_item_id += 1;
    expected.revision += 1;
    assert_eq!(app.db.assets(2)?, expected);

    let mut mount = [0; 8];
    mount[..2].copy_from_slice(&326u16.to_le_bytes());
    mount[2..4].copy_from_slice(&80u16.to_le_bytes());
    mount[4..].copy_from_slice(&10355242u32.to_le_bytes());
    let mounted = recent.dispatch(&app, &mut session, runes::MOUNT, 2, &mount, 0)?;
    assert_eq!(stacks(&mounted[0]), [3, 2]);
    assert_eq!(quantity(&mounted[0], 326), 1);
    let replay = recent.dispatch(&app, &mut session, 19, 1, &move_two, 1)?;
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(stacks(&replay[1]), [3, 2]);
    let remove = &mount[..2];
    let returned = recent.dispatch(&app, &mut session, runes::REMOVE, 3, remove, 1)?;
    assert_eq!(stacks(&returned[0]), [4, 2]);
    for (op, seq, body) in [(runes::MOUNT, 2, &mount[..]), (runes::REMOVE, 3, remove)] {
        let retry = recent.dispatch(&app, &mut session, op, seq, body, 2)?;
        assert_eq!(retry[0].body[0], 0);
        assert_eq!(retry[1..], returned[..returned.len() - 1]);
    }
    expected.revision += 2;
    expected.next_item_id += 1;
    assert_eq!(app.db.assets(2)?, expected);
    Ok(())
}

#[test]
fn stacked_runes_split_return_and_replay_without_losing_the_source() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::{runes, u32at};

    let (app, mut session) = stacked_rune_app(12, 238)?;
    let mut merge = charm_move(80, 10355242, 46, 81, 10355242);
    merge[0] = 46;
    merge[7] = 9;
    let moved = app.dispatch(&mut session, 19, &merge, 0)?;
    assert_eq!(u32at(&moved[0].body, 4)?, 8);
    assert_eq!((moved[1].id, moved[1].body[0]), (14, 46));
    assert_eq!((quantity(&moved[1], 80), quantity(&moved[1], 81)), (2, 10));

    let mut expected = app.db.assets(2)?;
    let mut mount = [0; 8];
    mount[..2].copy_from_slice(&326u16.to_le_bytes());
    mount[2..4].copy_from_slice(&80u16.to_le_bytes());
    mount[4..].copy_from_slice(&10355242u32.to_le_bytes());
    let mut recent = crate::replay::RecentRequests::default();
    let first = recent.dispatch(&app, &mut session, runes::MOUNT, 1, &mount, 0)?;
    assert_eq!((first[0].id, first[0].body[0]), (13, 46));
    assert_eq!((quantity(&first[0], 80), quantity(&first[0], 326)), (1, 1));
    let mounted = app.db.assets(2)?;
    let socket = Position::mounted_rune(6)?;
    let split = mounted.items.iter().find(|i| i.position == socket).unwrap();
    assert_eq!(split.identity(), (2, expected.next_item_id));
    let remove = &mount[..2];
    let returned = recent.dispatch(&app, &mut session, runes::REMOVE, 2, remove, 0)?;
    assert_eq!(quantity(&returned[0], 80), 2);
    expected.revision += 2;
    expected.next_item_id += 1;
    assert_eq!(app.db.assets(2)?, expected);
    let retry = recent.dispatch(&app, &mut session, runes::MOUNT, 1, &mount, 1)?;
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(retry[1..], returned[..returned.len() - 1]);
    assert_eq!(app.db.assets(2)?, expected);

    // 首孔可归堆，末孔退回时没有空格，整次卸下必须回滚。
    app.dispatch(&mut session, runes::MOUNT, &mount, 0)?;
    mount[..2].copy_from_slice(&328u16.to_le_bytes());
    mount[2..4].copy_from_slice(&82u16.to_le_bytes());
    mount[4..].copy_from_slice(&10355244u32.to_le_bytes());
    app.dispatch(&mut session, runes::MOUNT, &mount, 0)?;
    request(
        &app,
        2,
        app.db.asset_revision(2)?,
        json!({"action":"grant","template":572,"quantity":1}),
    )?;
    let full = app.db.assets(2)?;
    let mut unequip = charm_move(0, 0, 3, 36, 100400000);
    unequip[0] = 46;
    unequip[7] = 1;
    assert!(app.dispatch(&mut session, 19, &unequip, 0).is_err());
    assert_eq!(app.db.assets(2)?, full);
    Ok(())
}

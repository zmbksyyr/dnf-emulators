use super::*;

#[test]
fn weapon_bead_rejects_an_unqualified_offhand_and_accepts_main_hand() -> anyhow::Result<()> {
    use crate::replay::RecentRequests;
    use game::inventory::Position;
    use wire::enchant::APPLY_BEAD;

    let mut app = App::fixture(Path::new(":memory:"), None)?;
    let items = &mut app.resources.items;
    items.append_debug_items(
        br#"[
        {"template":701,"name":"Blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":811701,"durability":48}},
        {"template":702,"name":"Weapon bead","max_stack":5,"client_material":811702,
         "bag_page":"consumables","enchant_bead":{"card":3600,"slots":[0]}}
    ]"#,
    )?;
    let before = app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(items.get(701)?, 1, Value::Null)?;
        assets.grant(items.get(702)?, 2, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut movement = charm_move(9, 811701, 3, 24, 0);
    movement[7] = 1;
    assert!(app.dispatch(&mut session, 19, &movement, 1).is_err());
    assert_eq!(app.db.assets(1)?, before);
    movement[12] = 12;
    app.dispatch(&mut session, 19, &movement, 1)?;

    // 旧存档即使已把武器放在副手，也不能替代角色的副手资格。
    let place = |revision, slot| {
        app.db.edit_assets(1, revision, |assets, _| {
            let weapon = assets.items.iter_mut().find(|i| i.template == 701).unwrap();
            weapon.position = Position::worn(slot)?;
            Ok(())
        })
    };
    let stale = place(before.revision + 1, 12)?;
    let mut recent = RecentRequests::default();
    let mut body = [0, 65, 0, 3, 24, 0, 0, 0, 0, 0];
    let error = recent
        .dispatch(&app, &mut session, APPLY_BEAD, 10, &body, 2)
        .unwrap_err();
    assert!(format!("{error:#}").contains("目标不满足普通宝珠附魔条件"));
    assert_eq!(app.db.assets(1)?, stale);

    let mut expected = place(stale.revision, 0)?;
    body[4] = 12;
    let applied = recent.dispatch(&app, &mut session, APPLY_BEAD, 10, &body, 2)?;
    assert_eq!(&applied[0].body[..5], &[3, 1, 0, 12, 0]);
    assert_eq!(wire::u32at(&applied[0].body, 17)?, 3600);
    assert_eq!(applied[2], wire::a(APPLY_BEAD, [1, 3, 12, 0]));
    expected.revision += 1;
    for item in &mut expected.items {
        match item.template {
            701 => item.metadata["enchant_card"] = 3600.into(),
            702 => item.quantity -= 1,
            _ => (),
        }
    }
    assert_eq!(app.db.assets(1)?, expected);
    let retry = recent.dispatch(&app, &mut session, APPLY_BEAD, 10, &body, 3)?;
    assert_eq!(retry[1..3], applied[..2]);
    assert_eq!(app.db.assets(1)?, expected);
    Ok(())
}

#[test]
fn single_guardian_gem_stays_with_the_medal_across_exchange_and_replay() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::inventory::MOUNT_GUARDIAN_GEM;

    const MEDAL: u32 = 100380000;
    const GEM: u32 = 90000;
    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[
          {"template":680,"name":"Medal","max_stack":1,"equipment_slot":32,
           "client_equipment":{"template":100380000}},
          {"template":681,"name":"Gem","max_stack":1,"client_material":90000,"guardian_gem":true,
           "wear_job":0,"wear_grow":0},
          {"template":682,"name":"Job","max_stack":1,"client_material":90010,"guardian_gem":true,"wear_job":16},
          {"template":683,"name":"Branch","max_stack":1,"client_material":90020,"guardian_gem":true,"wear_grow":1},
          {"template":684,"name":"Level","max_stack":1,"client_material":90030,"guardian_gem":true,"minimum_level":110}
        ]"#,
    )?;
    app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(
            app.resources.items.get(680)?,
            1,
            json!({"bound":true,"force_trade_attach":true}),
        )?;
        assets.grant(app.resources.items.get(680)?, 1, Value::Null)?;
        assets.grant(app.resources.items.get(681)?, 2, Value::Null)?;
        for template in 682..=684 {
            assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let movement = |from, source, list, slot, target| {
        let mut body = charm_move(from, source, list, slot, target);
        body[0] = 38;
        body[7] = 1;
        body
    };
    let wear = movement(0, MEDAL, 3, 32, 0);
    recent.dispatch(&app, &mut session, 19, 1, &wear, 0)?;
    let mount = |slot: u16, gem: u32, socket| {
        let mut body = MEDAL.to_le_bytes().to_vec();
        body.extend(slot.to_le_bytes());
        body.extend(gem.to_le_bytes());
        body.push(socket);
        body
    };
    let mut expected = app.db.assets(1)?;
    for invalid in [
        mount(55, GEM, 3),
        mount(56, GEM + 1, 3),
        mount(56, GEM, 4),
        mount(58, 90010, 3),
        mount(59, 90020, 3),
        mount(60, 90030, 3),
    ] {
        assert!(
            app.dispatch(&mut session, MOUNT_GUARDIAN_GEM, &invalid, 0)
                .is_err()
        );
        assert_eq!(app.db.assets(1)?, expected);
    }
    let body = mount(56, GEM, 3);
    let mounted = recent.dispatch(&app, &mut session, MOUNT_GUARDIAN_GEM, 2, &body, 0)?;
    assert_eq!(mounted[2], wire::a(MOUNT_GUARDIAN_GEM, [1]));
    assert_eq!(wire::u16at(&mounted[0].body, 206)?, 57);
    let key = 3 + 0x65 + 3 * 2;
    assert_eq!(wire::u16at(&mounted[1].body, key)?, 1);
    assert_eq!(mounted[1].body[3 + 0x59], 1);
    assert_eq!(mounted[1].body[3 + 0x5e], 1);
    let source = Position::medal(56)?;
    let worn = Position::worn(resources::items::MEDAL_WORN_SLOT.into())?;
    expected.items.retain(|item| item.position != source);
    let original = expected
        .items
        .iter_mut()
        .find(|item| item.position == worn)
        .unwrap();
    assert_eq!(
        original.metadata,
        json!({"bound":true,"force_trade_attach":true})
    );
    original.metadata["guardian_gems"] = json!([0, 0, 0, GEM]);
    let identity = original.identity();
    expected.revision += 1;
    assert_eq!(app.db.assets(1)?, expected);
    assert!(
        app.dispatch(&mut session, MOUNT_GUARDIAN_GEM, &mount(57, GEM, 0), 0)
            .is_err()
    );
    assert_eq!(app.db.assets(1)?, expected);

    // 同模板勋章和单件珠子都换成新实例后，旧请求只能刷新当前两侧。
    let swap = movement(1, MEDAL, 3, 32, MEDAL);
    let swapped = recent.dispatch(&app, &mut session, 19, 3, &swap, 0)?;
    assert_eq!(wire::u16at(&swapped[1].body, key)?, 1);
    assert_eq!(wire::u16at(&swapped[2].body, key)?, 0);
    for offset in [0x59, 0x5e] {
        assert_eq!(swapped[1].body[3 + offset], 1);
        assert_eq!(swapped[2].body[3 + offset], 0);
    }
    let refill = movement(57, GEM, 38, 56, 0);
    recent.dispatch(&app, &mut session, 19, 4, &refill, 0)?;
    let before_retry = app.db.assets(1)?;
    let replay = recent.dispatch(&app, &mut session, MOUNT_GUARDIAN_GEM, 2, &body, 1)?;
    assert_eq!(wire::u16at(&replay[0].body, 206)?, 56);
    assert_eq!(replay[1], swapped[2]);
    assert_eq!(replay[2], mounted[2]);
    assert_eq!(app.db.assets(1)?, before_retry);

    let remove = movement(0, 0, 3, 32, MEDAL);
    recent.dispatch(&app, &mut session, 19, 5, &remove, 1)?;
    let wear_again = movement(1, MEDAL, 3, 32, 0);
    let restored = recent.dispatch(&app, &mut session, 19, 6, &wear_again, 1)?;
    assert_eq!(restored[2], mounted[1]);
    let (_, entered) = crate::tests::login(&app, 11, 0);
    let actor = mounted
        .iter()
        .find(|p| p.id == 2 && p.body[0] == 1)
        .unwrap();
    assert!(entered.contains(actor));
    let saved = app.db.assets(1)?;
    assert!(
        saved
            .items
            .iter()
            .any(|item| item.position == worn && item.identity() == identity)
    );
    Ok(())
}

#[test]
fn charm_discard_replays_current_fame_and_preserves_replacement() -> anyhow::Result<()> {
    let path = std::env::temp_dir().join(format!("s9a5-discard-charm-{}.json", std::process::id()));
    std::fs::write(
        &path,
        br#"[
          {"template":101,"name":"Charm","max_stack":1,"charm":true,"fame":325,
           "client_equipment":{"template":51,"durability":100}},
          {"template":52,"name":"Protected charm","max_stack":1,"charm":true,"fame":472,
           "discard_blocked":true,"client_equipment":{"template":52,"durability":50}},
          {"template":53,"name":"Supply","max_stack":10,"client_material":53,"bag_page":"consumables","fame":37,
           "consumable":true,"use_recipe":{"reward":{"template":54,"quantity":1},
           "cooldown_group":9,"cooldown_seconds":10,"scene":"town"}},
          {"template":54,"name":"Ore","max_stack":10,"client_material":54,"bag_page":"materials"}
        ]"#,
    )?;
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(path.clone()),
        ..Default::default()
    })?;
    std::fs::remove_file(path)?;
    app.db.edit_assets(1, 0, |assets, _| {
        for template in [101, 52, 53, 101] {
            assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let equipped = app.dispatch(&mut session, 19, &charm_move(9, 51, 0, 8, 0), 0)?;
    assert!(equipped.contains(&wire::character::fame(1, 325)));
    let roster = app.dispatch(&mut session, 8, &[], 0)?;
    let supply = app.dispatch(&mut session, 19, &charm_move(65, 53, 0, 6, 0), 0)?;
    assert_eq!(supply.iter().map(|p| p.id).collect::<Vec<_>>(), [19, 14]);
    app.dispatch(&mut session, 7, &[], 0)?;
    assert_eq!(app.dispatch(&mut session, 8, &[], 0)?, roster);
    app.dispatch(&mut session, 4, &[0, 0], 0)?;
    let entered = app.dispatch(&mut session, 666, &[], 0)?;
    assert!(entered.contains(&wire::character::fame(1, 325)));

    let discard = |slot, template| [10, 0, 0, 0, 26, 8, 8, 1, 16, slot, 24, template, 32, 1, 0];
    let mut recent = crate::replay::RecentRequests::default();
    for (seq, ordinary) in [(1, discard(6, 53)), (2, discard(11, 51))] {
        let plain = recent.dispatch(&app, &mut session, 18, seq, &ordinary, 0)?;
        assert_eq!(plain.iter().map(|p| p.id).collect::<Vec<_>>(), [18, 13]);
        assert_eq!(plain[0].body[0], 1);
        let replay = recent.dispatch(&app, &mut session, 18, seq, &ordinary, 0)?;
        assert_eq!(replay[1..], plain[1..]);
    }
    assert_eq!(app.dispatch(&mut session, 8, &[], 0)?, roster);

    let mut expected = app.db.assets(1)?;
    let mut body = discard(8, 51);
    // 移除生效中的纹章会跌破名望门槛，任务列表无法生成时实物仍在。
    app.resources
        .quests
        .fame_requirements
        .insert((1, 325, false));
    app.resources.quests.client_quests.push(u32::MAX);
    let error = recent
        .dispatch(&app, &mut session, 18, 3, &body, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("未知进度"));
    assert_eq!(app.db.assets(1)?, expected);
    assert_eq!(app.resources.quests.client_quests.pop(), Some(u32::MAX));
    let first = recent.dispatch(&app, &mut session, 18, 3, &body, 0)?;
    assert_eq!(
        first.iter().map(|p| p.id).collect::<Vec<_>>(),
        [18, 13, 2, 2, 2265]
    );
    assert_eq!(first[0], wire::discard::DiscardRequest::parse(&body)?.ack());
    for (mode, offset) in [(0, 151), (1, 26)] {
        let actor = first[2..4].iter().find(|p| p.body[0] == mode).unwrap();
        assert_eq!(wire::u32at(&actor.body, offset)?, 0);
    }
    assert_eq!(first[4], wire::character::fame(1, 0));
    expected.revision += 1;
    expected.items.retain(|item| item.template != 101);
    assert_eq!(app.db.assets(1)?, expected);
    *body.last_mut().unwrap() = 1;
    let replay = recent.dispatch(&app, &mut session, 18, 3, &body, 1)?;
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1..], first[1..]);
    assert_eq!(app.db.assets(1)?, expected);

    let replacement = app.dispatch(&mut session, 19, &charm_move(10, 52, 0, 8, 0), 2)?;
    assert!(replacement.contains(&wire::character::fame(1, 472)));
    let saved = app.db.assets(1)?;
    assert!(app.dispatch(&mut session, 18, &discard(8, 52), 3).is_err());
    assert_eq!(app.db.assets(1)?, saved);
    let current = recent.dispatch(&app, &mut session, 18, 3, &body, 4)?;
    let base = app.main_bag_template_for(&app.db.get(1)?)?;
    assert_eq!(
        current[1],
        wire::inventory::main_inventory(base, &saved, &app.resources.items)?
    );
    assert_eq!(current[2..], replacement[2..]);
    assert_eq!(app.db.assets(1)?, saved);
    Ok(())
}

#[test]
fn equipped_fame_is_shared_by_roster_town_and_channel_handoff() {
    use crate::session::Session;
    use crate::{Config, tests::login};
    use wire::{character::CREATE, u16at, u32at};

    let database = std::env::temp_dir().join(format!("s9a5-fame-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(&items, br#"[
        {"template":200,"name":"Trail blade","max_stack":1,"minimum_level":1,
         "equipment_slot":0,"fame":325,"enhancement_fame_rarity":4,"client_equipment":{"template":811200,"durability":45}},
        {"template":201,"name":"Trail ticket","max_stack":1,"client_material":811201,
         "bag_page":"consumables","reinforcement_ticket":{"target_level":12}},
        {"template":202,"name":"Plate","max_stack":1,"minimum_level":100,"equipment_slot":2,
         "fame":400,"enhancement_fame_rarity":4,"socket_colors":[4,4],"client_equipment":{"template":811202,"durability":45}},
        {"template":203,"name":"Static book","max_stack":1,"client_material":811203,
         "bag_page":"consumables","dimensional_book":{"count":1,"fixed_attribute":3}},
        {"template":204,"name":"Amplification ticket","max_stack":1,"client_material":811204,
         "bag_page":"consumables","amplification_ticket":{"target_level":12}},
        {"template":811205,"name":"Green emblem","max_stack":10,"client_material":811205,
         "bag_page":"emblems","socket_material":{"mask":4},"fame":46}
    ]"#)
        .unwrap();
    let config = Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Config::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let mut session = Session::new(11, 33102);
    app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 0)
        .unwrap();
    let mut create = b"\0\x06\0\0\0Saddle".to_vec();
    create.extend([0, 0, 0, 0, 0, 255, 0, 0, 0]);
    let created = app.dispatch(&mut session, CREATE, &create, 0).unwrap();
    let slot = u16at(&created[0].body, 1).unwrap();
    let id = app.db.role_at_slot(slot).unwrap().id;
    request(
        &app,
        id,
        0,
        json!({"action":"grant","template":200,"quantity":1}),
    )
    .unwrap();
    request(
        &app,
        id,
        1,
        json!({"action":"grant","template":201,"quantity":1}),
    )
    .unwrap();
    let login_created = |app: &App, channel| {
        let mut session = Session::new(channel, if channel == 91 { 33104 } else { 33102 });
        app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 0)
            .unwrap();
        app.dispatch(&mut session, 4, &slot.to_le_bytes(), 0)
            .unwrap();
        let packets = app.dispatch(&mut session, 666, &[], 0).unwrap();
        (session, packets)
    };
    let (mut session, entered) = login_created(&app, 11);
    let check = |packets: &[wire::Packet], expected| {
        assert!(packets.contains(&wire::character::fame(id, expected)));
        for (mode, offset) in [(0, 151), (1, 26)] {
            let packet = packets
                .iter()
                .find(|p| p.kind == 0 && p.id == 2 && p.body[0] == mode)
                .unwrap();
            assert_eq!(u32at(&packet.body, offset).unwrap(), expected);
        }
    };
    check(&entered, 0);
    let mut wear = charm_move(9, 811200, 3, 12, 0);
    wear[7] = 1;
    check(&app.dispatch(&mut session, 19, &wear, 1).unwrap(), 325);
    let mut reinforce = [0; 21];
    reinforce[1] = 3;
    reinforce[2..4].copy_from_slice(&12u16.to_le_bytes());
    reinforce[4..8].copy_from_slice(&811200u32.to_le_bytes());
    reinforce[8..10].copy_from_slice(&65u16.to_le_bytes());
    reinforce[10..12].fill(255);
    reinforce[16..20].fill(255);
    check(&app.dispatch(&mut session, 80, &reinforce, 1).unwrap(), 326);
    let prepared = app.db.assets(id).unwrap();
    app.db
        .edit_assets(id, prepared.revision, |assets, _| {
            assets.grant(app.resources.items.get(202)?, 1, serde_json::Value::Null)?;
            assets.grant(app.resources.items.get(203)?, 1, serde_json::Value::Null)?;
            assets.grant(app.resources.items.get(204)?, 1, serde_json::Value::Null)?;
            Ok(())
        })
        .unwrap();
    let mut book = [0; 18];
    book[5..7].copy_from_slice(&9u16.to_le_bytes());
    book[7..11].copy_from_slice(&811202u32.to_le_bytes());
    book[11..13].copy_from_slice(&65u16.to_le_bytes());
    book[13..17].copy_from_slice(&811203u32.to_le_bytes());
    app.dispatch(&mut session, 205, &book, 1).unwrap();
    let mut amplify = reinforce;
    amplify[0] = 1;
    amplify[1] = 0;
    amplify[2..4].copy_from_slice(&9u16.to_le_bytes());
    amplify[4..8].copy_from_slice(&811202u32.to_le_bytes());
    amplify[8..10].copy_from_slice(&66u16.to_le_bytes());
    app.dispatch(&mut session, 80, &amplify, 1).unwrap();
    let prepared = app.db.assets(id).unwrap();
    app.db
        .edit_assets(id, prepared.revision, |assets, _| {
            let item = assets
                .items
                .iter_mut()
                .find(|item| item.template == 202)
                .unwrap();
            item.position = game::inventory::Position::worn(2)?;
            item.metadata["sockets"] = json!([811205, -1]);
            Ok(())
        })
        .unwrap();
    let (mut session, entered) = login_created(&app, 11);
    check(&entered, 930);
    let roster = app.dispatch(&mut session, 8, &[], 1).unwrap();
    let mut at = 15;
    let mut read = None;
    for _ in 0..u16at(&roster[0].body, 13).unwrap() {
        let detail = at + 6 + u32at(&roster[0].body, at + 2).unwrap() as usize;
        if u16at(&roster[0].body, at).unwrap() == slot {
            read = Some(u32at(&roster[0].body, detail + 86).unwrap());
        }
        at = detail + 99;
    }
    assert_eq!(read, Some(930));
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    let (_, transferred) = login_created(&app, 91);
    check(&transferred, 930);
    let (mut session, _) = login_created(&app, 11);
    wear[3..7].fill(0);
    wear[14..18].copy_from_slice(&811200u32.to_le_bytes());
    check(&app.dispatch(&mut session, 19, &wear, 2).unwrap(), 604);
    let (_, legacy) = login(&app, 91, 1);
    assert!(legacy.contains(&wire::character::fame(2, app.resources.catalog.fame)));
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn equipment_and_avatar_emblem_fame_follow_client_templates() -> anyhow::Result<()> {
    use wire::sockets::{AVATAR_INLAY, INLAY};

    let mut app = App::fixture(Path::new(":memory:"), None)?;
    let items = &mut app.resources.items;
    items.append_debug_items(
        br#"[
        {"template":500,"name":"Coat","max_stack":1,"equipment_slot":2,"socket_colors":[4,1],
         "client_equipment":{"template":811500,"durability":48}},
        {"template":506,"name":"Avatar","max_stack":1,"equipment_slot":3,"socket_colors":[4,1],
         "client_equipment":{"template":811506,"avatar_ability":9}},
        {"template":502,"name":"Green emblem","max_stack":1,"client_material":811502,
         "bag_page":"emblems","socket_material":{"mask":4},"fame":46},
        {"template":811502,"name":"Other green emblem","max_stack":1,"client_material":811504,
         "bag_page":"emblems","socket_material":{"mask":4},"fame":99},
        {"template":503,"name":"Small green emblem","max_stack":1,"client_material":811503,
         "bag_page":"emblems","socket_material":{"mask":4},"fame":12}
    ]"#,
    )?;
    app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(items.get(500)?, 1, json!({"sockets":[-1,-1]}))?;
        for id in [506, 502, 503] {
            assets.grant(items.get(id)?, 1, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut coat = charm_move(9, 811500, 3, 14, 0);
    let mut avatar = charm_move(0, 811506, 3, 3, 0);
    avatar[0] = 1;
    for movement in [&mut coat, &mut avatar] {
        movement[7] = 1;
        let worn = app.dispatch(&mut session, 19, movement, 1)?;
        assert!(worn.contains(&wire::character::fame(1, 0)));
    }
    for (op, slot, gear, source, emblem, fame) in [
        (INLAY, 14u16, 811500u32, 289u16, 811502u32, 46),
        (AVATAR_INLAY, 3, 811506, 290, 811503, 58),
    ] {
        let mut inlay = Vec::new();
        if op == AVATAR_INLAY {
            inlay.push(3);
        }
        inlay.extend(slot.to_le_bytes());
        inlay.extend(gear.to_le_bytes());
        inlay.push(1);
        inlay.extend(source.to_le_bytes());
        inlay.extend(emblem.to_le_bytes());
        let socket = inlay.len();
        inlay.extend([1, 0]);
        let before = app.db.assets(1)?;
        assert!(app.dispatch(&mut session, op, &inlay, 2).is_err());
        assert_eq!(app.db.assets(1)?, before);
        inlay[socket] = 0;
        let applied = app.dispatch(&mut session, op, &inlay, 2)?;
        assert!(applied.contains(&wire::character::fame(1, fame)));
    }
    let (_, entered) = crate::tests::login(&app, 11, 0);
    assert!(entered.contains(&wire::character::fame(1, 58)));
    Ok(())
}

#[test]
fn charm_shortcut_move_is_atomic_and_reads_back_through_main_inventory() {
    use game::inventory::Position;

    let database = std::env::temp_dir().join(format!("s9a5-charm-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
            {"template":101,"name":"Charm A","max_stack":1,"charm":true,
             "client_equipment":{"template":400360003,"durability":100}},
            {"template":102,"name":"Charm B","max_stack":1,"charm":true,
             "client_equipment":{"template":400360004,"durability":50}},
            {"template":103,"name":"Material","max_stack":20,"client_material":810103}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, template) in [101, 102, 103].into_iter().enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let before = app.db.assets(2).unwrap();
    drop(app);
    let sql = rusqlite::Connection::open(&database).unwrap();
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), before);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    for invalid in [
        charm_move(11, 810103, 0, 3, 0),
        charm_move(9, 400360003, 2, 0, 0),
        charm_move(9, 400360003, 3, 12, 0),
    ] {
        assert!(app.dispatch(&mut session, 19, &invalid, 0).is_err());
    }
    sql.execute_batch(
        "CREATE TRIGGER fail_shortcut AFTER UPDATE ON character_assets
         BEGIN SELECT RAISE(ABORT,'shortcut rollback'); END;",
    )
    .unwrap();
    let request = charm_move(9, 400360003, 0, 3, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap_err();
    assert!(error.to_string().contains("shortcut rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER fail_shortcut;").unwrap();
    let sent = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap();
    assert_eq!(sent[0].body[0], 1);
    assert_eq!(sent.len(), 2);
    let update = &sent[1];
    assert_eq!(update.id, 14);
    assert_eq!(&update.body[..3], &[0, 2, 0]);
    assert_eq!(wire::u16at(&update.body, 3).unwrap(), 9);
    assert_eq!(wire::u32at(&update.body, 5).unwrap(), u32::MAX);
    assert_eq!(wire::u16at(&update.body, 206).unwrap(), 3);
    assert_eq!(wire::u32at(&update.body, 208).unwrap(), 400360003);
    assert_eq!(wire::u16at(&update.body, 217).unwrap(), 100);
    let replay = recent
        .dispatch(&app, &mut session, 19, 1, &request, 0)
        .unwrap();
    assert_eq!(replay[0].body[0], 0);
    assert_eq!(replay[1], *update);

    for movement in [
        charm_move(10, 400360004, 0, 3, 400360003),
        charm_move(8, 0, 0, 3, 400360004),
    ] {
        app.dispatch(&mut session, 19, &movement, 0).unwrap();
    }
    let saved = app.db.assets(2).unwrap();
    let original = before
        .items
        .iter()
        .find(|item| item.template == 102)
        .unwrap();
    let relocated = saved
        .items
        .iter()
        .find(|item| item.id == original.id)
        .unwrap();
    assert_eq!(relocated.position, Position::shortcut(5).unwrap());
    assert_eq!(saved.next_item_id, before.next_item_id);
    drop(sql);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, town) = crate::tests::login(&app, 11, 1);
    let main = town.iter().find(|p| p.id == 13 && p.body[0] == 0).unwrap();
    let shortcut = main.body[5..]
        .chunks_exact(203)
        .find(|row| wire::u16at(row, 0).unwrap() == 8)
        .unwrap();
    assert_eq!(wire::u32at(shortcut, 2).unwrap(), 400360004);
    assert_eq!(wire::u16at(shortcut, 11).unwrap(), 50);
    app.dispatch(&mut session, 19, &charm_move(8, 400360004, 0, 64, 0), 0)
        .unwrap();
    let after = app.db.assets(2).unwrap();
    assert_eq!(
        after
            .items
            .iter()
            .find(|item| item.id == original.id)
            .unwrap()
            .position,
        Position::bag(55).unwrap()
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn charm_warehouse_replay_restores_current_shortcut_fame_and_both_bags() -> anyhow::Result<()> {
    use game::inventory::Position;

    let items =
        std::env::temp_dir().join(format!("s9a5-charm-warehouse-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[{"template":101,"name":"Charm","max_stack":1,"charm":true,"fame":325,
            "account_warehouse_allowed":true,"client_equipment":{"template":400360003,"durability":50}}]"#,
    )?;
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    app.resources.account_warehouse_rules =
        Some(resources::items::account_warehouse::Catalog::parse(
            "[required level]\n1\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n1 10000",
        )?);
    app.db.edit_assets(1, 0, |assets, _| {
        assets.credit(100)?;
        assets.grant(app.resources.items.get(101)?, 1, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    app.dispatch(&mut session, 305, &[], 0)?;
    let mut recent = crate::replay::RecentRequests::default();

    // 金库的 3 号格与快捷格同号，普通装备页存入时不应刷新角色。
    let store = charm_move(9, 400360003, 12, 3, 0);
    let stored = recent.dispatch(&app, &mut session, 19, 1, &store, 1)?;
    assert_eq!(stored.len(), 3);
    let saved = app.db.assets(1)?;
    assert_eq!(saved.items.len(), 1);
    assert_eq!(saved.items[0].position, Position::account_warehouse(3)?);
    let repeated = recent.dispatch(&app, &mut session, 19, 1, &store, 2)?;
    assert_eq!(repeated[1..], stored[1..]);
    assert_eq!(app.db.assets(1)?, saved);

    let mut withdraw = charm_move(3, 400360003, 0, 8, 0);
    withdraw[0] = 12;
    let deposit = charm_move(8, 400360003, 12, 3, 0);
    let check_fame = |packets: &[wire::Packet], fame| {
        assert_eq!(packets.len(), 6);
        for (actor, offset) in [(&packets[3], 151), (&packets[4], 26)] {
            assert_eq!(actor.id, 2);
            assert_eq!(wire::u32at(&actor.body, offset).unwrap(), fame);
        }
        assert_eq!(packets[5], wire::character::fame(1, fame));
    };
    let mut expected = saved;
    for (seq, body, position, fame) in [
        (2, &withdraw, Position::shortcut(5)?, 325),
        (3, &deposit, Position::account_warehouse(3)?, 0),
    ] {
        let now = u64::from(seq) * 2;
        let first = recent.dispatch(&app, &mut session, 19, seq, body, now)?;
        assert_eq!(first[0].body[0], 1);
        assert_eq!((first[1].id, first[1].body[0]), (13, body[0]));
        assert_eq!((first[2].id, first[2].body[0]), (13, body[11]));
        check_fame(&first, fame);
        expected.items[0].position = position;
        expected.revision += 1;
        expected.account_warehouse.revision += 1;
        assert_eq!(app.db.assets(1)?, expected);

        let replay = recent.dispatch(&app, &mut session, 19, seq, body, now + 1)?;
        assert_eq!(replay[0], wire::inventory::move_rejected(body));
        assert_eq!(replay[1..], first[1..]);
        assert_eq!(app.db.assets(1)?, expected);
    }

    // 取出请求在重新存入后迟到，按原请求端点顺序恢复当前资产和名望。
    let late = recent.dispatch(&app, &mut session, 19, 2, &withdraw, 8)?;
    assert_eq!(late[1], stored[2]);
    assert_eq!(late[2], stored[1]);
    check_fame(&late, 0);
    assert_eq!(app.db.assets(1)?, expected);
    Ok(())
}

#[test]
fn charm_entry_checks_both_directions_and_warehouse_recipient() -> anyhow::Result<()> {
    use game::inventory::Position;

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(br#"[
        {"template":101,"name":"Basic","max_stack":1,"charm":true,
         "wear_job":0,"wear_grow":0,"client_equipment":{"template":400360001,"durability":20}},
        {"template":102,"name":"Advanced","max_stack":1,"charm":true,"minimum_level":110,
         "fame":325,"account_warehouse_allowed":true,"client_equipment":{"template":400360002,"durability":20}},
        {"template":103,"name":"Job","max_stack":1,"charm":true,"wear_job":16,
         "client_equipment":{"template":400360003,"durability":20}},
        {"template":104,"name":"Branch","max_stack":1,"charm":true,"wear_grow":1,
         "client_equipment":{"template":400360004,"durability":20}}
    ]"#)?;
    app.resources.account_warehouse_rules =
        Some(resources::items::account_warehouse::Catalog::parse(
            "[required level]\n1\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n1 10000",
        )?);
    app.db.edit_assets(1, 0, |assets, _| {
        assets.credit(100)?;
        for template in 101..=104 {
            assets.grant(app.resources.items.get(template)?, 1, Value::Null)?;
        }
        Ok(())
    })?;
    let (mut first, _) = crate::tests::login(&app, 11, 0);
    app.dispatch(&mut first, 305, &[], 0)?;
    app.dispatch(&mut first, 19, &charm_move(9, 400360001, 0, 3, 0), 0)?;
    let worn = app.db.assets(1)?;
    for movement in [
        charm_move(10, 400360002, 0, 4, 0),
        charm_move(4, 0, 0, 11, 400360003),
        charm_move(3, 400360001, 0, 12, 400360004),
    ] {
        let err = app.dispatch(&mut first, 19, &movement, 0).unwrap_err();
        assert!(err.to_string().contains("不满足纹章穿戴条件"), "{err:#}");
        assert_eq!(app.db.assets(1)?, worn);
    }
    // 旧档中已处于快捷栏的不合资格纹章仍可卸下。
    app.db.edit_assets(1, worn.revision, |assets, _| {
        let old = assets
            .items
            .iter_mut()
            .find(|item| item.template == 104)
            .unwrap();
        old.position = Position::shortcut(5)?;
        Ok(())
    })?;
    app.dispatch(&mut first, 19, &charm_move(8, 400360004, 0, 12, 0), 0)?;
    assert_eq!(app.db.assets(1)?.items, worn.items);
    app.dispatch(&mut first, 19, &charm_move(10, 400360002, 12, 3, 0), 0)?;
    let stored = app.db.assets(1)?;
    let original = stored
        .items
        .iter()
        .find(|item| item.template == 102)
        .unwrap();
    let mut withdraw = charm_move(3, 400360002, 0, 4, 0);
    withdraw[0] = 12;
    assert!(app.dispatch(&mut first, 19, &withdraw, 0).is_err());
    assert_eq!(app.db.assets(1)?, stored);
    let (mut second, _) = crate::tests::login(&app, 11, 1);
    app.dispatch(&mut second, 19, &withdraw, 0)?;
    let owned = app.db.assets(2)?;
    let charm = owned
        .items
        .iter()
        .find(|item| item.template == 102)
        .unwrap();
    assert_eq!(charm.identity(), original.identity());
    assert_eq!(charm.position, Position::shortcut(1)?);
    app.dispatch(&mut second, 19, &charm_move(4, 400360002, 0, 9, 0), 0)?;
    let removed = app.db.assets(2)?;
    let bag = Position::bag(0)?;
    assert!(
        removed
            .items
            .iter()
            .any(|item| { item.identity() == original.identity() && item.position == bag })
    );
    Ok(())
}

#[test]
fn guardian_gem_empty_first_split_replays_balances_after_mount() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::inventory::{MOUNT_GUARDIAN_GEM, move_rejected};

    const MEDAL: u32 = 100380000;
    const GEM: u32 = 90000;
    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[
          {"template":680,"name":"Medal","max_stack":1,"equipment_slot":32,
           "client_equipment":{"template":100380000}},
          {"template":681,"name":"Gem","max_stack":10,"client_material":90000,"guardian_gem":true}
        ]"#,
    )?;
    app.db.edit_assets(1, 0, |assets, _| {
        assets.grant(app.resources.items.get(680)?, 1, Value::Null)?;
        assets.grant(app.resources.items.get(681)?, 5, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 0);
    let mut recent = crate::replay::RecentRequests::default();
    let mut wear = charm_move(0, MEDAL, 3, 32, 0);
    wear[0] = 38;
    wear[7] = 1;
    recent.dispatch(&app, &mut session, 19, 1, &wear, 0)?;
    let mut expected = app.db.assets(1)?;
    let split = |slot, gem, count| {
        let mut body = charm_move(slot, 0, 38, 56, gem);
        body[0] = 38;
        body[7] = count;
        body
    };
    for invalid in [split(57, GEM, 6), split(57, 681, 2), split(55, GEM, 2)] {
        assert!(
            recent
                .dispatch(&app, &mut session, 19, 2, &invalid, 0)
                .is_err()
        );
        assert_eq!(app.db.assets(1)?, expected);
    }
    let rows = |received: u32| {
        let mut body = vec![38, 2, 0];
        for (slot, count) in [(57u16, received), (56, 3)] {
            body.extend(slot.to_le_bytes());
            body.extend(GEM.to_le_bytes());
            body.extend(count.to_le_bytes());
            body.extend([0; 193]);
        }
        wire::n(14, body)
    };
    let body = split(57, GEM, 2);
    let moved = recent.dispatch(&app, &mut session, 19, 2, &body, 0)?;
    let ack = wire::a(19, [1, 38, 57, 0, 2, 0, 0, 0, 38, 56, 0, 0, 0, 0, 0]);
    assert_eq!(moved, [ack, rows(2)]);
    let original = expected
        .items
        .iter_mut()
        .find(|i| i.template == 681)
        .unwrap();
    let mut part = original.clone();
    original.quantity = 3;
    part.position = Position::medal(57)?;
    part.quantity = 2;
    part.id = expected.next_item_id;
    expected.next_item_id += 1;
    expected.items.push(part);
    expected.items.sort_by_key(|i| i.position);
    expected.revision += 1;
    assert_eq!(app.db.assets(1)?, expected);

    let mut mount = MEDAL.to_le_bytes().to_vec();
    mount.extend(57u16.to_le_bytes());
    mount.extend(GEM.to_le_bytes());
    mount.push(0);
    let mounted = recent.dispatch(&app, &mut session, MOUNT_GUARDIAN_GEM, 3, &mount, 1)?;
    assert_eq!(mounted[2], wire::a(MOUNT_GUARDIAN_GEM, [1]));
    assert_eq!(wire::u16at(&mounted[1].body, 3 + 0x65)?, 1);
    for item in &mut expected.items {
        if item.template == 680 {
            item.metadata = json!({"guardian_gems":[GEM,0,0,0]});
        } else if item.position == Position::medal(57)? {
            item.quantity = 1;
        }
    }
    expected.revision += 1;
    assert_eq!(app.db.assets(1)?, expected);
    let replay = recent.dispatch(&app, &mut session, 19, 2, &body, 2)?;
    assert_eq!(replay, [move_rejected(&body), rows(1)]);
    assert_eq!(app.db.assets(1)?, expected);
    Ok(())
}

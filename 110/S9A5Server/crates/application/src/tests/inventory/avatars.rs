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

#[test]
fn unique_avatar_action_rejects_eight_non_native_parts_and_legacy_projection() -> anyhow::Result<()> {
    use game::inventory::{Container, Position};
    use wire::character::CHANGE_UNIQUE_AVATAR;

    let mut app = crate::tests::app();
    let templates = [417550025, 417560023, 417570023, 417500023,
        417510023, 417540023, 417520023, 417530022];
    let definitions: Vec<_> = templates.into_iter().enumerate().map(|(slot, template)| {
        json!({"template":template,"name":"Test Avatar","max_stack":1,"equipment_slot":slot,
            "client_equipment":{"template":template,"avatar_ability":0},
            "unique_avatar_set":{"type_id":42,"part_set":1045}})
    }).collect();
    app.resources.items.append_debug_items(&serde_json::to_vec(&definitions)?)?;
    let items = &app.resources.items;
    app.db.edit_assets(2, app.db.asset_revision(2)?, |assets, role| {
        for (slot, template) in templates.into_iter().enumerate() {
            let definition = items.get(template)?;
            assert!(definition.unique_avatar_set().is_none());
            assets.grant(definition, 1, Value::Null)?;
            let source = assets.items.iter().find(|item| item.template == template
                && item.position.container == Container::Avatar).unwrap().position;
            assets.equip(items, role, source, Position::worn(16 + slot as u16)?)?;
        }
        Ok(())
    })?;
    let packet = app.wire.characters[1].town.iter_mut().find(|packet| {
        (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&0))
    }).unwrap();
    packet.body[138..140].copy_from_slice(&[3, 42]);
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let actor = entered.iter().find(|packet| {
        (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&0))
    }).unwrap();
    assert_eq!(&actor.body[138..140], &[0, 0]);
    let original = app.db.assets(2)?;
    let mut body = [0; 20];
    body[16..].copy_from_slice(&2u32.to_le_bytes());
    let (result, writes) = store::observe_writes(|| app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, &body, 1));
    assert!(result.is_err());
    assert_eq!(writes.commits, 0);
    assert_eq!(app.db.assets(2)?, original);
    assert!(session.unique_avatar_action.is_none());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，本版原生神器装扮八件套及选图复位"]
fn v50_unique_avatar_action_checks_worn_native_set_and_resets_at_gate() -> anyhow::Result<()> {
    use anyhow::Context;
    use game::inventory::{Container, Position};
    use resources::items::UniqueAvatarSet;
    use wire::{Packet, character::CHANGE_UNIQUE_AVATAR};

    const SET: [u32; 8] = [417550025, 417560023, 417570023, 417500023,
        417510023, 417540023, 417520023, 417530022];
    const ORDINARY: u32 = 417540080;
    let native = UniqueAvatarSet { type_id: 42, part_set: 1045 };
    let mut app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Default::default()
    })?;
    let role = app.db.role_at_slot(1)?;
    assert_eq!((role.job, role.grow, role.stage, role.level), (16, 1, 3, 110));
    let id = role.id;
    let items = &app.resources.items;
    for (slot, template) in SET.into_iter().enumerate() {
        let definition = items.get(template)?;
        assert_eq!(definition.equipment_slot, Some(slot as u8));
        assert_eq!(definition.unique_avatar_set(), Some(native));
    }
    assert_eq!(items.get(ORDINARY)?.unique_avatar_set(), None);
    app.db.edit_assets(id, app.db.asset_revision(id)?, |assets, role| {
        for (slot, template) in SET.into_iter().enumerate() {
            let worn = if slot == 5 { ORDINARY } else { template };
            assets.grant(items.get(worn)?, 1, Value::Null)?;
            let source = assets.items.iter().find(|item| item.template == worn
                && item.position.container == Container::Avatar).context("缺少原生装扮实例")?.position;
            assets.equip(items, role, source, Position::worn(16 + slot as u16)?)?;
        }
        assets.grant(items.get(SET[5])?, 1, Value::Null)
    })?;

    fn mode_zero(packets: &[Packet]) -> &Packet {
        packets.iter().find(|packet| {
            (packet.kind, packet.id, packet.body.first()) == (0, 2, Some(&0))
        }).expect("缺少角色外观")
    }
    fn action(value: u32) -> [u8; 20] {
        let mut body = [0; 20];
        body[16..].copy_from_slice(&value.to_le_bytes());
        body
    }
    let request = app.db.assets(id)?;
    let shoe_slot = request.items.iter().find(|item| item.template == SET[5]).unwrap().position.slot;
    let mut wear = charm_move(u8::try_from(shoe_slot)?, SET[5], 3, 5, ORDINARY);
    wear[0] = 1;
    wear[7] = 1;
    let mut remove = wear;
    remove[3..7].copy_from_slice(&ORDINARY.to_le_bytes());
    remove[14..18].copy_from_slice(&SET[5].to_le_bytes());

    // 沿用真实普通入口测试所需的已完成任务，之后只打开选图。
    let completed = app.wire.characters[1].town.iter_mut().find(|p| p.id == 342).unwrap();
    let count = wire::u32at(&completed.body, 0)? + 4;
    completed.body[..4].copy_from_slice(&count.to_le_bytes());
    for quest in [3514u32, 12122, 13488, 13595] {
        completed.body.extend(quest.to_le_bytes());
    }
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(&mode_zero(&entered).body[138..140], &[0, 0]);
    assert!(app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, &action(2), 1).is_err());
    assert_eq!(app.db.assets(id)?, request);

    let equipped = app.dispatch(&mut session, 19, &wear, 2)?;
    let default = mode_zero(&equipped).clone();
    assert_eq!(&default.body[138..140], &[1, 42]);
    let actual = app.db.assets(id)?;
    assert_eq!(actual.unique_avatar_set(&app.resources.items, &role), Some(native));
    let mut bad = actual.clone();
    let shoe = bad.items.iter_mut().find(|item| item.template == SET[5]).unwrap();
    shoe.quantity = 2;
    assert_eq!(bad.unique_avatar_set(&app.resources.items, &role), None);
    let mut wrong_role = role.clone();
    wrong_role.job = 0;
    assert_eq!(actual.unique_avatar_set(&app.resources.items, &wrong_role), None);
    let mut other_role = role.clone();
    other_role.id += 1;
    assert_eq!(actual.unique_avatar_set(&app.resources.items, &other_role), None);
    let alternate = app.resources.items.definitions().find(|item| {
        item.equipment_slot == Some(5) && item.unique_avatar_set().is_some_and(|set| set != native)
            && !item.avatar_requires_source && item.can_wear(role.level, role.job, role.grow, |skill| {
                role.skills.iter().any(|row| row.id == skill && row.level > 0)
            })
    }).context("缺少其他原生鞋部位套装对照")?;
    let mut mixed = actual.clone();
    mixed.items.iter_mut().find(|item| item.template == SET[5]).unwrap().template = alternate.template;
    assert_eq!(mixed.unique_avatar_set(&app.resources.items, &role), None);

    let saved_role = serde_json::to_value(app.db.get(id)?)?;
    let mut recent = crate::replay::RecentRequests::default();
    for (value, seq) in [(2, 3), (2, 3), (3, 4)] {
        let (reply, writes) = store::observe_writes(|| recent.dispatch(
            &app, &mut session, CHANGE_UNIQUE_AVATAR, seq, &action(value), 3,
        ));
        let mut expected = default.clone();
        expected.body[138] = value as u8;
        assert_eq!(reply?, vec![wire::a(CHANGE_UNIQUE_AVATAR, [1]), expected]);
        assert_eq!(writes.commits, 0);
    }
    assert_eq!(app.db.assets(id)?, actual);
    assert_eq!(serde_json::to_value(app.db.get(id)?)?, saved_role);
    for body in [&action(4)[..], &action(2)[..19]] {
        assert!(app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, body, 4).is_err());
        assert_eq!(session.unique_avatar_action, Some((native, 3)));
    }
    let broken = app.dispatch(&mut session, 19, &remove, 5)?;
    assert_eq!(&mode_zero(&broken).body[138..140], &[0, 0]);
    assert!(session.unique_avatar_action.is_none());
    assert!(app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, &action(3), 6).is_err());
    let restored = app.dispatch(&mut session, 19, &wear, 7)?;
    assert_eq!(&mode_zero(&restored).body[138..140], &[1, 42]);
    app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, &action(3), 8)?;

    let mut region = [0; 13];
    region[..4].copy_from_slice(&162u32.to_le_bytes());
    region[4..8].copy_from_slice(&1u32.to_le_bytes());
    region[8] = 1;
    region[10] = 1;
    app.dispatch(&mut session, 36, &region, 9)?;
    assert_eq!(session.unique_avatar_action, Some((native, 3)));
    let choices = session.solo_choices().to_vec();
    let before_gate = app.db.assets(id)?;
    if let Ok(packets) = app.dispatch(&mut session, 15, &u32::MAX.to_le_bytes(), 10) {
        assert!(!packets.iter().any(|packet| {
            (packet.kind, packet.id) == (1, 15) && packet.body.first() == Some(&1)
        }));
        assert!(!packets.iter().any(|packet| (packet.kind, packet.id) == (0, 2)));
    }
    assert_eq!(session.scene, crate::session::Scene::Town);
    assert_eq!(session.town_region(), Some((162, 1)));
    assert_eq!(session.solo_choices(), choices.as_slice());
    assert_eq!(session.unique_avatar_action, Some((native, 3)));
    assert_eq!(app.db.assets(id)?, before_gate);
    let opened = app.dispatch(&mut session, 15, &[0; 4], 11)?;
    assert_eq!((opened[0].kind, opened[0].id), (0, 2));
    assert_eq!(&opened[0].body[138..140], &[1, 42]);
    assert_eq!(opened[1], wire::a(15, [1]));
    assert_eq!(session.scene, crate::session::Scene::SoloSelection);
    assert!(session.solo_choices().contains(&100003221));
    assert!(session.unique_avatar_action.is_none());
    assert!(app.dispatch(&mut session, CHANGE_UNIQUE_AVATAR, &action(2), 12).is_err());
    app.dispatch(&mut session, 132, &[], 13)?;
    let reopened = app.dispatch(&mut session, 15, &[0; 4], 14)?;
    assert_eq!(reopened[0], wire::a(15, [1]));
    assert_eq!(session.scene, crate::session::Scene::SoloSelection);
    assert!(!reopened.iter().any(|packet| (packet.kind, packet.id) == (0, 2)));
    assert_eq!(app.db.assets(id)?, before_gate);
    let (_, reentered) = crate::tests::login(&app, 11, 1);
    assert_eq!(&mode_zero(&reentered).body[138..140], &[1, 42]);
    Ok(())
}

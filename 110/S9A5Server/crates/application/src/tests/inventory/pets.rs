use super::*;
#[test]
fn player_pet_and_three_artifacts_keep_identity_across_equip_and_database_reopen() {
    let base = std::env::temp_dir().join(format!("s9a5-pet-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
       {"template":601,"name":"Pet","max_stack":1,"equipment_slot":26,
        "client_equipment":{"template":812601,"creature":true}},
       {"template":602,"name":"Red Artifact","max_stack":1,"equipment_slot":27,
        "client_equipment":{"template":812602,"creature":true}},
       {"template":603,"name":"Blue Artifact","max_stack":1,"equipment_slot":28,
        "client_equipment":{"template":812603,"creature":true}},
       {"template":604,"name":"Green Artifact","max_stack":1,"equipment_slot":29,
        "client_equipment":{"template":812604,"creature":true}}
    ]"#,
    )
    .unwrap();
    let config = crate::Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: database.clone(),
        run_directory: std::env::temp_dir(),
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: None,
        vendor: None,
        solo_dungeon: None,
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    let pet = app.db.assets(2).unwrap().next_item_id;
    for (revision, template) in (601..=604).enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":1}),
        )
        .unwrap();
    }
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let registration = entered.iter().position(|p| p.id == 105).unwrap();
    assert!(registration < entered.iter().position(|p| p.id == 2).unwrap());
    let mut state = vec![1];
    let key = 0x0200_0000 | pet as u32;
    state.extend(key.to_le_bytes());
    state.extend([100, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0]);
    assert_eq!(entered[registration].body, state);
    let inventory = entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 7)
        .unwrap();
    assert_eq!(inventory.body.len(), 3 + 4 * 203);
    assert_eq!(&inventory.body[..3], &[7, 4, 0]);
    assert_eq!(wire::u32at(&inventory.body, 9).unwrap(), key);
    assert_eq!(wire::u16at(&inventory.body, 206).unwrap(), 160);
    assert_eq!(wire::u32at(&inventory.body, 212).unwrap(), 1);

    let mut movement = [0; 28];
    movement[0] = 7;
    movement[7] = 1;
    movement[11] = 3;
    movement[22..26].fill(255);
    let mut equipped = Vec::new();
    for (index, slot) in [0u8, 160, 161, 162].into_iter().enumerate() {
        let template = 812601 + index as u32;
        movement[1] = slot;
        movement[3..7].copy_from_slice(&template.to_le_bytes());
        movement[12] = 26 + index as u8;
        if index > 0 {
            let mut wrong_slot = movement;
            wrong_slot[12] = 26;
            wrong_slot[14..18].copy_from_slice(&812601u32.to_le_bytes());
            assert!(app.dispatch(&mut session, 19, &wrong_slot, 0).is_err());
        }
        equipped = app.dispatch(&mut session, 19, &movement, 0).unwrap();
        assert_eq!(equipped[0].body[0], 1);
        assert!(equipped.iter().all(|packet| packet.id != 105));
    }
    assert_eq!(equipped[1].body, [7, 0, 0]);
    let appearance = &equipped[2].body;
    let offset = 226 + wire::u32at(appearance, 217).unwrap() as usize;
    assert_eq!(appearance[offset], 4);
    let summary = offset + 1 + 4 * 35 + 30;
    assert_eq!(wire::u32at(appearance, summary).unwrap(), 812601);
    assert_eq!(&appearance[summary + 4..summary + 9], &[0, 0, 0, 0, 1]);
    let worn = &equipped[3].body;
    assert_eq!(worn[346], 5);
    let start = 347 + 131;
    assert_eq!(worn[start], 26);
    assert_eq!(wire::u32at(worn, start + 5).unwrap(), key);
    assert_eq!(&worn[start + 40..start + 45], &[0; 5]);
    assert_eq!(worn[start + 136], 27);
    assert_eq!(worn[start + 136 + 131], 28);
    assert_eq!(worn[start + 136 + 262], 29);
    let assets = app.db.assets(2).unwrap();
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), assets);
    let (mut session, reentered) = crate::tests::login(&app, 11, 1);
    assert!(
        equipped[2..]
            .iter()
            .all(|packet| reentered.contains(packet))
    );
    assert!(
        reentered
            .iter()
            .any(|packet| packet.id == 105 && packet.body == state)
    );

    movement[1] = 0;
    movement[3..7].fill(0);
    movement[12] = 26;
    movement[14..18].copy_from_slice(&812601u32.to_le_bytes());
    let removed = app.dispatch(&mut session, 19, &movement, 0).unwrap();
    assert_eq!(&removed[0].body[..4], &[1, 7, 0, 0]);
    assert_eq!(wire::u32at(&removed[1].body, 9).unwrap(), key);
    assert_eq!(&removed[2].body[summary..summary + 9], &[0; 9]);
    assert_eq!(
        app.db
            .assets(2)
            .unwrap()
            .items
            .iter()
            .find(|item| item.id == pet)
            .unwrap()
            .position,
        game::inventory::Position::pet(0).unwrap()
    );
    drop(app);
    std::fs::remove_file(items).unwrap();
    std::fs::remove_file(database).unwrap();
}

#[test]
fn npc_enhancement_discounts_apply_title_then_pet_and_ignore_weapon_avatar() -> anyhow::Result<()> {
    use game::inventory::{BAG_MATERIAL_SLOTS, Position};
    use resources::{equipment::reinforcement::Rules, pvf::Token};

    fn prices(table: &str) -> anyhow::Result<Rules> {
        let text = |kind, name: &str| Token {
            kind,
            value: 0,
            text: Some(name.into()),
        };
        let number = |value| Token {
            kind: 0,
            value,
            text: None,
        };
        let mut tokens = vec![text(3, "[table]"), text(3, "[table type]"), text(6, table)];
        let mut row = [0; 24];
        row[10..16].copy_from_slice(&[1, 0, 1, 0, 605, 1]);
        tokens.extend(row.map(number));
        tokens.push(text(3, "[/table]"));
        for (tag, values) in [
            ("[cost]", &[113][..]),
            ("[cost 100lv]", &[113]),
            ("[type]", &[1]),
            ("[cost weights by rarity]", &[1]),
            ("[cost weights by rarity 100lv]", &[1]),
            ("[cost weight by upgrade level]", &[0, 1, 1, 1, 1]),
        ] {
            tokens.push(text(3, tag));
            tokens.extend(values.iter().copied().map(number));
        }
        Rules::parse(&tokens, table)
    }

    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(br#"[
        {"template":601,"name":"Pet","max_stack":1,"equipment_slot":26,
         "reinforcement_discount":20,"amplification_discount":30,
         "client_equipment":{"template":812601,"creature":true}},
        {"template":602,"name":"Weapon avatar","max_stack":1,"equipment_slot":10,
         "reinforcement_discount":50,"amplification_discount":50,
         "client_equipment":{"template":812602,"avatar_ability":0}},
        {"template":603,"name":"Title","max_stack":1,"equipment_slot":1,
         "reinforcement_discount":10,"amplification_discount":10,
         "client_equipment":{"template":812603,"durability":25}},
        {"template":604,"name":"Blade","max_stack":1,"equipment_slot":0,
         "enhancement_grade":0,"enhancement_fame_rarity":0,
         "client_equipment":{"template":812604,"durability":48}},
        {"template":605,"name":"Material","max_stack":20,"bag_page":"materials","client_material":605}
    ]"#)?;
    let items = &app.resources.items;
    app.db.edit_assets(2, 0, |assets, _| {
        for template in 601..=603 {
            assets.grant(items.get(template)?, 1, Value::Null)?;
        }
        assets.grant(items.get(604)?, 2, Value::Null)?;
        assets.grant(items.get(604)?, 1, json!({"dimensional":2}))?;
        assets.grant(items.get(605)?, 3, Value::Null)?;
        assets.gold = 79;
        Ok(())
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    for (list, from, template, slot) in [(7, 0, 812601, 26), (1, 0, 812602, 10), (0, 9, 812603, 13)]
    {
        let mut equip = charm_move(from, template, 3, slot, 0);
        equip[0] = list;
        equip[7] = 1;
        app.dispatch(&mut session, 19, &equip, 0)?;
    }
    let short = app.db.assets(2)?;
    for (template, slot) in [(601, 28), (602, 26), (603, 1)] {
        let position = Position::worn(slot)?;
        assert!(
            short
                .items
                .iter()
                .any(|item| item.template == template && item.position == position)
        );
    }
    let normal = prices("normal")?;
    let amplify = prices("amplify")?;
    let enhance = |slot, rules: &Rules, amplified: bool| {
        app.db
            .edit_assets(2, app.db.asset_revision(2)?, |assets, role| {
                assets.enhance_at_npc(
                    items,
                    rules,
                    Position::bag(BAG_MATERIAL_SLOTS.start)?,
                    Position::bag(slot)?,
                    812604,
                    amplified.then_some(role),
                    || unreachable!(),
                )?;
                Ok(())
            })
    };
    // 113 先扣称号的 10% 得 101，再扣宠物的 20% 或 30% 得 80 或 70。反序会各多收 1。
    let error = enhance(1, &normal, false).unwrap_err();
    assert!(error.to_string().contains("强化金币不足"), "{error:#}");
    assert_eq!(app.db.assets(2)?, short);
    let funded = app
        .db
        .edit_assets(2, short.revision, |assets, _| assets.credit(1 + 70 + 113))?;
    let reinforced = enhance(1, &normal, false)?;
    assert_eq!(funded.gold - reinforced.gold, 80);
    let amplified = enhance(3, &amplify, true)?;
    assert_eq!(reinforced.gold - amplified.gold, 70);

    for (list, from, template, slot) in [(7, 0, 812601, 26), (0, 9, 812603, 13)] {
        let mut remove = charm_move(from, 0, 3, slot, template);
        remove[0] = list;
        remove[7] = 1;
        app.dispatch(&mut session, 19, &remove, 0)?;
    }
    let full_price = enhance(2, &normal, false)?;
    assert_eq!(amplified.gold - full_price.gold, 113);
    assert!(!full_price.items.iter().any(|item| item.template == 605));
    Ok(())
}

#[test]
fn empty_first_slot_moves_pet_and_artifact_within_their_pages() -> anyhow::Result<()> {
    let mut app = crate::tests::app();
    app.resources.items.append_debug_items(
        br#"[
            {"template":601,"name":"Pet","max_stack":1,"equipment_slot":26,
             "client_equipment":{"template":812601,"creature":true}},
            {"template":602,"name":"Red Artifact","max_stack":1,"equipment_slot":27,
             "client_equipment":{"template":812602,"creature":true}}
        ]"#,
    )?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(601)?, 1, Value::Null)?;
        assets.grant(app.resources.items.get(602)?, 1, Value::Null)
    })?;
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let mut expected = app.db.assets(2)?;
    let movement = |empty, slot, template, quantity| {
        let mut body = charm_move(empty, u32::MAX, 7, slot, template);
        body[0] = 7;
        body[7] = quantity;
        body
    };
    for invalid in [
        movement(161, 0, 812601, 1),
        movement(1, 160, 812602, 1),
        movement(160, 0, 812601, 1),
        movement(1, 0, 812602, 1),
        movement(161, 160, 812602, 2),
    ] {
        assert!(app.dispatch(&mut session, 19, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2)?, expected);
    }
    let registration = entered.iter().find(|p| p.id == 105).unwrap();
    let mut bag = entered
        .iter()
        .find(|p| p.id == 13 && p.body[0] == 7)
        .unwrap()
        .clone();
    for (slot, template, quantity, offset) in [(0, 601, 0, 3), (160, 602, 1, 206)] {
        let body = movement(slot + 1, slot, 812000 + template, quantity);
        let moved = app.dispatch(&mut session, 19, &body, 0)?;
        assert_eq!(&moved[0].body[..5], &[1, 7, slot + 1, 0, quantity]);
        bag.body[offset] = slot + 1;
        assert_eq!(moved[1], bag);
        let item = expected
            .items
            .iter_mut()
            .find(|i| i.template == template)
            .unwrap();
        item.position = game::inventory::Position::pet(u16::from(slot + 1))?;
        expected.revision += 1;
        assert_eq!(app.db.assets(2)?, expected);
    }
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert!(entered.contains(registration) && entered.contains(&bag));
    Ok(())
}

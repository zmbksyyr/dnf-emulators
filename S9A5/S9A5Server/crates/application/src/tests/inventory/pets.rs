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
        debug_mixed: false,
        shared_materials: false,
        logging: Default::default(),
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

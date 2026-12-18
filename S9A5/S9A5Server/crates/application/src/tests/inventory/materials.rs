use super::*;
#[test]
fn native_bag_pages_preserve_storage_scope_and_consolidate_stacks() {
    let database = std::env::temp_dir().join(format!("s9a5-pages-{}.sqlite", std::process::id()));
    let items = database.with_extension("json");
    std::fs::write(
        &items,
        br#"[
          {"template":11,"name":"Material","max_stack":20,"client_material":810011,"bag_page":"materials"},
          {"template":12,"name":"Supply","max_stack":10,"client_material":810012,"bag_page":"consumables"},
          {"template":13,"name":"Restricted material","max_stack":20,"client_material":810013,
           "bag_page":"materials","personal_warehouse_blocked":true},
          {"template":14,"name":"Quest","max_stack":20,"client_material":10335387,"bag_page":"quest",
           "account_warehouse_allowed":true}
        ]"#,
    ).unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for (revision, (template, quantity)) in [(11, 26), (12, 3), (13, 1)].into_iter().enumerate() {
        request(
            &app,
            2,
            revision as i64,
            json!({"action":"grant","template":template,"quantity":quantity}),
        )
        .unwrap();
    }
    let rows = |packets: &[wire::Packet]| {
        let main = packets
            .iter()
            .find(|p| p.kind == 0 && p.id == 13 && p.body[0] == 0)
            .unwrap();
        main.body[5..]
            .chunks_exact(203)
            .map(|row| {
                (
                    wire::u16at(row, 0).unwrap(),
                    (wire::u32at(row, 2).unwrap(), wire::u32at(row, 6).unwrap()),
                )
            })
            .collect::<std::collections::BTreeMap<_, _>>()
    };
    let (mut session, packets) = crate::tests::login(&app, 11, 1);
    let main = rows(&packets);
    assert_eq!(main[&65], (810012, 3));
    assert_eq!(main[&121], (810011, 20));
    assert_eq!(main[&122], (810011, 6));
    assert_eq!(main[&123], (810013, 1));
    let before = app.db.assets(2).unwrap();
    for movement in [
        charm_move(121, 810011, 0, 66, 0),
        charm_move(123, 810013, 2, 0, 0),
    ] {
        assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    }
    assert_eq!(app.db.assets(2).unwrap(), before);
    let mut store = charm_move(121, 810011, 2, 0, 0);
    store[7] = 5;
    let stored = app.dispatch(&mut session, 19, &store, 0).unwrap();
    assert_eq!(rows(&stored)[&121], (810011, 15));
    assert_eq!(wire::u32at(&stored[2].body, 11).unwrap(), 5);
    let mut withdraw = charm_move(0, 810011, 0, 124, 0);
    withdraw[0] = 2;
    let withdrawn = app.dispatch(&mut session, 19, &withdraw, 0).unwrap();
    assert_eq!(rows(&withdrawn)[&124], (810011, 5));

    let mut sort = vec![0, 3, 177, 0];
    let mut permutation: Vec<u16> = (0..177).collect();
    permutation.swap(121, 124);
    sort.extend(permutation.iter().flat_map(|slot| slot.to_le_bytes()));
    let mut recent = crate::replay::RecentRequests::default();
    let sorted = recent
        .dispatch(&app, &mut session, 20, 43, &sort, 0)
        .unwrap();
    let main = rows(&sorted);
    assert_eq!(main[&65], (810012, 3));
    assert_eq!(main[&121], (810011, 20));
    assert_eq!(main[&123], (810013, 1));
    assert_eq!(main[&124], (810011, 6));
    assert!(!main.contains_key(&122));
    let saved = app.db.assets(2).unwrap();
    let retry = recent
        .dispatch(&app, &mut session, 20, 43, &sort, 0)
        .unwrap();
    assert_eq!(retry[0].body[0], 0);
    assert_eq!(rows(&retry), main);
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(rows(&entered), main);
    request(
        &app,
        2,
        saved.revision,
        json!({"action":"grant","template":14,"quantity":25}),
    )
    .unwrap();
    let (mut session, entered) = crate::tests::login(&app, 11, 1);
    let main = rows(&entered);
    assert_eq!(main[&177], (10335387, 20));
    assert_eq!(main[&178], (10335387, 5));
    let before = app.db.assets(2).unwrap();
    for movement in [
        charm_move(177, 10335387, 0, 122, 0),
        charm_move(177, 10335387, 2, 0, 0),
    ] {
        assert!(app.dispatch(&mut session, 19, &movement, 0).is_err());
    }
    assert_eq!(app.db.assets(2).unwrap(), before);
    let mut candidate = before.clone();
    candidate.account_warehouse.capacity = 1;
    assert!(
        candidate
            .transfer(
                &app.resources.items,
                game::inventory::Position::bag(176).unwrap(),
                game::inventory::Position::account_warehouse(0).unwrap(),
                1,
            )
            .is_err()
    );
    assert_eq!(candidate.items, before.items);
    let mut sort = vec![0, 4, 233, 0];
    let mut permutation: Vec<u16> = (0..233).collect();
    permutation.swap(177, 232);
    sort.extend(permutation.iter().flat_map(|slot| slot.to_le_bytes()));
    let sorted = app.dispatch(&mut session, 20, &sort, 0).unwrap();
    let quest_bag = rows(&sorted);
    assert!(!quest_bag.contains_key(&177));
    assert_eq!(quest_bag[&178], (10335387, 20));
    assert_eq!(quest_bag[&232], (10335387, 5));
    let moved = app
        .dispatch(&mut session, 19, &charm_move(232, 10335387, 0, 177, 0), 0)
        .unwrap();
    let quest_bag = rows(&moved);
    assert_eq!(quest_bag[&177], (10335387, 5));
    assert!(!quest_bag.contains_key(&232));
    let saved = app.db.assets(2).unwrap();
    drop(app);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (_, entered) = crate::tests::login(&app, 11, 1);
    assert_eq!(rows(&entered), quest_bag);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

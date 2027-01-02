use super::*;

#[test]
fn purchase_replay_after_reselection_uses_current_bag_and_week() -> anyhow::Result<()> {
    use game::inventory::Position;
    let items = std::env::temp_dir().join(format!("shop-reselect-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[
          {"template":3033,"name":"Crystal","max_stack":20,"bag_page":"materials","client_material":3033},
          {"template":91,"name":"Salve","max_stack":10,"bag_page":"consumables","client_material":810091}
        ]"#,
    )?;
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        vendor: Some(serde_json::from_str(
            r#"{"town":39,"area":0,"npc":9001,"shop":9010,
            "material_prices":{"810091":{"template":3033,"quantity":3}},
            "purchase_limits":{"810091":{"owner":"account","period":"weekly","limit":2}}}"#,
        )?),
        shared_materials: true,
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(app.resources.items.get(3033)?, 12, Value::Null)
    })?;
    let order = |quantity| {
        let mut body = [810091u32, quantity, 9010, 9001]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect::<Vec<_>>();
        body.extend([0; 5]);
        body
    };
    let balance = |role| -> anyhow::Result<_> {
        let assets = app.db.assets(role)?;
        let quantity = |pos| {
            assets
                .items
                .iter()
                .find(|i| i.position == pos)
                .map_or(0, |i| i.quantity)
        };
        Ok((
            quantity(Position::shared_material(363)?),
            quantity(Position::bag(64)?),
        ))
    };
    let reset = 7 * 86_400 - 7_200;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut recent = crate::replay::RecentRequests::default();
    let paid = recent.dispatch(&app, &mut session, 21, 10, &order(1), reset - 2)?;
    assert_eq!(balance(2)?, (9, 1));

    // 同一连接切换两次。先重放上一角色的旧单，再提交本角色的新单。
    for (slot, seq, now) in [(2u16, 10, reset - 1), (1, 11, reset)] {
        recent.dispatch(&app, &mut session, 7, 20, &[], now)?;
        recent.dispatch(&app, &mut session, 8, 21, &[], now)?;
        if slot == 2 {
            // 选角时忽略的订单，入城后仍可用同一个序号正式购买。
            assert!(
                recent
                    .dispatch(&app, &mut session, 21, 11, &order(1), now)?
                    .is_empty()
            );
        }
        recent.dispatch(&app, &mut session, 4, 22, &slot.to_le_bytes(), now)?;
        let entered = recent.dispatch(&app, &mut session, 666, 23, &[], now)?;
        let before = [app.db.assets(2)?, app.db.assets(3)?];
        let replay = recent.dispatch(&app, &mut session, 21, seq, &order(1), now)?;
        assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
        assert_eq!(replay[1].id, 13);
        assert!(entered.contains(&replay[1]));
        assert_eq!(replay[2].id, 1569);
        assert_eq!(replay[3].id, 14);
        assert_eq!(wire::u16at(&replay[3].body, 3)?, 363);
        assert_eq!(wire::u32at(&replay[3].body, 9)?, balance(slot + 1)?.0);
        assert_eq!([app.db.assets(2)?, app.db.assets(3)?], before);
        if slot == 2 {
            assert_ne!(replay[1], paid[1]);
            assert_eq!(replay[2], paid[2]);
            recent.dispatch(&app, &mut session, 21, 11, &order(1), now)?;
            assert_eq!(balance(3)?, (6, 1));
            assert!(
                recent
                    .dispatch(&app, &mut session, 21, 12, &order(1), now)
                    .is_err()
            );
        } else {
            assert_eq!(replay[2].body, [0; 16]);
            // 同一序号的不同正文仍应按新订单结算。
            let bought = recent.dispatch(&app, &mut session, 21, seq, &order(2), now)?;
            assert_eq!(bought[0].body[0], 1);
            assert_eq!(balance(2)?, (0, 3));
            assert_eq!(balance(3)?, (0, 1));
            let retry = recent.dispatch(&app, &mut session, 21, seq, &order(2), now)?;
            assert_eq!(retry[1..3], bought[1..3]);
            assert_eq!(retry[3], bought[3]);
            assert_eq!(wire::u32at(&retry[3].body, 9)?, 0);
            assert_eq!(balance(2)?, (0, 3));
        }
    }
    Ok(())
}

#[test]
fn sale_replay_after_reselection_keeps_current_inventory() -> anyhow::Result<()> {
    let app = native_asset_app(Some(serde_json::from_str(
        r#"{"town":39,"area":0,"npc":9001,"shop":9010}"#,
    )?));
    for id in [2, 3] {
        app.db.edit_assets(id, 0, |assets, _| {
            assets.grant(app.resources.items.get(10)?, 5, Value::Null)
        })?;
    }
    let sale = |quantity: u32| {
        let mut body = 9001u32.to_le_bytes().to_vec();
        body.extend(9010u32.to_le_bytes());
        body.extend([1, 0, 9, 0]);
        body.extend(quantity.to_le_bytes());
        body.extend(((9 + quantity) * 2).to_le_bytes());
        body
    };
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut recent = crate::replay::RecentRequests::default();
    let order = sale(1);
    let sold = recent.dispatch(&app, &mut session, 22, 10, &order, 0)?;
    assert_eq!(sold[0], wire::shop::sold(2, &[(9, 1)])?);

    // 重选原角色，再换到同一格也有可售物品的另一角色。
    for (slot, id, seq) in [(1u16, 2, 11), (2, 3, 12)] {
        recent.dispatch(&app, &mut session, 7, 20, &[], 1)?;
        recent.dispatch(&app, &mut session, 8, 21, &[], 1)?;
        let ignored = recent.dispatch(&app, &mut session, 22, seq, &order, 1)?;
        assert!(ignored.is_empty());
        assert!(
            recent
                .dispatch(&app, &mut session, 22, 10, &order, 1)?
                .is_empty()
        );
        recent.dispatch(&app, &mut session, 4, 22, &slot.to_le_bytes(), 1)?;
        assert!(
            recent
                .dispatch(&app, &mut session, 22, 10, &order, 1)?
                .is_empty()
        );
        let entered = recent.dispatch(&app, &mut session, 666, 23, &[], 1)?;
        let before = [app.db.assets(2)?, app.db.assets(3)?];
        let replay = recent.dispatch(&app, &mut session, 22, 10, &order, 2)?;
        let after = [app.db.assets(2)?, app.db.assets(3)?];
        let fresh = recent.dispatch(&app, &mut session, 22, seq, &order, 3)?;
        assert_eq!((replay[0].body[0], fresh[0].body[0]), (0, 1));
        assert_eq!(after, before);
        assert_eq!(replay[0], wire::a(22, [0, 19, 0]));
        assert_eq!(replay[1].id, 13);
        assert!(entered.contains(&replay[1]));
        let saved = app.db.assets(id)?;
        let expected = if id == 2 { (4, 3) } else { (2, 4) };
        assert_eq!((saved.gold, saved.items[0].quantity), expected);
    }
    // 同序号但数量不同，按新卖单处理。
    let changed = recent.dispatch(&app, &mut session, 22, 10, &sale(2), 4)?;
    assert_eq!(changed[0], wire::shop::sold(6, &[(9, 2)])?);
    let saved = app.db.assets(3)?;
    assert_eq!((saved.gold, saved.items[0].quantity), (6, 2));
    Ok(())
}

#[test]
fn equipment_batch_sale_preserves_six_items_and_reused_slots_on_retry() -> anyhow::Result<()> {
    use game::inventory::{Assets, Position};
    use wire::{inventory::client_bag_slot, u16at, u32at};

    let mut app = native_asset_app(Some(serde_json::from_str(
        r#"{"town":39,"area":0,"npc":9001,"shop":9010}"#,
    )?));
    app.resources.items.append_debug_items(br#"[{"template":94,"name":"Blade","max_stack":1,
        "equipment_slot":0,"sell_price":8,"client_equipment":{"template":810094,"durability":48}}]"#)?;
    let blade = app.resources.items.get(94)?;
    let keep = [9, 10, 13, 31, 43, 44];
    let slots = [
        64, 27, 48, 37, 54, 63, 29, 42, 60, 46, 61, 50, 52, 38, 41, 57, 49, 56, 45, 53, 59, 47, 62,
        55, 51, 58,
    ];
    let fill = |assets: &mut Assets, places: &[u16]| -> anyhow::Result<()> {
        let start = assets.items.len();
        assets.grant(blade, places.len() as u32, Value::Null)?;
        for (item, &slot) in assets.items[start..].iter_mut().zip(places) {
            item.position = Position::bag(slot - 9)?;
        }
        Ok(())
    };
    let mut expected = app.db.edit_assets(2, 0, |assets, _| {
        fill(assets, &keep)?;
        fill(assets, &slots)
    })?;
    assert_eq!(
        expected.items.iter().filter_map(client_bag_slot).count(),
        32
    );
    let batch = |slots: [u16; 26]| {
        let mut body = 9001u32.to_le_bytes().to_vec();
        body.extend(9010u32.to_le_bytes());
        body.push(26);
        for slot in slots {
            body.push(0);
            body.extend(slot.to_le_bytes());
            body.extend(1u32.to_le_bytes());
            body.extend(((u32::from(slot) + 1) * 2).to_le_bytes());
        }
        body
    };
    let (mut s, _) = crate::tests::login(&app, 11, 1);
    let mut recent = crate::replay::RecentRequests::default();
    let mut invalid = slots;
    invalid[25] = 11;
    let error = recent
        .dispatch(&app, &mut s, 22, 7, &batch(invalid), 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("出售槽为空"));
    assert_eq!(app.db.assets(2)?, expected);

    let order = batch(slots);
    let sold = recent.dispatch(&app, &mut s, 22, 7, &order, 1)?;
    assert_eq!((sold[0].id, sold[1].id), (22, 13));
    let ack = &sold[0].body;
    assert_eq!((order.len(), ack.len()), (295, 191));
    assert_eq!((ack[0], u32at(ack, 1)?, u32at(ack, 5)?), (1, 208, 26));
    for (row, slot) in ack[9..].chunks_exact(7).zip(slots) {
        assert_eq!((row[0], u16at(row, 1)?, u32at(row, 3)?), (0, slot, 1));
    }
    let remaining: Vec<_> = sold[1].body[5..]
        .chunks_exact(203)
        .filter(|row| u32at(row, 2).unwrap() == 810094)
        .map(|row| u16at(row, 0).unwrap())
        .collect();
    assert_eq!(remaining, keep);
    expected
        .items
        .retain(|item| client_bag_slot(item).is_none_or(|slot| keep.contains(&slot)));
    expected.gold = 208;
    expected.revision += 1;
    assert_eq!(app.db.assets(2)?, expected);

    // 全部源格重新放入可售的新实例，旧单不能靠空槽校验偶然被拒。
    let refilled = app
        .db
        .edit_assets(2, expected.revision, |assets, _| fill(assets, &slots))?;
    recent.dispatch(&app, &mut s, 7, 8, &[], 2)?;
    recent.dispatch(&app, &mut s, 8, 9, &[], 2)?;
    recent.dispatch(&app, &mut s, 4, 10, &1u16.to_le_bytes(), 2)?;
    let entered = recent.dispatch(&app, &mut s, 666, 11, &[], 2)?;
    let retry = recent.dispatch(&app, &mut s, 22, 7, &order, 3)?;
    assert_eq!(retry[0], wire::a(22, [0, 19, 0]));
    assert_eq!((retry.len(), retry[1].id), (2, 13));
    assert!(entered.contains(&retry[1]));
    assert_ne!(retry[1], sold[1]);
    assert_eq!(app.db.assets(2)?, refilled);
    Ok(())
}

#[test]
fn player_vendor_transactions_follow_matching_scene_and_refresh_retries() {
    let app = native_asset_app(Some(game::shops::Vendor {
        town: 39,
        area: 0,
        npc: 9001,
        shop: 9010,
        material_prices: Default::default(),
        purchase_limits: Default::default(),
    }));
    trade(&app, 0, json!({"action":"deposit","amount":100})).unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let counts = app
        .dispatch(&mut session, 707, &9001u32.to_le_bytes(), 0)
        .unwrap();
    assert_eq!(
        (counts[0].kind, counts[0].id, counts[0].body.len()),
        (1, 707, 25)
    );
    assert_eq!(counts[0].body[0], 1);
    assert_eq!(counts[0].body[1..], [0; 24]);
    assert!(app.dispatch(&mut session, 707, &[0; 3], 0).is_err());
    let mut requests = crate::replay::RecentRequests::default();
    let mut buy = vec![];
    for field in [810010u32, 3, 9010, 9001] {
        buy.extend(field.to_le_bytes());
    }
    buy.push(0);
    let funded = app.db.assets(2).unwrap();
    let mut wrong_region = session.clone();
    wrong_region.loc.area = 1;
    assert!(app.dispatch(&mut wrong_region, 21, &buy, 0).is_err());
    let mut no_service = session.clone();
    no_service.scene = crate::session::Scene::Gate;
    assert!(
        app.dispatch(&mut no_service, 21, &buy, 0)
            .unwrap()
            .is_empty()
    );
    assert_eq!(
        app.dispatch(&mut no_service, 707, &[0; 4], 0).unwrap(),
        counts
    );
    assert_eq!(app.db.assets(2).unwrap(), funded);
    let mut wrong_vendor = buy.clone();
    wrong_vendor[12] ^= 1;
    assert!(
        requests
            .dispatch(&app, &mut session, 21, 1, &wrong_vendor, 0)
            .is_err()
    );
    // 同一合法城镇、货架和角色，普通世界频道不参与成交资格。
    session.channel = 16;
    let paid = requests
        .dispatch(&app, &mut session, 21, 2, &buy, 0)
        .unwrap();
    assert_eq!(
        (paid[0].body.len(), wire::u32at(&paid[0].body, 1).unwrap()),
        (231, 76)
    );
    assert_eq!(wire::u16at(&paid[0].body, 21).unwrap(), 9);
    assert_eq!(wire::u32at(&paid[0].body, 23).unwrap(), 810010);
    assert_eq!(wire::u32at(&paid[0].body, 27).unwrap(), 3);
    assert_eq!(&paid[0].body[224..], &[0; 7]);
    let mut extended = buy.clone();
    extended.extend([0; 4]);
    let saved = app.db.assets(2).unwrap();
    for offset in 16..21 {
        let mut invalid = extended.clone();
        invalid[offset] = 1;
        assert!(requests.dispatch(&app, &mut session, 21, 2, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2).unwrap(), saved);
    }
    let mut wrong_shelf = extended.clone();
    wrong_shelf[8] ^= 1;
    let mut no_vendor = extended.clone();
    no_vendor[12..16].fill(0);
    for invalid in [wrong_shelf, no_vendor] {
        assert!(requests.dispatch(&app, &mut session, 21, 1, &invalid, 0).is_err());
        assert_eq!(app.db.assets(2).unwrap(), saved);
    }
    let repeated = requests
        .dispatch(&app, &mut session, 21, 2, &extended, 0)
        .unwrap();
    assert_eq!(repeated[0], wire::a(21, [0, 19, 0]));
    assert_eq!(repeated[1], paid[1]);

    let mut sell = vec![];
    sell.extend(9001u32.to_le_bytes());
    sell.extend(9010u32.to_le_bytes());
    sell.extend([1, 0, 9, 0]);
    sell.extend(2u32.to_le_bytes());
    sell.extend(22u32.to_le_bytes());
    session.channel = 17;
    let sold = requests
        .dispatch(&app, &mut session, 22, 3, &sell, 0)
        .unwrap();
    assert_eq!(
        &sold[0].body,
        &[1, 80, 0, 0, 0, 1, 0, 0, 0, 0, 9, 0, 2, 0, 0, 0]
    );
    let late = requests
        .dispatch(&app, &mut session, 22, 3, &sell, 0)
        .unwrap();
    assert_eq!(late[0], wire::a(22, [0, 19, 0]));
    assert_eq!(late[1], sold[1]);
    let assets = app.db.assets(2).unwrap();
    assert_eq!(
        (assets.gold, assets.items[0].quantity, assets.revision),
        (80, 1, 3)
    );
}

#[test]
fn player_vendor_fixed_growth_equipment_commits_gold_and_material_orders() {
    let items = std::env::temp_dir().join(format!("s9a5-shop-growth-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[
            {"template":90,"name":"Token","max_stack":10,"bag_page":"materials","client_material":810090},
            {"template":91,"name":"Blade","max_stack":1,"equipment_slot":0,"minimum_level":111,"buy_price":8,
             "client_equipment":{"template":810091,"durability":48,"fixed_growth":[1,2,3,4],"initial_growth_exp":100}}
        ]"#,
    )
    .unwrap();
    let mut order = [810091u32, 1, 9010, 9001]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    order.extend([0; 5]);
    for by_material in [false, true] {
        let mut vendor: game::shops::Vendor = serde_json::from_str(
            r#"{"town":39,"area":0,"npc":9001,"shop":9010,"purchase_limits":{"810091":2}}"#,
        )
        .unwrap();
        if by_material {
            vendor.material_prices.insert(
                810091,
                resources::quests::milestones::RewardItem {
                    template: 90,
                    quantity: 3,
                },
            );
        }
        let app = App::fixture_from_config(&crate::Config {
            database: ":memory:".into(),
            items: Some(items.clone()),
            vendor: Some(vendor),
            ..Default::default()
        })
        .unwrap();
        let (mut buyer, _) = crate::tests::login(&app, 11, 1);
        let empty = app.db.assets(2).unwrap();
        let error = app.dispatch(&mut buyer, 21, &order, 0).unwrap_err();
        let reason = if by_material {
            "兑换材料不足"
        } else {
            "金币不足"
        };
        assert!(format!("{error:#}").contains(reason));
        assert_eq!(app.db.assets(2).unwrap(), empty);

        let gear = app.resources.items.get(91).unwrap();
        assert!(app.db.get(2).unwrap().level < gear.minimum_level);
        app.db
            .edit_assets(2, empty.revision, |assets, _| {
                assets.credit(100)?;
                assets.grant(app.resources.items.get(90)?, 6, Value::Null)?;
                assets.grant(gear, 1, Value::Null)
            })
            .unwrap();
        let before = app.db.assets(2).unwrap();
        let mut pair = order.clone();
        pair[4] = 2;
        assert!(app.dispatch(&mut buyer, 21, &pair, 0).is_err());
        assert_eq!(app.db.assets(2).unwrap(), before);

        let mut recent = crate::replay::RecentRequests::default();
        let paid = recent.dispatch(&app, &mut buyer, 21, 1, &order, 0).unwrap();
        let (gold, tokens) = if by_material { (100, 3) } else { (92, 6) };
        assert_eq!((paid[0].id, paid[1].id, paid[2].id), (21, 13, 1569));
        assert_eq!(paid[0].body[0], 1);
        assert_eq!(wire::u32at(&paid[0].body, 1).unwrap(), gold);
        let row = &paid[0].body[21..224];
        assert_eq!(wire::u16at(row, 0).unwrap(), 10);
        assert_eq!(wire::u32at(row, 2).unwrap(), 810091);
        assert_eq!(&row[0x9a..0xa2], &[1, 0, 2, 0, 3, 0, 4, 0]);
        assert_eq!(&row[0xa7..0xaf], &100u64.to_le_bytes());
        assert!(paid[1].body[5..].chunks_exact(203).any(|item| item == row));
        assert_eq!(wire::u32at(&paid[2].body, 4).unwrap(), 810091);
        assert_eq!(wire::u32at(&paid[2].body, 8).unwrap(), 1);
        let saved = app.db.assets(2).unwrap();
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(saved.gold, i64::from(gold));
        assert_eq!(saved.vendor_purchases.get(&810091), Some(&1));
        let balance = saved.items.iter().find(|i| i.template == 90).unwrap();
        assert_eq!(balance.quantity, tokens);
        let old = before.items.iter().find(|i| i.template == 91).unwrap();
        assert!(saved.items.contains(old));
        let bought = saved
            .items
            .iter()
            .find(|i| i.template == 91 && i.identity() != old.identity())
            .unwrap();
        assert_eq!(bought.fixed_growth(), Some([1, 2, 3, 4]));
        assert_eq!(bought.growth_exp(), 100);
        let replay = recent.dispatch(&app, &mut buyer, 21, 1, &order, 1).unwrap();
        assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
        assert_eq!(replay[1..], paid[1..]);
        let compact = recent.dispatch(&app, &mut buyer, 21, 1, &order[..17], 1).unwrap();
        assert_eq!(compact, replay);
        assert_eq!(app.db.assets(2).unwrap(), saved);
        let mut wear = charm_move(10, 810091, 3, 12, 0);
        wear[7] = 1;
        assert!(app.dispatch(&mut buyer, 19, &wear, 1).is_err());
        assert_eq!(app.db.assets(2).unwrap(), saved);

        app.db
            .edit_assets(2, saved.revision, |assets, _| {
                assets.grant(
                    gear,
                    u32::from(game::inventory::BAG_EQUIPMENT_PAGE) - 2,
                    Value::Null,
                )
            })
            .unwrap();
        let full = app.db.assets(2).unwrap();
        let error = app.dispatch(&mut buyer, 21, &order, 2).unwrap_err();
        assert!(format!("{error:#}").contains("背包空间不足"));
        assert_eq!(app.db.assets(2).unwrap(), full);
    }
    std::fs::remove_file(items).unwrap();
}

#[test]
fn player_vendor_exchange_frees_small_stacks_only_when_space_is_needed() -> anyhow::Result<()> {
    use game::inventory::Position;
    use wire::{u16at, u32at};

    let items =
        std::env::temp_dir().join(format!("s9a5-exchange-space-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[
            {"template":3033,"name":"Crystal","max_stack":10,"bag_page":"materials","client_material":3033},
            {"template":90,"name":"Filler","max_stack":1,"bag_page":"materials","client_material":810090},
            {"template":91,"name":"Ore","max_stack":1,"bag_page":"materials","client_material":810091}
        ]"#,
    )?;
    let config = crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        shared_materials: true,
        vendor: Some(serde_json::from_str(
            r#"{"town":39,"area":0,"npc":9001,"shop":9010,
                "material_prices":{"810091":{"template":3033,"quantity":2}}}"#,
        )?),
        ..Default::default()
    };
    for full in [false, true] {
        let app = App::fixture_from_config(&config)?;
        let catalog = &app.resources.items;
        let before = app.db.edit_assets(2, 0, |assets, _| {
            // 共享槽 10，普通材料栏按槽序为 10、3、1。
            assets.grant(catalog.get(3033)?, 24, Value::Null)?;
            assets.transfer(catalog, Position::bag(121)?, Position::bag(122)?, 1)?;
            if full {
                assets.grant(catalog.get(90)?, 53, Value::Null)?;
            }
            Ok(())
        })?;
        let (mut buyer, _) = crate::tests::login(&app, 11, 1);
        let mut recent = crate::replay::RecentRequests::default();
        let mut buy = |quantity| {
            let body: Vec<_> = [810091, quantity, 9010, 9001]
                .into_iter()
                .flat_map(u32::to_le_bytes)
                .chain([0])
                .collect();
            recent.dispatch(&app, &mut buyer, 21, 1, &body, 0)
        };
        if full {
            assert!(buy(3).is_err());
            assert_eq!(app.db.assets(2)?, before);
        }
        let paid = buy(2)?;
        let first = if full { 122 } else { 124 };
        let row = &paid[0].body[21..];
        assert_eq!(
            (u16at(row, 0)?, u32at(row, 2)?, u32at(row, 6)?),
            (first, 810091, 1)
        );
        let saved = app.db.assets(2)?;
        assert_eq!(saved.revision, before.revision + 1);
        assert_eq!(saved.account_warehouse, before.account_warehouse);
        assert_eq!(saved.gold, before.gold);
        let (goods, remaining): (Vec<_>, Vec<_>) =
            saved.items.iter().partition(|item| item.template == 91);
        assert_eq!(goods.len(), 2);
        for (item, slot) in goods.iter().zip([first, first + 1]) {
            assert_eq!(
                (item.position, item.quantity),
                (Position::bag(slot - 1)?, 1)
            );
        }
        let mut kept = before.items;
        if full {
            kept.retain(|item| item.template != 3033 || item.quantity == 10);
        } else {
            let large = Position::bag(120)?;
            kept.iter_mut()
                .find(|item| item.position == large)
                .unwrap()
                .quantity = 6;
        }
        assert!(remaining.into_iter().eq(&kept));
        let replay = buy(2)?;
        assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
        assert_eq!(replay[1], paid[1]);
        assert_eq!(app.db.assets(2)?, saved);
    }
    std::fs::remove_file(items)?;
    Ok(())
}

#[test]
fn player_vendor_exchange_rolls_back_material_and_goods_together() {
    let base = std::env::temp_dir().join(format!("s9a5-exchange-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
            {"template":90,"name":"Glass token","max_stack":2,"bag_page":"materials","client_material":810090},
            {"template":91,"name":"Salve","max_stack":20,"bag_page":"consumables","client_material":810091}
        ]"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(game::shops::Vendor {
            town: 39,
            area: 0,
            npc: 9001,
            shop: 9010,
            material_prices: [(
                810091,
                resources::quests::milestones::RewardItem {
                    template: 90,
                    quantity: 3,
                },
            )]
            .into(),
            purchase_limits: [(810091, game::shops::VendorLimit::Cumulative(1))].into(),
        }),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    request(
        &app,
        2,
        0,
        json!({"action":"grant","template":90,"quantity":4}),
    )
    .unwrap();
    let before = app.db.assets(2).unwrap();
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER reject_exchange AFTER INSERT ON character_items
         WHEN NEW.template=91 BEGIN SELECT RAISE(ABORT,'exchange rollback'); END;",
    )
    .unwrap();
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut buy = [810091u32, 1, 9010, 9001]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect::<Vec<_>>();
    buy.extend([0; 5]);
    let mut recent = crate::replay::RecentRequests::default();
    let error = recent
        .dispatch(&app, &mut session, 21, 1, &buy, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("exchange rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    sql.execute_batch("DROP TRIGGER reject_exchange").unwrap();
    let reply = recent.dispatch(&app, &mut session, 21, 1, &buy, 0).unwrap();
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, before.gold);
    assert_eq!(saved.vendor_purchases.get(&810091), Some(&1));
    assert_eq!(saved.items.len(), 3);
    for template in [90, 91] {
        let item = saved
            .items
            .iter()
            .find(|item| item.template == template)
            .unwrap();
        assert_eq!(item.quantity, 1);
    }
    let replay = recent.dispatch(&app, &mut session, 21, 1, &buy, 0).unwrap();
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[1], reply[1]);
    assert_eq!(reply[2].id, 1569);
    assert_eq!(wire::u32at(&reply[2].body, 0).unwrap(), 1);
    assert_eq!(wire::u32at(&reply[2].body, 4).unwrap(), 810091);
    assert_eq!(wire::u32at(&reply[2].body, 8).unwrap(), 1);
    assert_eq!(replay[2], reply[2]);
    let error = recent
        .dispatch(&app, &mut session, 21, 2, &buy, 0)
        .unwrap_err();
    assert!(format!("{error:#}").contains("角色限购"));
    assert_eq!(app.db.assets(2).unwrap(), saved);
    drop(app);
    drop(sql);
    let app = App::fixture_from_config(&config).unwrap();
    assert_eq!(app.db.assets(2).unwrap(), saved);
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let counts = app.dispatch(&mut session, 707, &[0; 4], 1).unwrap();
    assert_eq!(counts[0].body.len(), 33);
    assert_eq!(wire::u32at(&counts[0].body, 1).unwrap(), 1);
    assert_eq!(wire::u32at(&counts[0].body, 5).unwrap(), 810091);
    assert_eq!(wire::u32at(&counts[0].body, 9).unwrap(), 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    assert_eq!(
        app.dispatch(&mut other, 707, &[0; 4], 1).unwrap()[0]
            .body
            .len(),
        25
    );
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn player_vendor_weekly_exchange_shares_materials_and_counts_across_characters() {
    use game::inventory::Position;

    let reset = 7 * 86_400 - 7_200;
    let base = std::env::temp_dir().join(format!("s9a5-weekly-vendor-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[
            {"template":3033,"name":"Crystal","max_stack":20,"bag_page":"materials","client_material":3033},
            {"template":91,"name":"Salve","max_stack":20,"bag_page":"consumables","client_material":810091}
        ]"#,
    )
    .unwrap();
    let vendor = serde_json::from_str(
        r#"{"town":39,"area":0,"npc":9001,"shop":9010,
        "material_prices":{"810091":{"template":3033,"quantity":3}},
        "purchase_limits":{"810091":{"owner":"account","period":"weekly","limit":2}}}"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(vendor),
        shared_materials: true,
        ..Default::default()
    })
    .unwrap();
    let shared = Position::shared_material(363).unwrap();
    let private = Position::bag(120).unwrap();
    let crystal = app.resources.items.get(3033).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            assets.grant(crystal, 6, Value::Null)?;
            assets.transfer(&app.resources.items, shared, private, 1)
        })
        .unwrap();
    // 模拟已到期的旧存档行，核对可用余额不含该行。
    let sql = rusqlite::Connection::open(&database).unwrap();
    assert_eq!(
        sql.execute(
            "UPDATE character_items SET metadata=json_object('quest_expires_at',1)
             WHERE character_id=2 AND container=0 AND slot=120 AND template=3033",
            [],
        )
        .unwrap(),
        1
    );
    drop(sql);
    let order = |quantity| {
        let mut body = [810091u32, quantity, 9010, 9001]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect::<Vec<_>>();
        body.push(0);
        body
    };
    let count = |session: &mut crate::session::Session, at| {
        let reply = app.dispatch(session, 707, &[0; 4], at).unwrap();
        let body = &reply[0].body;
        assert_eq!(wire::u32at(body, 1).unwrap(), 0);
        assert_eq!(wire::u32at(body, 9).unwrap(), 1);
        assert_eq!(wire::u32at(body, 13).unwrap(), 810091);
        wire::u32at(body, 17).unwrap()
    };
    let (mut buyer, _) = crate::tests::login(&app, 11, 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    let mut recent = crate::replay::RecentRequests::default();
    let mut other_recent = crate::replay::RecentRequests::default();
    let quantity = |assets: &game::inventory::Assets, position| {
        assets
            .items
            .iter()
            .find(|item| item.position == position)
            .map_or(0, |item| item.quantity)
    };
    let before = app.db.assets(2).unwrap();
    assert_eq!(
        (quantity(&before, shared), quantity(&before, private)),
        (5, 0)
    );
    let error = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), reset - 1)
        .unwrap_err();
    assert!(format!("{error:#}").contains("兑换材料不足"));
    assert_eq!(app.db.assets(2).unwrap(), before);

    // 共享槽补满至 20，私有堆 2，首单共扣 6。
    let funded = app
        .db
        .edit_assets(2, before.revision, |assets, _| {
            assets.grant(crystal, 17, Value::Null)
        })
        .unwrap();
    assert_eq!(
        (quantity(&funded, shared), quantity(&funded, private)),
        (20, 2)
    );
    let paid = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), reset - 1)
        .unwrap();
    assert_eq!(wire::u32at(&paid[0].body, 27).unwrap(), 2);
    assert_eq!((paid[2].id, paid[3].id), (1569, 14));
    assert_eq!(wire::u16at(&paid[3].body, 3).unwrap(), 363);
    assert_eq!(wire::u32at(&paid[3].body, 9).unwrap(), 16);
    let saved = app.db.assets(2).unwrap();
    assert_eq!(saved.gold, funded.gold);
    assert_eq!(
        (quantity(&saved, shared), quantity(&saved, private)),
        (16, 0)
    );
    let goods = Position::bag(64).unwrap();
    assert_eq!(quantity(&saved, goods), 2);
    assert_eq!(count(&mut other, reset - 1), 2);
    assert!(app.dispatch(&mut other, 21, &order(1), reset - 1).is_err());

    let replay = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), reset)
        .unwrap();
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[1], paid[1]);
    assert_eq!(replay[2].body, [0; 16]);
    assert_eq!(replay[3], paid[3]);
    assert_eq!(app.db.assets(2).unwrap(), saved);
    other_recent
        .dispatch(&app, &mut other, 21, 2, &order(1), reset)
        .unwrap();
    assert_eq!(count(&mut buyer, reset), 1);
    assert_eq!(count(&mut buyer, reset - 1), 1);
    let second = app.db.assets(3).unwrap();
    assert_eq!(
        (quantity(&second, shared), quantity(&second, goods)),
        (13, 1)
    );
    let current = app.db.assets(2).unwrap();
    let late = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), reset)
        .unwrap();
    assert_eq!(late[0], wire::a(21, [0, 19, 0]));
    assert_eq!(late[3].id, 14);
    assert_eq!(wire::u16at(&late[3].body, 3).unwrap(), 363);
    assert_eq!(wire::u32at(&late[3].body, 9).unwrap(), 13);
    assert_eq!(app.db.assets(2).unwrap(), current);
    assert!(app.dispatch(&mut buyer, 21, &order(2), reset - 1).is_err());
    assert_eq!(app.db.assets(3).unwrap(), second);
    app.dispatch(&mut buyer, 21, &order(1), reset - 1).unwrap();
    assert_eq!(count(&mut other, reset), 2);
    let full = app.db.assets(3).unwrap();
    assert_eq!(quantity(&full, shared), 10);
    assert!(app.dispatch(&mut other, 21, &order(1), reset).is_err());
    assert_eq!(app.db.assets(3).unwrap(), full);
    drop(app);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn player_vendor_account_daily_limits_share_usage_and_reset_at_business_day() {
    let now = 86_400 - 7_200;
    let base = std::env::temp_dir().join(format!("s9a5-daily-vendor-{}", std::process::id()));
    let items = base.with_extension("json");
    let database = base.with_extension("sqlite");
    std::fs::write(
        &items,
        br#"[{"template":10,"name":"Glass beads","max_stack":20,"client_material":810010,"buy_price":8}]"#,
    ).unwrap();
    let vendor: game::shops::Vendor = serde_json::from_str(
        r#"{"town":39,"area":0,"npc":9001,"shop":9010,
        "purchase_limits":{"810010":{"owner":"account","period":"daily","limit":2}}}"#,
    )
    .unwrap();
    let config = crate::Config {
        database: database.clone(),
        items: Some(items.clone()),
        vendor: Some(vendor),
        ..Default::default()
    };
    let app = App::fixture_from_config(&config).unwrap();
    for role in [2, 3] {
        app.db
            .edit_assets(role, 0, |assets, _| assets.credit(100))
            .unwrap();
    }
    let order = |quantity| {
        let mut request: Vec<u8> = [810010, quantity, 9010, 9001]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect();
        request.push(0);
        request
    };
    let (mut buyer, _) = crate::tests::login(&app, 11, 1);
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    let sql = rusqlite::Connection::open(&database).unwrap();
    sql.execute_batch(
        "CREATE TRIGGER fail_account_bill AFTER UPDATE ON account_warehouse
         BEGIN SELECT RAISE(ABORT,'account purchase rollback'); END;",
    )
    .unwrap();
    let before = app.db.assets(2).unwrap();
    let error = app
        .dispatch(&mut buyer, 21, &order(2), now - 1)
        .unwrap_err();
    assert!(format!("{error:#}").contains("account purchase rollback"));
    assert_eq!(app.db.assets(2).unwrap(), before);
    assert!(app.db.assets(3).unwrap().account_purchase_counts.is_empty());
    sql.execute_batch("DROP TRIGGER fail_account_bill").unwrap();
    let mut recent = crate::replay::RecentRequests::default();
    recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), now - 1)
        .unwrap();
    assert!(app.dispatch(&mut other, 21, &order(1), now - 1).is_err());
    let counts = app.dispatch(&mut other, 707, &[0; 4], now - 1).unwrap();
    assert_eq!(wire::u32at(&counts[0].body, 1).unwrap(), 0);
    assert_eq!(wire::u32at(&counts[0].body, 9).unwrap(), 1);
    assert_eq!(wire::u32at(&counts[0].body, 13).unwrap(), 810010);
    assert_eq!(wire::u32at(&counts[0].body, 17).unwrap(), 2);
    assert_eq!(app.db.assets(3).unwrap().gold, 100);
    let replay = recent
        .dispatch(&app, &mut buyer, 21, 1, &order(2), now)
        .unwrap();
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[2].body, [0; 16]);
    assert_eq!(app.db.assets(2).unwrap().gold, 84);
    drop(app);

    let app = App::fixture_from_config(&config).unwrap();
    let (mut other, _) = crate::tests::login(&app, 11, 2);
    assert_eq!(
        app.dispatch(&mut other, 707, &[0; 4], now).unwrap()[0]
            .body
            .len(),
        25
    );
    app.dispatch(&mut other, 21, &order(1), now).unwrap();
    assert!(app.dispatch(&mut other, 21, &order(2), now).is_err());
    assert!(app.dispatch(&mut other, 21, &order(2), now - 1).is_err());
    assert_eq!(app.db.assets(3).unwrap().gold, 92);
    use game::shops::PurchasePeriod::Weekly;
    assert_eq!(Weekly.starts_at(7 * 86_400 - 7_201), 0);
    assert_eq!(Weekly.starts_at(7 * 86_400 - 7_200), 1);
    drop(app);
    drop(sql);
    std::fs::remove_file(database).unwrap();
    std::fs::remove_file(items).unwrap();
}

#[test]
fn vendor_shared_material_exchange_retry_refreshes_both_current_slots() -> anyhow::Result<()> {
    use game::inventory::Position;

    let items = std::env::temp_dir().join(format!(
        "s9a5-shop-shared-retry-{}.json",
        std::process::id()
    ));
    std::fs::write(
        &items,
        br#"[
        {"template":3033,"name":"Crystal A","max_stack":20,"bag_page":"materials","client_material":3033},
        {"template":3034,"name":"Crystal B","max_stack":20,"bag_page":"materials","client_material":3034}
    ]"#,
    )?;
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        vendor: Some(serde_json::from_str(
            r#"{"town":39,"area":0,"npc":9001,"shop":9010,
            "material_prices":{"3034":{"template":3033,"quantity":2}}}"#,
        )?),
        shared_materials: true,
        ..Default::default()
    })?;
    std::fs::remove_file(items)?;
    let catalog = &app.resources.items;
    app.db.edit_assets(2, 0, |assets, _| {
        assets.grant(catalog.get(3033)?, 4, Value::Null)
    })?;
    let (mut session, _) = crate::tests::login(&app, 11, 1);
    let mut order: Vec<u8> = [3034u32, 2, 9010, 9001]
        .into_iter()
        .flat_map(u32::to_le_bytes)
        .collect();
    order.push(0);
    let mut recent = crate::replay::RecentRequests::default();
    let paid = recent.dispatch(&app, &mut session, 21, 1, &order, 0)?;
    assert_eq!(paid[0].body[0], 1);
    let saved = app.db.assets(2)?;
    let update = |slot, assets: &game::inventory::Assets| {
        wire::inventory::bag_slot_update(slot, Position::shared_material(slot)?, assets, catalog)
    };
    assert_eq!(paid[2], update(363, &saved)?);
    assert_eq!(paid[3], update(364, &saved)?);
    let current = app.db.edit_assets(2, saved.revision, |assets, _| {
        assets.grant(catalog.get(3034)?, 1, Value::Null)
    })?;
    let replay = recent.dispatch(&app, &mut session, 21, 1, &order, 1)?;
    assert_eq!(replay[0], wire::a(21, [0, 19, 0]));
    assert_eq!(replay[2], paid[2]);
    assert_eq!(wire::u32at(&replay[2].body, 9)?, 0);
    assert_eq!(replay[3], update(364, &current)?);
    assert_eq!(wire::u32at(&replay[3].body, 9)?, 3);
    assert_eq!(app.db.assets(2)?, current);
    Ok(())
}

#[test]
fn player_vendor_mixed_sale_keeps_emblem_slots_and_credits_once() {
    use game::inventory::{Position, TradeLockAction};

    let items = std::env::temp_dir().join(format!("s9a5-shop-emblems-{}.json", std::process::id()));
    std::fs::write(
        &items,
        br#"[
            {"template":90,"name":"Token","max_stack":10,"bag_page":"materials","client_material":810090,"sell_price":2},
            {"template":91,"name":"Emblem","max_stack":3,"bag_page":"emblems","client_material":810091,
             "socket_material":{"mask":4},"sell_price":5},
            {"template":92,"name":"Keepsake","max_stack":10,"bag_page":"materials","client_material":810092},
            {"template":93,"name":"Letter","max_stack":10,"bag_page":"quest","client_material":810093,"sell_price":1},
            {"template":94,"name":"Blade","max_stack":1,"equipment_slot":0,"sell_price":8,
             "client_equipment":{"template":810094,"durability":48}}
        ]"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        items: Some(items.clone()),
        vendor: Some(
            serde_json::from_str(r#"{"town":39,"area":0,"npc":9001,"shop":9010}"#).unwrap(),
        ),
        ..Default::default()
    })
    .unwrap();
    std::fs::remove_file(items).unwrap();
    app.db
        .edit_assets(2, 0, |assets, _| {
            let catalog = &app.resources.items;
            assets.credit(i64::from(u32::MAX) - 12)?;
            for (template, quantity) in [(90, 2), (91, 72 * 3), (92, 1), (93, 1), (94, 1)] {
                assets.grant(catalog.get(template)?, quantity, Value::Null)?;
            }
            assets.change_trade_lock(catalog, Position::bag(0)?, TradeLockAction::Lock, 0)?;
            Ok(())
        })
        .unwrap();
    let (mut seller, _) = crate::tests::login(&app, 11, 1);
    let mut recent = crate::replay::RecentRequests::default();
    let batch = |last_slot, last_quantity| {
        let mut body = 9001u32.to_le_bytes().to_vec();
        body.extend(9010u32.to_le_bytes());
        body.push(3);
        for (slot, quantity) in [(121u16, 1u32), (289, 1), (last_slot, last_quantity)] {
            body.push(0);
            body.extend(slot.to_le_bytes());
            body.extend(quantity.to_le_bytes());
            body.extend(((u32::from(slot) + quantity) * 2).to_le_bytes());
        }
        body
    };
    let before = app.db.assets(2).unwrap();
    for (slot, quantity, reason) in [
        (360, 4, "出售数量超出库存"),
        (360, 2, "金币余额超出上限"),
        (122, 1, "商店不收购此物品"),
        (177, 1, "任务道具不可出售"),
        (9, 1, "交易保护中的物品不可出售"),
    ] {
        let error = recent
            .dispatch(&app, &mut seller, 22, 7, &batch(slot, quantity), 0)
            .unwrap_err();
        assert!(format!("{error:#}").contains(reason), "{error:#}");
        assert_eq!(app.db.assets(2).unwrap(), before);
    }
    let order = batch(360, 1);
    let sold = recent
        .dispatch(&app, &mut seller, 22, 7, &order, 0)
        .unwrap();
    assert_eq!((sold[0].id, sold[1].id), (22, 13));
    let ack = &sold[0].body;
    assert_eq!(ack[0], 1);
    assert_eq!(wire::u32at(ack, 1).unwrap(), u32::MAX);
    assert_eq!(wire::u32at(ack, 5).unwrap(), 3);
    for (index, slot) in [121, 289, 360].into_iter().enumerate() {
        assert_eq!(wire::u16at(ack, 10 + index * 7).unwrap(), slot);
        assert_eq!(wire::u32at(ack, 12 + index * 7).unwrap(), 1);
    }
    let mut expected = before;
    expected.gold = i64::from(u32::MAX);
    expected.revision += 1;
    for slot in [120, 288, 359] {
        let position = Position::bag(slot).unwrap();
        expected
            .items
            .iter_mut()
            .find(|i| i.position == position)
            .unwrap()
            .quantity -= 1;
    }
    assert_eq!(app.db.assets(2).unwrap(), expected);
    let replay = recent
        .dispatch(&app, &mut seller, 22, 7, &order, 1)
        .unwrap();
    assert_eq!(replay[0], wire::a(22, [0, 19, 0]));
    assert_eq!(replay[1], sold[1]);
    assert_eq!(app.db.assets(2).unwrap(), expected);
}

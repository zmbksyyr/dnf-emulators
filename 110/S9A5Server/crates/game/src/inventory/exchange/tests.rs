use super::*;

fn items() -> Result<ItemCatalog> {
    ItemCatalog::parse(br#"[
        {"template":901,"name":"Ore","max_stack":10,"bag_page":"materials","client_material":901,"free_transfer":true},
        {"template":902,"name":"Wood","max_stack":10,"bag_page":"materials","client_material":902,"free_transfer":true},
        {"template":903,"name":"Bound","max_stack":10,"bag_page":"materials","client_material":903,"account_warehouse_allowed":true},
        {"template":904,"name":"Shared","max_stack":10,"bag_page":"materials","client_material":3033,"free_transfer":true},
        {"template":905,"name":"Potion","max_stack":10,"bag_page":"consumables","client_material":905,"free_transfer":true}
    ]"#)
}

fn bag(catalog: &ItemCatalog, character: u16, template: u32, quantity: u32) -> Result<Assets> {
    let mut assets = Assets {
        character,
        revision: 5,
        gold: 20,
        revival_coins: 0,
        warehouse_capacity: 8,
        account_warehouse: Default::default(),
        items: Vec::new(),
        cooldowns: Default::default(),
        vendor_purchases: Default::default(),
        character_purchase_counts: Default::default(),
        account_purchase_counts: Default::default(),
        shared_materials: false,
        next_item_id: 1,
    };
    assets.grant(catalog.get(template)?, quantity, Value::Null)?;
    Ok(assets)
}

#[test]
fn partial_exchange_preserves_source_and_merges_only_into_ordinary_stacks() -> Result<()> {
    let catalog = items()?;
    let mut a = bag(&catalog, 1, 901, 8)?;
    let mut b = bag(&catalog, 2, 905, 7)?;
    // 从本账号另一角色的金库取出的实物仍保留原始身份。
    a.items[0].origin_character = 3;
    a.items[0].trade_lock_until = Some(100);
    assert!(a.offer_stack(&catalog, 120, 3, 99).is_err());
    b.grant(catalog.get(901)?, 18, Value::Null)?;
    b.items[1].quantity = 5;
    b.items[1].trade_lock_until = Some(0);
    let offers = [a.offer_stack(&catalog, 120, 3, 100)?, b.offer_stack(&catalog, 64, 2, 100)?];
    let [left, right] = exchange_stacks(&catalog, [&a, &b], offers, 100)?;
    // 投影和重开均按背包槽位排序，消耗品槽在原材料槽之前。
    assert_eq!(left.items.len(), 2);
    let potion = &left.items[0];
    let ore = &left.items[1];
    assert_eq!((potion.position, potion.template, potion.quantity), (Position::bag(64)?, 905, 2));
    assert_eq!(potion.identity(), (1, 2));
    assert_eq!((ore.position, ore.identity()), (Position::bag(120)?, (3, 1)));
    assert_eq!((ore.quantity, ore.trade_lock_until), (5, None));
    assert_eq!(right.items[0].quantity, 5);
    assert_eq!(right.items[1], b.items[1]);
    assert_eq!(right.items[2].quantity, 10);
    assert_eq!((right.items[3].identity(), right.items[3].quantity), ((2, 4), 1));
    assert_eq!((left.gold, right.gold), (a.gold, b.gold));
    Ok(())
}

#[test]
fn incoming_stacks_only_merge_after_the_receivers_lock_expires() -> Result<()> {
    let catalog = items()?;
    let sender = bag(&catalog, 1, 901, 1)?;
    let mut receiver = bag(&catalog, 2, 901, BAG_MATERIAL_SLOTS.len() as u32 * 10)?;
    receiver.items[0].quantity = 9;
    receiver.items[1].template = 902; // 只换出一件，不能靠腾格接收。
    receiver.items[2].trade_lock_until = Some(1); // 已满，未接收的堆保持原样。
    let offers = [
        sender.offer_stack(&catalog, 120, 1, 100)?,
        receiver.offer_stack(&catalog, 121, 1, 100)?,
    ];
    for until in [0, 101, 100, 99] {
        receiver.items[0].trade_lock_until = Some(until);
        assert!(receiver.clone().grant(catalog.get(901)?, 1, Value::Null).is_err());
        let swapped = exchange_stacks(&catalog, [&sender, &receiver], offers, 100);
        let mut received = receiver.clone();
        let claim = received.receive_escrow(&catalog, sender.items[0].clone(), 100);
        if until == 0 || until > 100 {
            assert!(swapped.is_err() && claim.is_err());
            assert_eq!(received, receiver);
            continue;
        }
        claim?;
        let mut expected = receiver.clone();
        expected.items[0].quantity = 10;
        expected.items[0].trade_lock_until = None;
        assert_eq!(received, expected);
        expected.items[1].quantity -= 1;
        assert_eq!(swapped?[1], expected);
    }
    Ok(())
}

#[test]
fn full_bags_swap_only_after_both_debits_and_roll_back_late_failure() -> Result<()> {
    let catalog = items()?;
    let full = BAG_MATERIAL_SLOTS.len() as u32 * 10;
    let a = bag(&catalog, 1, 901, full)?;
    let b = bag(&catalog, 2, 902, full)?;
    let original = [a.clone(), b.clone()];
    let first = a.offer_stack(&catalog, 120, 10, 1)?;
    let partial = b.offer_stack(&catalog, 120, 9, 1)?;
    assert!(exchange_stacks(&catalog, [&a, &b], [first, partial], 1).is_err());
    assert_eq!([&a, &b], original.each_ref());
    let second = b.offer_stack(&catalog, 120, 10, 1)?;
    let next = exchange_stacks(&catalog, [&a, &b], [first, second], 1)?;
    for ((assets, expected), incoming) in next.iter().zip([902, 901]).zip([second, first]) {
        let slot = Position::bag(120)?;
        let item = assets.items.iter().find(|item| item.position == slot).unwrap();
        assert_eq!(assets.items.len(), BAG_MATERIAL_SLOTS.len());
        assert_eq!((item.template, item.quantity), (expected, 10));
        assert_eq!(item.identity(), (incoming.origin_character, incoming.id));
        assert_eq!(assets.next_item_id, a.next_item_id);
    }
    Ok(())
}

#[test]
fn same_template_exchange_rechecks_owner_identity_revision_and_quantity() -> Result<()> {
    let catalog = items()?;
    let a = bag(&catalog, 1, 901, 8)?;
    let b = bag(&catalog, 2, 901, 4)?;
    let first = a.offer_stack(&catalog, 120, 5, 1)?;
    let second = b.offer_stack(&catalog, 120, 1, 1)?;
    let swap = |left: &Assets, right: &Assets| {
        exchange_stacks(&catalog, [left, right], [first, second], 1)
    };
    let next = swap(&a, &b)?;
    assert_eq!(next.each_ref().map(|s| (s.items.len(), s.items[0].quantity)), [(1, 4), (1, 8)]);
    assert!(swap(&a, &a).is_err());
    assert!(swap(&b, &a).is_err());
    let mut changed = a.clone();
    changed.revision += 1;
    assert!(swap(&changed, &b).is_err());
    for edit in [
        (|i: &mut Item| i.id += 1) as fn(&mut Item),
        |i| i.origin_character += 1,
        |i| i.quantity -= 1,
        |i| i.template = 902,
        |i| i.position.slot += 1,
        |i| i.position.container = Container::AccountWarehouse,
        |i| i.metadata = serde_json::json!({"bound":true}),
        |i| i.durability = Some(1),
        |i| i.sort_locked = true,
        |i| i.trade_lock_until = Some(0),
        |i| i.trade_lock_until = Some(2),
    ] {
        let mut invalid = a.clone();
        edit(&mut invalid.items[0]);
        assert!(swap(&invalid, &b).is_err());
    }
    Ok(())
}

#[test]
fn refuses_invalid_pages_bound_stacks_and_shared_storage_on_either_side() -> Result<()> {
    let catalog = items()?;
    let bound = bag(&catalog, 1, 903, 6)?;
    assert!(bound.offer_stack(&catalog, 120, 1, 0).is_err());
    let mut a = bag(&catalog, 1, 904, 6)?;
    let mut b = bag(&catalog, 2, 901, 8)?;
    for quantity in [0, 7] {
        assert!(a.offer_stack(&catalog, 120, quantity, 0).is_err());
    }
    let offers = [a.offer_stack(&catalog, 120, 1, 0)?, b.offer_stack(&catalog, 120, 1, 0)?];
    b.shared_materials = true;
    assert!(exchange_stacks(&catalog, [&a, &b], offers, 0).is_err());
    a.shared_materials = true;
    assert!(a.offer_stack(&catalog, 120, 1, 0).is_err());
    a.shared_materials = false;
    a.items[0].position = Position::bag(64)?;
    assert!(a.offer_stack(&catalog, 64, 1, 0).is_err());
    Ok(())
}

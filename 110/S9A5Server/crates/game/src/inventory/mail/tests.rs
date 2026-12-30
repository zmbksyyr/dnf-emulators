use super::*;

fn assets(character: u16) -> Assets {
    Assets {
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
    }
}

#[test]
fn mail_keeps_stack_escrow_and_debug_equipment_denial() -> Result<()> {
    let catalog = ItemCatalog::parse(br#"[
        {"template":901,"name":"Ore","max_stack":10,"bag_page":"materials","client_material":901,"free_transfer":true},
        {"template":902,"name":"Coat","max_stack":1,"equipment_slot":2,"client_equipment":{"template":902,"durability":60}}
    ]"#)?;
    let mut sender = assets(1);
    sender.grant(catalog.get(901)?, 8, Value::Null)?;
    sender.items[0].trade_lock_until = Some(100);
    assert!(sender.offer_mail(&catalog, 120, 3, 99).is_err());
    let offer = sender.offer_mail(&catalog, 120, 3, 100)?;
    assert_eq!(offer, sender.offer_stack(&catalog, 120, 3, 100)?);
    let mut original = sender.clone();
    let parcel = sender.escrow_mail(&catalog, offer, 100)?;
    assert_eq!(parcel, original.escrow_stack(&catalog, offer, 100)?);
    assert_eq!(sender, original);
    let mut receiver = assets(2);
    receiver.grant(catalog.get(901)?, 9, Value::Null)?;
    let mut original = receiver.clone();
    receiver.receive_mail(&catalog, parcel.clone(), 100)?;
    original.receive_escrow(&catalog, parcel, 100)?;
    assert_eq!(receiver, original);

    let definition = catalog.get(902)?;
    assert!(definition.ordinary_shop_equipment() && !definition.mailable_equipment());
    sender.grant(definition, 1, Value::Null)?;
    let equipment = sender.items.iter().find(|item| item.template == 902).unwrap();
    assert!(equipment.validate_mail_equipment(definition, 100).is_err());
    assert!(sender.offer_mail(&catalog, equipment.position.slot, 1, 100).is_err());
    let before = receiver.clone();
    assert!(receiver.receive_mail(&catalog, equipment.clone(), 100).is_err());
    assert_eq!(receiver, before);
    Ok(())
}

#[test]
#[ignore = "需要本版原生装备目录"]
fn v50_mail_equipment_moves_original_and_rejects_invalid_instances() -> Result<()> {
    use resources::pvf::Archive;

    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let mut catalog = ItemCatalog::default();
    catalog.merge_from_pvf(&mut archive)?;
    let now = 100;
    for (template, durability) in [(31062, Some(12)), (400070176, None)] {
        let definition = catalog.get(template)?;
        assert!(definition.mailable_equipment());
        let mut sender = assets(1);
        sender.grant(definition, 1, Value::Null)?;
        sender.items[0].origin_character = 3;
        sender.items[0].durability = durability;
        sender.items[0].trade_lock_until = Some(now);
        assert!(sender.offer_mail(&catalog, 0, 1, now - 1).is_err());
        assert!(sender.offer_stack(&catalog, 0, 1, now).is_err());
        assert!(sender.offer_mail(&catalog, 0, 2, now).is_err());
        assert!(sender.offer_mail(&catalog, 0, 0, now).is_err());
        let offer = sender.offer_mail(&catalog, 0, 1, now)?;
        let before = sender.clone();
        assert!(sender.escrow_stack(&catalog, offer, now).is_err());
        assert_eq!(sender, before);
        // 无论属性、位置还是来源不符，都不能重用原报价或作为完整托管领取。
        for edit in [
            (|i: &mut Item| i.origin_character = 0) as fn(&mut Item),
            |i| i.id = 0,
            |i| i.quantity = 2,
            |i| i.position.slot = BAG_EQUIPMENT_PAGE,
            |i| i.position.container = Container::Worn,
            |i| i.metadata = serde_json::json!({"bound": true}),
            |i| i.metadata = serde_json::json!({}),
            |i| i.sort_locked = true,
            |i| i.trade_lock_until = Some(0),
            |i| i.trade_lock_until = Some(101),
            |i| i.durability = Some(u16::MAX),
        ] {
            let mut invalid = sender.clone();
            edit(&mut invalid.items[0]);
            let before = invalid.clone();
            assert!(invalid.escrow_mail(&catalog, offer, now).is_err());
            assert_eq!(invalid, before);
            let mut receiver = assets(2);
            let before = receiver.clone();
            assert!(receiver.receive_mail(&catalog, invalid.items[0].clone(), now).is_err());
            assert_eq!(receiver, before);
        }
        let mut stale = sender.clone();
        stale.revision += 1;
        let before = stale.clone();
        assert!(stale.escrow_mail(&catalog, offer, now).is_err());
        assert_eq!(stale, before);
        let mut original = sender.items[0].clone();
        original.trade_lock_until = None;
        let parcel = sender.escrow_mail(&catalog, offer, now)?;
        assert_eq!(parcel, original);
        assert!(sender.items.is_empty());
        assert_eq!(sender.next_item_id, 2);
        assert!(sender.escrow_mail(&catalog, offer, now).is_err());

        let mut receiver = assets(2);
        receiver.grant(definition, u32::from(BAG_EQUIPMENT_PAGE), Value::Null)?;
        let before = receiver.clone();
        assert!(receiver.pay_auction(&catalog, offer, 1).is_err());
        assert!(receiver.receive_escrow(&catalog, parcel.clone(), now).is_err());
        assert!(receiver.receive_mail(&catalog, parcel.clone(), now).unwrap_err().is::<BagFull>());
        assert_eq!(receiver, before);
        receiver.take(7, 1)?;
        receiver.receive_mail(&catalog, parcel.clone(), now)?;
        original.position = Position::bag(7)?;
        assert_eq!(receiver.items[7], original);
        assert_eq!(receiver.next_item_id, before.next_item_id);
        // 即使还有空位也不得再次接收同一实物。
        receiver.take(8, 1)?;
        let before = receiver.clone();
        assert!(receiver.receive_mail(&catalog, parcel, now).is_err());
        assert_eq!(receiver, before);
    }
    let denied = catalog.get(100390990)?;
    assert!(!denied.mailable_equipment());
    Ok(())
}

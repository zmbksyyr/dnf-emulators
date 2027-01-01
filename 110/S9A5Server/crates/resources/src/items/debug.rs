//! Validation of explicitly supplied item definitions.
use super::*;

impl ItemCatalog {
    pub fn parse(bytes: &[u8]) -> Result<Self> {
        Self::parse_with_base(bytes, None)
    }

    pub fn append_debug_items(&mut self, bytes: &[u8]) -> Result<()> {
        let extra = Self::parse_with_base(bytes, Some(self))?;
        let mapping = |item: &ItemDefinition| {
            item.client_material.or(item.client_equipment.map(|gear| gear.template))
        };
        let mut mapped: std::collections::BTreeSet<_> =
            self.definitions().filter_map(mapping).collect();
        for item in extra.definitions() {
            ensure!(!self.0.contains_key(&item.template),
                "调试物品编号 {} 与原生物品重复", item.template);
            if let Some(id) = mapping(item) {
                ensure!(mapped.insert(id), "调试物品的客户端映射 {id} 重复");
            }
        }
        self.0.extend(extra.0);
        Ok(())
    }

    fn parse_with_base(bytes: &[u8], base: Option<&Self>) -> Result<Self> {
        let mut items = BTreeMap::new();
        let mut client_ids = std::collections::BTreeSet::new();
        for mut item in serde_json::from_slice::<Vec<ItemDefinition>>(bytes)? {
            if item.bag_page.is_none()
                && !item.consumable
                && item.use_recipe.is_none()
                && item.rune_color.is_none()
                && !item.guardian_gem
                && item.client_equipment.is_none()
                && item.client_material.and_then(shared_material_slot).is_some()
            {
                item.bag_page = Some(BagPage::Materials);
            }
            ensure!(
                item.template != 0 && !item.name.trim().is_empty() && item.max_stack > 0,
                "物品定义无效，编号 {}",
                item.template
            );
            ensure!(!item.system_mail_single_gift, "系统单件附件需要原生资源许可");
            ensure!(
                !item.free_transfer || (base.is_none() && item.transferable_stack()),
                "只有纯调试目录的普通堆叠物可显式指定自由转移，编号 {}",
                item.template
            );
            ensure!(!item.mail_equipment, "调试物品不能授予原生装备邮寄许可");
            if let Some(slot) = item.equipment_slot {
                ensure!(
                    (slot < 16 || item.is_creature() || item.is_talisman() || item.is_medal())
                        && item.max_stack == 1
                        && !item.consumable,
                    "装备定义无效，编号 {}",
                    item.template
                );
            }
            if let Some(maximum) = item.level_up_ticket_maximum {
                ensure!(
                    maximum.get() >= item.minimum_level
                        && matches!(item.bag_page, Some(BagPage::Consumables))
                        && item.client_material.is_some() && item.equipment_slot.is_none()
                        && !item.consumable && item.use_recipe.is_none()
                        && item.warehouse_ticket.is_none() && item.reinforcement_ticket.is_none()
                        && item.amplification_ticket.is_none() && item.forging_ticket.is_none(),
                    "单级升级券资源无效，编号 {}", item.template
                );
            }
            if let Some(ticket) = &item.warehouse_ticket {
                ensure!(
                    matches!(item.bag_page, Some(BagPage::Consumables))
                        && item.equipment_slot.is_none()
                        && item.client_material.is_some()
                        && ticket.maximum_level >= item.minimum_level
                        && ticket.target_capacity.is_none_or(|target| {
                            target > INITIAL_WAREHOUSE_CAPACITY
                                && WarehouseTicket::valid_capacity(target)
                        }),
                    "个人金库扩容券资源无效"
                );
            }
            for (ticket, maximum) in [
                (&item.reinforcement_ticket, 13),
                (&item.amplification_ticket, 13),
                (&item.forging_ticket, 8),
            ] {
                let Some(ticket) = ticket else { continue };
                ensure!(
                    item.equipment_slot.is_none() && item.client_material.is_some()
                    && matches!(item.bag_page, Some(BagPage::Consumables))
                    && (1..=maximum).contains(&ticket.target_level)
                    && (1..=100).contains(&ticket.success_chance)
                    && ticket.role_maximum.is_none_or(|max| max >= item.minimum_level)
                    && ticket.equipment_levels.is_none_or(|[min, max]| min <= max),
                    "装备打造券定义无效，编号 {}", item.template
                );
            }
            if let Some(book) = &item.dimensional_book {
                ensure!(
                    item.equipment_slot.is_none() && item.client_material.is_some()
                    && matches!(item.bag_page, Some(BagPage::Consumables))
                    && (1..=item.max_stack).contains(&book.count) && book.fixed_attribute <= 4
                    && book.role_maximum.is_none_or(|max| max >= item.minimum_level)
                    && book.equipment_levels.is_none_or(|[min, max]| min <= max),
                    "异次元属性书定义无效，编号 {}", item.template
                );
                ensure!(book.amplification_random.is_empty() || book.valid_random_upgrade(),
                    "随机增幅书定义无效，编号 {}", item.template);
            }
            if let Some(protection) = &item.amplification_protection {
                ensure!(item.equipment_slot.is_none() && item.client_material.is_some()
                    && matches!(item.bag_page, Some(BagPage::Materials))
                    && protection.role_maximum.is_none_or(|max| item.minimum_level <= max)
                    && protection.equipment_levels.is_none_or(|[min, max]| min <= max),
                    "增幅保护定义无效，编号 {}", item.template);
            }
            if let Some(bead) = &item.enchant_bead {
                ensure!(item.equipment_slot.is_none() && item.client_material.is_some()
                    && matches!(item.bag_page, Some(BagPage::Consumables))
                    && bead.card != 0 && !bead.slots.is_empty()
                    && bead.slots.iter().all(|slot| matches!(slot, 0..=11 | 13))
                    && item.minimum_level <= bead.maximum
                    && bead.equipment_levels.is_none_or(|[min, max]| min <= max),
                    "宝珠定义无效，编号 {}", item.template);
            }
            if !item.socket_colors.is_empty() {
                let avatar = item.is_avatar();
                ensure!(item.client_equipment.is_some()
                    && if avatar {
                        item.socket_colors.len() <= 5
                            && item.socket_colors.iter().all(|color| matches!(color, 1 | 2 | 4 | 8 | 16 | 0xffef | 0xffff))
                    } else {
                        item.socket_colors.len() <= 2 && item.equipment_slot.is_some_and(|slot| (2..=11).contains(&slot))
                            && item.socket_colors.iter().all(|color| matches!(color, 1 | 2 | 4 | 8 | 16))
                    },
                    "装备徽章孔定义无效，编号 {}", item.template);
            }
            ensure!(!item.avatar_drill_required || item.is_avatar() && !item.socket_colors.is_empty()
                && item.equipment_slot.is_some_and(|slot| slot <= 7), "装扮打孔部位无效，编号 {}", item.template);
            if let Some(material) = &item.socket_material {
                ensure!(item.client_material.is_some() && item.equipment_slot.is_none()
                    && (material.mask == 0 && matches!(item.bag_page, Some(BagPage::Consumables))
                        || material.mask != 0 && matches!(item.bag_page, Some(BagPage::Emblems)))
                    && (!material.avatar_drill || material.mask == 0)
                    && material.maximum.is_none_or(|max| item.minimum_level <= max),
                    "徽章或打孔装置定义无效，编号 {}", item.template);
            }
            if let Some(rarity) = item.enhancement_fame_rarity {
                ensure!(rarity < 8 && item.equipment_slot.is_some_and(|slot| matches!(slot, 0 | 2..=11 | 13))
                    && item.client_equipment.is_some(), "装备强化名望定义无效，编号 {}", item.template);
            }
            for discount in [item.reinforcement_discount, item.amplification_discount].into_iter().flatten() {
                ensure!((0.0..=100.0).contains(&discount) && item.equipment_slot.is_some(),
                    "装备强化折扣无效，编号 {}", item.template);
            }
            if let Some(options) = item.client_equipment.and_then(|gear| gear.fixed_growth) {
                ensure!(
                    item.equipment_slot.is_some_and(|slot| slot < 14)
                    && options.iter().all(|&value| value != 0),
                    "装备固定词条定义无效，编号 {}", item.template
                );
            }
            ensure!(item.client_equipment.is_none_or(|gear| gear.initial_growth_exp == 0 || gear.fixed_growth.is_some()),
                "装备初始经验缺少词条，编号 {}", item.template);
            ensure!(
                item.buy_price.is_none_or(|price| price > 0)
                    && item.sell_price.is_none_or(|price| price > 0)
                    && match (item.buy_price, item.sell_price) {
                        (Some(buy), Some(sell)) => sell <= buy,
                        _ => true,
                    },
                "物品价格无效，编号 {}",
                item.template
            );
            if let Some(client) = item.client_material {
                ensure!(
                    client > 1
                        && client <= i32::MAX as u32
                        && (item.max_stack > 1
                            || item.rune_color.is_some()
                            || item.guardian_gem
                            || item.bag_page.is_some())
                        && item.max_stack <= i32::MAX as u32
                        && item.equipment_slot.is_none()
                        && client_ids.insert(client),
                    "客户端材料映射无效，编号 {}",
                    item.template
                );
            }
            if let Some(color) = item.rune_color {
                ensure!(
                    (1..=5).contains(&color)
                        && item.client_material.is_some()
                        && item.client_equipment.is_none()
                        && !item.consumable,
                    "符文定义无效，编号 {}",
                    item.template
                );
            }
            if item.guardian_gem {
                ensure!(
                    item.client_material.is_some()
                        && item.client_equipment.is_none()
                        && item.rune_color.is_none()
                        && !item.consumable,
                    "守护珠定义无效，编号 {}",
                    item.template
                );
            }
            ensure!(
                item.bag_page.is_none()
                    || (item.client_material.is_some()
                        && item.rune_color.is_none()
                        && !item.guardian_gem
                        && item.client_equipment.is_none()),
                "道具分页定义无效，编号 {}",
                item.template
            );
            if let Some(equipment) = item.client_equipment {
                let valid_slot = if item.charm {
                    item.equipment_slot.is_none()
                        && equipment.avatar_ability.is_none()
                        && !equipment.creature
                } else if item.is_talisman() || item.is_medal() {
                    !equipment.creature
                        && equipment.avatar_ability.is_none()
                        && equipment.durability == 0
                } else if equipment.creature {
                    equipment.avatar_ability.is_none()
                        && matches!(item.equipment_slot, Some(26..=29))
                        && (item.equipment_slot != Some(26) || equipment.durability == 0)
                } else if equipment.avatar_ability.is_some() {
                    matches!(item.equipment_slot, Some(0..=11)) && equipment.durability == 0
                } else {
                    matches!(item.equipment_slot, Some(0..=13))
                        && (item.equipment_slot == Some(1) || equipment.durability > 0)
                };
                ensure!(
                    equipment.template > 1
                        && equipment.template <= i32::MAX as u32
                        && valid_slot
                        && client_ids.insert(equipment.template),
                    "客户端装备映射无效，编号 {}",
                    item.template
                );
            }
            ensure!(
                !item.avatar_requires_source || (item.is_avatar() && item.max_stack == 1),
                "外观来源只能用于单件装扮，编号 {}",
                item.template
            );
            ensure!(
                !item.bind_on_equip || item.ordinary_shop_equipment(),
                "穿戴绑定仅支持普通装备，编号 {}",
                item.template
            );
            ensure!(
                !item.charm
                    || (item.client_equipment.is_some() && item.max_stack == 1 && !item.consumable),
                "纹章定义无效，编号 {}",
                item.template
            );
            ensure!(
                item.repair.is_none_or(|price| {
                    price.price >= 0
                        && price.rate > 0.0
                        && price.rate <= 1.0
                        && item
                            .client_equipment
                            .is_some_and(|gear| gear.durability > 0)
                }),
                "装备修理价格无效，编号 {}",
                item.template
            );
            let id = item.template;
            ensure!(items.insert(id, item).is_none(), "物品定义重复，编号 {id}");
        }
        let catalog = Self(items, BTreeMap::new(), growth::Curves::default(), BTreeMap::new(), Vec::new());
        for item in catalog.definitions() {
            if let Some(recipe) = &item.use_recipe {
                ensure!(!recipe.scene.guided(), "调试配方不能配置原生引导道具");
                let grant = recipe.reward.as_ref().context("调试道具使用配方缺少产物")?;
                ensure!(recipe.clear_boost.is_none(), "调试配方不能混用原生通关药剂效果");
                let reward = catalog
                    .0
                    .get(&grant.template)
                    .or_else(|| base?.0.get(&grant.template))
                    .with_context(|| format!("未知物品 {}", grant.template))?;
                ensure!(
                    item.consumable
                        && matches!(item.bag_page, Some(BagPage::Consumables))
                        && recipe.maximum_level.is_none_or(|max| max >= item.minimum_level && max > 0)
                        && reward.template != item.template
                        && (matches!(reward.bag_page, Some(BagPage::Materials))
                            || reward.ordinary_shop_equipment())
                        && grant.quantity > 0
                        && recipe.cooldown_group > 0
                        && recipe.cooldown_seconds > 0,
                    "道具使用配方无效，编号 {}",
                    item.template
                );
            }
        }
        Ok(catalog)
    }

}

#[test]
fn level_ticket_requires_a_valid_consumable_page_and_range() {
    use serde_json::json;
    let ticket = json!({"template":61,"name":"Level ticket","max_stack":12,"client_material":61,
        "minimum_level":5,"level_up_ticket_maximum":45,"bag_page":"consumables"});
    let parse = |value| ItemCatalog::parse(&serde_json::to_vec(&[value]).unwrap());
    assert!(parse(ticket.clone()).is_ok());
    for (key, value) in [
        ("minimum_level", json!(46)), ("level_up_ticket_maximum", json!(0)),
        ("equipment_slot", json!(1)), ("client_material", json!(null)),
        ("bag_page", json!("materials")), ("consumable", json!(true)),
    ] {
        let mut invalid = ticket.clone();
        invalid[key] = value;
        assert!(parse(invalid).is_err(), "{key}");
    }
}

#[test]
fn zero_durability_title_keeps_slot_and_repair_checks() -> Result<()> {
    use serde_json::json;

    let mut title = json!({"template":701,"name":"Title","max_stack":1,"equipment_slot":1,
                           "client_equipment":{"template":812701,"durability":0}});
    let parse = |item| ItemCatalog::parse(&serde_json::to_vec(&[item])?);
    let catalog = parse(title.clone())?;
    let item = catalog.get(701)?;
    assert_eq!(item.worn_slot(), Some(1));
    assert_eq!(item.client_equipment.unwrap().durability, 0);
    for (slot, durability) in [(0, 0), (2, 0), (14, 1)] {
        let mut invalid = title.clone();
        invalid["equipment_slot"] = json!(slot);
        invalid["client_equipment"]["durability"] = json!(durability);
        assert!(parse(invalid).is_err(), "{slot}");
    }
    title["repair"] = json!({"grade":1,"price":60,"rate":0.5});
    assert!(parse(title).is_err());
    Ok(())
}

#[test]
fn single_guardian_gem_keeps_dedicated_mapping_checks() -> Result<()> {
    use serde_json::json;

    let gem = json!({"template":681,"name":"Gem","max_stack":1,
                     "client_material":90000,"guardian_gem":true});
    let parse = |item| ItemCatalog::parse(&serde_json::to_vec(&[item])?);
    let mut catalog = parse(gem.clone())?;
    assert!(catalog.get(681)?.guardian_gem);
    for (key, value) in [
        ("guardian_gem", json!(false)),
        ("max_stack", json!(0)),
        ("max_stack", json!(2_147_483_648u32)),
        ("client_material", json!(null)),
        ("client_material", json!(1)),
        ("rune_color", json!(1)),
        ("bag_page", json!("materials")),
        ("consumable", json!(true)),
    ] {
        let mut invalid = gem.clone();
        invalid[key] = value;
        assert!(parse(invalid).is_err(), "{key}");
    }
    let mut duplicate = gem;
    duplicate["template"] = json!(682);
    let extra = serde_json::to_vec(&[duplicate])?;
    assert!(catalog.append_debug_items(&extra).is_err());
    assert!(catalog.get(682).is_err());
    Ok(())
}

#[test]
fn starter_weapon_uses_the_weapon_mapped_to_the_client_template() -> Result<()> {
    let mut catalog = ItemCatalog::parse(br#"[
        {"template":701,"name":"Other","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":702,"durability":18},"personal_warehouse_blocked":true},
        {"template":703,"name":"Blade","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":701,"durability":42},
         "repair":{"grade":3,"price":80,"rate":0.5},
         "bind_on_equip":true,"discard_blocked":true,"account_warehouse_allowed":true},
        {"template":704,"name":"Bow","max_stack":1,"equipment_slot":0,
         "client_equipment":{"template":704,"durability":37},"personal_warehouse_blocked":true},
        {"template":705,"name":"Coat","max_stack":1,"equipment_slot":2,
         "client_equipment":{"template":705,"durability":24},"personal_warehouse_blocked":true}
    ]"#)?;

    // 701 是另一件武器的内部编号，两个分支都应从 703 读取同一把武器。
    for grow in [1, 2] {
        let id = catalog.register_starter_weapon(1, grow, 701)?;
        let item = catalog.get(id)?;
        let gear = item.client_equipment.unwrap();
        assert_eq!((gear.template, gear.durability, item.wear_grow), (701, 42, Some(grow)));
        let repair = item.repair.unwrap();
        assert_eq!((repair.grade, repair.price, repair.rate), (3, 80, 0.5));
        assert!(item.bind_on_equip && item.discard_blocked);
        assert!(!item.personal_warehouse_blocked && item.account_warehouse_allowed);
    }
    let id = catalog.register_starter_weapon(1, 0, 704)?;
    let bow = catalog.get(id)?;
    assert_eq!(bow.client_equipment.unwrap().durability, 37);
    assert!(bow.personal_warehouse_blocked);

    // 703 只有同号的内部记录，705 对应上衣，都没有可继承的武器来源。
    for (grow, client) in [(3, 703), (4, 705)] {
        let id = catalog.register_starter_weapon(1, grow, client)?;
        let item = catalog.get(id)?;
        let gear = item.client_equipment.unwrap();
        assert_eq!((gear.template, gear.durability), (client, 50));
        assert!(item.repair.is_none() && !item.bind_on_equip && !item.discard_blocked);
        assert!(!item.personal_warehouse_blocked && !item.account_warehouse_allowed);
    }
    // 没有原始定义时，后一分支不能复用前一分支生成的默认名称。
    let first = catalog.register_starter_weapon(2, 1, 706)?;
    let second = catalog.register_starter_weapon(2, 2, 706)?;
    assert_ne!(catalog.get(first)?.name, catalog.get(second)?.name);
    Ok(())
}

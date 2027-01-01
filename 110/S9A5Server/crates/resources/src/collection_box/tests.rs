use super::*;

fn text(kind: u8, value: &str) -> Token {
    Token {
        kind,
        value: 0,
        text: Some(value.into()),
    }
}

fn number(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn box_fields(index: i32) -> Vec<Token> {
    vec![
        text(3, "[Collect Box Info]"),
        text(3, "[Index]"),
        number(index),
        text(3, "[UI Back Image]"),
        text(8, "interface2/CollectBox/test.img"),
        number(0),
        text(3, "[Item Position Info]"),
        number(1),
        number(1),
        number(0),
        number(0),
        text(3, "[/Item Position Info]"),
        text(3, "[/Collect Box Info]"),
    ]
}

fn grid_fields(index: i32, cells: &[(i32, i32)]) -> Vec<Token> {
    let mut fields = box_fields(index);
    let mut grid = vec![number(cells.len() as i32), number(1)];
    for &(template, effect) in cells {
        grid.extend([number(template), number(effect)]);
    }
    fields.splice(7..11, grid);
    fields
}

fn item_fields(binding: &str, kind: &str, mode: i32, stack: Option<i32>) -> Vec<Token> {
    let mut tokens = vec![
        text(3, "[attach type]"),
        text(6, binding),
        text(3, "[stackable type]"),
        text(6, kind),
        number(mode),
        text(3, "[minimum level]"),
        number(1),
    ];
    if kind == "[enchant waste]" {
        tokens.extend([text(3, "[monster card id]"), number(3000)]);
    }
    if let Some(stack) = stack {
        tokens.extend([text(3, "[stack limit]"), number(stack)]);
    }
    tokens
}

#[test]
fn collection_box_catalog_requires_unique_indexes_and_complete_ui_records() -> Result<()> {
    let first = box_fields(2);
    let last = box_fields(17);
    let catalog = Catalog::parse(&[last.clone(), first.clone()].concat())?;
    assert_eq!(catalog.indexes(), &BTreeSet::from([2, 17]));
    assert_eq!(catalog.latest(), 17);
    assert!(!catalog.contains(1) && catalog.contains(2));
    assert!(Catalog::parse(&[first.clone(), first.clone()].concat()).is_err());
    for invalid in [
        box_fields(0),
        box_fields(256),
        first[..first.len() - 1].to_vec(),
    ] {
        assert!(Catalog::parse(&invalid).is_err());
    }
    let mut invalid = first.clone();
    invalid[4] = text(8, "invalid.img");
    assert!(Catalog::parse(&invalid).is_err());
    let mut invalid = first.clone();
    invalid[7] = number(2);
    assert!(Catalog::parse(&invalid).is_err());
    let mut invalid = first.clone();
    invalid.splice(3..3, [text(3, "[Index]"), number(4)]);
    assert!(Catalog::parse(&invalid).is_err());
    Ok(())
}

#[test]
fn collection_box_grid_preserves_native_positions_templates_and_effects() -> Result<()> {
    let mut data = grid_fields(1, &[(901, 1), (-1, 3), (0, 0), (902, 2)]);
    data.extend(grid_fields(2, &[(903, 4)]));
    let catalog = Catalog::parse(&data)?;
    assert_eq!(catalog.slots(1).unwrap().len(), 4);
    assert_eq!(catalog.template(1, 0), Some(901));
    assert_eq!(catalog.template(1, 1), None);
    assert_eq!(
        catalog.slot(1, 1),
        Some(Slot {
            raw_template: -1,
            effect: 3
        })
    );
    assert_eq!(
        catalog.slot(1, 2),
        Some(Slot {
            raw_template: 0,
            effect: 0
        })
    );
    assert_eq!(catalog.template(1, 3), Some(902));
    assert_eq!(catalog.slot(1, 3).unwrap().effect, 2);
    assert_eq!(catalog.template(2, 0), Some(903));
    assert_eq!(catalog.slot(1, 4), None);
    assert_eq!(catalog.slot(3, 0), None);
    assert_eq!(catalog.item_rule(901), None);
    assert!(Catalog::parse(&[data, grid_fields(3, &[(901, 5)])].concat()).is_err());
    assert!(Catalog::parse(&grid_fields(1, &[(-2, 0)])).is_err());
    assert!(Catalog::parse(&grid_fields(1, &[(901, 0)])).is_err());
    Ok(())
}

#[test]
fn collection_box_native_item_binding_and_standard_definition_are_independent_of_warehouse()
-> Result<()> {
    let free = item_fields("[free]", "[enchant waste]", 0, Some(1000));
    let account = item_fields("[account]", "[enchant waste]", 0, None);
    let expert = item_fields("[account]", "[material expert job]", 1, None);
    let mut catalog = Catalog::parse(&grid_fields(1, &[(901, 1), (0, 0), (902, 2), (903, 3)]))?;
    let free_rule = read_item(&free)?;
    let account_rule = read_item(&account)?;
    assert_eq!(
        (free_rule.binding, free_rule.stack_limit),
        (Binding::Free, Some(1000))
    );
    assert_eq!(
        (account_rule.binding, account_rule.stack_limit),
        (Binding::Account, None)
    );
    assert_eq!(free_rule.kind, ItemKind::Bead { card: 3000 });
    assert_eq!(account_rule.kind, ItemKind::Bead { card: 3000 });
    let expert_rule = read_item(&expert)?;
    assert_eq!(expert_rule.kind, ItemKind::ExpertMaterial);
    catalog.items.insert(901, free_rule);
    catalog.items.insert(902, account_rule);
    catalog.items.insert(903, expert_rule);

    let items = ItemCatalog::parse(br#"[
        {"template":901,"name":"Test bead","max_stack":1000,"minimum_level":1,"bag_page":"consumables","client_material":901,"personal_warehouse_blocked":true},
        {"template":902,"name":"Test account bead","max_stack":10,"minimum_level":1,"bag_page":"consumables","client_material":902,"personal_warehouse_blocked":true},
        {"template":903,"name":"Test wrong card page","max_stack":10,"minimum_level":1,"bag_page":"materials","client_material":903}
    ]"#)?;
    for (position, template) in [(0, 901), (2, 902)] {
        let definition = catalog.storage_definition(1, position, &items).unwrap();
        assert_eq!(definition.template, template);
        assert!(!definition.account_warehouse_allowed && definition.personal_warehouse_blocked);
        assert!(!definition.transferable_stack());
    }
    assert!(catalog.storage_definition(1, 1, &items).is_none());
    assert!(catalog.storage_definition(1, 3, &items).is_none());
    let wrong_expert = ItemCatalog::parse(br#"[{"template":903,"name":"Test wrong expert page","max_stack":10,"minimum_level":1,"bag_page":"consumables","client_material":903}]"#)?;
    assert!(catalog.storage_definition(1, 3, &wrong_expert).is_none());
    assert!(catalog.storage_definition(2, 0, &items).is_none());

    let wrong = ItemCatalog::parse(br#"[{"template":901,"name":"Test wrong cap","max_stack":999,"minimum_level":1,"bag_page":"consumables","client_material":901}]"#)?;
    assert!(catalog.storage_definition(1, 0, &wrong).is_none());
    let transferable = ItemCatalog::parse(br#"[{"template":901,"name":"Test trade","max_stack":1000,"minimum_level":1,"bag_page":"consumables","client_material":901,"free_transfer":true}]"#)?;
    assert!(catalog.storage_definition(1, 0, &transferable).is_none());
    let wrong_card = ItemCatalog::parse(br#"[{"template":901,"name":"Test wrong card","max_stack":1000,"minimum_level":1,"bag_page":"consumables","client_material":901,"enchant_bead":{"card":3001,"slots":[1]}}]"#)?;
    assert!(catalog.storage_definition(1, 0, &wrong_card).is_none());

    assert!(read_item(&item_fields("[trade]", "[material expert job]", 1, None)).is_err());
    assert!(read_item(&item_fields("[free]", "[material]", 1, Some(1000))).is_err());
    let mut duplicate = free.clone();
    duplicate.extend([text(3, "[attach type]"), text(6, "[free]")]);
    assert!(read_item(&duplicate).is_err());
    let mut timed = account;
    timed.extend([text(3, "[usable period]"), number(1)]);
    assert!(read_item(&timed).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_collection_box_catalog_loads_seventeen_native_indexes() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.context("缺少本版收集箱目录")?;
    assert_eq!(
        catalog.indexes().iter().copied().collect::<Vec<_>>(),
        (1..=17).collect::<Vec<_>>()
    );
    assert_eq!(catalog.latest(), 17);
    let slots = catalog.slots.values().flatten().collect::<Vec<_>>();
    let templates = slots
        .iter()
        .filter_map(|slot| slot.template())
        .collect::<BTreeSet<_>>();
    assert_eq!(
        (slots.len(), templates.len(), catalog.items.len()),
        (193, 174, 174)
    );
    assert_eq!(
        slots
            .iter()
            .filter(|slot| slot.template().is_none())
            .count(),
        19
    );
    for id in templates {
        let rule = catalog.item_rule(id).context("缺少原生收集箱实物资格")?;
        assert_eq!(rule.minimum_level, 1);
        assert!(rule.stack_limit.is_none_or(|limit| limit == 1000));
    }
    assert_eq!(
        catalog
            .items
            .values()
            .filter(|rule| rule.binding == Binding::Free)
            .count(),
        74
    );
    assert_eq!(
        catalog
            .items
            .values()
            .filter(|rule| rule.binding == Binding::Account)
            .count(),
        100
    );
    assert_eq!(
        catalog
            .items
            .values()
            .filter(|rule| rule.stack_limit == Some(1000))
            .count(),
        113
    );
    assert_eq!(
        catalog
            .items
            .values()
            .filter(|rule| rule.stack_limit.is_none())
            .count(),
        61
    );
    assert_eq!(
        catalog
            .items
            .values()
            .filter(|rule| rule.kind == ItemKind::ExpertMaterial)
            .count(),
        21
    );
    assert_eq!(
        catalog.slot(3, 11),
        Some(Slot {
            raw_template: -1,
            effect: 3
        })
    );
    for index in 9..=17 {
        assert_eq!(
            catalog.slot(index, 5),
            Some(Slot {
                raw_template: 0,
                effect: 0
            })
        );
        assert_eq!(
            catalog.slot(index, 8),
            Some(Slot {
                raw_template: 0,
                effect: 0
            })
        );
        assert!(catalog.template(index, 6).is_some());
    }
    assert_eq!(
        catalog.slot(17, 0),
        Some(Slot {
            raw_template: 490715309,
            effect: 10
        })
    );
    assert_eq!(
        catalog.slot(17, 6),
        Some(Slot {
            raw_template: 490715316,
            effect: 11
        })
    );
    assert_eq!(catalog.template(1, 0), Some(10007322));
    assert_eq!(catalog.template(9, 0), Some(490705984));
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源及标准物品目录装配"]
fn collection_box_native_standard_inventory_then_targeted_registration() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.context("缺少本版收集箱目录")?;
    let mut items = ItemCatalog::default();
    items.merge_from_pvf(&mut archive)?;
    let before = items.definitions().len();
    let mut counts = [[0u32; 3]; 2];
    let mut existing = Vec::new();
    let mut absent = Vec::new();
    let mut mismatch = Vec::new();
    for &index in catalog.indexes() {
        for (position, slot) in catalog.slots(index).unwrap().iter().enumerate() {
            let Some(template) = slot.template() else {
                continue;
            };
            let rule = catalog
                .item_rule(template)
                .context("原生收集箱物品资格缺失")?;
            let group = if rule.binding == Binding::Free { 0 } else { 1 };
            let position = u16::try_from(position)?;
            if let Ok(definition) = items.get(template) {
                existing.push((template, serde_json::to_value(definition)?));
            }
            if let Some(definition) = catalog.storage_definition(index, position, &items) {
                assert_eq!(definition.template, template);
                assert!(!definition.transferable_stack());
                counts[group][0] += 1;
            } else if items.get(template).is_ok() {
                counts[group][1] += 1;
                mismatch.push((index, position, template));
            } else {
                counts[group][2] += 1;
                absent.push((index, position, template));
            }
        }
    }
    assert_eq!(counts[0].iter().sum::<u32>(), 74);
    assert_eq!(counts[1].iter().sum::<u32>(), 100);
    assert_eq!(items.definitions().len(), before);
    assert_eq!(
        catalog
            .storage_definition(1, 0, &items)
            .map(|item| item.template),
        Some(10007322)
    );
    assert_eq!(
        catalog
            .storage_definition(9, 0, &items)
            .map(|item| item.template),
        Some(490705984)
    );
    assert!(catalog.storage_definition(9, 5, &items).is_none());
    println!(
        "收集箱标准模板预检（可托管、不匹配、未登记）：自由 {:?}，账号 {:?}",
        counts[0], counts[1]
    );
    let added = items.prepare_collection_box_items(&mut archive, &catalog)?;
    assert_eq!(items.definitions().len(), before + added);
    for (template, definition) in &existing {
        assert_eq!(&serde_json::to_value(items.get(*template)?)?, definition);
    }
    assert_eq!(
        catalog
            .storage_definition(8, 0, &items)
            .map(|item| item.template),
        Some(490705309)
    );
    assert_eq!(
        catalog
            .storage_definition(16, 0, &items)
            .map(|item| item.template),
        Some(490714306)
    );
    let mut unresolved = Vec::new();
    let mut defaulted = Vec::new();
    for &(index, position, template) in absent.iter().chain(&mismatch) {
        let rule = catalog.item_rule(template).unwrap();
        if let Some(definition) = catalog.storage_definition(index, position, &items) {
            assert!(definition.buy_price.is_none() && definition.sell_price.is_none());
            assert!(definition.enchant_bead.is_none() && definition.use_recipe.is_none());
            assert!(!definition.transferable_stack());
            if rule.stack_limit.is_none() {
                assert_eq!(definition.max_stack, 9_999_999);
                defaulted.push((index, position, template));
            }
        } else {
            let reason = if rule.kind == ItemKind::ExpertMaterial {
                "未支持专业材料分页"
            } else if items.get(template).is_ok() {
                "现有定义与原生格位不匹配"
            } else if items.definitions().any(|definition| {
                definition.client_material.or(definition.client_equipment.map(|gear| gear.template))
                    == Some(template)
            }) {
                "客户端映射已被其他物品占用"
            } else {
                "未取得合规库存定义"
            };
            unresolved.push((index, position, template, reason));
        }
    }
    println!(
        "定点补登记 {added} 个模板，使用已有缺省堆叠规则的新增格位（箱号、原始位置、模板号）：{defaulted:?}"
    );
    println!("仍未取得托管资格的格位（箱号、原始位置、模板号、原因）：{unresolved:?}");
    assert_eq!(counts, [[54, 0, 20], [52, 0, 48]]);
    assert_eq!(added, 47);
    assert_eq!(defaulted.len(), 16);
    assert_eq!(unresolved.len(), 21);
    assert!(unresolved.iter().all(|&(index, _, template, reason)| {
        matches!(index, 3 | 7) && reason == "未支持专业材料分页" && items.get(template).is_err()
    }));
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn collection_box_native_targeted_registration_uses_existing_bead_stack_defaults() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let boxes = Catalog::load(&mut archive)?.context("缺少本版收集箱目录")?;
    // 已有物品占用客户端映射时仍保留原映射，不为收集箱创建重号物品。
    let mut items = ItemCatalog::parse(br#"[{"template":900000002,"name":"Test mapping",
        "max_stack":10,"bag_page":"consumables","client_material":490715309}]"#)?;
    let mapped_before = serde_json::to_value(items.get(900000002)?)?;
    // 先按现有奖励道具的标准资源入口读取两个真实物品，定向补齐不能覆盖它们。
    items.prepare_reward_items(
        &mut archive,
        BTreeSet::from([10007322, 490705984]),
        &mut None,
        false,
    )?;
    let free_before = serde_json::to_value(items.get(10007322)?)?;
    let account_before = serde_json::to_value(items.get(490705984)?)?;
    assert_eq!(
        items.prepare_collection_box_items(&mut archive, &boxes)?,
        150
    );
    assert_eq!(items.definitions().len(), 153);
    assert_eq!(serde_json::to_value(items.get(900000002)?)?, mapped_before);
    assert_eq!(serde_json::to_value(items.get(10007322)?)?, free_before);
    assert_eq!(serde_json::to_value(items.get(490705984)?)?, account_before);
    assert_eq!(
        boxes.storage_definition(1, 0, &items).unwrap().template,
        10007322
    );
    assert_eq!(
        boxes.storage_definition(9, 0, &items).unwrap().template,
        490705984
    );

    // 活动宝珠和另有库存选择标记的宝珠可保有真实库存定义，不因此获得附魔能力。
    let free = boxes
        .storage_definition(8, 0, &items)
        .context("缺少自由绑定宝珠库存定义")?;
    let account = boxes
        .storage_definition(16, 0, &items)
        .context("缺少账号绑定宝珠库存定义")?;
    assert_eq!((free.template, account.template), (490705309, 490714306));
    for definition in [free, account] {
        assert_eq!(definition.max_stack, 1000);
        assert!(definition.buy_price.is_none() && definition.sell_price.is_none());
        assert!(definition.enchant_bead.is_none() && definition.use_recipe.is_none());
        assert!(!definition.transferable_stack());
    }
    assert_eq!(boxes.template(17, 0), Some(490715309));
    assert!(boxes.storage_definition(17, 0, &items).is_none());
    assert!(items.get(490715309).is_err());
    let defaulted = boxes.storage_definition(17, 6, &items).context("缺少无上限声明的原生账号宝珠")?;
    assert_eq!((defaulted.template, defaulted.max_stack), (490715316, 9_999_999));
    assert_eq!(boxes.item_rule(defaulted.template).unwrap().stack_limit, None);
    assert!(boxes.storage_definition(9, 5, &items).is_none());

    for &index in boxes.indexes() {
        for (position, slot) in boxes.slots(index).unwrap().iter().enumerate() {
            let Some(template) = slot.template() else {
                continue;
            };
            let rule = boxes
                .item_rule(template)
                .context("收集箱原生实物规则缺失")?;
            let definition = boxes.storage_definition(index, u16::try_from(position)?, &items);
            if matches!(rule.kind, ItemKind::Bead { .. }) && template != 490715309 {
                let definition = definition.context("合规宝珠库存定义未登记")?;
                assert_eq!(definition.max_stack, rule.stack_limit.unwrap_or(9_999_999));
                assert!(!definition.transferable_stack());
                if !matches!(template, 10007322 | 490705984) {
                    assert!(definition.buy_price.is_none() && definition.sell_price.is_none());
                    assert!(definition.enchant_bead.is_none() && definition.use_recipe.is_none());
                }
            } else {
                assert!(definition.is_none() && items.get(template).is_err());
            }
        }
    }
    assert_eq!(items.prepare_collection_box_items(&mut archive, &boxes)?, 0);
    assert_eq!(items.definitions().len(), 153);
    Ok(())
}

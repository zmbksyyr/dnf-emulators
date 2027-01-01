use super::*;
use crate::items::gift_boxes::{BoxRule, Catalog, Reward};

// Sources selected for native verification. Rewards and choices always come from their scripts.
const SOURCES: [u32; 2] = [10359606, 10362226];

fn one<'a>(rows: &[(&str, &'a [Token])], tag: &str) -> Option<&'a [Token]> {
    let mut matches = rows.iter().filter(|(name, _)| *name == tag);
    let result = matches.next()?.1;
    matches.next().is_none().then_some(result)
}

fn numbers(values: &[Token]) -> Option<Vec<u32>> {
    values
        .iter()
        .map(|v| u32::try_from(integer(Some(v))?).ok())
        .collect()
}

fn gift_shape(rows: &[(&str, &[Token])]) -> Option<&'static str> {
    if !matches!(one(rows, "[attach type]")?, [attach] if text(Some(attach), 6) == Some("[trade]"))
        || !matches!(one(rows, "[usable job]")?, [job] if text(Some(job), 6) == Some("[all]"))
        || !matches!(one(rows, "[minimum level]")?, [level] if integer(Some(level)).is_some_and(|value| (1..=110).contains(&value)))
        || rows.iter().any(|(tag, _)| {
            matches!(
                *tag,
                "[usable period]"
                    | "[expiration date]"
                    | "[daily delete item]"
                    | "[weekly delete item]"
                    | "[monthly delete]"
                    | "[fatiguetime monthly delete]"
                    | "[stack in account inventory]"
                    | "[stack in account common item inventory]"
                    | "[raid booster item]"
                    | "[action usable place]"
                    | "[maximum level]"
                    | "[cool time]"
                    | "[cooltime]"
                    | "[action type]"
            )
        })
    {
        return None;
    }
    match one(rows, "[stackable type]")? {
        [kind, mode] if integer(Some(mode)) == Some(0) => match text(Some(kind), 6)? {
            "[booster]" => Some("[booster]"),
            "[booster selection]" => Some("[booster selection]"),
            _ => None,
        },
        _ => None,
    }
}

fn inventory_definition(id: u32, tokens: &[Token]) -> Option<ItemDefinition> {
    gift_shape(&sections(tokens).collect::<Vec<_>>())?;
    let mut item = stackable_definition_with_recipe(
        id,
        tokens,
        |_| None,
        None,
        false,
        true,
        None,
        false,
        None,
        true,
    )?;
    // Registration of existing boxes and contained goods must not create a merchant offer.
    item.buy_price = None;
    item.sell_price = None;
    Some(item)
}

fn parse_rule(tokens: &[Token]) -> Option<BoxRule> {
    let rows: Vec<_> = sections(tokens).collect();
    let shape = gift_shape(&rows)?;
    if rows
        .iter()
        .filter(|(tag, _)| *tag == "[stack limit]")
        .count()
        > 1
    {
        return None;
    }
    if rows.iter().any(|(tag, _)| {
        !matches!(
            *tag,
            "[name]"
                | "[explain]"
                | "[grade]"
                | "[rarity]"
                | "[usable job]"
                | "[/usable job]"
                | "[attach type]"
                | "[minimum level]"
                | "[price]"
                | "[icon]"
                | "[icon marks]"
                | "[/icon marks]"
                | "[stackable type]"
                | "[move wav]"
                | "[stack limit]"
                | "[purchase limit]"
                | "[/purchase limit]"
                | "[booster info]"
                | "[/booster info]"
                | "[etc]"
                | "[/etc]"
                | "[booster category num]"
                | "[booster selection num]"
                | "[booster select category]"
                | "[/booster select category]"
                | "[equipment]"
                | "[/equipment]"
                | "[booster category name]"
                | "[/booster category name]"
        )
    }) {
        return None;
    }
    if shape == "[booster]" {
        one(&rows, "[booster info]")?;
        one(&rows, "[/booster info]")?;
        if rows.iter().any(|(tag, _)| {
            tag.starts_with("[booster category")
                || *tag == "[booster selection num]"
                || *tag == "[booster select category]"
                || *tag == "[equipment]"
        }) {
            return None;
        }
        let start = rows.iter().position(|(tag, _)| *tag == "[booster info]")?;
        let end = rows.iter().position(|(tag, _)| *tag == "[/booster info]")?;
        let (pools, tail) = rows.get(start + 1..end)?.as_chunks::<2>();
        if pools.is_empty()
            || !tail.is_empty()
            || rows.iter().filter(|(tag, _)| *tag == "[etc]").count() != pools.len()
            || rows.iter().filter(|(tag, _)| *tag == "[/etc]").count() != pools.len()
        {
            return None;
        }
        let mut rewards = Vec::new();
        for [(tag, values), (close, _)] in pools {
            let nums = numbers(values)?;
            let [1, template, weight, count] = nums.as_slice() else {
                return None;
            };
            if *tag != "[etc]"
                || *close != "[/etc]"
                || *template == 0
                || *weight == 0
                || *count == 0
            {
                return None;
            }
            rewards.push(Reward {
                template: *template,
                count: *count,
            });
        }
        return Some(BoxRule::Fixed(rewards));
    }
    let dimensions = numbers(one(&rows, "[booster category num]")?)?;
    let [1, size] = dimensions.as_slice() else {
        return None;
    };
    let size = u8::try_from(*size).ok()?;
    if size == 0 || numbers(one(&rows, "[booster selection num]")?)? != [1] {
        return None;
    }
    if rows.iter().any(|(tag, _)| {
        matches!(
            *tag,
            "[booster info]" | "[/booster info]" | "[etc]" | "[/etc]"
        )
    }) {
        return None;
    }
    for tag in [
        "[booster select category]",
        "[/booster select category]",
        "[equipment]",
        "[/equipment]",
    ] {
        if rows.iter().filter(|(name, _)| *name == tag).count() != usize::from(size) {
            return None;
        }
    }
    let mut categories = BTreeMap::new();
    for (index, (tag, values)) in rows.iter().enumerate() {
        if *tag != "[booster select category]" {
            continue;
        }
        let ids = numbers(values)?;
        let [category, 0] = ids.as_slice() else {
            return None;
        };
        let category = u8::try_from(*category).ok()?;
        let [
            ("[equipment]", rewards),
            ("[/equipment]", _),
            ("[/booster select category]", _),
        ] = rows.get(index + 1..index + 4)?
        else {
            return None;
        };
        let numbers = numbers(rewards)?;
        let (entries, tail) = numbers.as_chunks::<2>();
        let mut unique = BTreeSet::new();
        if entries.is_empty()
            || !tail.is_empty()
            || entries
                .iter()
                .any(|[id, count]| *id == 0 || *count != 1 || !unique.insert(*id))
            || categories
                .insert(
                    (category, 0),
                    entries
                        .iter()
                        .map(|[template, count]| Reward {
                            template: *template,
                            count: *count,
                        })
                        .collect(),
                )
                .is_some()
        {
            return None;
        }
    }
    (categories.len() == usize::from(size) && (0..size).all(|id| categories.contains_key(&(id, 0))))
        .then_some(BoxRule::Selection(categories))
}

fn permanent_trade_stone(item: &ItemDefinition, tokens: &[Token]) -> bool {
    let rows: Vec<_> = sections(tokens).collect();
    item.is_fusion_stone()
        && item.epic_period_days.is_none()
        && !item.bind_on_equip
        && !item.has_growth_options()
        && item.client_equipment.is_some_and(|gear| {
            gear.template == item.template && gear.durability == 0 && gear.initial_growth_exp == 0
        })
        && matches!(one(&rows, "[attach type]"), Some([attach]) if text(Some(attach), 6) == Some("[trade]"))
        && !rows.iter().any(|(tag, _)| {
            matches!(
                *tag,
                "[expiration date]"
                    | "[usable period]"
                    | "[weekly delete item]"
                    | "[daily delete item]"
                    | "[monthly delete]"
                    | "[fatiguetime monthly delete]"
                    | "[parent file]"
                    | "[inheritance]"
            )
        })
}

impl ItemCatalog {
    /// Load the verified ordinary box subset after item-cache restoration.
    pub fn prepare_gift_boxes(&mut self, archive: &mut Archive) -> Result<Catalog> {
        let stackables = archive.shared_list("list/stackable.lst")?;
        let equipment = archive.shared_list("list/equipment.lst")?;
        let mut catalog = Catalog::default();
        for id in SOURCES {
            let Some(path) = stackables.get(&(id as i32)) else {
                continue;
            };
            let Ok(tokens) = archive.read_tokens(&resource_path("stackable", path)) else {
                continue;
            };
            let Some(rule) = parse_rule(&tokens) else {
                continue;
            };
            let Some(source) = inventory_definition(id, &tokens) else {
                continue;
            };
            let mut prepared = BTreeMap::from([(id, source)]);
            let mut valid = true;
            for reward in rule.targets() {
                let target = reward.template;
                if target == id {
                    valid = false;
                    break;
                }
                match &rule {
                    BoxRule::Selection(_) => {
                        let Some(path) = equipment.get(&(target as i32)) else {
                            valid = false;
                            break;
                        };
                        let Ok(tokens) = archive.read_tokens(&resource_path("equipment", path))
                        else {
                            valid = false;
                            break;
                        };
                        if !self
                            .get(target)
                            .is_ok_and(|item| permanent_trade_stone(item, &tokens))
                        {
                            valid = false;
                            break;
                        }
                    }
                    BoxRule::Fixed(_) => {
                        let Some(path) = stackables.get(&(target as i32)) else {
                            valid = false;
                            break;
                        };
                        let Ok(tokens) = archive.read_tokens(&resource_path("stackable", path))
                        else {
                            valid = false;
                            break;
                        };
                        let Some(item) = inventory_definition(target, &tokens) else {
                            valid = false;
                            break;
                        };
                        if reward.count > item.max_stack {
                            valid = false;
                            break;
                        }
                        prepared.insert(target, item);
                    }
                }
            }
            if !valid
                || prepared.iter().any(|(&id, item)| {
                    self.0.get(&id).is_some_and(|old| {
                        old.client_material != Some(id)
                            || old.max_stack != item.max_stack
                            || old.minimum_level != item.minimum_level
                            || !matches!(old.bag_page, Some(BagPage::Consumables))
                            || old.epic_period_days.is_some()
                            || old.use_recipe.is_some()
                            || old.client_equipment.is_some()
                            || old.bind_on_equip
                            || old.warehouse_ticket.is_some()
                            || old.consumable
                            || old.account_warehouse_allowed != item.account_warehouse_allowed
                            || old.personal_warehouse_blocked != item.personal_warehouse_blocked
                            || old.discard_blocked != item.discard_blocked
                            || old.transferable_stack()
                    })
                })
            {
                continue;
            }
            for (id, item) in prepared {
                self.0.entry(id).or_insert(item);
            }
            catalog.0.insert(id, rule);
        }
        Ok(catalog)
    }
}

#[test]
fn gift_boxes_native_shape_rejects_random_expiry_and_invalid_categories() {
    let tag = |s: &str| Token {
        kind: 3,
        value: 0,
        text: Some(s.into()),
    };
    let word = |s: &str| Token {
        kind: 6,
        value: 0,
        text: Some(s.into()),
    };
    let num = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let base = |kind: &str| {
        vec![
            tag("[attach type]"),
            word("[trade]"),
            tag("[usable job]"),
            word("[all]"),
            tag("[/usable job]"),
            tag("[minimum level]"),
            num(1),
            tag("[stackable type]"),
            word(kind),
            num(0),
        ]
    };
    let mut fixed = base("[booster]");
    fixed.extend([
        tag("[booster info]"),
        tag("[etc]"),
        num(1),
        num(100),
        num(1000),
        num(1),
        tag("[/etc]"),
        tag("[etc]"),
        num(1),
        num(101),
        num(1000),
        num(1),
        tag("[/etc]"),
        tag("[/booster info]"),
    ]);
    assert!(
        matches!(parse_rule(&fixed), Some(BoxRule::Fixed(rows)) if rows == [
        Reward { template: 100, count: 1 }, Reward { template: 101, count: 1 }])
    );
    let mut random = fixed.clone();
    let offset = random
        .iter()
        .position(|token| token.text.as_deref() == Some("[/etc]"))
        .unwrap();
    random.splice(offset..offset, [num(103), num(50), num(1)]);
    assert!(parse_rule(&random).is_none());
    fixed.extend([tag("[weekly delete item]"), num(4)]);
    assert!(parse_rule(&fixed).is_none());
    let mut selection = base("[booster selection]");
    selection.extend([
        tag("[booster category num]"),
        num(1),
        num(1),
        tag("[booster selection num]"),
        num(1),
        tag("[booster select category]"),
        num(0),
        num(0),
        tag("[equipment]"),
        num(100),
        num(1),
        num(101),
        num(1),
        tag("[/equipment]"),
        tag("[/booster select category]"),
    ]);
    let rule = parse_rule(&selection).unwrap();
    let catalog = Catalog(BTreeMap::from([(200, rule)]));
    assert_eq!(
        catalog.rewards(200, Some((0, 0, 101))).unwrap(),
        [Reward {
            template: 101,
            count: 1
        }]
    );
    assert!(catalog.rewards(200, Some((1, 0, 101))).is_err());
    assert!(catalog.rewards(200, None).is_err());
    selection.extend([tag("[booster equipment grade]"), num(4)]);
    assert!(parse_rule(&selection).is_none());
}

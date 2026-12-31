use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::equipment::reinforcement::{Penalty, Quote, Rules};
use resources::items::ItemCatalog;

pub struct EnhancementResult {
    pub previous: u8,
    pub level: u8,
    pub remaining: u32,
    pub destroyed: bool,
    pub protection: Option<Position>,
}

impl Item {
    pub fn reinforcement(&self) -> u8 {
        super::enhancement_value(&self.metadata, "reinforcement", 31) as u8
    }

    pub fn forging(&self) -> u8 {
        super::enhancement_value(&self.metadata, "forging", 8) as u8
    }

    fn covers_npc_material(&self, items: &ItemCatalog, quote: &Quote, allow_shared: bool) -> bool {
        self.template == quote.material
            && self.quantity >= quote.count
            && self.trade_lock_until.is_none()
            && self.metadata.is_null()
            && match self.position.container {
                Container::Bag => true,
                Container::SharedMaterial if allow_shared => {
                    items.get(self.template).is_ok_and(|definition| {
                        definition.client_material == Some(quote.material)
                            && definition.shared_material_slot() == Some(self.position.slot)
                    })
                }
                _ => false,
            }
    }
}

impl Assets {
    pub fn forge_weapon(
        &mut self,
        items: &ItemCatalog,
        npc: Option<&resources::equipment::forging::Rules>,
        source: Position,
        target: Position,
        client_template: u32,
        role: &crate::Role,
        draw: impl FnOnce() -> Result<u32>,
    ) -> Result<EnhancementResult> {
        ensure!(
            source != target
                && source.container == Container::Bag
                && matches!(target.container, Container::Bag | Container::Worn),
            "锻造物品位置无效"
        );
        let material_index = self.index(source).context("缺少锻造材料或锻造券")?;
        let target_index = self.index(target).context("缺少待锻造武器")?;
        let material = &self.items[material_index];
        let gear = &self.items[target_index];
        let definition = items.get(gear.template)?;
        ensure!(
            gear.quantity == 1
                && gear.trade_lock_until.is_none()
                && definition.equipment_slot == Some(0)
                && !definition.is_avatar()
                && !definition.forging_blocked
                && definition
                    .client_equipment
                    .is_some_and(|item| item.template == client_template)
                && gear.plain_or_fixed_growth(definition),
            "锻造目标无效或已变更"
        );
        let previous = gear.forging();
        let (count, success, target_level) = if let Some(rules) = npc {
            let quote = rules.quote(definition, previous)?;
            ensure!(material.template == quote.material, "普通锻造材料不可使用");
            (quote.count, quote.success, previous + 1)
        } else {
            let source_definition = items.get(material.template)?;
            let ticket = source_definition
                .forging_ticket
                .as_ref()
                .context("道具不支持锻造")?;
            ensure!(
                previous < ticket.target_level
                    && ticket.allows(
                        role.level,
                        role.job,
                        source_definition.minimum_level,
                        definition.minimum_level
                    ),
                "角色或武器不满足锻造券条件"
            );
            (
                1,
                u32::from(ticket.success_chance) * 100,
                ticket.target_level,
            )
        };
        ensure!(
            material.quantity >= count
                && material.trade_lock_until.is_none()
                && material.metadata.is_null(),
            "锻造材料不足或不可使用"
        );
        let roll = if matches!(success, 0 | 10_000) {
            0
        } else {
            draw()?
        };
        ensure!(roll < 10_000, "锻造随机值超出范围");
        let level = if roll < success {
            self.items[target_index].metadata["forging"] = target_level.into();
            target_level
        } else {
            previous
        };
        let remaining = self.items[material_index].quantity - count;
        self.take(material_index, count)?;
        Ok(EnhancementResult {
            previous,
            level,
            remaining,
            destroyed: false,
            protection: None,
        })
    }

    pub fn enhance_at_npc(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        source: Position,
        target: Position,
        client_template: u32,
        amplification: Option<&crate::Role>,
        draw: impl FnOnce() -> Result<u32>,
    ) -> Result<EnhancementResult> {
        ensure!(
            source != target && matches!(target.container, Container::Bag | Container::Worn),
            "强化物品位置无效"
        );
        let material_index = self.index(source).context("缺少普通强化材料")?;
        let target_index = self.index(target).context("缺少待强化装备")?;
        let material = &self.items[material_index];
        let gear = &self.items[target_index];
        let definition = items.get(gear.template)?;
        ensure!(
            gear.quantity == 1
                && gear.trade_lock_until.is_none()
                && (gear.dimensional_attribute() != 0) == amplification.is_some()
                && definition
                    .client_equipment
                    .is_some_and(|item| item.template == client_template)
                && gear.plain_or_fixed_growth(definition),
            "目标不支持强化或已变更"
        );
        if let Some(role) = amplification {
            ensure!(
                !definition.dimensional_blocked
                    && definition
                        .dimensional_role_levels
                        .is_none_or(|[min, max]| (min..=max).contains(&role.level)),
                "目标不支持该角色增幅"
            );
        }
        let discount = |slot| {
            self.index(Position {
                container: Container::Worn,
                slot,
            })
            .and_then(|index| items.get(self.items[index].template).ok())
            .filter(|item| item.worn_slot().map(u16::from) == Some(slot))
            .and_then(|item| {
                if amplification.is_some() {
                    item.amplification_discount
                } else {
                    item.reinforcement_discount
                }
            })
            .unwrap_or_default()
        };
        let previous = gear.reinforcement();
        let discounts = [discount(1), discount(crate::pets::PET_WORN_SLOT)];
        let quote = if amplification.is_some() {
            rules.quote_enhancement(definition, previous, discounts)?
        } else {
            rules.quote(definition, previous, discounts)?
        };
        ensure!(
            material.covers_npc_material(
                items,
                &quote,
                self.shared_materials && amplification.is_none()
            ),
            "普通强化材料不足或不可使用"
        );
        ensure!(self.gold >= i64::from(quote.gold), "强化金币不足");
        let roll = if quote.success == 100_000 { 0 } else { draw()? };
        ensure!(roll < 100_000, "强化随机值超出范围");
        let protection = amplification
            .filter(|_| roll >= quote.success && quote.penalty == Penalty::Destroy)
            .and_then(|role| {
                self.items
                    .iter()
                    .filter_map(|item| {
                        if item.position.container != Container::Bag
                            || !BAG_MATERIAL_SLOTS.contains(&item.position.slot)
                            || item.position == source
                            || item.trade_lock_until.is_some()
                            || !item.metadata.is_null()
                        {
                            return None;
                        }
                        let definition_for_guard = items.get(item.template).ok()?;
                        let guard = definition_for_guard.amplification_protection.as_ref()?;
                        (role.level >= definition_for_guard.minimum_level
                            && guard.role_maximum.is_none_or(|max| role.level <= max)
                            && (guard.jobs.is_empty() || guard.jobs.contains(&role.job))
                            && guard.equipment_levels.is_none_or(|[min, max]| {
                                (min..=max).contains(&definition.minimum_level)
                            }))
                        .then_some(item.position)
                    })
                    .min()
            });
        let level = match (roll < quote.success, quote.penalty) {
            (true, _) => Some(previous + 1),
            (false, Penalty::Keep) => Some(previous),
            (false, Penalty::Lose(levels)) => Some(previous.saturating_sub(levels)),
            (false, Penalty::Destroy) => protection.map(|_| 0),
        };
        let remaining = self.items[material_index].quantity - quote.count;
        if let Some(level) = level {
            if level != previous {
                self.items[target_index].metadata["reinforcement"] = level.into();
            }
        } else {
            self.take(target_index, 1)?;
        }
        let material_index = self.index(source).context("打造材料已变化")?;
        self.take(material_index, quote.count)?;
        if let Some(guard) = protection {
            let index = self.index(guard).context("增幅保护券已变化")?;
            self.take(index, 1)?;
        }
        self.gold -= i64::from(quote.gold);
        Ok(EnhancementResult {
            previous,
            level: level.unwrap_or(0),
            remaining,
            destroyed: level.is_none(),
            protection,
        })
    }

    pub fn use_enhancement_ticket(
        &mut self,
        items: &ItemCatalog,
        source: Position,
        target: Position,
        client_template: u32,
        role: &crate::Role,
        amplify: bool,
        draw_percent: impl FnOnce() -> Result<u8>,
    ) -> Result<EnhancementResult> {
        let shortcut = source.container == Container::Shortcut;
        ensure!(
            source != target
                && matches!(target.container, Container::Bag | Container::Worn)
                && (source.container == Container::Bag || shortcut && amplify && target.container == Container::Worn),
            "强化物品位置无效"
        );
        let source = self.index(source).context("缺少强化券")?;
        let target = self.index(target).context("缺少待强化装备")?;
        let source_definition = items.get(self.items[source].template)?;
        let ticket = if amplify {
            &source_definition.amplification_ticket
        } else {
            &source_definition.reinforcement_ticket
        }
        .as_ref()
        .context("道具不支持该打造方式")?;
        ensure!(!shortcut || ticket.success_chance == 100, "快捷栏仅支持必定成功的增幅券");
        let item = &self.items[target];
        let definition = items.get(item.template)?;
        ensure!(
            ticket.allows(
                role.level,
                role.job,
                source_definition.minimum_level,
                definition.minimum_level
            ),
            "角色或装备不满足强化券条件"
        );
        let eligible = if amplify {
            !definition.dimensional_blocked
                && definition
                    .dimensional_role_levels
                    .is_none_or(|[min, max]| (min..=max).contains(&role.level))
                && definition
                    .equipment_slot
                    .is_some_and(|slot| matches!(slot, 0 | 2..=11 | 13))
        } else {
            !definition.reinforcement_blocked
                && definition.equipment_slot.is_some_and(|slot| slot < 14)
        };
        ensure!(
            item.quantity == 1
                && item.trade_lock_until.is_none()
                && eligible
                && !definition.is_avatar()
                && (item.dimensional_attribute() != 0) == amplify
                && definition
                    .client_equipment
                    .is_some_and(|gear| gear.template == client_template)
                && item.plain_or_fixed_growth(definition),
            "目标不支持强化或已变更"
        );
        let previous = item.reinforcement();
        ensure!(previous < ticket.target_level, "目标强化等级无效");
        let remaining = self.items[source]
            .quantity
            .checked_sub(1)
            .context("强化券已用完")?;
        ensure!(
            self.items[source].trade_lock_until.is_none() && self.items[source].metadata.is_null(),
            "强化券带有附加属性或处于交易保护中"
        );
        let roll = if ticket.success_chance == 100 {
            0
        } else {
            draw_percent()?
        };
        ensure!(roll < 100, "强化随机值超出范围");
        let level = if roll < ticket.success_chance {
            self.items[target].metadata["reinforcement"] = ticket.target_level.into();
            ticket.target_level
        } else {
            previous
        };
        self.take(source, 1)?;
        Ok(EnhancementResult {
            previous,
            level,
            remaining,
            destroyed: false,
            protection: None,
        })
    }
}

#[test]
fn shared_reinforcement_requires_the_quoted_unlocked_stack_in_its_fixed_slot() -> Result<()> {
    let items = ItemCatalog::parse(
        br#"[{"template":3037,"name":"Crystal","client_material":3037,"max_stack":1000,"bag_page":"materials"}]"#,
    )?;
    let quote = Quote {
        material: 3037,
        count: 10,
        gold: 18,
        success: 100_000,
        penalty: Penalty::Keep,
    };
    let mut stack = Item {
        id: 1,
        origin_character: 2,
        template: 3037,
        quantity: 10,
        position: Position::shared_material(367)?,
        durability: None,
        metadata: serde_json::Value::Null,
        sort_locked: false,
        trade_lock_until: None,
    };
    assert!(stack.covers_npc_material(&items, &quote, true));
    assert!(!stack.covers_npc_material(&items, &quote, false));
    stack.position = Position::shared_material(366)?;
    assert!(!stack.covers_npc_material(&items, &quote, true));
    stack.position = Position::shared_material(367)?;
    stack.quantity = 9;
    assert!(!stack.covers_npc_material(&items, &quote, true));
    stack.quantity = 10;
    stack.trade_lock_until = Some(0);
    assert!(!stack.covers_npc_material(&items, &quote, true));
    stack.trade_lock_until = None;
    stack.position = Position::bag(BAG_MATERIAL_SLOTS.start)?;
    assert!(stack.covers_npc_material(&items, &quote, false));
    stack.template = 3036;
    assert!(!stack.covers_npc_material(&items, &quote, true));
    Ok(())
}

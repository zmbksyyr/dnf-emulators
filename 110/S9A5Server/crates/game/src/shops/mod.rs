use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container, Position};
use anyhow::{Context, Result, ensure};
use resources::{
    items::{BagPage, ItemCatalog, ItemDefinition},
    quests::milestones::RewardItem,
};
use serde::Deserialize;
use std::collections::BTreeMap;

#[derive(Debug)]
pub struct InsufficientGold {
    pub required: i64,
    pub actual: i64,
}
impl std::fmt::Display for InsufficientGold {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("金币不足")
    }
}
impl std::error::Error for InsufficientGold {}

#[derive(Clone, Deserialize)]
pub struct Vendor {
    pub town: u32,
    pub area: u32,
    pub npc: u32,
    pub shop: u32,
    #[serde(default)]
    pub material_prices: BTreeMap<u32, RewardItem>,
    #[serde(default)]
    pub purchase_limits: BTreeMap<u32, VendorLimit>,
}

#[derive(Clone, Copy, Deserialize)]
#[serde(untagged)]
pub enum VendorLimit {
    Cumulative(u32),
    Scoped(PurchaseLimit),
}

impl VendorLimit {
    pub fn rule(self) -> PurchaseLimit {
        match self {
            Self::Cumulative(limit) => PurchaseLimit {
                limit,
                owner: PurchaseOwner::Character,
                period: PurchasePeriod::Lifetime,
            },
            Self::Scoped(rule) => rule,
        }
    }
}

impl Vendor {
    pub fn validate(&self, catalog: &ItemCatalog) -> Result<()> {
        for (&template, price) in &self.material_prices {
            let product = product(catalog, template)?;
            let material = catalog.get(price.template)?;
            ensure!(
                price.quantity > 0
                    && material.template != product.template
                    && !product.is_fusion_stone()
                    && matches!(material.bag_page, Some(BagPage::Materials))
                    && !matches!(product.bag_page, Some(BagPage::Quest)),
                "兑换商品 {template} 的材料价格无效"
            );
        }
        for (&template, &limit) in &self.purchase_limits {
            let item = product(catalog, template)?;
            ensure!(
                (1..=i32::MAX as u32).contains(&limit.rule().limit)
                    && !matches!(item.bag_page, Some(BagPage::Quest))
                    && (item.buy_price.is_some() || self.material_prices.contains_key(&template)),
                "商品 {template} 的限购配置无效"
            );
        }
        Ok(())
    }
}

pub fn product(catalog: &ItemCatalog, template: u32) -> Result<&ItemDefinition> {
    catalog
        .definitions()
        .find(|item| {
            item.client_material == Some(template)
                || item
                    .client_equipment
                    .is_some_and(|gear| gear.template == template)
                    && item.npc_purchase_equipment()
        })
        .context("货架上没有此商品")
}

/// Group confirmed non-zero purchases by role and account for display.
pub fn purchase_counts(vendor: Option<&Vendor>, assets: &Assets, now: u64) -> [Vec<(u32, u32)>; 2] {
    [PurchaseOwner::Character, PurchaseOwner::Account].map(|owner| {
        let Some(vendor) = vendor else {
            return Vec::new();
        };
        vendor
            .purchase_limits
            .iter()
            .filter_map(|(&template, limit)| {
                let rule = limit.rule();
                if rule.owner != owner {
                    return None;
                }
                let used = assets.purchase_count(template, rule, now);
                (used > 0).then_some((template, used))
            })
            .collect()
    })
}

#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "snake_case", deny_unknown_fields)]
pub enum Trade {
    Deposit { amount: i64 },
    Buy { template: u32, quantity: u32 },
    Sell { from: u8, quantity: u32 },
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum PurchaseOwner {
    Character,
    Account,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum PurchasePeriod {
    Lifetime,
    Daily,
    Weekly,
}

impl PurchasePeriod {
    pub fn starts_at(self, now: u64) -> i64 {
        // Business days begin at 06:00 UTC+8. Unix day zero was Thursday.
        let day = (i128::from(now) + 2 * 3600).div_euclid(86400) as i64;
        match self {
            Self::Lifetime => 0,
            Self::Daily => day,
            Self::Weekly => day.div_euclid(7),
        }
    }

    pub fn code(self) -> u8 {
        match self {
            Self::Lifetime => 0,
            Self::Daily => 1,
            Self::Weekly => 2,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct PurchaseLimit {
    pub owner: PurchaseOwner,
    pub period: PurchasePeriod,
    pub limit: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct PurchaseCount {
    pub period: i64,
    pub used: u32,
}

impl Assets {
    pub fn record_vendor_purchase(
        &mut self,
        template: u32,
        quantity: u32,
        limit: u32,
    ) -> Result<()> {
        let count = self.vendor_purchases.get(&template).copied().unwrap_or(0);
        let next = count
            .checked_add(quantity)
            .context("商店已购数量超出范围")?;
        ensure!(quantity > 0 && next <= limit, "超过此商品的角色限购数量");
        self.vendor_purchases.insert(template, next);
        Ok(())
    }

    pub fn scoped_purchases(
        &self,
        owner: PurchaseOwner,
    ) -> &std::collections::BTreeMap<(u32, u8), PurchaseCount> {
        match owner {
            PurchaseOwner::Character => &self.character_purchase_counts,
            PurchaseOwner::Account => &self.account_purchase_counts,
        }
    }

    pub fn purchase_count(&self, template: u32, rule: PurchaseLimit, now: u64) -> u32 {
        if rule.owner == PurchaseOwner::Character && rule.period == PurchasePeriod::Lifetime {
            return self
                .vendor_purchases
                .get(&template)
                .copied()
                .unwrap_or_default();
        }
        self.scoped_purchases(rule.owner)
            .get(&(template, rule.period.code()))
            .filter(|count| count.period >= rule.period.starts_at(now))
            .map_or(0, |count| count.used)
    }

    pub fn record_scoped_purchase(
        &mut self,
        template: u32,
        quantity: u32,
        rule: PurchaseLimit,
        now: u64,
    ) -> Result<()> {
        if rule.owner == PurchaseOwner::Character && rule.period == PurchasePeriod::Lifetime {
            return self.record_vendor_purchase(template, quantity, rule.limit);
        }
        let used = self
            .purchase_count(template, rule, now)
            .checked_add(quantity)
            .context("商店已购数量超出范围")?;
        ensure!(quantity > 0 && used <= rule.limit, "超过此商品的限购数量");
        let counts = match rule.owner {
            PurchaseOwner::Character => &mut self.character_purchase_counts,
            PurchaseOwner::Account => &mut self.account_purchase_counts,
        };
        let key = (template, rule.period.code());
        let current = rule.period.starts_at(now);
        let period = counts
            .get(&key)
            .map_or(current, |previous| current.max(previous.period));
        counts.insert(key, PurchaseCount { period, used });
        Ok(())
    }

    pub fn buy_with_material(
        &mut self,
        catalog: &ItemCatalog,
        product: &ItemDefinition,
        quantity: u32,
        price: &RewardItem,
    ) -> Result<()> {
        let material = catalog.get(price.template)?;
        ensure!(
            quantity > 0
                && product.max_stack > 0
                && price.quantity > 0
                && material.template != product.template
                && !product.is_fusion_stone()
                && matches!(material.bag_page, Some(BagPage::Materials))
                && !matches!(product.bag_page, Some(BagPage::Quest)),
            "材料兑换定义无效"
        );
        let cost = quantity
            .checked_mul(price.quantity)
            .context("兑换材料数量超出范围")?;
        let mut sources = Vec::new();
        for (index, item) in self.items.iter().enumerate() {
            if item.template == material.template
                && ((item.position.container == Container::Bag
                    && BAG_MATERIAL_SLOTS.contains(&item.position.slot))
                    || (self.shared_materials
                        && item.position.container == Container::SharedMaterial))
                && item.metadata.is_null()
            {
                sources.push(index);
            }
        }
        sources.sort_by_key(|&i| self.items[i].position.container);
        let plan = |sources: &[usize]| -> Result<_> {
            let mut remaining = cost;
            let mut debits = Vec::new();
            let mut freed = 0;
            for &index in sources {
                let item = &self.items[index];
                let amount = remaining.min(item.quantity);
                if amount > 0 {
                    debits.push((index, amount));
                    if item.position.container == Container::Bag && amount == item.quantity {
                        freed += 1;
                    }
                    remaining -= amount;
                }
                if remaining == 0 {
                    break;
                }
            }
            ensure!(remaining == 0, "兑换材料不足");
            Ok((debits, freed))
        };
        let (mut debits, freed) = plan(&sources)?;
        let needed = self.material_slots_to_free(product, quantity);
        if freed < needed
            && debits
                .iter()
                .all(|&(i, _)| self.items[i].trade_lock_until.is_none())
        {
            // 常规扣料不能腾出足够位置时，优先扣空较小的私有堆，共享库存仍排在最后。
            sources.retain(|&i| self.items[i].trade_lock_until.is_none());
            sources.sort_by_key(|&i| (self.items[i].position.container, self.items[i].quantity));
            let (alternate, available) = plan(&sources)?;
            ensure!(available >= needed, "背包空间不足");
            debits = alternate;
        }
        debits.sort_unstable_by_key(|&(index, _)| index);
        for (index, amount) in debits.into_iter().rev() {
            self.take(index, amount)?;
        }
        self.grant(product, quantity, serde_json::Value::Null)
    }

    fn material_slots_to_free(&self, product: &ItemDefinition, mut quantity: u32) -> usize {
        if !matches!(product.bag_page, Some(BagPage::Materials)) {
            return 0;
        }
        let shared = product
            .shared_material_slot()
            .filter(|_| self.shared_materials);
        let mut empty = BAG_MATERIAL_SLOTS.len() + usize::from(shared.is_some());
        for item in &self.items {
            match item.position.container {
                Container::Bag if BAG_MATERIAL_SLOTS.contains(&item.position.slot) => {}
                Container::SharedMaterial if shared == Some(item.position.slot) => {}
                _ => continue,
            }
            empty -= 1;
            if item.template == product.template && item.metadata.is_null() {
                quantity = quantity.saturating_sub(product.max_stack.saturating_sub(item.quantity));
            }
        }
        (quantity.div_ceil(product.max_stack) as usize).saturating_sub(empty)
    }

    pub fn trade(&mut self, catalog: &ItemCatalog, trade: Trade) -> Result<()> {
        match trade {
            Trade::Deposit { amount } => self.credit(amount),
            Trade::Buy { template, quantity } => {
                let definition = catalog.get(template)?;
                ensure!(
                    !matches!(definition.bag_page, Some(BagPage::Quest)),
                    "任务道具不可购买"
                );
                let cost = total(definition.buy_price.context("商店未出售此物品")?, quantity)?;
                ensure!(
                    self.gold >= cost,
                    InsufficientGold {
                        required: cost,
                        actual: self.gold
                    }
                );
                self.grant(definition, quantity, serde_json::Value::Null)?;
                self.gold -= cost;
                Ok(())
            }
            Trade::Sell { from, quantity } => self.sell_bag_item(catalog, from.into(), quantity),
        }
    }

    pub fn sell_bag_item(&mut self, catalog: &ItemCatalog, from: u16, quantity: u32) -> Result<()> {
        let slot = self.index(Position::bag(from)?).context("背包槽为空")?;
        let item = &self.items[slot];
        ensure!(!item.has_magic_seal_state(), "带解封状态的装备目前不支持出售");
        ensure!((1..=item.quantity).contains(&quantity), "出售数量超出库存");
        ensure!(!item.bound(), "已绑定物品不可出售");
        ensure!(item.trade_lock_until.is_none(), "交易保护中的物品不可出售");
        let definition = catalog.get(item.template)?;
        ensure!(
            !matches!(definition.bag_page, Some(BagPage::Quest)),
            "任务道具不可出售"
        );
        let price = if let Some(quote) = definition.equipment_sale {
            let maximum = definition
                .client_equipment
                .context("缺少装备原始耐久")?
                .durability;
            ensure!(quantity == 1 && item.quantity == 1, "装备只能按实例出售");
            let current = item.durability.unwrap_or(maximum).min(maximum);
            let base = quote.value as f32 * quote.rate as f32 * 0.001;
            let adjusted = if maximum > 0 {
                base * f32::from(current) / f32::from(maximum)
            } else {
                base
            };
            (adjusted as i64 * 90 / 100).clamp(0, i64::from(i32::MAX))
        } else {
            definition.sell_price.context("商店不收购此物品")?
        };
        let amount = total(price, quantity)?;
        if amount > 0 {
            self.credit(amount)?;
        }
        self.take(slot, quantity)
    }
}

fn total(price: i64, quantity: u32) -> Result<i64> {
    ensure!(quantity > 0, "数量必须为正数");
    price
        .checked_mul(i64::from(quantity))
        .context("交易金额超出范围")
}

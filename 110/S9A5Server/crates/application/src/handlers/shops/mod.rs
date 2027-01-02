use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{
    inventory::{AssetRepository, Assets, Container},
    shops::{Trade, purchase_counts},
};
use resources::{items::ItemCatalog, quests::milestones::RewardItem};
use wire::{Packet, equipment::client_equipment, inventory, shop::Purchase, trade_locks};

#[cfg(test)]
mod cash_shop_tests;

impl App {
    /// 静态商城价格和商品定义查询。商品存在不构成实际购买资格。
    pub fn cash_shop_product(&self, goods_id: u32) -> Option<&resources::cash_shop::Product> {
        self.resources.cash_shop.as_ref()?.get(goods_id)
    }

    pub(crate) fn shop_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        if op == 707 {
            ensure!(s.account.is_some() && b.len() == 4, "商店限购查询无效");
            let character = s.selected.context("商店限购查询需要已选角色")?;
            return Ok(vec![wire::shop::purchase_counts(
                b,
                &purchase_counts(
                    self.resources.vendor.as_ref(),
                    &self.db.assets(character)?,
                    now,
                ),
            )?]);
        }
        if matches!(op, 21 | 22)
            && s.scene == Scene::Town
            && let Some(id) = s.selected
        {
            let (npc, shop) = crate::diagnostics::parsed(Purchase::shop_identity(op, b))?;
            let (town, area) = s.town_region().context("商店交易需要已入城角色")?;
            let configured = self.resources.vendor.as_ref().filter(|vendor| {
                (vendor.town, vendor.area, vendor.npc, vendor.shop) == (town, area, npc, shop)
            });
            let (completed, active) = if configured.is_some() {
                Default::default()
            } else {
                self.entry_quest_states(id)?
            };
            let purchase = crate::diagnostics::parsed(Purchase::parse(op, b, npc, shop))?;
            if let Purchase::Buy { template, quantity } = purchase {
                crate::diagnostics::record(|f| {
                    f.item = Some(template);
                    f.quantity = Some(quantity);
                });
            }
            return self.edit_player_assets(id, |base, assets, role| {
                let before = assets.shared_materials.then(|| assets.clone());
                let previous_locks = trade_locks::rows(assets, 0);
                assets.expire_trade_locks(now);
                if configured.is_none() {
                    let shelf = self
                        .resources
                        .town_shops
                        .shelf((town, area), role.level, &completed, &active, npc, shop)
                        .context("本区域没有可交易的对应商人")?;
                    if let Purchase::Buy { template, .. } = purchase {
                        ensure!(
                            shelf.sells(role.job, template),
                            "货架上没有此职业可购买的商品"
                        );
                    }
                }
                let material_price = match (&purchase, configured) {
                    (Purchase::Buy { template, .. }, Some(vendor)) => {
                        vendor.material_prices.get(template)
                    }
                    _ => None,
                };
                let limited_vendor = if let (Purchase::Buy { template, quantity }, Some(vendor)) =
                    (&purchase, configured)
                    && let Some(&limit) = vendor.purchase_limits.get(template)
                {
                    assets.record_scoped_purchase(*template, *quantity, limit.rule(), now)?;
                    Some(vendor)
                } else {
                    None
                };
                let ack =
                    execute_purchase(&purchase, assets, &self.resources.items, material_price)?;
                assets.items.sort_by_key(|item| item.position);
                let mut packets = vec![
                    ack,
                    inventory::main_inventory(base, assets, &self.resources.items)?,
                ];
                if let Some(vendor) = limited_vendor {
                    packets.push(wire::shop::purchase_count_update(&purchase_counts(
                        Some(vendor),
                        assets,
                        now,
                    )));
                }
                if let Some(before) = &before {
                    packets.extend(crate::projection::containers::changed_shared_materials(
                        before,
                        assets,
                        &self.resources.items,
                    )?);
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    assets,
                    now,
                ));
                Ok(packets)
            });
        }
        self.dispatch_scene(s, op, b, now)
    }
}

pub(crate) fn execute_purchase(
    purchase: &Purchase,
    assets: &mut Assets,
    catalog: &ItemCatalog,
    material_price: Option<&RewardItem>,
) -> Result<Packet> {
    match *purchase {
        Purchase::Buy { template, quantity } => {
            let definition = game::shops::product(catalog, template)?;
            ensure!(
                !definition.npc_purchase_equipment() || quantity == 1,
                "装备商品每次购买一件"
            );
            let before = assets.items.clone();
            if let Some(price) = material_price {
                assets.buy_with_material(catalog, definition, quantity, price)?;
            } else {
                assets.trade(
                    catalog,
                    Trade::Buy {
                        template: definition.template,
                        quantity,
                    },
                )?;
            }
            let mut delivered = 0u64;
            let mut principal = None;
            for item in &assets.items {
                let Some(slot) = inventory::client_bag_slot(item) else {
                    continue;
                };
                if item.template != definition.template
                    || (!item.metadata.is_null() && !definition.has_growth_options())
                {
                    continue;
                }
                let old = before
                    .iter()
                    .find(|prev| prev.identity() == item.identity())
                    .map_or(0, |prev| prev.quantity);
                if item.quantity > old && inventory::client_id(catalog, item) == Some(template) {
                    let diff = item.quantity - old;
                    delivered += u64::from(diff);
                    principal.get_or_insert((slot, diff, item));
                }
            }
            ensure!(delivered == u64::from(quantity), "客户端背包空间不足");
            let (slot, increase, item) = principal.context("没有可交付的商品")?;
            wire::shop::bought(
                assets.gold,
                slot,
                template,
                increase,
                item,
                definition,
                catalog,
            )
        }
        Purchase::Sell(ref rows) => {
            for &(slot, quantity) in rows {
                let position = inventory::position(0, slot)?;
                ensure!(position.container == Container::Bag, "出售需要主背包物品");
                let item = assets
                    .items
                    .iter()
                    .find(|item| item.position == position)
                    .context("出售槽为空")?;
                let definition = catalog.get(item.template)?;
                ensure!(
                    inventory::client_material(catalog, item).is_some()
                        || client_equipment(catalog, item).is_some()
                            && quantity == 1
                            && definition.npc_sale_equipment(),
                    "此物品不属于玩家商店"
                );
                assets.sell_bag_item(catalog, position.slot, quantity)?;
            }
            wire::shop::sold(assets.gold, rows)
        }
    }
}

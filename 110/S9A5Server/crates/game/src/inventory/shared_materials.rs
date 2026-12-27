use super::{Assets, BAG_LEGACY_CAPACITY, BAG_MATERIAL_SLOTS, Container, Position};
use anyhow::{Context, Result, ensure};
use resources::items::ItemCatalog;

impl Assets {
    pub fn relocate_legacy_materials(&mut self, catalog: &ItemCatalog) {
        let mut free = BAG_MATERIAL_SLOTS
            .filter_map(|slot| {
                Position::bag(slot)
                    .ok()
                    .filter(|&slot| self.index(slot).is_none())
            })
            .collect::<Vec<_>>()
            .into_iter();
        for item in &mut self.items {
            if item.position.container == Container::Bag
                && item.position.slot < BAG_LEGACY_CAPACITY
                && catalog
                    .get(item.template)
                    .is_ok_and(|definition| definition.shared_material_slot().is_some())
            {
                let Some(slot) = free.next() else { break };
                item.position = slot;
            }
        }
    }

    pub(super) fn move_shared_material(
        &mut self,
        catalog: &ItemCatalog,
        from: Position,
        to: Position,
        quantity: u32,
    ) -> Result<()> {
        ensure!(self.shared_materials, "共享材料仓库未启用");
        let index = self.index(from).context("材料源槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        let shared = Position::shared_material(
            definition
                .shared_material_slot()
                .context("物品没有固定共享槽")?,
        )?;
        let valid = |position: Position| {
            position == shared
                || (position.container == Container::Bag
                    && BAG_MATERIAL_SLOTS.contains(&position.slot))
                || (position.container == Container::Warehouse
                    && position.slot < self.warehouse_capacity)
        };
        ensure!(valid(from) && valid(to), "共享材料的来源或目标槽无效");
        ensure!(
            to.container != Container::Warehouse || !definition.personal_warehouse_blocked,
            "该物品无法存入个人仓库"
        );
        ensure!(
            item.metadata.is_null() && !item.sort_locked && item.trade_lock_until.is_none(),
            "锁定的材料不可转移"
        );
        let quantity = if quantity == 0 {
            item.quantity
        } else {
            quantity
        };
        ensure!((1..=item.quantity).contains(&quantity), "材料数量不足");
        if from == to {
            return Ok(());
        }
        if let Some(destination) = self.index(to) {
            let target = &self.items[destination];
            ensure!(
                item.template == target.template
                    && item.metadata == target.metadata
                    && item.durability == target.durability
                    && !target.sort_locked
                    && target.trade_lock_until.is_none(),
                "材料目标与源堆不兼容"
            );
            let moved = definition
                .max_stack
                .saturating_sub(target.quantity)
                .min(quantity);
            ensure!(moved > 0, "材料目标槽已满");
            self.items[destination].quantity += moved;
            return self.take(index, moved);
        }
        if quantity == item.quantity {
            self.items[index].position = to;
        } else {
            self.insert_stack(item.template, to, quantity, item.metadata.clone())?;
            self.take(index, quantity)?;
        }
        Ok(())
    }
}

use crate::inventory::{Assets, BAG_EQUIPMENT_PAGE, BAG_MATERIAL_SLOTS, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::{
    equipment::inheritance::Rules,
    items::{ItemCatalog, ItemDefinition},
};

const TRANSFER_FIELDS: [&str; 5] = [
    "reinforcement",
    "forging",
    "dimensional",
    "enchant_card",
    "sockets",
];

pub struct Inheritance {
    pub source: Position,
    pub target: Position,
    pub source_template: u32,
    pub target_template: u32,
    pub currency: u32,
}

impl Item {
    pub fn inherited(&self) -> bool {
        self.metadata
            .get("inherited")
            .and_then(|value| value.as_bool())
            == Some(true)
    }
}

impl Assets {
    pub fn inherit(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        request: &Inheritance,
    ) -> Result<()> {
        ensure!(request.source != request.target, "装备继承需要两件装备");
        let source = self.index(request.source).context("缺少继承来源装备")?;
        let target = self.index(request.target).context("缺少继承目标装备")?;
        let donor = &self.items[source];
        let recipient = &self.items[target];
        let source_rules = items.get(donor.template)?;
        let target_rules = items.get(recipient.template)?;
        let valid = |item: &Item, definition: &ItemDefinition, template| {
            let position = item.position;
            let valid_slot = if position.container == Container::Worn {
                u8::try_from(position.slot)
                    .ok()
                    .is_some_and(|slot| definition.fits_worn_slot(slot))
            } else {
                position.container == Container::Bag && position.slot < BAG_EQUIPMENT_PAGE
            };
            valid_slot
                && item.quantity == 1
                && item.trade_lock_until.is_none()
                && definition
                    .client_equipment
                    .is_some_and(|equipment| equipment.template == template)
                && item.plain_or_fixed_growth(definition)
        };
        ensure!(
            valid(donor, source_rules, request.source_template)
                && valid(recipient, target_rules, request.target_template),
            "继承装备已变化或不可用"
        );
        rules.check(source_rules, target_rules)?;
        let sockets = donor.sockets();
        ensure!(
            sockets.is_empty() || source_rules.socket_colors == target_rules.socket_colors,
            "继承来源和目标徽章孔不相容"
        );
        ensure!(
            donor.reinforcement() != 0
                || donor.forging() != 0
                || donor.dimensional_attribute() != 0
                || donor.enchant_card() != 0
                || !sockets.is_empty(),
            "来源装备没有可继承的打造"
        );
        let count = rules.cost(request.currency)?;
        let mut debits = Vec::new();
        if request.currency == 0 {
            ensure!(self.gold >= i64::from(count), "装备继承金币不足");
        } else {
            let mut remaining = count;
            for material in &self.items {
                if material.template != request.currency
                    || material.trade_lock_until.is_some()
                    || !material.metadata.is_null()
                {
                    continue;
                }
                if material.position.container != Container::SharedMaterial
                    && (material.position.container != Container::Bag
                        || !BAG_MATERIAL_SLOTS.contains(&material.position.slot))
                {
                    continue;
                }
                let spent = remaining.min(material.quantity);
                debits.push((material.position, spent));
                remaining -= spent;
                if remaining == 0 {
                    break;
                }
            }
            ensure!(remaining == 0, "装备继承材料不足");
        }
        for key in TRANSFER_FIELDS {
            let value = self.items[source]
                .metadata
                .as_object_mut()
                .and_then(|metadata| metadata.remove(key));
            if let Some(value) = value {
                self.items[target].metadata[key] = value;
            } else if let Some(metadata) = self.items[target].metadata.as_object_mut() {
                metadata.remove(key);
            }
        }
        for index in [source, target] {
            self.items[index].metadata["inherited"] = true.into();
        }
        for (position, spent) in debits {
            let index = self.index(position).context("装备继承材料已变化")?;
            self.take(index, spent)?;
        }
        if request.currency == 0 {
            self.gold -= i64::from(count);
        }
        Ok(())
    }
}

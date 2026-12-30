use crate::inventory::{Assets, BAG_EQUIPMENT_PAGE, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::{
    equipment::fusion::Rules,
    items::{ItemCatalog, ItemDefinition},
};
use serde::Deserialize;
use serde_json::Value;

const FUSION: &str = "fusion";

pub struct Fusion {
    pub source: Position,
    pub target: Position,
    pub source_template: u32,
    pub target_template: u32,
}

pub(crate) fn saved_fusion(value: &Value) -> Option<Item> {
    let donor = Item::deserialize(value).ok()?;
    (donor.id > 0
        && donor.origin_character > 0
        && donor.template > 1
        && donor.quantity == 1
        && donor.trade_lock_until.is_none()
        && donor.position.container == Container::Bag
        && donor.position.slot < BAG_EQUIPMENT_PAGE
        && (donor.metadata.is_null()
            || donor
                .metadata
                .as_object()
                .is_some_and(|fields| !fields.contains_key(FUSION))))
    .then_some(donor)
}

impl Item {
    pub fn fusion_template(&self) -> Option<u32> {
        self.metadata
            .get(FUSION)
            .and_then(saved_fusion)
            .map(|item| item.template)
    }
}

impl Assets {
    pub fn fuse_equipment(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        request: &Fusion,
    ) -> Result<()> {
        ensure!(
            request.source != request.target && request.source.container == Container::Bag,
            "装备融合需要背包装备作为来源"
        );
        let (source, source_definition) =
            self.fusion_item(items, request.source, request.source_template)?;
        let (target, target_definition) =
            self.fusion_item(items, request.target, request.target_template)?;
        ensure!(
            source.metadata.get(FUSION).is_none() && target.metadata.get(FUSION).is_none(),
            "装备已处于融合状态"
        );
        rules.check(source_definition, target_definition)?;
        let mut saved = serde_json::to_value(source)?;
        ensure!(saved_fusion(&saved).is_some(), "装备融合来源实例无效");

        self.pay_gear_cost(rules.costs())?;
        self.items.retain_mut(|item| {
            if item.position == request.target {
                item.metadata[FUSION] = saved.take();
            }
            item.position != request.source
        });
        Ok(())
    }

    pub fn separate_equipment(
        &mut self,
        items: &ItemCatalog,
        rules: &Rules,
        target: Position,
        target_template: u32,
    ) -> Result<Position> {
        let (item, definition) = self.fusion_item(items, target, target_template)?;
        let mut donor = item
            .metadata
            .get(FUSION)
            .and_then(saved_fusion)
            .context("装备没有可分离的融合来源")?;
        let donor_definition = items.get(donor.template)?;
        rules.check(donor_definition, definition)?;
        ensure!(
            donor.plain_or_fixed_growth(donor_definition)
                && self
                    .items
                    .iter()
                    .all(|item| item.identity() != donor.identity()),
            "装备融合来源实例无效或已存在"
        );
        let position = (0..BAG_EQUIPMENT_PAGE)
            .map(|slot| Position {
                container: Container::Bag,
                slot,
            })
            .find(|&candidate| self.index(candidate).is_none())
            .context("装备背包没有分离所需的空槽")?;

        let index = self.index(target).context("装备分离目标已变化")?;
        let state = &mut self.items[index].metadata;
        let fields = state.as_object_mut().context("装备融合状态无效")?;
        fields.remove(FUSION);
        if fields.is_empty() {
            *state = Value::Null;
        }
        donor.position = position;
        // 资产按位置读入，分离预检和重发的背包行序应一致。
        let insert_at = self.items.partition_point(|item| item.position < position);
        self.items.insert(insert_at, donor);
        Ok(position)
    }

    fn fusion_item<'a>(
        &self,
        items: &'a ItemCatalog,
        position: Position,
        client_template: u32,
    ) -> Result<(&Item, &'a ItemDefinition)> {
        let index = self.index(position).context("装备融合槽为空")?;
        let item = &self.items[index];
        let definition = items.get(item.template)?;
        let slot_matches = match position.container {
            Container::Bag => position.slot < BAG_EQUIPMENT_PAGE,
            Container::Worn => {
                u8::try_from(position.slot).is_ok_and(|slot| definition.fits_worn_slot(slot))
            }
            _ => false,
        };
        ensure!(
            slot_matches
                && item.quantity == 1
                && item.trade_lock_until.is_none()
                && definition
                    .client_equipment
                    .is_some_and(|gear| gear.template == client_template)
                && item.plain_or_fixed_growth(definition),
            "融合装备已变化或不可用"
        );
        Ok((item, definition))
    }
}

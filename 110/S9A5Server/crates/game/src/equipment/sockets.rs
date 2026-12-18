use crate::inventory::{
    Assets, BAG_CONSUMABLE_SLOTS, BAG_EMBLEM_SLOTS, BAG_EQUIPMENT_PAGE, Container, Item, Position,
};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, ItemDefinition, SocketMaterial};
use std::collections::BTreeMap;

const AVATAR_EMBLEMS: &str = "avatar_emblems";
const AVATAR_DRILLED: &str = "avatar_drilled";

#[derive(Clone, Copy)]
pub struct Emblem {
    pub source: Position,
    pub template: u32,
    pub socket: usize,
}

impl Item {
    pub fn sockets(&self) -> Vec<i32> {
        saved_sockets(&self.metadata).unwrap_or_default()
    }

    pub fn avatar_sockets(&self, definition: &ItemDefinition) -> ([u16; 5], [u32; 5]) {
        let mut colors = [0; 5];
        let mut emblems = [0; 5];
        if !definition.is_avatar()
            || definition.avatar_drill_required
                && self
                    .metadata
                    .get(AVATAR_DRILLED)
                    .and_then(serde_json::Value::as_bool)
                    != Some(true)
        {
            return (colors, emblems);
        }
        for (color, &supported) in colors.iter_mut().zip(&definition.socket_colors) {
            *color = supported;
        }
        if let Some(stored) = self
            .metadata
            .get(AVATAR_EMBLEMS)
            .and_then(serde_json::Value::as_array)
        {
            for ((color, emblem), value) in colors.iter().zip(&mut emblems).zip(stored) {
                if *color != 0 {
                    *emblem = value
                        .as_u64()
                        .and_then(|id| u32::try_from(id).ok())
                        .unwrap_or(0);
                }
            }
        }
        (colors, emblems)
    }
}

pub(crate) fn saved_sockets(metadata: &serde_json::Value) -> Option<Vec<i32>> {
    let entries = metadata.get("sockets")?.as_array()?;
    if (1..=2).contains(&entries.len()) {
        entries
            .iter()
            .map(|entry| i32::try_from(entry.as_i64()?).ok().filter(|&id| id != 0))
            .collect()
    } else {
        None
    }
}

pub(crate) fn fame_sockets(metadata: &serde_json::Value) -> ([u32; 5], bool) {
    let mut emblems = [0; 5];
    if let Some(sockets) = saved_sockets(metadata) {
        for (emblem, value) in emblems.iter_mut().zip(sockets) {
            *emblem = u32::try_from(value).unwrap_or_default();
        }
    } else if let Some(installed) = metadata
        .get(AVATAR_EMBLEMS)
        .and_then(serde_json::Value::as_array)
    {
        for (emblem, value) in emblems.iter_mut().zip(installed) {
            *emblem = value
                .as_u64()
                .and_then(|id| u32::try_from(id).ok())
                .unwrap_or_default();
        }
    }
    (
        emblems,
        metadata
            .get(AVATAR_DRILLED)
            .and_then(serde_json::Value::as_bool)
            == Some(true),
    )
}

impl Assets {
    pub fn open_sockets(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        source: Position,
        target: Position,
        template: u32,
    ) -> Result<()> {
        ensure!(
            source.container == Container::Bag
                && BAG_CONSUMABLE_SLOTS.contains(&source.slot)
                && target.container == Container::Bag,
            "打孔装备和装置须在主背包"
        );
        let source_index = self.index(source).context("缺少打孔装置")?;
        let expense = &self.items[source_index];
        let definition = items.get(expense.template)?;
        ensure!(
            socket_material(definition, expense, role)
                .is_some_and(|rule| rule.mask == 0 && !rule.avatar_drill),
            "打孔装置不可用"
        );
        let target_index = self.index(target).context("缺少待打孔装备")?;
        let equipment = &self.items[target_index];
        let scheme = socket_target(items, equipment, template)?;
        ensure!(
            equipment.metadata.get("sockets").is_none(),
            "装备已有徽章孔"
        );
        self.items[target_index].metadata["sockets"] = serde_json::json!(vec![-1i32; scheme.len()]);
        self.take(source_index, 1)
    }

    pub fn drill_avatar(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        source: Position,
        target: Position,
        template: u32,
    ) -> Result<()> {
        ensure!(
            source.container == Container::Bag
                && BAG_CONSUMABLE_SLOTS.contains(&source.slot)
                && target.container == Container::Avatar,
            "装扮打孔须使用背包消耗品和未穿戴装扮"
        );
        let source = self.index(source).context("缺少装扮打孔装置")?;
        let expense = &self.items[source];
        ensure!(
            socket_material(items.get(expense.template)?, expense, role)
                .is_some_and(|rule| rule.avatar_drill),
            "装扮打孔装置不可用"
        );
        let target = self.index(target).context("缺少待打孔装扮")?;
        let avatar = &self.items[target];
        let definition = avatar_socket_target(items, avatar, role, template)?;
        ensure!(
            definition.avatar_drill_required && avatar.metadata.get(AVATAR_DRILLED).is_none(),
            "装扮无需打孔或已经打孔"
        );
        self.items[target].metadata[AVATAR_DRILLED] = serde_json::Value::Bool(true);
        self.take(source, 1)
    }

    pub fn inlay_emblems(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        target: Position,
        template: u32,
        entries: &[Emblem],
    ) -> Result<()> {
        let target_index = self.index(target).context("缺少待镶嵌装备")?;
        let equipment = &self.items[target_index];
        let scheme = socket_target(items, equipment, template)?;
        let mut sockets = equipment.sockets();
        ensure!(
            scheme.len() == sockets.len() && (1..=2).contains(&entries.len()),
            "装备孔数或请求徽章数量无效"
        );
        let mut changed = [false; 2];
        let mut costs = BTreeMap::new();
        for entry in entries {
            ensure!(
                entry.socket < sockets.len()
                    && !changed[entry.socket]
                    && sockets[entry.socket] >= -1,
                "目标徽章孔无效"
            );
            self.check_emblem(items, role, entry, scheme[entry.socket], true, &mut costs)?;
            sockets[entry.socket] = i32::try_from(entry.template)?;
            changed[entry.socket] = true;
        }
        self.items[target_index].metadata["sockets"] = serde_json::json!(sockets);
        self.take_emblems(costs)
    }

    pub fn inlay_avatar_emblems(
        &mut self,
        items: &ItemCatalog,
        role: &crate::Role,
        target: Position,
        template: u32,
        entries: &[Emblem],
    ) -> Result<()> {
        let index = self.index(target).context("缺少待镶嵌装扮")?;
        let avatar = &self.items[index];
        let definition = avatar_socket_target(items, avatar, role, template)?;
        let (colors, mut emblems) = avatar.avatar_sockets(definition);
        ensure!((1..=5).contains(&entries.len()), "装扮徽章数量无效");
        let mut changed = [false; 5];
        let mut costs = BTreeMap::new();
        for entry in entries {
            ensure!(
                entry.socket < 5 && !changed[entry.socket],
                "装扮目标徽章孔无效"
            );
            self.check_emblem(
                items,
                role,
                entry,
                colors[entry.socket],
                emblems[entry.socket] != entry.template,
                &mut costs,
            )?;
            emblems[entry.socket] = entry.template;
            changed[entry.socket] = true;
        }
        if !costs.is_empty() {
            self.items[index].metadata[AVATAR_EMBLEMS] = serde_json::json!(emblems);
        }
        self.take_emblems(costs)
    }

    fn check_emblem(
        &self,
        items: &ItemCatalog,
        role: &crate::Role,
        entry: &Emblem,
        color: u16,
        consume: bool,
        costs: &mut BTreeMap<Position, u32>,
    ) -> Result<()> {
        ensure!(
            entry.source.container == Container::Bag
                && BAG_EMBLEM_SLOTS.contains(&entry.source.slot),
            "徽章位置无效"
        );
        let index = self.index(entry.source).context("徽章槽为空")?;
        let emblem = &self.items[index];
        let definition = items.get(emblem.template)?;
        ensure!(
            definition.client_material == Some(entry.template)
                && socket_material(definition, emblem, role)
                    .is_some_and(|rule| rule.mask & color != 0),
            "徽章和装备孔不相容"
        );
        if consume {
            let count = costs.entry(entry.source).or_default();
            *count += 1;
            ensure!(*count <= emblem.quantity, "徽章数量不足");
        }
        Ok(())
    }

    fn take_emblems(&mut self, costs: BTreeMap<Position, u32>) -> Result<()> {
        for (position, count) in costs {
            let index = self.index(position).context("徽章实例已变化")?;
            self.take(index, count)?;
        }
        Ok(())
    }
}

fn socket_target<'a>(items: &'a ItemCatalog, item: &Item, template: u32) -> Result<&'a [u16]> {
    let definition = items.get(item.template)?;
    let valid = match item.position.container {
        Container::Bag => item.position.slot < BAG_EQUIPMENT_PAGE,
        Container::Worn => u8::try_from(item.position.slot)
            .ok()
            .is_some_and(|slot| definition.fits_worn_slot(slot)),
        _ => false,
    };
    ensure!(
        valid
            && item.quantity == 1
            && item.trade_lock_until.is_none()
            && definition
                .client_equipment
                .is_some_and(|equipment| equipment.template == template)
            && !definition.is_avatar()
            && !definition.socket_colors.is_empty()
            && item.plain_or_fixed_growth(definition),
        "目标不能镶嵌徽章"
    );
    Ok(&definition.socket_colors)
}

fn avatar_socket_target<'a>(
    items: &'a ItemCatalog,
    item: &Item,
    role: &crate::Role,
    template: u32,
) -> Result<&'a ItemDefinition> {
    let definition = items.get(item.template)?;
    let valid = match item.position.container {
        Container::Avatar => true,
        Container::Worn => u8::try_from(item.position.slot)
            .ok()
            .is_some_and(|slot| definition.fits_worn_slot(slot)),
        _ => false,
    };
    ensure!(
        valid
            && definition.is_avatar()
            && item.quantity == 1
            && item.trade_lock_until.is_none()
            && definition
                .client_equipment
                .is_some_and(|equipment| equipment.template == template)
            && crate::avatars::avatar_wearable(definition, role),
        "装扮目标不可镶嵌徽章"
    );
    Ok(definition)
}

fn socket_material<'a>(
    definition: &'a ItemDefinition,
    item: &Item,
    role: &crate::Role,
) -> Option<&'a SocketMaterial> {
    let material = definition.socket_material.as_ref()?;
    (item.metadata.is_null()
        && item.trade_lock_until.is_none()
        && item.quantity > 0
        && definition.minimum_level <= role.level
        && material.maximum.is_none_or(|max| role.level <= max)
        && (material.jobs.is_empty() || material.jobs.contains(&role.job)))
    .then_some(material)
}

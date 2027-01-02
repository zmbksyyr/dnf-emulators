pub mod consumables;
pub mod discard;
pub mod disassembly;
pub mod sorting;
pub mod trade_locks;

use crate::{
    Packet, a,
    equipment::{
        avatar_sockets, client_equipment, equipment_flags, fusion_template, growth_block, pet_key,
    },
    inventory::{BagMove, FIRST_SHORTCUT, FIRST_SLOT, RepairRequest, position},
    n, u16at, u32at,
};
use anyhow::{Context, Result, ensure};
use game::inventory::{
    Assets, BAG_EMBLEM_SLOTS, BAG_EQUIPMENT_PAGE, BAG_LEGACY_CAPACITY, BAG_QUEST_SLOTS, Container,
    Item, Position,
};
use resources::items::{ItemCatalog, TALISMAN_SOCKET_COLORS, shared_material_template};

const ROW_BYTES: usize = 203;
const TRADE_STATE_OFFSET: usize = 0x59;
const SORT_LOCK_OFFSET: usize = 0x60;

pub fn client_id(catalog: &ItemCatalog, item: &Item) -> Option<u32> {
    if item.position.container == Container::Jade {
        return Some(catalog.get(item.template).ok()?.client_equipment?.template);
    }
    client_material(catalog, item).or_else(|| client_equipment(catalog, item).map(|e| e.template))
}

pub fn client_material(catalog: &ItemCatalog, item: &Item) -> Option<u32> {
    let definition = catalog.get(item.template).ok()?;
    definition.client_material.filter(|_| {
        item.metadata.is_null()
            || definition.epic_period_days.is_some() && item.metadata.as_object().is_some_and(|fields| {
                fields.len() == 1 && fields.get("quest_expires_at").is_some_and(|v| v.is_u64())
            })
    })
}

pub fn main_inventory(template: &[u8], assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
    let count = u16at(template, 3)?;
    ensure!(
        template.first() == Some(&0) && template.len() == 5 + usize::from(count) * ROW_BYTES,
        "主背包基础包长度不符"
    );
    let mut body = template[..5].to_vec();
    for row in template[5..].chunks_exact(ROW_BYTES) {
        if !assets.shared_materials || shared_material_template(u16at(row, 0)?).is_none() {
            body.extend_from_slice(row);
        }
    }
    let mut slots = std::collections::BTreeSet::new();
    for row in body[5..].as_chunks_mut::<ROW_BYTES>().0 {
        let slot = u16at(row, 0)?;
        ensure!(slots.insert(slot), "基础背包槽位重复");
        if slot == 0 {
            ensure!(u32at(row, 2)? == 0, "金币行模板错误");
            // A save from before the wallet limit keeps its original SQLite value.
            let gold = u32::try_from(assets.gold).unwrap_or(u32::MAX);
            row[6..10].copy_from_slice(&gold.to_le_bytes());
        } else if slot == 1 {
            ensure!(u32at(row, 2)? == 1, "复活币行模板错误");
            row[6..10].copy_from_slice(&assets.revival_coins.to_le_bytes());
        }
    }
    ensure!(slots.contains(&0), "主背包缺少金币行");
    if assets.revival_coins != 0 && slots.insert(1) {
        append_item(&mut body, 1, 1, assets.revival_coins);
    }
    let mut rows = u16::try_from((body.len() - 5) / ROW_BYTES)?;
    for item in &assets.items {
        if item.position.container == Container::SharedMaterial && !assets.shared_materials {
            continue;
        }
        let slot = match item.position.container {
            Container::Shortcut => FIRST_SHORTCUT + u16::from(item.position.slot),
            Container::Bag | Container::SharedMaterial => match client_bag_slot(item) {
                Some(slot) => slot,
                None => continue,
            },
            _ => continue,
        };
        if let Some(template) = client_id(catalog, item) {
            if item.position.container == Container::SharedMaterial {
                ensure!(
                    shared_material_template(slot) == Some(template),
                    "共享材料槽物品不符"
                );
            }
            ensure!(slots.insert(slot), "客户端背包槽位冲突");
            append_stack_or_gear(&mut body, slot, template, item, catalog);
            rows += 1;
        } else if item.position.container == Container::SharedMaterial {
            anyhow::bail!("共享材料槽物品不可投影");
        }
    }
    body[3..5].copy_from_slice(&rows.to_le_bytes());
    Ok(n(13, body))
}

pub(crate) fn append_item(body: &mut Vec<u8>, slot: u16, template: u32, quantity: u32) {
    let mut row = [0; ROW_BYTES];
    row[..2].copy_from_slice(&slot.to_le_bytes());
    row[2..6].copy_from_slice(&template.to_le_bytes());
    row[6..10].copy_from_slice(&quantity.to_le_bytes());
    body.extend(row);
}

pub(crate) fn append_stack_or_gear(
    body: &mut Vec<u8>,
    slot: u16,
    template: u32,
    item: &Item,
    catalog: &ItemCatalog,
) {
    let start = body.len();
    if let Some(equipment) = client_equipment(catalog, item) {
        append_ordinary_gear(
            body,
            slot,
            template,
            equipment.durability,
            equipment.fixed_growth,
            equipment.initial_growth_exp,
        );
        if catalog.get(item.template).is_ok_and(|definition| definition.ordinary_weapon()) {
            body[start + 6..start + 10].copy_from_slice(&item.quality_seed().to_le_bytes());
        }
        body[start + TRADE_STATE_OFFSET] = u8::from(item.bound());
        body[start + 0x5e] = u8::from(item.metadata.get("force_trade_attach").and_then(|v| v.as_bool()) == Some(true));
        body[start + 10] = item.reinforcement();
        body[start + 14..start + 18].copy_from_slice(&item.enchant_card().to_le_bytes());
        body[start + 19] = item.dimensional_attribute();
        let sockets = item.sockets();
        body[start + 0x3c] = sockets.len() as u8;
        for (index, value) in sockets.into_iter().enumerate() {
            let offset = start + 0x3d + index * 4;
            body[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
        }
        if let Some(options) = catalog.get(item.template).ok()
            .and_then(|definition| item.magic_seal_options(definition))
        {
            let block = &mut body[start + 0x47..start + 0x57];
            block[0] = options.len() as u8;
            for (index, option) in options.iter().enumerate() {
                block[1 + index] = option.id;
                block[4 + index] = option.values[0];
                block[7 + index] = option.values[1];
            }
            block[11] = 255;
        }
        body[start + 0x57] = item.forging();
        if catalog
            .get(item.template)
            .is_ok_and(|definition| definition.is_medal())
        {
            body[start + 0x65..start + 0x6d].copy_from_slice(&item.guardian_gem_keys());
        }
        let fusion = fusion_template(catalog, item);
        body[start + 0x7b] = equipment_flags(item, fusion);
        body[start + 0x7c..start + 0x80].copy_from_slice(&fusion.to_le_bytes());
    } else {
        append_item(body, slot, template, item.quantity);
    }
    body[start + SORT_LOCK_OFFSET] = u8::from(item.sort_locked);
}

pub(crate) fn append_ordinary_gear(
    body: &mut Vec<u8>,
    slot: u16,
    template: u32,
    durability: u16,
    fixed_growth: Option<[u16; 4]>,
    growth_exp: u64,
) {
    let start = body.len();
    append_item(body, slot, template, 1);
    body[start + 11..start + 13].copy_from_slice(&durability.to_le_bytes());
    if let Some(options) = fixed_growth {
        body[start + 0x9a..start + 0xaf].copy_from_slice(&growth_block(options, growth_exp));
    }
}

pub fn durability_update(
    position: Position,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Packet> {
    let (list, slot) = match position.container {
        Container::Worn => (3, u16::from(position.slot) + 12),
        Container::Shortcut => (0, u16::from(position.slot) + FIRST_SHORTCUT),
        _ => anyhow::bail!("耐久回包位置无效"),
    };
    let item = assets
        .items
        .iter()
        .find(|item| item.position == position)
        .context("缺少耐久实例")?;
    let equipment = client_equipment(catalog, item).context("耐久实例不可投影")?;
    let mut body = vec![list, 1, 0];
    append_stack_or_gear(&mut body, slot, equipment.template, item, catalog);
    Ok(n(14, body))
}

impl RepairRequest {
    pub fn update(&self, repaired: Position, assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
        if let Some(target) = self.target {
            ensure!(target == repaired, "修理位置与请求不符");
            return slot_update(self.list, self.slot, repaired, assets, catalog);
        }
        durability_update(repaired, assets, catalog)
    }

    pub fn ack(&self, gold: i64) -> Result<Packet> {
        let mut body = vec![1];
        body.extend(u32::try_from(gold)?.to_le_bytes());
        body.push(self.list);
        body.extend(self.slot.to_le_bytes());
        body.extend([0, 0]);
        Ok(a(23, body))
    }
}

pub fn warehouse(assets: &Assets, catalog: &ItemCatalog) -> Packet {
    let mut body = vec![2];
    body.extend(assets.warehouse_capacity.to_le_bytes());
    body.extend([0, 0]);
    let mut count = 0u16;
    for item in assets
        .items
        .iter()
        .filter(|item| item.position.container == Container::Warehouse)
    {
        if let Some(template) = client_id(catalog, item) {
            append_stack_or_gear(
                &mut body,
                item.position.slot.into(),
                template,
                item,
                catalog,
            );
            count += 1;
        }
    }
    body[3..5].copy_from_slice(&count.to_le_bytes());
    body.push(0);
    n(13, body)
}

pub fn account_warehouse(assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
    let mut body = vec![12];
    body.extend(assets.account_warehouse.capacity.to_le_bytes());
    body.extend(assets.account_warehouse.gold.to_le_bytes());
    body.extend([0, 0]);
    let mut count = 0u16;
    for item in assets
        .items
        .iter()
        .filter(|item| item.position.container == Container::AccountWarehouse)
    {
        let template = client_id(catalog, item).context("账号金库实例无法同步")?;
        append_stack_or_gear(&mut body, item.position.slot, template, item, catalog);
        count += 1;
    }
    body[7..9].copy_from_slice(&count.to_le_bytes());
    Ok(n(13, body))
}

pub fn gold_update(assets: &Assets) -> Packet {
    let mut body = vec![0, 1, 0];
    let gold = u32::try_from(assets.gold).unwrap_or(u32::MAX);
    append_item(&mut body, 0, 0, gold);
    n(14, body)
}

pub fn revival_coin_update(coins: u32) -> Packet {
    let mut body = vec![0, 1, 0];
    append_item(&mut body, 1, 1, coins);
    n(14, body)
}

pub fn bag_slot_update(
    slot: u16,
    source: Position,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Packet> {
    slot_update(0, slot, source, assets, catalog)
}

pub fn slot_update(
    list: u8,
    slot: u16,
    source: Position,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Packet> {
    let mut row = vec![list, 1, 0];
    if let Some(item) = assets.items.iter().find(|item| item.position == source) {
        let template = client_id(catalog, item).context("背包实例不可投影")?;
        if source.container == Container::SharedMaterial {
            ensure!(
                shared_material_template(slot) == Some(template),
                "共享材料槽物品不符"
            );
        }
        let definition = catalog.get(item.template)?;
        if definition.is_avatar() {
            append_avatar(&mut row, slot, item, definition)?;
        } else {
            append_stack_or_gear(&mut row, slot, template, item, catalog);
        }
    } else {
        append_item(
            &mut row,
            slot,
            shared_material_template(slot).unwrap_or(u32::MAX),
            0,
        );
    }
    Ok(n(14, row))
}

pub fn warehouse_capacity(assets: &Assets) -> Packet {
    let [low, high] = assets.warehouse_capacity.to_le_bytes();
    n(66, [1, 0, low, high])
}

pub fn avatar_inventory(assets: &Assets, catalog: &ItemCatalog) -> Packet {
    let mut body = vec![1, 0, 0, 0, 0];
    let mut count = 0u16;
    for item in assets
        .items
        .iter()
        .filter(|item| item.position.container == Container::Avatar)
    {
        let Ok(definition) = catalog.get(item.template) else {
            continue;
        };
        if append_avatar(&mut body, item.position.slot, item, definition).is_ok() {
            count += 1;
        }
    }
    body[3..5].copy_from_slice(&count.to_le_bytes());
    n(13, body)
}

fn append_avatar(
    body: &mut Vec<u8>,
    slot: u16,
    item: &Item,
    definition: &resources::items::ItemDefinition,
) -> Result<()> {
    let equipment = definition.client_equipment.context("装扮缺少客户端编号")?;
    let ability = equipment.avatar_ability.context("物品缺少装扮能力")?;
    ensure!(item.quantity == 1, "装扮只能包含单件实例");
    let start = body.len();
    append_item(body, slot, equipment.template, 0);
    body[start + 11..start + 13].copy_from_slice(&ability.to_le_bytes());
    body[start + SORT_LOCK_OFFSET] = u8::from(item.sort_locked);
    body.extend(avatar_sockets(item, definition));
    body.extend([0; 4]);
    Ok(())
}

pub fn pet_inventory(character: u16, assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
    let mut body = vec![7, 0, 0];
    let mut count = 0u16;
    for item in &assets.items {
        if item.position.container != Container::Pet {
            continue;
        }
        let Some(equipment) = client_equipment(catalog, item).filter(|gear| gear.creature) else {
            continue;
        };
        let start = body.len();
        let value = if catalog.get(item.template)?.equipment_slot == Some(26) {
            pet_key(character, item)?
        } else {
            item.quantity
        };
        append_item(
            &mut body,
            item.position.slot.into(),
            equipment.template,
            value,
        );
        body[start + 11..start + 13].copy_from_slice(&equipment.durability.to_le_bytes());
        count += 1;
    }
    body[1..3].copy_from_slice(&count.to_le_bytes());
    Ok(n(13, body))
}

fn append_talisman(body: &mut Vec<u8>, slot: u16, template: u32) {
    let start = body.len();
    append_item(body, slot, template, 0);
    body[start + 0x72..start + 0x75].copy_from_slice(&TALISMAN_SOCKET_COLORS);
}

pub fn talisman_inventory(assets: &Assets, catalog: &ItemCatalog) -> Packet {
    let mut body = vec![46, 0, 0];
    for item in &assets.items {
        let slot = match item.position.container {
            Container::Talisman => item.position.slot.into(),
            Container::Rune => 80 + u16::from(item.position.slot),
            Container::MountedRune => 320 + u16::from(item.position.slot),
            _ => continue,
        };
        if let Some(template) = client_id(catalog, item) {
            if item.position.container == Container::Talisman {
                append_talisman(&mut body, slot, template);
            } else {
                append_item(&mut body, slot, template, item.quantity);
            }
        }
    }
    let count = ((body.len() - 3) / ROW_BYTES) as u16;
    body[1..3].copy_from_slice(&count.to_le_bytes());
    n(13, body)
}

pub fn jade_inventory(assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
    let mut body = vec![47, 0, 0];
    for item in &assets.items {
        if item.position.container == Container::Jade {
            append_jade(&mut body, item, catalog)?;
        }
    }
    let count = ((body.len() - 3) / ROW_BYTES) as u16;
    body[1..3].copy_from_slice(&count.to_le_bytes());
    Ok(n(13, body))
}

pub fn medal_inventory(assets: &Assets, catalog: &ItemCatalog) -> Packet {
    let mut body = vec![38, 0, 0];
    for item in &assets.items {
        if item.position.container == Container::Medal
            && let Some(template) = client_id(catalog, item)
        {
            append_stack_or_gear(
                &mut body,
                item.position.slot.into(),
                template,
                item,
                catalog,
            );
        }
    }
    let count = ((body.len() - 3) / ROW_BYTES) as u16;
    body[1..3].copy_from_slice(&count.to_le_bytes());
    n(13, body)
}

fn append_jade(body: &mut Vec<u8>, item: &Item, catalog: &ItemCatalog) -> Result<()> {
    let template = client_id(catalog, item).context("玉石缺少客户端编号")?;
    let definition = catalog
        .get(item.template)?
        .client_equipment
        .context("玉石缺少客户端装备")?;
    let start = body.len();
    append_item(body, item.position.slot.into(), template, 1);
    body[start + 11..start + 13].copy_from_slice(&definition.durability.to_le_bytes());
    body[start + 0x80..start + 0x90].copy_from_slice(&item.jade_options(catalog)?);
    Ok(())
}

pub fn client_bag_slot(item: &Item) -> Option<u16> {
    if item.position.container == Container::SharedMaterial {
        return Some(item.position.slot);
    }
    if item.position.container != Container::Bag {
        return None;
    }
    let slot = item.position.slot;
    match slot {
        0..BAG_EQUIPMENT_PAGE => Some(FIRST_SLOT + u16::from(slot)),
        slot if (BAG_LEGACY_CAPACITY..BAG_QUEST_SLOTS.end).contains(&slot)
            || BAG_EMBLEM_SLOTS.contains(&slot) =>
        {
            Some(1 + slot)
        }
        _ => None,
    }
}

pub fn visible_bag_quantity(assets: &Assets, catalog: &ItemCatalog, template: u32) -> u64 {
    assets
        .items
        .iter()
        .filter(|item| {
            item.template == template
                && client_bag_slot(item).is_some()
                && client_id(catalog, item).is_some()
        })
        .map(|item| u64::from(item.quantity))
        .sum()
}

pub fn acquired_bag_items(
    before: &Assets,
    after: &Assets,
    catalog: &ItemCatalog,
) -> Result<Option<Packet>> {
    let mut body = vec![0, 0, 0];
    let mut count = 0u16;
    for entry in &after.items {
        let old = before
            .items
            .iter()
            .find(|item| item.identity() == entry.identity());
        if old.is_some_and(|item| item.quantity >= entry.quantity) {
            continue;
        }
        let slot = client_bag_slot(entry).context("任务奖励物品没有背包位置")?;
        let template = client_id(catalog, entry).context("任务奖励物品无法投影")?;
        append_stack_or_gear(&mut body, slot, template, entry, catalog);
        count += 1;
    }
    body[1..3].copy_from_slice(&count.to_le_bytes());
    Ok((count != 0).then(|| n(14, body)))
}

pub fn pickup_inventory(
    before: &Assets,
    after: &Assets,
    catalog: &ItemCatalog,
    item: u32,
    quantity: u32,
) -> Result<(Packet, Option<u16>)> {
    let mut body = vec![0, 0, 0];
    let mut count = 0u16;
    let mut total = 0u64;
    let mut destination = None;
    for entry in &after.items {
        if entry.template != item {
            continue;
        }
        let (Some(slot), Some(template)) = (client_bag_slot(entry), client_id(catalog, entry))
        else {
            continue;
        };
        let previous = before
            .items
            .iter()
            .find(|old| old.identity() == entry.identity())
            .map_or(0, |old| old.quantity);
        if entry.quantity > previous {
            total += u64::from(entry.quantity - previous);
            count += 1;
            destination = if count == 1 { Some(slot) } else { None };
            append_stack_or_gear(&mut body, slot, template, entry, catalog);
        }
    }
    ensure!(total == u64::from(quantity), "客户端背包空间不足");
    body[1..3].copy_from_slice(&count.to_le_bytes());
    Ok((n(14, body), destination))
}

impl BagMove {
    pub fn shortcuts(&self, assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
        let mut body = vec![0, 2, 0];
        for slot in [self.from, self.to] {
            let position = position(0, slot)?;
            if let Some(item) = assets.items.iter().find(|item| item.position == position) {
                let template = client_id(catalog, item).context("快捷栏移动实例不可投影")?;
                append_stack_or_gear(&mut body, slot, template, item, catalog);
            } else {
                append_item(&mut body, slot, u32::MAX, 0);
            }
        }
        Ok(n(14, body))
    }

    pub fn jade(&self, assets: &Assets, catalog: &ItemCatalog) -> Result<Packet> {
        let mut body = vec![47, 2, 0];
        for slot in [self.from, self.to] {
            let position = position(47, slot)?;
            if let Some(item) = assets.items.iter().find(|item| item.position == position) {
                append_jade(&mut body, item, catalog)?;
            } else {
                append_item(&mut body, slot, u32::MAX, 0);
            }
        }
        Ok(n(14, body))
    }

    pub fn storage(
        &self,
        storage: u8,
        list: u8,
        assets: &Assets,
        catalog: &ItemCatalog,
    ) -> Result<Option<Packet>> {
        let endpoints = [(self.from_list, self.from), (self.to_list, self.to)];
        let mut body = vec![list, 0, 0];
        for &(_, slot) in endpoints.iter().filter(|(entry, _)| *entry == list) {
            let position = position(list, slot)?;
            let item = assets.items.iter().find(|item| item.position == position);
            if let Some(item) = item {
                let template = client_id(catalog, item).context("专用背包实例不可投影")?;
                if storage == 46 && item.position.container != Container::Rune {
                    append_talisman(&mut body, slot, template);
                } else {
                    append_stack_or_gear(&mut body, slot, template, item, catalog);
                }
            } else {
                append_item(&mut body, slot, u32::MAX, 0);
            }
            body[1] += 1;
        }
        Ok((body[1] > 0).then(|| n(14, body)))
    }

    pub fn ack(&self, quantity: u32) -> Packet {
        // The client consumes a trailing DWORD after the destination slot.
        let mut body = [0; 15];
        body[0] = 1;
        body[1] = self.from_list;
        body[2..4].copy_from_slice(&self.from.to_le_bytes());
        body[4..8].copy_from_slice(&quantity.to_le_bytes());
        body[8] = self.to_list;
        body[9..11].copy_from_slice(&self.to.to_le_bytes());
        a(19, body)
    }
}

pub fn move_rejected(body: &[u8]) -> Packet {
    a(
        19,
        [
            0,
            2,
            0,
            body.first().copied().unwrap_or(0),
            body.get(11).copied().unwrap_or(0),
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
        ],
    )
}

use anyhow::Result;
use game::inventory::{Assets, Container, Position};
use resources::items::ItemCatalog;
use wire::{
    Packet,
    discard::DiscardRequest,
    inventory::{
        self, BagMove, account_warehouse, avatar_inventory, bag_slot_update, main_inventory,
        pet_inventory, position, talisman_inventory, warehouse, warehouse_capacity,
    },
    trade_locks::{LockRows, cleared, rows, snapshot},
};

pub(crate) fn warehouse_ticket_update(
    slot: u16,
    source: Position,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Vec<Packet>> {
    Ok(vec![
        bag_slot_update(slot, source, assets, catalog)?,
        warehouse_capacity(assets),
        warehouse(assets, catalog),
    ])
}

pub(crate) fn changed_shared_materials(
    before: &Assets,
    after: &Assets,
    catalog: &ItemCatalog,
) -> Result<Vec<Packet>> {
    if !after.shared_materials {
        return Ok(Vec::new());
    }
    (363..=374)
        .filter_map(|slot| {
            let position = Position {
                container: Container::SharedMaterial,
                slot,
            };
            let previous = before.items.iter().find(|item| item.position == position);
            let current = after.items.iter().find(|item| item.position == position);
            (previous != current).then(|| bag_slot_update(slot, position, after, catalog))
        })
        .collect()
}

pub(crate) fn cleared_locks(previous: &LockRows, current: &LockRows) -> Vec<Packet> {
    previous
        .keys()
        .filter(|key| !current.contains_key(key))
        .map(|&(list, slot)| cleared(list, slot))
        .collect()
}

pub(crate) fn restore_after_move(previous: LockRows, assets: &Assets, now: u64) -> Vec<Packet> {
    let current = rows(assets, now);
    let mut packets = cleared_locks(&previous, &current);
    packets.extend(snapshot(current));
    packets
}

pub(crate) fn shared_updates(
    discard: &DiscardRequest,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Vec<Packet>> {
    discard
        .rows()
        .iter()
        .filter(|row| resources::items::shared_material_template(row.slot).is_some())
        .map(|row| {
            inventory::bag_slot_update(row.slot, inventory::position(0, row.slot)?, assets, catalog)
        })
        .collect()
}

pub(crate) fn movement(
    movement: &BagMove,
    base: Option<&[u8]>,
    character: u16,
    assets: &Assets,
    catalog: &ItemCatalog,
    retry: bool,
) -> Result<Vec<Packet>> {
    if movement.from_list == movement.to_list && movement.from == movement.to {
        return Ok(vec![]);
    }
    if movement.uses_shared_materials() && movement.from_list == 0 && movement.to_list == 0 {
        return [movement.from, movement.to]
            .into_iter()
            .map(|slot| bag_slot_update(slot, position(0, slot)?, assets, catalog))
            .collect();
    }
    if movement.moves_shortcut() {
        return Ok(vec![movement.shortcuts(assets, catalog)?]);
    }
    if movement.from_list == 47 && movement.to_list == 47 {
        return Ok(vec![movement.jade(assets, catalog)?]);
    }
    if let Some(storage) = [movement.from_list, movement.to_list]
        .into_iter()
        .find(|list| matches!(list, 38 | 46))
    {
        let mut packets = Vec::new();
        for list in [storage, 3] {
            packets.extend(movement.storage(storage, list, assets, catalog)?);
        }
        if storage == 46 && movement.changes_equipment() {
            packets.push(talisman_inventory(assets, catalog));
        }
        return Ok(packets);
    }
    let mut packets = Vec::new();
    for list in [
        Some(movement.from_list),
        (movement.to_list != movement.from_list).then_some(movement.to_list),
    ]
    .into_iter()
    .flatten()
    {
        match list {
            0 => {
                if let Some(base) = base {
                    packets.push(main_inventory(base, assets, catalog)?);
                }
            }
            1 => packets.push(avatar_inventory(assets, catalog)),
            2 => packets.push(warehouse(assets, catalog)),
            7 => packets.push(pet_inventory(character, assets, catalog)?),
            12 => packets.push(account_warehouse(assets, catalog)?),
            _ => (),
        };
    }
    if matches!((movement.from_list, movement.to_list), (0, 3) | (3, 0)) {
        // 主背包快照不含穿戴格。按请求两端读取当前实物，空格也要同步。
        for (list, slot) in [
            (movement.from_list, movement.from),
            (movement.to_list, movement.to),
        ] {
            let current = position(list, slot)?;
            // 重发时原格可能已被背包快照不展示的实物占用，其他格和外观仍须恢复。
            if retry
                && current.container == Container::Bag
                && assets.items.iter().any(|item| {
                    item.position == current && inventory::client_id(catalog, item).is_none()
                })
            {
                continue;
            }
            packets.push(inventory::slot_update(
                list, slot, current, assets, catalog,
            )?);
        }
    }
    Ok(packets)
}

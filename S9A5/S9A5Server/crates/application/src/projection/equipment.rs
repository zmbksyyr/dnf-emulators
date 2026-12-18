use anyhow::Result;
use game::inventory::{Assets, Position};
use resources::items::{ItemCatalog, MEDAL_WORN_SLOT};
use wire::{
    Packet, enchant, inheritance,
    inventory::{self, medal_inventory, slot_update},
    sockets::{self, AVATAR_OPEN},
};

pub(crate) fn guardian_gems(assets: &Assets, catalog: &ItemCatalog) -> Result<[Packet; 2]> {
    Ok([
        medal_inventory(assets, catalog),
        slot_update(
            3,
            32,
            Position::worn(u16::from(MEDAL_WORN_SLOT))?,
            assets,
            catalog,
        )?,
    ])
}

pub(crate) fn enchant(
    req: &enchant::Request,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Vec<Packet>> {
    let source = inventory::bag_slot_update(req.source_slot, req.source, assets, catalog)?;
    let target = inventory::slot_update(
        req.target_list,
        req.target_slot,
        req.target,
        assets,
        catalog,
    )?;
    Ok(vec![target, source])
}

pub(crate) fn worn_updates(
    req: &inheritance::Request,
    assets: &Assets,
    catalog: &ItemCatalog,
) -> Result<Vec<Packet>> {
    [
        (req.source_list, req.source_slot, req.source),
        (req.target_list, req.target_slot, req.target),
    ]
    .into_iter()
    .filter(|&(list, _, _)| list == 3)
    .map(|(list, slot, position)| inventory::slot_update(list, slot, position, assets, catalog))
    .collect()
}

pub(crate) fn open(
    req: &sockets::Open,
    assets: &Assets,
    items: &ItemCatalog,
) -> Result<Vec<Packet>> {
    let ack = req.ack();
    if req.opcode == AVATAR_OPEN {
        // The client uses the avatar bag's replacement object in the result dialog.
        return Ok(vec![
            inventory::avatar_inventory(assets, items),
            ack,
            inventory::bag_slot_update(req.source_slot, req.source, assets, items)?,
        ]);
    }
    Ok(vec![
        inventory::slot_update(req.target_list, req.target_slot, req.target, assets, items)?,
        ack,
    ])
}

pub(crate) fn restore(
    req: &sockets::Open,
    assets: &Assets,
    items: &ItemCatalog,
) -> Result<Vec<Packet>> {
    let target = if req.opcode == AVATAR_OPEN {
        inventory::avatar_inventory(assets, items)
    } else {
        inventory::slot_update(req.target_list, req.target_slot, req.target, assets, items)?
    };
    Ok(vec![
        target,
        inventory::bag_slot_update(req.source_slot, req.source, assets, items)?,
    ])
}

pub(crate) fn inlay(
    req: &sockets::Inlay,
    assets: &Assets,
    items: &ItemCatalog,
) -> Result<Vec<Packet>> {
    let mut packets = req
        .sources
        .iter()
        .map(|(&slot, &position)| inventory::bag_slot_update(slot, position, assets, items))
        .collect::<Result<Vec<_>>>()?;
    packets.push(inventory::slot_update(
        req.target_list,
        req.target_slot,
        req.target,
        assets,
        items,
    )?);
    Ok(packets)
}

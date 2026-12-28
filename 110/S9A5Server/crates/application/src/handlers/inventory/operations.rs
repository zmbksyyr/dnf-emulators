use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{
        Assets, BAG_CONSUMABLE_SLOTS, BAG_EMBLEM_SLOTS, BAG_MATERIAL_SLOTS, BAG_QUEST_SLOTS,
        Container, Item, Position,
    },
};
use resources::items::{ItemCatalog, shared_material_template};
use wire::{
    discard::DiscardRequest,
    inventory::{self, BagMove, client_id, position},
    sorting::{InventorySort, SortLock},
};

pub(super) fn move_bag(
    request: &BagMove,
    assets: &mut Assets,
    catalog: &ItemCatalog,
    role: &Role,
) -> Result<u32> {
    let mut from = position(request.from_list, request.from)?;
    let mut to = position(request.to_list, request.to)?;
    let mut source = request.source;
    let mut target = request.target;
    let item_at = |position| assets.items.iter().find(|item| item.position == position);
    let empty_hint = |position: Position, value| {
        matches!(value, 0 | u32::MAX)
            || (position.container == Container::SharedMaterial
                && shared_material_template(position.slot) == Some(value))
    };
    let jade = request.from_list == 47 || request.to_list == 47;
    let dedicated = jade
        || (from.container == to.container
            && matches!(from.container, Container::Avatar | Container::Pet))
        || [request.from_list, request.to_list]
            .iter()
            .any(|list| matches!(list, 38 | 46));
    // The client can put an empty receiving slot first.
    if (request.changes_equipment()
        || dedicated
        || request.moves_shortcut()
        || request.uses_shared_materials())
        && empty_hint(from, source)
        && item_at(from).is_none()
        && let Some(actual_source) = item_at(to)
        && (request.quantity <= 1
            || request.uses_shared_materials()
            || (from.container == to.container
                && matches!(from.container, Container::Rune | Container::Medal)
                && request.quantity <= catalog.get(actual_source.template)?.max_stack))
    {
        std::mem::swap(&mut from, &mut to);
        std::mem::swap(&mut source, &mut target);
    }
    let item = item_at(from).context("源槽为空")?;
    ensure!(
        client_id(catalog, item) == Some(source) && request.quantity <= item.quantity,
        "源物品或数量已变更"
    );
    let destination = item_at(to);
    let matches_hint = |item: Option<&Item>| match item {
        Some(item) => client_id(catalog, item) == Some(target),
        None => empty_hint(to, target),
    };
    let stack_limit = if request.uses_account_warehouse()
        && request.from_list != request.to_list
        && request.quantity > 0
    {
        catalog.get(item.template)?.max_stack
    } else {
        1
    };
    if stack_limit > 1 {
        // The quantity dialog can report a hint from the destination index in the source list.
        let source_slot_hint = position(request.from_list, request.to)
            .ok()
            .and_then(item_at);
        ensure!(
            (matches_hint(destination) || matches_hint(source_slot_hint))
                && destination.is_none_or(|entry| entry.template == item.template
                    && entry.metadata == item.metadata
                    && entry.durability == item.durability
                    && entry.quantity < stack_limit),
            "拆分的账号金库目标无法接收该物品"
        );
    } else {
        ensure!(matches_hint(destination), "目标物品已变更");
    }
    if jade {
        assets.move_jade(catalog, role, from, to)?;
        return Ok(request.quantity);
    }
    if !request.changes_equipment() {
        let count = item.quantity;
        let identity = item.identity();
        let same_template = destination.is_some_and(|other| other.template == item.template);
        assets.transfer_for_role(catalog, Some(role), from, to, request.quantity)?;
        if ((request.uses_account_warehouse() || same_template) && request.quantity != 0
            || request.uses_shared_materials())
            && from != to
        {
            let remaining = assets
                .items
                .iter()
                .find(|entry| entry.position == from && entry.identity() == identity)
                .map_or(0, |entry| entry.quantity);
            return Ok(count - remaining);
        }
        return Ok(request.quantity);
    }
    match (from.container, to.container, destination) {
        (
            Container::Bag
            | Container::Avatar
            | Container::Pet
            | Container::Talisman
            | Container::Medal,
            Container::Worn,
            _,
        ) => assets.equip(catalog, role, from, to),
        (
            Container::Worn,
            Container::Bag
            | Container::Avatar
            | Container::Pet
            | Container::Talisman
            | Container::Medal,
            Some(_),
        ) => assets.equip(catalog, role, to, from),
        (
            Container::Worn,
            Container::Bag
            | Container::Avatar
            | Container::Pet
            | Container::Talisman
            | Container::Medal,
            None,
        ) => assets.unequip(catalog, from, to),
        _ => anyhow::bail!("装备只能与对应背包交换"),
    }?;
    Ok(request.quantity)
}

pub(super) fn discard_items(
    request: &DiscardRequest,
    assets: &mut Assets,
    catalog: &ItemCatalog,
) -> Result<()> {
    for row in request.rows() {
        let position = inventory::position(0, row.slot)?;
        let index = assets
            .items
            .iter()
            .position(|item| item.position == position)
            .context("丢弃来源槽为空")?;
        let item = &assets.items[index];
        ensure!(
            matches!(position.container, Container::Bag | Container::Shortcut)
                || (position.container == Container::SharedMaterial && assets.shared_materials),
            "丢弃来源容器无效"
        );
        ensure!(
            (row.action != 2
                || matches!(
                    position.container,
                    Container::Bag | Container::SharedMaterial
                ))
                && inventory::client_id(catalog, item) == Some(row.template),
            "丢弃来源物品已变更"
        );
        assets.discard_bag_item(catalog, index, row.quantity)?;
    }
    Ok(())
}

pub(super) fn set_sort_lock(
    request: &SortLock,
    assets: &mut Assets,
    items: &ItemCatalog,
    locked: bool,
) -> Result<()> {
    let item = assets
        .items
        .iter()
        .find(|item| item.position == request.position)
        .context("整理锁目标槽为空")?;
    ensure!(
        inventory::client_id(items, item).is_some(),
        "整理锁目标未显示"
    );
    assets.set_sort_lock(request.position, locked)
}

pub(super) fn sort_inventory(
    request: &InventorySort,
    assets: &mut Assets,
    items: &ItemCatalog,
) -> Result<()> {
    let (container, capacity) = match request.list {
        2 => (Container::Warehouse, Some(assets.warehouse_capacity)),
        12 => (
            Container::AccountWarehouse,
            Some(assets.account_warehouse.capacity),
        ),
        _ => (Container::Bag, None),
    };
    if let Some(capacity) = capacity {
        let capacity = usize::from(capacity);
        ensure!(
            capacity > 0
                && request.destinations[capacity..]
                    .iter()
                    .copied()
                    .enumerate()
                    .all(|(index, target)| usize::from(target) == index + capacity),
            "整理请求修改了未开放的金库格"
        );
    }
    for item in assets
        .items
        .iter_mut()
        .filter(|item| item.position.container == container)
    {
        let source = if request.list == 0 {
            let Some(slot) = inventory::client_bag_slot(item) else {
                continue;
            };
            usize::from(slot)
        } else {
            usize::from(item.position.slot)
        };
        if !(request.first..request.end).contains(&source) {
            continue;
        }
        let dest = usize::from(request.destinations[source]);
        if dest != source {
            ensure!(
                !item.sort_locked && inventory::client_id(items, item).is_some(),
                "整理涉及客户端未显示的物品"
            );
            item.position =
                inventory::position(request.list, dest.try_into().context("整理位置超出容量")?)?;
        }
    }
    if request.list == 0
        && let Some(page) = [
            BAG_CONSUMABLE_SLOTS,
            BAG_MATERIAL_SLOTS,
            BAG_QUEST_SLOTS,
            BAG_EMBLEM_SLOTS,
        ]
        .into_iter()
        .find(|page| {
            request.first == usize::from(page.start + 1) && request.end == usize::from(page.end + 1)
        })
    {
        assets.consolidate_bag_page(items, page)?;
    }
    Ok(())
}

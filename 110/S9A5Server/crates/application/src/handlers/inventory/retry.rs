use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::Result;
use game::{Repository, inventory::{AssetRepository, Container}};
use wire::{
    Packet,
    inventory,
    reinforcement, runes,
    sorting::{self, InventorySort, SortLock},
    trade_locks,
};

impl App {
    pub(crate) fn restore_inventory_retry(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
        now: u64,
        warehouse_shared_slots: &[u16],
    ) -> Result<Vec<Packet>> {
        let mut packets = wire::rejected(op, body);
        if op == wire::consumables::USE
            && let Ok(request) = wire::consumables::UseItem::parse(body)
            && self.guided_consumable(request.template)
        {
            if let Some(id) = super::inventory_character(session) {
                let (role, assets, states) = self.db.town_snapshot(id, self.quest_progress_ids())?;
                packets.push(inventory::bag_slot_update(request.slot, request.source, &assets, &self.resources.items)?);
                let state = self.quest_state(&role, states)?;
                packets.extend(self.project_quest_snapshots(&role, &state, Some(&assets))?);
            }
            return Ok(packets);
        }
        let discard = (op == 18)
            .then(|| wire::discard::DiscardRequest::parse(body))
            .transpose()?;
        let ordinary_discard = discard.as_ref().is_some_and(|request| {
            request.rows().iter().all(|row| row.action != 2)
        });
        let personal = matches!(op, 19 | 20 | wire::consumables::USE | sorting::LOCK | sorting::UNLOCK
            | trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK) || ordinary_discard;
        if (personal || op == 18) && super::inventory_character(session).is_none() {
            return Ok(packets);
        }
        if (session.scene == Scene::Town
            || personal
            || op == 18 && session.in_active_combat()
            || op == 18 && self.shared_materials && session.scene == Scene::Training)
            && let Some(id) = session.selected
        {
            if op == 18 && !ordinary_discard
                && session.scene == Scene::Training
                && let Ok(ack) = wire::town::crystals(body)
            {
                crate::diagnostics::route("training_crystals");
                return Ok(vec![ack]);
            }
            let movement = if op == 19 {
                let Some(request) = self.bag_movement(session, id, body)? else {
                    return Ok(packets);
                };
                Some(request)
            } else {
                None
            };
            let quests = &self.resources.quests.client_quests;
            let (assets, role, progress) = if !quests.is_empty()
                && discard.as_ref().is_some_and(|r| r.includes_quest_slots())
            {
                // 重传没有丢弃前的进度，按同一快照恢复当前背包和任务。
                let (role, assets, states) = self.db.town_snapshot(id, quests.iter().copied())?;
                let rows = self.active_quest_rows(&states, Some(&assets))?;
                (assets, role, Some(wire::quests::active_progress(&rows)?))
            } else {
                (self.db.assets(id)?, self.db.get(id)?, None)
            };
            let base = self.main_bag_template_for(&role)?;
            if op == wire::consumables::USE {
                let request = wire::consumables::UseItem::parse(body)?;
                let items = &self.resources.items;
                packets.push(inventory::bag_slot_update(
                    request.slot,
                    request.source,
                    &assets,
                    items,
                )?);
                // 来源可能已经耗尽或换槽，按请求中的客户端编号恢复配方产物。
                let recipe = items
                    .get(request.template)
                    .ok()
                    .into_iter()
                    .chain(items.definitions())
                    .find(|item| item.client_material == Some(request.template))
                    .and_then(|item| item.use_recipe.as_ref());
                if recipe.is_some_and(|recipe| recipe.reward.is_some()) {
                    packets.push(inventory::main_inventory(base, &assets, items)?);
                }
            } else if op == wire::quality_box::USE {
                let request = wire::quality_box::Request::parse(body)?;
                let items = &self.resources.items;
                packets.push(inventory::slot_update(request.target_list, request.target_slot, request.target, &assets, items)?);
                packets.push(inventory::bag_slot_update(request.source_slot, request.source, &assets, items)?);
            } else if op == reinforcement::USE_TICKET {
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                packets.push(inventory::gold_update(&assets));
                let request = reinforcement::Request::parse(body)?;
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == wire::forging::FORGE {
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                let request = wire::forging::Request::parse(body)?;
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == wire::dimensional::INVEST {
                let request = wire::dimensional::Request::parse(body)?;
                if request.invest.mode == game::equipment::DimensionalMode::RandomUpgrade {
                    packets.push(inventory::bag_slot_update(request.source_slot, request.invest.source, &assets, &self.resources.items)?);
                    packets.push(inventory::slot_update(request.target_list, request.target_slot, request.invest.target, &assets, &self.resources.items)?);
                    let fame = role.fame(&self.resources.catalog, &self.resources.items, assets.fame_equipment());
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                } else {
                    packets.push(inventory::main_inventory(base, &assets, &self.resources.items)?);
                }
            } else if op == wire::enchant::APPLY_BEAD {
                let request = wire::enchant::Request::parse(body)?;
                packets.extend(crate::projection::equipment::enchant(
                    &request,
                    &assets,
                    &self.resources.items,
                )?);
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == wire::inheritance::INHERIT {
                let request = wire::inheritance::Request::parse(body)?;
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                if request.currency == 0 {
                    packets.push(inventory::gold_update(&assets));
                }
                let worn = crate::projection::equipment::worn_updates(
                    &request,
                    &assets,
                    &self.resources.items,
                )?;
                if !worn.is_empty() {
                    packets.extend(worn);
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == inventory::MOUNT_GUARDIAN_GEM {
                packets =
                    crate::projection::equipment::guardian_gems(&assets, &self.resources.items)?
                        .to_vec();
                packets.push(wire::a(op, [1]));
            } else if matches!(op, wire::sockets::OPEN | wire::sockets::AVATAR_OPEN) {
                let request = wire::sockets::Open::parse(op, body)?;
                packets.extend(crate::projection::equipment::restore(
                    &request,
                    &assets,
                    &self.resources.items,
                )?);
            } else if matches!(op, wire::sockets::INLAY | wire::sockets::AVATAR_INLAY) {
                let request = wire::sockets::Inlay::parse(op, body)?;
                packets.extend(crate::projection::equipment::inlay(
                    &request,
                    &assets,
                    &self.resources.items,
                )?);
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if let Some(movement) = movement {
                use game::inventory::{BAG_EQUIPMENT_PAGE, Container};

                packets.extend(crate::projection::containers::movement(
                    &movement,
                    (session.scene == Scene::Town || (movement.from_list == 0 && movement.to_list == 0)).then_some(base),
                    id,
                    &assets,
                    &self.resources.items,
                    true,
                )?);
                let from = (movement.from_list, movement.from);
                let to = (movement.to_list, movement.to);
                let ends = [
                    inventory::position(from.0, from.1)?,
                    inventory::position(to.0, to.1)?,
                ];
                let warehouse_shortcut = movement.uses_account_warehouse()
                    && ends.iter().any(|p| p.container == Container::Shortcut);
                if movement.changes_equipment() || movement.moves_shortcut() || warehouse_shortcut {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.bag_movement_actors(session, &movement, &assets, fame)?);
                }
                let stored = trade_locks::rows(&assets, 0);
                let current = trade_locks::rows(&assets, now);
                packets.extend(crate::projection::containers::cleared_locks(
                    &stored, &current,
                ));
                // 接收空格可能在前。按两端当前状态清除对侧旧标记，到期格已在上面处理。
                if ends.iter().all(|p| match p.container {
                    Container::Bag => p.slot < BAG_EQUIPMENT_PAGE,
                    Container::Avatar
                    | Container::Worn
                    | Container::Warehouse
                    | Container::AccountWarehouse => true,
                    _ => false,
                }) {
                    for (slot, other) in [(from, to), (to, from)] {
                        if stored.contains_key(&other) && !stored.contains_key(&slot) {
                            packets.push(trade_locks::cleared(slot.0, slot.1));
                        }
                    }
                }
                packets.extend(trade_locks::snapshot(current));
            } else if matches!(op, trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK) {
                let request = trade_locks::Request::parse(op, body)?;
                if session.scene == Scene::Town || !matches!(request.position.container,
                    Container::Warehouse | Container::AccountWarehouse) {
                    packets.push(request.refresh(&assets, now));
                }
            } else if matches!(op, runes::MOUNT | runes::REMOVE) {
                packets.push(inventory::talisman_inventory(
                    &assets,
                    &self.resources.items,
                ));
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                packets.extend(self.equipment_actors(session, &assets, fame)?);
            } else if matches!(op, 305..=308) {
                let inventory = if matches!(op, 305 | 306) {
                    inventory::main_inventory(base, &assets, &self.resources.items)?
                } else {
                    inventory::gold_update(&assets)
                };
                packets.extend([
                    inventory,
                    inventory::account_warehouse(&assets, &self.resources.items)?,
                ]);
                if matches!(op, 305 | 306) && assets.shared_materials {
                    for &slot in warehouse_shared_slots {
                        packets.push(inventory::bag_slot_update(
                            slot,
                            inventory::position(0, slot)?,
                            &assets,
                            &self.resources.items,
                        )?);
                    }
                }
            } else if op == 400 {
                let (slot, source) = inventory::warehouse_ticket_slot(body)?;
                packets.extend(crate::projection::containers::warehouse_ticket_update(
                    slot,
                    source,
                    &assets,
                    &self.resources.items,
                )?);
            } else if matches!(op, sorting::LOCK | sorting::UNLOCK) {
                let request = SortLock::parse(body)?;
                if session.scene == Scene::Town || !matches!(request.position.container,
                    Container::Warehouse | Container::AccountWarehouse) {
                    packets.extend(request.restore(&assets));
                }
            } else if op == 20 {
                let sorting = InventorySort::parse(body)?;
                if session.scene != Scene::Town && sorting.list != 0 {
                    return Ok(packets);
                }
                packets.push(sorting.snapshot(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                packets.extend(crate::projection::containers::restore_after_move(
                    trade_locks::rows(&assets, 0),
                    &assets,
                    now,
                ));
            } else {
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                if let Some(discard) = &discard {
                    packets.extend(crate::projection::containers::shared_updates(
                        discard,
                        &assets,
                        &self.resources.items,
                    )?);
                    // 原快捷格可能已空或换物，按请求中的客户端模板识别纹章。
                    let items = &self.resources.items;
                    let was_charm = |template| {
                        let matches = |item: &resources::items::ItemDefinition| {
                            item.client_equipment
                                .is_some_and(|gear| gear.template == template)
                        };
                        if let Ok(item) = items.get(template)
                            && (matches(item) || item.client_material == Some(template))
                        {
                            return item.charm;
                        }
                        items.definitions().any(|item| item.charm && matches(item))
                    };
                    if super::discarded_shortcuts(discard).any(was_charm) {
                        let fame =
                            role.fame(&self.resources.catalog, items, assets.fame_equipment());
                        packets.extend(self.movement_actors(session, &assets, fame)?);
                    }
                }
                if op == 21 {
                    let template = wire::u32at(body, 0)?;
                    let vendor = self.resources.vendor.as_ref();
                    if let Some(vendor) = vendor
                        && vendor.purchase_limits.contains_key(&template)
                    {
                        packets.push(wire::shop::purchase_count_update(
                            &game::shops::purchase_counts(Some(vendor), &assets, now),
                        ));
                    }
                    if assets.shared_materials {
                        // 兑换可能已经扣空共享材料格，重传也须显式同步该格当前数量。
                        let catalog = &self.resources.items;
                        let (npc, shop) = wire::shop::Purchase::shop_identity(op, body)?;
                        let price = vendor
                            .filter(|vendor| (vendor.npc, vendor.shop) == (npc, shop))
                            .and_then(|vendor| vendor.material_prices.get(&template));
                        let material_slot = price
                            .map(|price| catalog.get(price.template))
                            .transpose()?
                            .and_then(|item| item.shared_material_slot());
                        let product_slot = game::shops::product(catalog, template)?
                            .shared_material_slot();
                        let slots: std::collections::BTreeSet<_> =
                            [material_slot, product_slot].into_iter().flatten().collect();
                        for slot in slots {
                            packets.push(inventory::bag_slot_update(
                                slot,
                                inventory::position(0, slot)?,
                                &assets,
                                catalog,
                            )?);
                        }
                    }
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    trade_locks::rows(&assets, 0),
                    &assets,
                    now,
                ));
                packets.extend(progress);
            }
        }
        Ok(packets)
    }
}

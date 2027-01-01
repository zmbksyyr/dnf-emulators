mod operations;
mod gift_boxes;
mod retry;
mod warehouse;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{AssetRepository, Assets, BAG_EQUIPMENT_PAGE, Container},
};
use wire::{
    Packet,
    inventory::{self, BagMove},
    reinforcement,
    runes::{self, RuneRequest},
    sorting::{self, InventorySort, SortLock},
    trade_locks,
};

#[derive(Clone, Copy)]
pub(crate) enum AssetRoute {
    Gear,
    Crafting,
    Shop,
    Inventory,
    Discard,
    Durability,
    Repair,
    Other,
}

fn discarded_shortcuts(request: &wire::discard::DiscardRequest) -> impl Iterator<Item = u32> {
    request.rows().iter().filter_map(|row| {
        let position = inventory::position(0, row.slot).ok()?;
        (position.container == Container::Shortcut).then_some(row.template)
    })
}

fn inventory_character(s: &Session) -> Option<u16> {
    s.selected.filter(|id| {
        s.account.is_some() && s.scene != Scene::Selection
            && s.role.as_ref().is_some_and(|role| role.id == *id)
    })
}

impl App {
    pub(crate) fn asset_route(&self, op: u16, body: &[u8]) -> Option<AssetRoute> {
        Some(match op {
            wire::gear_growth::GROW
            | wire::gear_upgrade::UPGRADE
            | wire::fusion::FUSE
            | wire::fusion::SEPARATE => AssetRoute::Gear,
            18 if wire::discard::DiscardRequest::parse(body).is_ok_and(|request| {
                !request.includes_shared_materials() || self.shared_materials
            }) =>
            {
                AssetRoute::Discard
            }
            21 | 22 | 707 => AssetRoute::Shop,
            19
            | 20
            | 305..=308
            | 400
            | wire::consumables::USE
            | runes::MOUNT
            | runes::REMOVE
            | sorting::LOCK
            | sorting::UNLOCK
            | trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK => AssetRoute::Inventory,
            reinforcement::USE_TICKET
            | wire::quality_box::USE
            | wire::forging::FORGE
            | wire::dimensional::INVEST
            | wire::enchant::APPLY_BEAD
            | wire::inheritance::INHERIT
            | inventory::MOUNT_GUARDIAN_GEM
            | wire::sockets::OPEN
            | wire::sockets::INLAY
            | wire::sockets::AVATAR_OPEN
            | wire::sockets::AVATAR_INLAY => AssetRoute::Crafting,
            48 => AssetRoute::Durability,
            23 => AssetRoute::Repair,
            18 => AssetRoute::Other,
            _ => return None,
        })
    }

    fn bag_movement(&self, s: &Session, id: u16, body: &[u8]) -> Result<Option<BagMove>> {
        if inventory_character(s) != Some(id) {
            return Ok(None);
        }
        if s.scene == Scene::Town {
            return crate::diagnostics::parsed(BagMove::parse(body)).map(Some);
        }
        let Ok(movement) = BagMove::parse(body) else { return Ok(None) };
        let mut bag = inventory::position(movement.from_list, movement.from)?;
        let mut worn = inventory::position(movement.to_list, movement.to)?;
        if bag.container == Container::Worn {
            std::mem::swap(&mut bag, &mut worn);
        }
        // 本人背包和穿戴操作由各自的槽位、资源和实物规则办理；仓库仍使用原入口。
        let shared_bag = self.shared_materials && movement.from_list == 0 && movement.to_list == 0
            && movement.uses_shared_materials()
            && [bag, worn].iter().all(|p| {
                matches!(p.container, Container::Bag | Container::SharedMaterial)
            });
        let same_bag = shared_bag || [bag, worn].iter().all(|p| {
            matches!(p.container, Container::Bag | Container::Shortcut)
        });
        let ordinary_wear = bag.container == Container::Bag && bag.slot < BAG_EQUIPMENT_PAGE
            && worn.container == Container::Worn && worn.slot < 16;
        let special_bag = bag.container == worn.container && matches!(bag.container,
            Container::Avatar | Container::Pet | Container::Medal | Container::Talisman
                | Container::Rune | Container::Jade);
        let special_wear = worn.container == Container::Worn && matches!(bag.container,
            Container::Avatar | Container::Pet | Container::Medal | Container::Talisman);
        if !same_bag && !ordinary_wear && !special_bag && !special_wear {
            return Ok(None);
        }
        if let Some(run) = &s.solo {
            ensure!(self.db.solo_run(id, run.dungeon_id())?.as_ref() == Some(run),
                "当前角色的战局已变化");
        }
        Ok(Some(movement))
    }

    fn movement_actors(&self, s: &Session, assets: &Assets, fame: u32) -> Result<Vec<Packet>> {
        if s.scene == Scene::Town {
            return self.equipment_actors(s, assets, fame);
        }
        let id = s.selected.context("缺少换装角色")?;
        Ok(vec![wire::character::fame(id, fame.max(s.epic_fame_floor))])
    }

    fn bag_movement_actors(&self, s: &Session, movement: &BagMove, assets: &Assets, fame: u32) -> Result<Vec<Packet>> {
        // 装扮和宠物的穿戴位置仍由原角色外观投影同步；其他专用栏已有独立槽位更新。
        if matches!((movement.from_list, movement.to_list), (1 | 7, 3) | (3, 1 | 7)) {
            return self.equipment_actors(s, assets, fame);
        }
        self.movement_actors(s, assets, fame)
    }

    pub(crate) fn inventory_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        if matches!(op, 305..=308) {
            return self.account_warehouse_request(s, op, b);
        }
        if op == wire::consumables::USE {
            let id = inventory_character(s).context("缺少当前道具使用角色")?;
            let request = crate::diagnostics::parsed(wire::consumables::UseItem::parse(b))?;
            crate::diagnostics::record(|f| f.item = Some(request.template));
            if self.guided_consumable(request.template) {
                return self.use_guide_consumable(s, id, request, now);
            }
            let combat = s.in_active_combat();
            ensure!(
                s.scene == Scene::Town || combat,
                "当前场景无法使用道具"
            );
            let revision = self.db.asset_revision(id)?;
            let (role, packets) = self.db.use_consumable(id, revision, |assets, role| {
                let before = assets.clone();
                assets.use_item(
                    &self.resources.items,
                    role,
                    request.source,
                    request.template,
                    combat,
                    now,
                )?;
                assets.items.sort_by_key(|item| item.position);
                let mut packets = vec![
                    request.ack(true),
                    inventory::bag_slot_update(
                        request.slot,
                        request.source,
                        assets,
                        &self.resources.items,
                    )?,
                ];
                packets.extend(inventory::acquired_bag_items(
                    &before,
                    assets,
                    &self.resources.items,
                )?);
                Ok(packets)
            })?;
            s.refresh_role(role);
            return Ok(packets);
        }
        if op == 400 {
            ensure!(
                s.account.is_some() && s.scene == Scene::Town,
                "扩容券只能在城镇使用"
            );
            let id = s.selected.context("缺少扩容券角色")?;
            let (slot, source) = inventory::warehouse_ticket_slot(b)?;
            return self.edit_player_assets(id, |_, assets, role| {
                assets.expand_warehouse(&self.resources.items, role, source)?;
                let mut packets = vec![wire::a(400, [1])];
                packets.extend(crate::projection::containers::warehouse_ticket_update(
                    slot,
                    source,
                    assets,
                    &self.resources.items,
                )?);
                Ok(packets)
            });
        }
        if op == 48 {
            let [slot] = b else {
                anyhow::bail!("耐久请求须携带一个装备槽")
            };
            if s.scene == Scene::Training {
                return Ok(vec![]);
            }
            ensure!(
                s.account.is_some() && s.in_active_combat(),
                "耐久请求需要已加载的存活角色"
            );
            let id = s.selected.context("缺少耐久请求角色")?;
            return self.edit_player_assets(id, |_, assets, _| {
                assets
                    .wear_equipment(&self.resources.items, *slot)?
                    .map(|position| {
                        inventory::durability_update(position, assets, &self.resources.items)
                    })
                    .into_iter()
                    .collect()
            });
        }
        if op == 23 {
            ensure!(
                s.account.is_some() && s.scene == Scene::Town,
                "普通修理需要在城镇进行"
            );
            let request = crate::diagnostics::parsed(inventory::RepairRequest::parse(b))?;
            let id = s.selected.context("缺少修理请求角色")?;
            return self.edit_player_assets(id, |_, assets, _| {
                let catalog = &self.resources.items;
                let before_gold = assets.gold;
                let changed = assets.repair_equipment(catalog, request.target)?;
                let mut packets = vec![request.ack(assets.gold)?];
                for position in changed {
                    packets.push(request.update(position, assets, catalog)?);
                }
                if assets.gold != before_gold {
                    packets.push(inventory::gold_update(assets));
                }
                Ok(packets)
            });
        }
        if op == 18 {
            let discard = wire::discard::DiscardRequest::parse(b);
            if s.scene == Scene::Town
                || discard.as_ref().is_ok_and(|request| {
                    !request.includes_shared_materials() || self.shared_materials
                })
            {
                let discard = discard?;
                ensure!(
                    !discard.includes_private_crystals() || s.in_active_combat(),
                    "私有晶块只能在战斗中消耗"
                );
                let consumes_crystals = discard.rows().iter().all(|row| row.action == 2);
                ensure!(
                    !consumes_crystals || (s.scene == Scene::Town
                            || s.in_active_combat()
                            || (s.scene == Scene::Training
                                && discard.includes_shared_materials()
                                && self.shared_materials)),
                    "当前场景无法消耗晶块"
                );
                let id = inventory_character(s).context("缺少丢弃角色")?;
                if s.scene == Scene::Training && consumes_crystals {
                    crate::diagnostics::route("training_crystals");
                    let ack = crate::diagnostics::parsed(wire::town::crystals(b))?;
                    // 只在快照上校验共享晶块的来源与数量，练习不写回资产。
                    let mut snapshot = self.db.assets(id)?;
                    operations::discard_items(&discard, &mut snapshot, &self.resources.items)?;
                    return Ok(vec![ack]);
                }
                let quest_items = discard.includes_quest_slots()
                    && !self.resources.quests.client_quests.is_empty();
                let shortcut = discarded_shortcuts(&discard).next().is_some();
                let revision = self.db.asset_revision(id)?;
                return self.db.with_quest(id, |tx| {
                    let role = tx.role()?;
                    let base = self.main_bag_template_for(&role)?;
                    // 混合丢弃只读一次任务进度。仅移除快捷格时等名望跨过门槛再读。
                    let states = match (quest_items, shortcut) {
                        (false, _) => None,
                        (true, true) => Some(tx.quest_progress(self.quest_progress_ids())?),
                        (true, false) => Some(
                            tx.quest_progress(self.resources.quests.client_quests.iter().copied())?,
                        ),
                    };
                    let fame = |assets: &Assets| {
                        role.fame(
                            &self.resources.catalog,
                            &self.resources.items,
                            assets.fame_equipment(),
                        )
                    };
                    let mut before = None;
                    let assets = tx.edit_assets(revision, |assets| {
                        let locks = trade_locks::rows(assets, 0);
                        assets.expire_trade_locks(now);
                        let prior = states
                            .as_ref()
                            .map(|states| self.active_quest_rows(states, Some(assets)))
                            .transpose()?;
                        before = Some((locks, prior, shortcut.then(|| fame(assets))));
                        operations::discard_items(&discard, assets, &self.resources.items)?;
                        if let Some(states) = &states {
                            self.check_story_material_discard(&role, states, assets, &discard)?;
                        }
                        Ok(())
                    })?;
                    let (previous_locks, prior, prior_fame) =
                        before.context("缺少丢弃前的角色状态")?;
                    let items = &self.resources.items;
                    let mut packets = vec![discard.ack()];
                    if s.scene == Scene::Solo
                        && s.in_active_combat()
                        && let [row] = discard.rows()
                        && row.action == 2
                        && (3033..=3037).contains(&row.template)
                        && let Some(stack) = assets
                            .items
                            .iter()
                            .find(|item| inventory::client_bag_slot(item) == Some(row.slot))
                        && stack.quantity > 0
                        && inventory::client_id(items, stack) == Some(row.template)
                    {
                        packets.push(inventory::bag_slot_update(
                            row.slot,
                            stack.position,
                            &assets,
                            items,
                        )?);
                    } else {
                        packets.push(inventory::main_inventory(base, &assets, items)?);
                        packets.extend(crate::projection::containers::shared_updates(
                            &discard, &assets, items,
                        )?);
                    }
                    let change = prior_fame.map(|previous| (previous, fame(&assets)));
                    if let Some((previous, current)) = change {
                        if current.max(s.epic_fame_floor) != previous.max(s.epic_fame_floor) {
                            packets.extend(self.movement_actors(s, &assets, current)?);
                        }
                    }
                    packets.extend(crate::projection::containers::restore_after_move(
                        previous_locks,
                        &assets,
                        now,
                    ));
                    if let Some(states) = &states {
                        let current = self.active_quest_rows(states, Some(&assets))?;
                        if prior.as_ref() != Some(&current) {
                            packets.push(wire::quests::active_progress(&current)?);
                        }
                    }
                    if let Some((previous, current)) = change {
                        packets.extend(self.equipment_quest_update(
                            &role,
                            previous,
                            current,
                            || match states {
                                Some(states) => Ok(states),
                                None => tx.quest_progress(self.quest_progress_ids()),
                            },
                        )?);
                    }
                    Ok(packets)
                });
            }
        }
        if op == 19
            && let Some(id) = s.selected
            && let Some(movement) = self.bag_movement(s, id, b)?
        {
            if movement.changes_equipment() {
                crate::diagnostics::route("equipment_change");
            }
            crate::diagnostics::record(|f| {
                f.item = Some(movement.source);
                f.quantity = Some(movement.quantity)
            });
            let revision = self.db.asset_revision(id)?;
            let (packets, avatar_action) = self.db.with_quest(id, |tx| {
                let role = tx.role()?;
                let base = self.main_bag_template_for(&role)?;
                let mut moved = None;
                let assets = tx.edit_assets(revision, |assets| {
                    let locks = trade_locks::rows(assets, 0);
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    assets.expire_trade_locks(now);
                    if movement.uses_account_warehouse() {
                        self.check_account_warehouse_stage(assets)?;
                    }
                    let quantity =
                        operations::move_bag(&movement, assets, &self.resources.items, &role)?;
                    assets.items.sort_by_key(|item| item.position);
                    moved = Some((locks, fame, quantity));
                    Ok(())
                })?;
                let (previous_locks, prior_fame, quantity) = moved.context("缺少物品移动结果")?;
                let mut packets = vec![movement.ack(quantity)];
                packets.extend(crate::projection::containers::movement(
                    &movement,
                    (s.scene == Scene::Town || (movement.from_list == 0 && movement.to_list == 0)).then_some(base),
                    id,
                    &assets,
                    &self.resources.items,
                    false,
                )?);
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                let avatar_action = s.unique_avatar_action.filter(|&(set, _)| {
                    assets.unique_avatar_set(&self.resources.items, &role) == Some(set)
                });
                if movement.changes_equipment() || fame != prior_fame {
                    packets.extend(self.bag_movement_actors(s, &movement, &assets, fame)?);
                    packets.extend(self.equipment_quest_update(&role, prior_fame, fame, || {
                        tx.quest_progress(self.quest_progress_ids())
                    })?);
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    &assets,
                    now,
                ));
                Ok((packets, avatar_action))
            })?;
            s.unique_avatar_action = avatar_action;
            return Ok(packets);
        }
        if op == 20
            && let Some(id) = inventory_character(s)
        {
            let sorting = crate::diagnostics::parsed(InventorySort::parse(b))?;
            if s.scene != Scene::Town && sorting.list != 0 {
                crate::diagnostics::reject("validate", "wrong_scene");
                return Ok(vec![]);
            }
            return self.edit_player_assets(id, |base, assets, _| {
                let previous_locks = trade_locks::rows(assets, 0);
                assets.expire_trade_locks(now);
                if sorting.uses_account_warehouse() {
                    self.check_account_warehouse_stage(assets)?;
                }
                operations::sort_inventory(&sorting, assets, &self.resources.items)?;
                assets.items.sort_by_key(|item| item.position);
                let mut packets = vec![
                    sorting.acknowledgment(),
                    sorting.snapshot(base, assets, &self.resources.items)?,
                ];
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    assets,
                    now,
                ));
                Ok(packets)
            });
        }
        if matches!(op, sorting::LOCK | sorting::UNLOCK) {
            let character = inventory_character(s).context("缺少整理锁角色")?;
            let request = SortLock::parse(b)?;
            ensure!(s.scene == Scene::Town || !matches!(request.position.container,
                Container::Warehouse | Container::AccountWarehouse), "仓库整理锁需要在城镇操作");
            let locked = op == sorting::LOCK;
            return self.edit_player_assets(character, |_, assets, _| {
                if request.position.container == Container::AccountWarehouse {
                    self.check_account_warehouse_stage(assets)?;
                }
                operations::set_sort_lock(&request, assets, &self.resources.items, locked)?;
                Ok(vec![request.acknowledgment(locked)])
            });
        }
        if matches!(op, trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK) {
            let id = inventory_character(s).context("缺少交易保护角色")?;
            let request = trade_locks::Request::parse(op, b)?;
            ensure!(s.scene == Scene::Town || !matches!(request.position.container,
                Container::Warehouse | Container::AccountWarehouse), "仓库交易保护需要在城镇操作");
            let mut deadline = None;
            let packets = self.edit_player_assets(id, |_, assets, _| {
                if request.position.container == Container::AccountWarehouse {
                    self.check_account_warehouse_stage(assets)?;
                }
                let previous_locks = trade_locks::rows(assets, 0);
                assets.expire_trade_locks(now);
                let state = assets.change_trade_lock(
                    &self.resources.items,
                    request.position,
                    request.action,
                    now,
                )?;
                let mut packets = vec![request.accepted(state)];
                deadline = assets.next_trade_unlock(now);
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    assets,
                    now,
                ));
                Ok(packets)
            })?;
            s.trade_unlock_deadline = deadline;
            return Ok(packets);
        }
        if matches!(op, runes::MOUNT | runes::REMOVE)
            && s.scene == Scene::Town
            && let Some(id) = s.selected
        {
            let request = RuneRequest::parse(op, b)?;
            return self.edit_player_assets(id, |_, assets, role| {
                if let Some((source, template)) = request.source() {
                    assets.mount_rune(
                        &self.resources.items,
                        role,
                        request.socket(),
                        source,
                        template,
                    )?;
                } else {
                    assets.remove_rune(&self.resources.items, request.socket())?;
                };
                assets.items.sort_by_key(|item| item.position);
                let mut packets =
                    vec![inventory::talisman_inventory(assets, &self.resources.items)];
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                packets.extend(self.equipment_actors(s, assets, fame)?);
                packets.push(request.ack());
                Ok(packets)
            });
        }
        if op != 18 {
            crate::diagnostics::reject("validate", "wrong_scene");
        }
        self.dispatch_scene(s, op, b, now)
    }

    pub(crate) fn expire_trade_unlocks(
        &self,
        s: &mut Session,
        now: u64,
    ) -> Result<Option<Vec<Packet>>> {
        if s.trade_unlock_deadline.is_none_or(|at| at > now) {
            return Ok(None);
        }
        crate::diagnostics::route("trade_unlock_timeout");
        let id = s.selected.context("缺少交易保护角色")?;
        let mut next = None;
        let packets = self.edit_player_assets(id, |_, assets, _| {
            // 到期前可能已穿戴或转入金库。仅以本次事务读到的位置生成解除通知。
            let previous = trade_locks::rows(assets, 0);
            assets.expire_trade_locks(now);
            next = assets.next_trade_unlock(now);
            Ok(crate::projection::containers::cleared_locks(
                &previous,
                &trade_locks::rows(assets, now),
            ))
        })?;
        s.trade_unlock_deadline = next;
        Ok((!packets.is_empty()).then_some(packets))
    }

    pub(crate) fn edit_player_assets(
        &self,
        id: u16,
        edit: impl FnOnce(&[u8], &mut Assets, &Role) -> Result<Vec<Packet>>,
    ) -> Result<Vec<Packet>> {
        let revision = self.db.asset_revision(id)?;
        let mut packets = None;
        let mut gold_delta = None;
        self.db.edit_assets(id, revision, |assets, role| {
            let before = assets.gold;
            packets = Some(edit(self.main_bag_template_for(role)?, assets, role)?);
            if assets.gold != before {
                gold_delta = assets.gold.checked_sub(before);
            }
            Ok(())
        })?;
        crate::diagnostics::record(|f| f.gold_delta = gold_delta);
        packets.context("缺少已提交资产回执")
    }
}

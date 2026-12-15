mod operations;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{
    Repository, Role,
    inventory::{AssetRepository, Assets},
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
            let combat = s.in_active_combat();
            ensure!(
                s.account.is_some() && (s.scene == Scene::Town || combat),
                "当前场景无法使用道具"
            );
            let id = s.selected.context("缺少道具使用角色")?;
            let request = wire::consumables::UseItem::parse(b)?;
            return self.edit_player_assets(id, |_, assets, role| {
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
            });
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
            let request = inventory::RepairRequest::parse(b)?;
            let id = s.selected.context("缺少修理请求角色")?;
            return self.edit_player_assets(id, |_, assets, _| {
                assets.repair_equipment(&self.resources.items, request.target)?;
                Ok(vec![request.ack(assets.gold)?])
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
                ensure!(
                    s.account.is_some()
                        && (s.scene == Scene::Town
                            || s.in_active_combat()
                            || (s.scene == Scene::Training
                                && discard.includes_shared_materials()
                                && self.shared_materials)),
                    "当前场景无法丢弃物品"
                );
                let id = s.selected.context("缺少丢弃角色")?;
                let quest_items = discard.includes_quest_slots()
                    && !self.resources.quests.client_quests.is_empty();
                let states = quest_items
                    .then(|| {
                        self.db
                            .quest_progress(id, self.resources.quests.client_quests.iter().copied())
                    })
                    .transpose()?;
                return self.edit_player_assets(id, |base, assets, _| {
                    let previous_locks = trade_locks::rows(assets, 0);
                    assets.expire_trade_locks(now);
                    let prior = states
                        .as_ref()
                        .map(|states| self.active_quest_rows(states, Some(assets)))
                        .transpose()?;
                    operations::discard_items(&discard, assets, &self.resources.items)?;
                    let mut packets = vec![
                        discard.ack(),
                        inventory::main_inventory(base, assets, &self.resources.items)?,
                    ];
                    packets.extend(crate::projection::containers::shared_updates(
                        &discard,
                        assets,
                        &self.resources.items,
                    )?);
                    packets.extend(crate::projection::containers::restore_after_move(
                        previous_locks,
                        assets,
                        now,
                    ));
                    if let Some(states) = &states {
                        let current = self.active_quest_rows(states, Some(assets))?;
                        if prior.as_ref() != Some(&current) {
                            packets.push(wire::quests::active_progress(&current)?);
                        }
                    }
                    Ok(packets)
                });
            }
        }
        if op == 19
            && s.scene == Scene::Town
            && let Some(id) = s.selected
        {
            let movement = BagMove::parse(b)?;
            return self.edit_player_assets(id, |base, assets, role| {
                let previous_locks = trade_locks::rows(assets, 0);
                let prior_fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                assets.expire_trade_locks(now);
                if movement.uses_account_warehouse() {
                    self.check_account_warehouse_stage(assets)?;
                }
                let quantity =
                    operations::move_bag(&movement, assets, &self.resources.items, role)?;
                assets.items.sort_by_key(|item| item.position);
                let mut packets = vec![movement.ack(quantity)];
                packets.extend(crate::projection::containers::movement(
                    &movement,
                    base,
                    id,
                    assets,
                    &self.resources.items,
                )?);
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                if movement.changes_equipment() || fame != prior_fame {
                    packets.extend(self.equipment_actors(s, assets, fame)?);
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    assets,
                    now,
                ));
                Ok(packets)
            });
        }
        if op == 20
            && s.scene == Scene::Town
            && let Some(id) = s.selected
        {
            let sorting = InventorySort::parse(b)?;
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
            ensure!(
                s.account.is_some() && s.scene == Scene::Town,
                "整理锁需要已入城角色"
            );
            let character = s.selected.context("缺少整理锁角色")?;
            let request = SortLock::parse(b)?;
            let locked = op == sorting::LOCK;
            return self.edit_player_assets(character, |_, assets, _| {
                operations::set_sort_lock(&request, assets, &self.resources.items, locked)?;
                Ok(vec![request.acknowledgment(locked)])
            });
        }
        if matches!(op, trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK) {
            ensure!(
                s.account.is_some() && s.scene == Scene::Town,
                "交易保护需要已入城角色"
            );
            let id = s.selected.context("缺少交易保护角色")?;
            let request = trade_locks::Request::parse(op, b)?;
            return self.edit_player_assets(id, |_, assets, _| {
                let previous_locks = trade_locks::rows(assets, 0);
                assets.expire_trade_locks(now);
                let state = assets.change_trade_lock(
                    &self.resources.items,
                    request.position,
                    request.action,
                    now,
                )?;
                let mut packets = vec![request.accepted(state)];
                packets.extend(crate::projection::containers::restore_after_move(
                    previous_locks,
                    assets,
                    now,
                ));
                Ok(packets)
            });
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
        self.dispatch_scene(s, op, b, now)
    }

    fn check_account_warehouse_stage(&self, assets: &Assets) -> Result<()> {
        self.resources
            .account_warehouse_rules
            .as_ref()
            .and_then(|rules| rules.stage(assets.account_warehouse.capacity))
            .context("账号金库未开通或档位不可用")?;
        Ok(())
    }

    fn account_warehouse_request(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
    ) -> Result<Vec<Packet>> {
        ensure!(
            session.account.is_some() && session.scene == Scene::Town,
            "账号金库需要已入城角色"
        );
        let id = session.selected.context("缺少账号金库角色")?;
        let rules = self
            .resources
            .account_warehouse_rules
            .as_ref()
            .context("缺少账号金库档位资源")?;
        if matches!(op, 305 | 306) {
            ensure!(body.is_empty(), "账号金库开通或升级请求长度无效");
            self.edit_player_assets(id, |base, assets, role| {
                let before = assets.shared_materials.then(|| assets.clone());
                assets.upgrade_account_warehouse(role, rules, &self.resources.items, op == 305)?;
                let mut packets = vec![
                    wire::a(op, [1]),
                    inventory::main_inventory(base, assets, &self.resources.items)?,
                    inventory::account_warehouse(assets, &self.resources.items)?,
                ];
                if let Some(before) = &before {
                    packets.extend(crate::projection::containers::changed_shared_materials(
                        before,
                        assets,
                        &self.resources.items,
                    )?);
                }
                Ok(packets)
            })
        } else {
            ensure!(body.len() == 4, "账号金库金币请求长度无效");
            let amount = wire::u32at(body, 0)?;
            self.edit_player_assets(id, |_, assets, role| {
                assets.transfer_account_gold(role, rules, op == 307, amount)?;
                let mut acknowledgment = vec![1];
                acknowledgment.extend(amount.to_le_bytes());
                Ok(vec![
                    wire::a(op, acknowledgment),
                    inventory::gold_update(assets),
                    inventory::account_warehouse(assets, &self.resources.items)?,
                ])
            })
        }
    }

    pub(crate) fn edit_player_assets(
        &self,
        id: u16,
        edit: impl FnOnce(&[u8], &mut Assets, &Role) -> Result<Vec<Packet>>,
    ) -> Result<Vec<Packet>> {
        let base = self.main_bag_template(id)?;
        let revision = self.db.assets(id)?.revision;
        let mut packets = None;
        self.db.edit_assets(id, revision, |assets, role| {
            packets = Some(edit(base, assets, role)?);
            Ok(())
        })?;
        packets.context("缺少已提交资产回执")
    }

    pub(crate) fn restore_inventory_retry(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        let mut packets = wire::rejected(op, body);
        if (session.scene == Scene::Town
            || matches!(op, 18 | wire::consumables::USE) && session.in_active_combat()
            || op == 18 && self.shared_materials && session.scene == Scene::Training)
            && let Some(id) = session.selected
        {
            let assets = self.db.assets(id)?;
            let base = self.main_bag_template(id)?;
            if op == wire::consumables::USE {
                let request = wire::consumables::UseItem::parse(body)?;
                packets.push(inventory::bag_slot_update(
                    request.slot,
                    request.source,
                    &assets,
                    &self.resources.items,
                )?);
            } else if op == reinforcement::USE_TICKET {
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                packets.push(inventory::gold_update(&assets));
                let request = reinforcement::Request::parse(body)?;
                if request.target.container == game::inventory::Container::Worn {
                    let fame = self.db.get(id)?.fame(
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
                    let fame = self.db.get(id)?.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == wire::dimensional::INVEST {
                packets.push(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
            } else if op == wire::enchant::APPLY_BEAD {
                let request = wire::enchant::Request::parse(body)?;
                packets.extend(crate::projection::equipment::enchant(
                    &request,
                    &assets,
                    &self.resources.items,
                )?);
                if request.target.container == game::inventory::Container::Worn {
                    let fame = self.db.get(id)?.fame(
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
                    let fame = self.db.get(id)?.fame(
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
                    let fame = self.db.get(id)?.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
            } else if op == 19 {
                let movement = BagMove::parse(body)?;
                packets.extend(crate::projection::containers::movement(
                    &movement,
                    base,
                    id,
                    &assets,
                    &self.resources.items,
                )?);
                if movement.changes_equipment() || movement.moves_shortcut() {
                    let fame = self.db.get(id)?.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(session, &assets, fame)?);
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    trade_locks::rows(&assets, 0),
                    &assets,
                    now,
                ));
            } else if matches!(op, trade_locks::LOCK..=trade_locks::CANCEL_UNLOCK) {
                packets.push(trade_locks::Request::parse(op, body)?.refresh(&assets, now));
            } else if matches!(op, runes::MOUNT | runes::REMOVE) {
                packets.push(inventory::talisman_inventory(
                    &assets,
                    &self.resources.items,
                ));
                let fame = self.db.get(id)?.fame(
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
            } else if op == 400 {
                let (slot, source) = inventory::warehouse_ticket_slot(body)?;
                packets.extend(crate::projection::containers::warehouse_ticket_update(
                    slot,
                    source,
                    &assets,
                    &self.resources.items,
                )?);
            } else if matches!(op, sorting::LOCK | sorting::UNLOCK) {
                packets.extend(SortLock::parse(body)?.restore(&assets));
            } else if op == 20 {
                packets.push(InventorySort::parse(body)?.snapshot(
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
                if op == 18 {
                    packets.extend(crate::projection::containers::shared_updates(
                        &wire::discard::DiscardRequest::parse(body)?,
                        &assets,
                        &self.resources.items,
                    )?);
                }
                if op == 21
                    && let Some(vendor) = &self.resources.vendor
                    && vendor.purchase_limits.contains_key(&wire::u32at(body, 0)?)
                {
                    packets.push(wire::shop::purchase_count_update(
                        &game::shops::purchase_counts(Some(vendor), &assets, now),
                    ));
                }
                packets.extend(crate::projection::containers::restore_after_move(
                    trade_locks::rows(&assets, 0),
                    &assets,
                    now,
                ));
            }
        }
        Ok(packets)
    }
}

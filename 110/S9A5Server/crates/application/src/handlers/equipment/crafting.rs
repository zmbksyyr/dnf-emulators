use super::draw_crafting;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{equipment::DimensionalMode, inventory::AssetRepository};
use wire::{Packet, inventory, reinforcement};

impl App {
    pub(crate) fn crafting_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        if op == wire::quality_box::USE {
            return self.quality_box_request(s, b, now);
        }
        if op == reinforcement::USE_TICKET {
            return self.reinforce(s, b, now, draw_crafting);
        }
        if op == wire::forging::FORGE {
            return self.forge(s, b, now, || draw_crafting(10_000));
        }
        if op == wire::dimensional::INVEST {
            ensure!(s.scene == Scene::Town, "异次元属性书只能在城镇使用");
            let character = s.selected.context("缺少使用异次元属性书的角色")?;
            let request = wire::dimensional::Request::parse(b)?;
            if request.invest.mode == DimensionalMode::RandomUpgrade {
                return self.edit_equipment(character, |_, assets, role| {
                    assets.expire_trade_locks(now);
                    let (attribute, remaining, level) = assets.invest_dimension(
                        &self.resources.items, role, &request.invest, now, draw_crafting,
                    )?;
                    let mut packets = vec![
                        request.random_applied(attribute, remaining, level.context("缺少随机增幅结果")?),
                        inventory::bag_slot_update(request.source_slot, request.invest.source, assets, &self.resources.items)?,
                        inventory::slot_update(request.target_list, request.target_slot, request.invest.target, assets, &self.resources.items)?,
                    ];
                    let fame = role.fame(&self.resources.catalog, &self.resources.items, assets.fame_equipment());
                    packets.extend(self.equipment_actors(s, assets, fame)?);
                    Ok(packets)
                });
            }
            return self.edit_player_assets(character, |base, assets, role| {
                assets.expire_trade_locks(now);
                let (attribute, remaining, _) =
                    assets.invest_dimension(&self.resources.items, role, &request.invest, now, draw_crafting)?;
                Ok(vec![
                    request.applied(attribute, remaining),
                    inventory::main_inventory(base, assets, &self.resources.items)?,
                ])
            });
        }
        if op == wire::enchant::APPLY_BEAD {
            ensure!(s.scene == Scene::Town, "普通宝珠只能在城镇使用");
            let character = s.selected.context("缺少附魔角色")?;
            let request = wire::enchant::Request::parse(b)?;
            return self.edit_equipment(character, |_, assets, role| {
                assets.expire_trade_locks(now);
                assets.apply_bead(
                    &self.resources.items,
                    role,
                    request.source,
                    request.target,
                    now,
                )?;
                let mut packets =
                    crate::projection::equipment::enchant(&request, assets, &self.resources.items)?;
                packets.push(request.applied());
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(s, assets, fame)?);
                }
                Ok(packets)
            });
        }
        if op == wire::inheritance::INHERIT {
            let character = s.selected.context("缺少继承角色")?;
            let location = s.town_region().context("装备继承只能在城镇使用")?;
            let (completed, active) = self.entry_quest_states(character)?;
            let rules = self
                .resources
                .equipment
                .npc_inheritance
                .as_ref()
                .context("普通装备继承未开放")?;
            let request = wire::inheritance::Request::parse(b)?;
            return self.edit_equipment(character, |base, assets, role| {
                ensure!(
                    self.resources
                        .town_shops
                        .offers_inheritance(location, role.level, &completed, &active),
                    "当前区域没有装备继承 NPC"
                );
                assets.expire_trade_locks(now);
                assets.inherit(
                    &self.resources.items,
                    rules,
                    &game::equipment::Inheritance {
                        source: request.source,
                        target: request.target,
                        source_template: request.source_template,
                        target_template: request.target_template,
                        currency: request.currency,
                    },
                )?;
                let mut packets = vec![
                    request.applied(),
                    inventory::main_inventory(base, assets, &self.resources.items)?,
                ];
                if request.currency == 0 {
                    packets.push(inventory::gold_update(assets));
                }
                let worn = crate::projection::equipment::worn_updates(
                    &request,
                    assets,
                    &self.resources.items,
                )?;
                if !worn.is_empty() {
                    packets.extend(worn);
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(s, assets, fame)?);
                }
                Ok(packets)
            });
        }
        if op == inventory::MOUNT_GUARDIAN_GEM {
            ensure!(s.scene == Scene::Town, "守护珠只能在城镇镶嵌");
            let character = s.selected.context("缺少守护珠操作角色")?;
            let request = inventory::GuardianGemMount::parse(b)?;
            return self.edit_player_assets(character, |_, assets, role| {
                assets.expire_trade_locks(now);
                assets.mount_guardian_gem(
                    &self.resources.items,
                    role,
                    request.medal,
                    request.gem_slot,
                    request.gem,
                    request.socket,
                )?;
                let mut packets =
                    crate::projection::equipment::guardian_gems(assets, &self.resources.items)?
                        .to_vec();
                packets.push(wire::a(op, [1]));
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                packets.extend(self.equipment_actors(s, assets, fame)?);
                Ok(packets)
            });
        }
        if matches!(
            op,
            wire::sockets::OPEN
                | wire::sockets::INLAY
                | wire::sockets::AVATAR_OPEN
                | wire::sockets::AVATAR_INLAY
        ) {
            ensure!(s.scene == Scene::Town, "徽章打孔和镶嵌只能在城镇使用");
            let character = s.selected.context("缺少徽章操作角色")?;
            if matches!(op, wire::sockets::OPEN | wire::sockets::AVATAR_OPEN) {
                let request = wire::sockets::Open::parse(op, b)?;
                return self.edit_player_assets(character, |_, assets, role| {
                    assets.expire_trade_locks(now);
                    if op == wire::sockets::AVATAR_OPEN {
                        assets.drill_avatar(
                            &self.resources.items,
                            role,
                            request.source,
                            request.target,
                            request.template,
                        )?;
                    } else {
                        assets.open_sockets(
                            &self.resources.items,
                            role,
                            request.source,
                            request.target,
                            request.template,
                        )?;
                    }
                    crate::projection::equipment::open(&request, assets, &self.resources.items)
                });
            }
            let request = wire::sockets::Inlay::parse(op, b)?;
            return self.edit_equipment(character, |_, assets, role| {
                assets.expire_trade_locks(now);
                if op == wire::sockets::AVATAR_INLAY {
                    assets.inlay_avatar_emblems(
                        &self.resources.items,
                        role,
                        request.target,
                        request.template,
                        &request.emblems,
                    )?;
                } else {
                    assets.inlay_emblems(
                        &self.resources.items,
                        role,
                        request.target,
                        request.template,
                        &request.emblems,
                    )?;
                }
                let mut packets =
                    crate::projection::equipment::inlay(&request, assets, &self.resources.items)?;
                if request.target.container == game::inventory::Container::Worn {
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    packets.extend(self.equipment_actors(s, assets, fame)?);
                }
                packets.push(request.applied(assets));
                Ok(packets)
            });
        }
        crate::diagnostics::reject("validate", "wrong_scene");
        self.dispatch_scene(s, op, b, now)
    }
    pub(crate) fn reinforce(
        &self,
        session: &Session,
        body: &[u8],
        now: u64,
        draw: impl FnOnce(u32) -> Result<u32>,
    ) -> Result<Vec<Packet>> {
        ensure!(session.scene == Scene::Town, "强化只能在城镇使用");
        let character = session.selected.context("缺少强化角色")?;
        let request = crate::diagnostics::parsed(reinforcement::Request::parse(body))?;
        let current = self.db.assets(character)?;
        let source = current
            .items
            .iter()
            .find(|item| item.position == request.source)
            .context("缺少强化来源")?;
        let definition = self.resources.items.get(source.template)?;
        let ticket = if request.amplify {
            definition.amplification_ticket.is_some()
        } else {
            definition.reinforcement_ticket.is_some()
        };
        let npc = if ticket {
            None
        } else {
            ensure!(request.source.container != game::inventory::Container::Shortcut, "快捷栏增幅需要固定增幅券");
            let rules = if request.amplify {
                &self.resources.equipment.npc_amplification
            } else {
                &self.resources.equipment.npc_reinforcement
            }
            .as_ref()
            .context("该 NPC 打造类型未开放")?;
            let location = session.town_region().context("当前区域没有打造 NPC")?;
            let (completed, active) = self.entry_quest_states(character)?;
            let level = session.level().context("缺少强化角色等级")?;
            ensure!(
                self.resources.town_shops.offers_enhancement(
                    location,
                    level,
                    &completed,
                    &active,
                    request.amplify
                ),
                "当前区域没有对应打造 NPC"
            );
            Some(rules)
        };
        self.edit_equipment(character, |base, assets, role| {
            assets.expire_trade_locks(now);
            ensure!(assets.revision == current.revision, "强化前资产已变化");
            let result = if let Some(rules) = npc {
                assets.enhance_at_npc(
                    &self.resources.items,
                    rules,
                    request.source,
                    request.target,
                    request.template,
                    request.amplify.then_some(role),
                    || draw(100_000),
                )?
            } else {
                assets.use_enhancement_ticket(
                    &self.resources.items,
                    request.source,
                    request.target,
                    request.template,
                    role,
                    request.amplify,
                    || Ok(u8::try_from(draw(100)?)?),
                )?
            };
            let mut packets = vec![
                request.applied(result, ticket),
                inventory::main_inventory(base, assets, &self.resources.items)?,
            ];
            if npc.is_some() {
                packets.push(inventory::gold_update(assets));
            }
            if request.target.container == game::inventory::Container::Worn {
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                packets.extend(self.equipment_actors(session, assets, fame)?);
            }
            Ok(packets)
        })
    }

    pub(crate) fn forge(
        &self,
        session: &Session,
        body: &[u8],
        now: u64,
        draw: impl FnOnce() -> Result<u32>,
    ) -> Result<Vec<Packet>> {
        let location = session.town_region().context("锻造只能在城镇使用")?;
        let character = session.selected.context("缺少锻造角色")?;
        let request = crate::diagnostics::parsed(wire::forging::Request::parse(body))?;
        let npc = if request.using_ticket {
            None
        } else {
            let rules = self
                .resources
                .equipment
                .npc_forging
                .as_ref()
                .context("普通 NPC 锻造未开放")?;
            let (completed, active) = self.entry_quest_states(character)?;
            let level = session.level().context("缺少锻造角色等级")?;
            ensure!(
                self.resources
                    .town_shops
                    .offers_forging(location, level, &completed, &active),
                "当前区域没有锻造 NPC"
            );
            Some(rules)
        };
        self.edit_equipment(character, |base, assets, role| {
            assets.expire_trade_locks(now);
            let result = assets.forge_weapon(
                &self.resources.items,
                npc,
                request.source,
                request.target,
                request.template,
                role,
                draw,
            )?;
            let mut packets = vec![
                request.applied(result),
                inventory::main_inventory(base, assets, &self.resources.items)?,
            ];
            if request.target.container == game::inventory::Container::Worn {
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                packets.extend(self.equipment_actors(session, assets, fame)?);
            }
            Ok(packets)
        })
    }
}

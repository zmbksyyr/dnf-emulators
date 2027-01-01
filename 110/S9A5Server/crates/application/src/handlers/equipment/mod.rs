mod crafting;
mod disassembly;
mod quality;
use crate::App;
use crate::session::Session;
use anyhow::{Context, Result, ensure};
use game::{
    Repository, Role,
    inventory::{AssetRepository, Assets, Container, Position},
};
use wire::{Packet, fusion, gear_growth, gear_upgrade, inventory};

impl App {
    // 在穿戴栏直接打造也会跨过任务名望门槛，须和换装一样在提交前预检任务书。
    pub(crate) fn edit_equipment(
        &self,
        character: u16,
        edit: impl FnOnce(&[u8], &mut Assets, &Role) -> Result<Vec<Packet>>,
    ) -> Result<Vec<Packet>> {
        let revision = self.db.asset_revision(character)?;
        let mut gold_delta = None;
        let packets = self.db.with_quest(character, |tx| {
            let role = tx.role()?;
            let fame = |assets: &Assets| {
                role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                )
            };
            let mut packets = Vec::new();
            tx.edit_assets(revision, |assets| {
                let gold = assets.gold;
                let before = self.quest_fame_needed(&role).then(|| fame(assets));
                packets = edit(self.main_bag_template_for(&role)?, assets, &role)?;
                if let Some(before) = before {
                    packets.extend(self.equipment_quest_update(
                        &role,
                        before,
                        fame(assets),
                        || tx.quest_progress(self.quest_progress_ids()),
                    )?);
                }
                if gold != assets.gold {
                    gold_delta = assets.gold.checked_sub(gold);
                }
                Ok(())
            })?;
            Ok(packets)
        })?;
        crate::diagnostics::record(|f| f.gold_delta = gold_delta);
        Ok(packets)
    }

    pub(crate) fn gear_request(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        match op {
            gear_growth::GROW => self.grow_gear(session, body, now),
            gear_upgrade::UPGRADE => self.upgrade_gear(session, body, now),
            fusion::FUSE | fusion::SEPARATE => self.fuse_gear(session, op, body, now),
            _ => unreachable!(),
        }
    }

    pub(crate) fn restore_gear_retry(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
    ) -> Result<Vec<Packet>> {
        let mut packets = wire::rejected(op, body);
        if session.scene == crate::session::Scene::Town {
            packets.extend(self.refresh_gear_progression(session, op, body)?);
        }
        Ok(packets)
    }

    fn grow_gear(&self, session: &Session, body: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少装备成长角色")?;
        let location = session.town_region().context("装备成长只能在城镇使用")?;
        let rules = self
            .resources
            .equipment
            .gear_growth
            .as_ref()
            .context("装备成长未开放")?;
        let (completed, active) = self.entry_quest_states(character)?;
        let request = crate::diagnostics::parsed(gear_growth::Request::parse(body))?;
        crate::diagnostics::record(|f| f.item = Some(request.template));
        self.edit_equipment(character, |base, assets, role| {
            ensure!(
                self.resources
                    .town_shops
                    .allows_region(location, role.level, &completed, &active),
                "装备成长需要已开放的城镇"
            );
            assets.expire_trade_locks(now);
            let bonus = assets.grow_equipment(
                &self.resources.items,
                rules,
                request.target,
                request.template,
                request.stones,
                draw_crafting,
            )?;
            let mut packets = self.gear_update(
                session,
                base,
                assets,
                role,
                request.target,
                request.slot_update(assets, &self.resources.items)?,
            )?;
            packets.push(gear_growth::applied(bonus.animation, bonus.super_success));
            Ok(packets)
        })
    }

    fn upgrade_gear(&self, session: &Session, body: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少神装备升级角色")?;
        let location = session.town_region().context("神装备升级只能在城镇使用")?;
        let rules = self
            .resources
            .equipment
            .gear_upgrade
            .as_ref()
            .context("神装备升级未开放")?;
        let (completed, active) = self.entry_quest_states(character)?;
        let request = crate::diagnostics::parsed(gear_upgrade::Request::parse(body))?;
        self.edit_equipment(character, |base, assets, role| {
            ensure!(
                self.resources
                    .town_shops
                    .offers_gear_upgrade(location, role.level, &completed, &active),
                "当前区域没有神装备升级 NPC"
            );
            assets.expire_trade_locks(now);
            let template =
                assets.upgrade_gear(&self.resources.items, rules, role, request.target)?;
            let mut packets = self.gear_update(
                session,
                base,
                assets,
                role,
                request.target,
                request.target_update(assets, &self.resources.items)?,
            )?;
            packets.push(request.applied(template));
            Ok(packets)
        })
    }

    fn fuse_gear(&self, session: &Session, op: u16, body: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少装备融合角色")?;
        let location = session.town_region().context("装备融合只能在城镇使用")?;
        let rules = self
            .resources
            .equipment
            .gear_fusion
            .as_ref()
            .context("装备融合未开放")?;
        let (completed, active) = self.entry_quest_states(character)?;
        self.edit_equipment(character, |base, assets, role| {
            ensure!(
                self.resources
                    .town_shops
                    .allows_region(location, role.level, &completed, &active),
                "装备融合需要已开放的城镇"
            );
            assets.expire_trade_locks(now);
            match op {
                fusion::FUSE => {
                    let request = fusion::FusionRequest::parse(body)?;
                    assets.fuse_equipment(&self.resources.items, rules, &request.operation())?;
                    let mut packets = self.gear_update(
                        session,
                        base,
                        assets,
                        role,
                        request.target.position,
                        request.target.slot_update(assets, &self.resources.items)?,
                    )?;
                    packets.push(request.source.slot_update(assets, &self.resources.items)?);
                    packets.push(request.applied());
                    Ok(packets)
                }
                fusion::SEPARATE => {
                    let request = fusion::SeparationRequest::parse(body)?;
                    let position = assets.separate_equipment(
                        &self.resources.items,
                        rules,
                        request.target.position,
                        request.target.template,
                    )?;
                    let returned = fusion::SeparationRequest::returned(
                        position,
                        assets,
                        &self.resources.items,
                    )?;
                    let mut packets = self.gear_update(
                        session,
                        base,
                        assets,
                        role,
                        request.target.position,
                        request.target.slot_update(assets, &self.resources.items)?,
                    )?;
                    packets.push(returned.slot_update(assets, &self.resources.items)?);
                    packets.push(request.applied(&returned));
                    Ok(packets)
                }
                _ => anyhow::bail!("未知装备融合操作"),
            }
        })
    }

    fn refresh_gear_progression(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
    ) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少装备操作角色")?;
        let assets = self.db.assets(character)?;
        let role = self.db.get(character)?;
        let base = self.main_bag_template_for(&role)?;
        let (target, row) = match op {
            gear_growth::GROW => {
                let request = crate::diagnostics::parsed(gear_growth::Request::parse(body))?;
                crate::diagnostics::record(|f| f.item = Some(request.template));
                (
                    request.target,
                    request.slot_update(&assets, &self.resources.items)?,
                )
            }
            gear_upgrade::UPGRADE => {
                let request = crate::diagnostics::parsed(gear_upgrade::Request::parse(body))?;
                (
                    request.target,
                    request.target_update(&assets, &self.resources.items)?,
                )
            }
            fusion::FUSE => {
                let request = fusion::FusionRequest::parse(body)?;
                (
                    request.target.position,
                    request.target.slot_update(&assets, &self.resources.items)?,
                )
            }
            fusion::SEPARATE => {
                let request = fusion::SeparationRequest::parse(body)?;
                (
                    request.target.position,
                    request.target.slot_update(&assets, &self.resources.items)?,
                )
            }
            _ => anyhow::bail!("未知装备操作"),
        };
        self.gear_update(session, base, &assets, &role, target, row)
    }

    fn gear_update(
        &self,
        session: &Session,
        base: &[u8],
        assets: &Assets,
        role: &Role,
        target: Position,
        row: Packet,
    ) -> Result<Vec<Packet>> {
        let mut packets = vec![
            inventory::main_inventory(base, assets, &self.resources.items)?,
            inventory::gold_update(assets),
            row,
        ];
        if target.container == Container::Worn {
            let fame = role.fame(
                &self.resources.catalog,
                &self.resources.items,
                assets.fame_equipment(),
            );
            packets.extend(self.equipment_actors(session, assets, fame)?);
        }
        Ok(packets)
    }
}

pub(crate) fn draw_crafting(limit: u32) -> Result<u32> {
    loop {
        let value =
            getrandom::u32().map_err(|error| anyhow::anyhow!("无法获取装备操作随机值 {error}"))?;
        if value < (u32::MAX / limit) * limit {
            return Ok(value % limit);
        }
    }
}

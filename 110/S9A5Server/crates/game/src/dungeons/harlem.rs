//! 哈林专用副本的离线入场与突击翻牌。持久化入口仍需把次数、材料与疲劳扣款一并提交。
use super::{
    Run,
    admission::{FatigueCheck, check_fatigue},
    loot_draw,
};
use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container};
use anyhow::{Context, Result, ensure};
use resources::{
    dungeons::{
        SoloDungeon,
        harlem::{FreeCard, Mode},
    },
    items::ItemCatalog,
    quests::milestones::RewardItem,
};
use serde::{Deserialize, Serialize};

/// 次数、日期、隐藏资格与选图结果须由服务端给出，不能由客户端自行选择任务。
#[derive(Clone, Copy)]
pub enum Selection {
    Daybreak { entered: u32 },
    Assault { parent: u32, mission: u32 },
}

#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub level: u8,
    pub fame: u32,
    pub completed: &'a [u32],
    pub active: &'a [u32],
    pub fatigue: Option<u16>,
    pub selection: Selection,
}

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct Visit {
    pub run: Run,
    character: u16,
    assault: Option<(u32, u8)>,
}

impl Visit {
    /// 只预检已核实的材料背包路径，未处理通行证、共享仓库或入场扣账。
    pub fn prepare(
        id: u64,
        now: u64,
        dungeon: &SoloDungeon,
        assets: &Assets,
        entry: Entry<'_>,
    ) -> Result<Self> {
        let rule = dungeon.harlem().context("缺少哈林专用入口")?;
        let assault = match (&rule.mode, entry.selection) {
            (Mode::Daybreak { daily_limit }, Selection::Daybreak { entered })
                if entered < *daily_limit =>
            {
                None
            }
            (
                Mode::Assault {
                    parent, weekday, ..
                },
                Selection::Assault {
                    parent: gate,
                    mission,
                },
            ) if *parent == gate && dungeon.id == mission => Some((gate, *weekday)),
            _ => anyhow::bail!("黎明裂缝已满次或突击任务未获准"),
        };
        ensure!(
            assets.character != 0
                && dungeon.allows_entry(entry.level, entry.completed, entry.active)
                && entry.fame >= rule.minimum_fame,
            "角色不满足哈林入场条件"
        );
        ensure!(
            check_fatigue(dungeon, None, entry.fatigue, None)? == FatigueCheck::Sufficient,
            "哈林入场疲劳不足或余额未确认"
        );
        let available = assets
            .items
            .iter()
            .filter(|item| {
                item.template == rule.ticket.template
                    && item.position.container == Container::Bag
                    && BAG_MATERIAL_SLOTS.contains(&item.position.slot)
                    && item.trade_lock_until.is_none()
                    && item.metadata.is_null()
            })
            .map(|item| u64::from(item.quantity))
            .sum::<u64>();
        ensure!(
            available >= u64::from(rule.ticket.quantity),
            "哈林入场材料不足"
        );
        Ok(Self {
            run: Run::new(id, now, dungeon),
            character: assets.character,
            assault,
        })
    }

    /// 跨日重登按首入时的父图和星期重新装配原任务。
    pub fn assault_schedule(&self) -> Option<(u32, u8)> {
        self.assault
    }

    fn check(&self, dungeon: &SoloDungeon, character: u16) -> Result<()> {
        let assault = match &dungeon.harlem().context("缺少哈林专用入口")?.mode {
            Mode::Daybreak { .. } => None,
            Mode::Assault {
                parent, weekday, ..
            } => Some((*parent, *weekday)),
        };
        ensure!(
            character != 0 && character == self.character && self.assault == assault,
            "哈林角色或入口已变更"
        );
        Ok(())
    }

    pub fn resume(&mut self, dungeon: &SoloDungeon, character: u16, now: u64) -> Result<()> {
        self.check(dungeon, character)?;
        self.run.resume(dungeon, now)
    }

    /// 同时更新战局和资产。满包等失败不提交，重试使用相同的抽取值。
    pub fn settle_assault(
        &mut self,
        dungeon: &SoloDungeon,
        assets: &mut Assets,
        items: &ItemCatalog,
    ) -> Result<Option<RewardItem>> {
        self.check(dungeon, assets.character)?;
        let Mode::Assault { card, .. } = &dungeon.harlem().context("缺少突击任务")?.mode
        else {
            anyhow::bail!("非突击任务不能翻牌")
        };
        let run = &self.run;
        run.validate_route(dungeon)?;
        let room = &dungeon.rooms[run.room];
        ensure!(
            run.loaded
                && !run.dead
                && run.cleared.is_some()
                && run.room + 1 == dungeon.rooms.len()
                && run.current_map() == room.final_map()
                && run.room_cleared(run.current_monsters(room)),
            "突击任务尚未清场"
        );
        if run.settled {
            return Ok(None);
        }
        let roll =
            loot_draw(run.id, 0, u64::from_le_bytes(*b"ASSAULT\0"))(u64::from(FreeCard::TOTAL));
        let reward = card.reward(u32::try_from(roll)?)?;
        let mut next = run.clone();
        next.settle(dungeon)?;
        run.require_new_settlement(&next)?;
        let mut pending = assets.clone();
        pending.grant(
            items.get(reward.template)?,
            reward.quantity,
            serde_json::Value::Null,
        )?;
        *assets = pending;
        self.run = next;
        Ok(Some(reward))
    }
}

#[cfg(test)]
mod tests;

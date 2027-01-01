//! 均衡仲裁者的离线角色进度。入场与清场只更新调用方提供的离线候选，不发物品和网络通知。
use super::{
    Defeat, Run,
    admission::{FatigueCheck, check_fatigue},
};
use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container};
use anyhow::{Context, Result, ensure};
use resources::dungeons::{FatigueRule, SoloDungeon, arbitrator::Requirements};
use serde::{Deserialize, Serialize};

/// 迷宫、支付来源和倍率档都由服务端选定。倍率表没有给出各档权重，不能推断为等概率。
#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub level: u8,
    pub fame: u32,
    pub completed: &'a [u32],
    pub active: &'a [u32],
    pub ticket: Option<u32>,
    pub step: usize,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Progress {
    character: u16,
    gauge: u32,
    visit: Option<Visit>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
struct Visit {
    run: Run,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    origin: Option<(u32, u32)>,
    result: Advance,
    step: usize,
    leader: u32,
    target: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Advance {
    pub before: u32,
    pub after: u32,
    pub full: bool,
}

impl Advance {
    fn plan(value: u32, rule: &Requirements, step: usize) -> Result<Self> {
        let gauge = &rule.gauge;
        ensure!(value <= gauge.maximum, "天平进度超出范围");
        let full = value >= gauge.threshold;
        let after = if full {
            value - gauge.threshold
        } else {
            let gain = *gauge.steps().get(step).context("天平倍率档不存在")?;
            value.saturating_add(gain).min(gauge.maximum)
        };
        Ok(Self {
            before: value,
            after,
            full,
        })
    }
}

impl Progress {
    pub fn new(character: u16, gauge: u32) -> Result<Self> {
        ensure!(character != 0, "仲裁者缺少角色");
        Ok(Self {
            character,
            gauge,
            visit: None,
        })
    }

    pub fn value(&self) -> u32 {
        self.gauge
    }
    pub fn run(&self) -> Option<&Run> {
        self.visit.as_ref().map(|visit| &visit.run)
    }

    /// 恢复路线时使用原城镇和区域，两个入口共用战斗地图也不能互换。
    pub fn origin(&self) -> Option<(u32, u32)> {
        self.visit.as_ref().and_then(|visit| visit.origin)
    }

    pub fn enter(
        &mut self,
        id: u64,
        now: u64,
        dungeon: &SoloDungeon,
        assets: &mut Assets,
        fatigue: &mut u16,
        entry: Entry<'_>,
    ) -> Result<()> {
        let rule = dungeon.arbitrator().context("缺少仲裁者专用入口")?;
        ensure!(
            self.character == assets.character
                && self.character != 0
                && id != 0
                && self.visit.as_ref().is_none_or(|visit| {
                    visit.origin.is_some() && visit.run.settled && visit.run.id != id
                }),
            "仲裁者角色或战局不符"
        );
        ensure!(
            dungeon.allows_entry_with_fame(entry.level, entry.completed, entry.active, entry.fame),
            "仲裁者等级、名望或入口任务不符"
        );
        let result = Advance::plan(self.gauge, rule, entry.step)?;
        let run = Run::start(id, now, dungeon, rule.difficulty)?;
        let pass = entry
            .ticket
            .map(|template| {
                rule.passes
                    .iter()
                    .find(|p| p.template == template && p.usable)
                    .context("仲裁者入场券不可用")
            })
            .transpose()?;
        let charged = if pass.is_some_and(|p| p.fatigue_free) {
            0
        } else {
            ensure!(
                check_fatigue(dungeon, None, Some(*fatigue), None)? == FatigueCheck::Sufficient,
                "仲裁者入场疲劳不足"
            );
            let FatigueRule::Start { cost, .. } = dungeon.fatigue else {
                anyhow::bail!("仲裁者疲劳未确认")
            };
            cost
        };
        let mut next = assets.clone();
        let mut remaining = pass.map_or(rule.cost, |p| p.quantity);
        let sources = pass.map_or(rule.materials.as_slice(), |p| {
            std::slice::from_ref(&p.template)
        });
        // 倒序扣除，整堆移除后其余候选下标仍然有效。失败时保留原背包、疲劳和进度。
        'sources: for &template in sources {
            for index in (0..next.items.len()).rev() {
                let item = &next.items[index];
                if item.template != template
                    || item.position.container != Container::Bag
                    || !BAG_MATERIAL_SLOTS.contains(&item.position.slot)
                    || !item.metadata.is_null()
                    || item.durability.is_some()
                    || item.trade_lock_until.is_some()
                    || item.quantity == 0
                {
                    continue;
                }
                let count = remaining.min(item.quantity);
                if pass.is_none_or(|p| p.consume) {
                    next.take(index, count)?;
                }
                remaining -= count;
                if remaining == 0 {
                    break 'sources;
                }
            }
        }
        ensure!(remaining == 0, "仲裁者入场物品不足");
        *assets = next;
        *fatigue = fatigue.saturating_sub(charged);
        self.visit = Some(Visit {
            run,
            origin: Some((dungeon.town, dungeon.area)),
            result,
            step: entry.step,
            leader: rule.pillar.leader,
            target: rule.pillar.target,
        });
        Ok(())
    }

    // run_id 由调用方的原局回执提供，防止上一局的加载和清场动作落到下一局。
    fn checked(&mut self, dungeon: &SoloDungeon, character: u16, run_id: u64, now: u64) -> Result<&mut Visit> {
        let rule = dungeon.arbitrator().context("缺少仲裁者专用入口")?;
        let visit = self.visit.as_mut().context("缺少原战局")?;
        let run = &visit.run;
        ensure!(
            character != 0
                && character == self.character
                && run_id != 0
                && run.id == run_id
                && run.started <= run.checkpoint_at
                && now >= run.checkpoint_at
                && run.cleared.is_none_or(|at| (run.started..=now).contains(&at))
                && visit.origin == Some((dungeon.town, dungeon.area))
                && run.maze() == Some(dungeon.maze)
                && (visit.leader, visit.target) == (rule.pillar.leader, rule.pillar.target)
                && Advance::plan(visit.result.before, rule, visit.step)? == visit.result
                && self.gauge
                    == if run.settled {
                        visit.result.after
                    } else {
                        visit.result.before
                    },
            "仲裁者角色、入口、时间、天平或原战局不符"
        );
        run.validate_route(dungeon)?;
        let room = &dungeon.rooms[run.room];
        let actors = run.current_monsters(room);
        let defeated = |template| {
            run.keys()
                .iter()
                .zip(actors)
                .any(|(&key, m)| m.template == template && run.defeated_actor(key))
        };
        ensure!(
            !defeated(visit.target) || defeated(visit.leader),
            "仲裁者清场先后不符"
        );
        ensure!(
            run.cleared.is_some()
                == (run.room + 1 == dungeon.rooms.len() && run.room_cleared(actors))
                && (!run.settled || run.cleared.is_some()),
            "仲裁者清场记录与原局不符"
        );
        Ok(visit)
    }

    pub fn resume(&mut self, dungeon: &SoloDungeon, character: u16, run_id: u64, now: u64) -> Result<()> {
        self.checked(dungeon, character, run_id, now)?.run.resume(dungeon, now)
    }

    pub fn confirm_loaded(&mut self, dungeon: &SoloDungeon, character: u16, run_id: u64, now: u64) -> Result<bool> {
        let run = &mut self.checked(dungeon, character, run_id, now)?.run;
        let loaded = run.confirm_loaded();
        if loaded {
            run.mark_checkpoint(now);
        }
        Ok(loaded)
    }

    pub fn walk(&mut self, dungeon: &SoloDungeon, character: u16, run_id: u64, cell: [u8; 2], now: u64) -> Result<()> {
        let run = &mut self.checked(dungeon, character, run_id, now)?.run;
        run.walk(dungeon, cell)?;
        run.mark_checkpoint(now);
        Ok(())
    }

    pub fn kill(
        &mut self,
        dungeon: &SoloDungeon,
        character: u16,
        run_id: u64,
        key: u16,
        now: u64,
    ) -> Result<Option<Defeat>> {
        let visit = self.checked(dungeon, character, run_id, now)?;
        let run = &mut visit.run;
        let room = &dungeon.rooms[run.room];
        let actors = run.current_monsters(room);
        if run
            .keys()
            .iter()
            .zip(actors)
            .any(|(&k, m)| k == key && m.template == visit.target)
        {
            ensure!(
                run.keys()
                    .iter()
                    .zip(actors)
                    .any(|(&k, m)| m.template == visit.leader && run.defeated_actor(k)),
                "仲裁者首领尚未击败"
            );
        }
        let result = run.kill(dungeon, key, now, false, false)?;
        if result.is_some() {
            run.mark_checkpoint(now);
        }
        Ok(result)
    }

    pub fn finish(&mut self, dungeon: &SoloDungeon, character: u16, run_id: u64, now: u64) -> Result<Advance> {
        let visit = self.checked(dungeon, character, run_id, now)?;
        let run = &mut visit.run;
        ensure!(
            !run.dead
                && !run.settled
                && run.room + 1 == dungeon.rooms.len()
                && run.room_cleared(run.current_monsters(&dungeon.rooms[run.room])),
            "仲裁者末房未完成或重复结算"
        );
        run.settle(dungeon)?;
        run.mark_checkpoint(now);
        let result = visit.result;
        self.gauge = result.after;
        Ok(result)
    }
}

#[cfg(test)]
mod tests;

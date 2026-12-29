//! 风暴逆鳞离线入场。调用方提供本周账号记录、真实角色及材料快照。只返回应付项目，不扣资产。
use super::{
    Run,
    admission::{FatigueCheck, check_fatigue},
};
use crate::{
    accounts::AccountId,
    inventory::{Assets, BAG_MATERIAL_SLOTS, Container},
};
use anyhow::{Context, Result, ensure};
use resources::dungeons::{FatigueRule, SoloDungeon, storm::Mode};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub level: u8,
    pub fame: u32,
    pub fatigue: Option<u16>,
    pub completed: &'a [u32],
    pub active: &'a [u32],
}

impl Entry<'_> {
    fn check(self, dungeon: &SoloDungeon, id: u64) -> Result<()> {
        ensure!(
            id != 0
                && dungeon.allows_entry_with_fame(
                    self.level,
                    self.completed,
                    self.active,
                    self.fame
                ),
            "风暴入口、任务、等级或名望未满足"
        );
        Ok(())
    }
}

#[derive(Clone, Copy)]
pub struct Participant {
    pub account: AccountId,
    pub character: u16,
    pub week: i64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Week {
    account: u16,
    week: i64,
    members: BTreeMap<u16, Member>,
    issued: BTreeMap<u64, u16>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
struct Member {
    claims: u8,
    last_run: u64,
    active: bool,
    dungeon: u32,
    maze: u8,
    town: u32,
    area: u32,
}

impl Week {
    pub fn new(account: AccountId, week: i64) -> Result<Self> {
        ensure!(account.0 != 0, "缺少逆鳞周常账号");
        Ok(Self {
            account: account.0,
            week,
            members: BTreeMap::new(),
            issued: BTreeMap::new(),
        })
    }

    fn check(&self, player: Participant, dungeon: &SoloDungeon) -> Result<(u8, u8)> {
        let Mode::Weekly {
            characters,
            rewards,
        } = dungeon.storm().context("缺少逆鳞入口")?.mode
        else {
            anyhow::bail!("非周常不能使用逆鳞名额")
        };
        ensure!(
            self.account != 0
                && (self.account, self.week) == (player.account.0, player.week)
                && player.character != 0,
            "逆鳞周常账号、角色或周期不符"
        );
        ensure!(
            self.members.len() <= usize::from(characters)
                && self.members.iter().all(|(&who, m)| who != 0
                    && m.last_run != 0
                    && self.issued.get(&m.last_run) == Some(&who)
                    && m.claims <= rewards
                    && (!m.active || m.claims < rewards)),
            "逆鳞周常记录无效"
        );
        Ok((characters, rewards))
    }

    /// 在本周记录副本上预演绑定和首入疲劳，需与战局和扣费一并保存。
    pub fn enter(
        &mut self,
        player: Participant,
        dungeon: &SoloDungeon,
        entry: Entry<'_>,
        id: u64,
        now: u64,
    ) -> Result<(Run, u16)> {
        let (characters, rewards) = self.check(player, dungeon)?;
        entry.check(dungeon, id)?;
        let bound = self.members.get(&player.character);
        ensure!(
            !self.issued.contains_key(&id)
                && bound.map_or(self.members.len() < usize::from(characters), |m| !m.active
                    && m.claims < rewards),
            "逆鳞名额已满、已领完或战局重复"
        );
        let FatigueRule::FirstEntry(cost) = dungeon.fatigue else {
            anyhow::bail!("周常首入疲劳未确认")
        };
        ensure!(
            matches!(
                check_fatigue(dungeon, None, entry.fatigue, Some(bound.is_some()))?,
                FatigueCheck::Sufficient | FatigueCheck::NotRequired
            ),
            "逆鳞首入疲劳不足或未确认"
        );
        let due = if bound.is_some() { 0 } else { cost };
        let run = Run::new(id, now, dungeon);
        self.issued.insert(id, player.character);
        self.members.insert(
            player.character,
            Member {
                claims: bound.map_or(0, |m| m.claims),
                last_run: id,
                active: true,
                dungeon: dungeon.id,
                maze: dungeon.maze,
                town: dungeon.town,
                area: dungeon.area,
            },
        );
        Ok((run, due))
    }

    fn current(&self, player: Participant, dungeon: &SoloDungeon, run: &Run) -> Result<()> {
        self.check(player, dungeon)?;
        let m = self
            .members
            .get(&player.character)
            .context("未绑定周常名额")?;
        ensure!(
            m.active
                && !run.settled
                && (m.last_run, m.dungeon, m.maze, m.town, m.area)
                    == (run.id, dungeon.id, dungeon.maze, dungeon.town, dungeon.area),
            "逆鳞周常与当前战局不符"
        );
        run.validate_route(dungeon)
    }

    pub fn resume(
        &self,
        player: Participant,
        dungeon: &SoloDungeon,
        run: &mut Run,
        now: u64,
    ) -> Result<()> {
        self.current(player, dungeon, run)?;
        run.resume(dungeon, now)
    }

    pub fn abandon(&mut self, player: Participant, dungeon: &SoloDungeon, run: &Run) -> Result<()> {
        self.current(player, dungeon, run)?;
        ensure!(run.cleared.is_none(), "已清场的逆鳞不能放弃");
        self.members.get_mut(&player.character).unwrap().active = false;
        Ok(())
    }

    /// 核对原局末房和全部有效击杀后占用一次奖励资格。这里只记录次数，不生成奖励。
    pub fn settle(
        &mut self,
        player: Participant,
        dungeon: &SoloDungeon,
        run: &mut Run,
    ) -> Result<()> {
        self.current(player, dungeon, run)?;
        let mut next = run.clone();
        next.settle(dungeon)?;
        ensure!(next.settled_in_last_room(dungeon), "逆鳞末房未清场");
        let m = self.members.get_mut(&player.character).unwrap();
        m.claims += 1;
        m.active = false;
        *run = next;
        Ok(())
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct DailyCost {
    /// 原生开局用量。最低入场余额另由疲劳规则判断。
    pub fatigue: u16,
    pub stones: u32,
    pub consumed_pass: Option<(u32, u32)>,
}

/// 通行证由服务端显式指定。无票时合计原生材料别名，仓库、锁定物品和带额外属性的票不计入。
pub fn prepare_daily(
    dungeon: &SoloDungeon,
    assets: &Assets,
    entry: Entry<'_>,
    pass: Option<u32>,
    id: u64,
    now: u64,
) -> Result<(Run, DailyCost)> {
    let Mode::Daily { cost, tickets } = &dungeon.storm().context("缺少逆鳞入口")?.mode else {
        anyhow::bail!("非普通逆鳞入口")
    };
    let FatigueRule::Start { cost: fatigue, .. } = dungeon.fatigue else {
        anyhow::bail!("逆鳞开局疲劳未确认")
    };
    ensure!(assets.character != 0, "缺少逆鳞角色");
    entry.check(dungeon, id)?;
    let available = assets.items.iter().filter(|i| {
        i.position.container == Container::Bag
            && BAG_MATERIAL_SLOTS.contains(&i.position.slot)
            && i.trade_lock_until.is_none()
            && i.metadata.is_null()
            && i.durability.is_none()
    });
    let mut due = DailyCost {
        fatigue,
        stones: 0,
        consumed_pass: None,
    };
    if let Some(template) = pass {
        let rule = tickets.passes.get(&template).context("逆鳞通行证无效")?;
        let count = available
            .filter(|i| i.template == template)
            .map(|i| u64::from(i.quantity))
            .sum::<u64>();
        ensure!(count >= u64::from(rule.quantity), "逆鳞通行证不足");
        if rule.free_fatigue {
            due.fatigue = 0;
        }
        due.consumed_pass = rule.consumable.then_some((template, rule.quantity));
    } else {
        let count = available
            .filter(|i| tickets.stones.contains(&i.template))
            .map(|i| u64::from(i.quantity))
            .sum::<u64>();
        ensure!(count >= u64::from(*cost), "逆鳞入场材料不足");
        due.stones = *cost;
    }
    ensure!(
        due.fatigue == 0
            || check_fatigue(dungeon, None, entry.fatigue, None)? == FatigueCheck::Sufficient,
        "逆鳞疲劳余额不足或未确认"
    );
    Ok((Run::new(id, now, dungeon), due))
}

#[cfg(test)]
mod tests;

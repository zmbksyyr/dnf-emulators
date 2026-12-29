//! 风暴逆鳞与风暴幽城的离线战局。调用方提供周期、角色和资产快照，实际扣账由接入方处理。
use super::{
    Run,
    admission::{FatigueCheck, check_fatigue},
};
use crate::{
    accounts::AccountId,
    inventory::{Assets, BAG_MATERIAL_SLOTS, Container},
};
use anyhow::{Context, Result, ensure};
use resources::dungeons::{
    FatigueRule, SoloDungeon,
    storm::{Landing, Mode},
};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

/// 新局由服务端战局号取一次迷宫，独立于物品抽取。同一次开局重试不会改选其他迷宫。
pub fn maze_draw(id: u64) -> impl FnOnce(u8) -> u8 {
    let mut draw = super::loot_draw(id, 0, u64::from_le_bytes(*b"STORMMAP"));
    move |count| draw(u64::from(count)) as u8
}

#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub town: u32,
    pub area: u32,
    pub selection: u32,
    pub level: u8,
    pub fame: u32,
    /// 本轮维护后服务端已确认的 (实际战斗图号, 入场名望)。推荐名望和角色面板不能代替。
    pub variable_fame: Option<(u32, u32)>,
    pub fatigue: Option<u16>,
    pub completed: &'a [u32],
    pub active: &'a [u32],
}

impl Entry<'_> {
    fn check(self, dungeon: &SoloDungeon, id: u64) -> Result<()> {
        ensure!(
            id != 0
                && (self.town, self.area) == (dungeon.town, dungeon.area)
                && dungeon.matches_selection(self.selection)
                && match self.variable_fame {
                    Some(threshold) => dungeon.allows_variable_fame_entry(
                        self.level,
                        self.completed,
                        self.active,
                        self.fame,
                        threshold,
                    ),
                    None => dungeon.allows_entry_with_fame(
                        self.level,
                        self.completed,
                        self.active,
                        self.fame,
                    ),
                },
            "风暴入口、任务、等级或名望未满足"
        );
        Ok(())
    }
}

// 逐房对象一致还不足以证明走过必经房。按当前迷宫的门和定向传送核对已清区域，
// 不能借尚未清理的房间或首领房连接分支。
fn check_route(run: &Run, dungeon: &SoloDungeon) -> Result<()> {
    run.validate_route(dungeon)?;
    let last = dungeon.rooms.len() - 1;
    let cleared = run.room_cleared(&dungeon.rooms[run.room].monsters);
    let mut pending: BTreeSet<_> = run.visited.keys().copied().collect();
    ensure!(
        !pending.contains(&last)
            && pending.insert(run.room)
            && pending.remove(&0)
            && run.cleared.is_some() == (run.room == last && cleared)
            && run.cleared.is_none_or(|at| !run.dead && at >= run.started),
        "风暴入口、已清记录或首领房状态不符"
    );
    let mut reached = vec![0];
    while let Some(from) = reached.pop() {
        if from == run.room && (!cleared || from == last) {
            continue;
        }
        pending.retain(|&to| {
            if dungeon.destination(from, dungeon.rooms[to].cell) == Some(to) {
                reached.push(to);
                return false;
            }
            true
        });
    }
    ensure!(pending.is_empty(), "风暴战局缺少通往已访问房间的路径");
    Ok(())
}

// 先在候选战局核对末房、加载和有效击杀。拒绝时保留原局及周次数。
fn settle_once(run: &mut Run, dungeon: &SoloDungeon) -> Result<()> {
    let mut next = run.clone();
    let end = next.settle(dungeon)?;
    run.require_new_settlement(&next)?;
    ensure!(
        end >= run.started && next.settled_in_last_room(dungeon),
        "风暴末房未清场或时间不符"
    );
    *run = next;
    Ok(())
}

#[derive(Clone, Copy)]
pub struct Participant {
    pub account: AccountId,
    pub character: u16,
    pub week: i64,
}

// 战局号只在各自周记录中去重。续局时还要核对保存该战局的账号、角色和周期。
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct WeeklyOwner {
    account: u16,
    character: u16,
    week: i64,
}

impl Participant {
    fn owner(self) -> WeeklyOwner {
        WeeklyOwner {
            account: self.account.0,
            character: self.character,
            week: self.week,
        }
    }
}

/// 本局服务端已确认的机关事件。距离取启用本次动作时的单人测量值，跟随物取 MOVE MAP 帧。
#[derive(Clone, Copy)]
pub struct WarpTrigger {
    pub run_id: u64,
    pub map: u32,
    pub gate: u32,
    pub to: [u8; 2],
    pub action: usize,
    pub frame: u32,
    pub distance: u32,
    pub following: Option<u32>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Week {
    account: u16,
    week: i64,
    members: BTreeMap<u16, Binding>,
    issued: BTreeMap<u64, u16>,
}

/// 本周最后一局的实际战斗图和原门。放弃后仍保留首入记录。
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Binding {
    pub claims: u8,
    pub last_run: u64,
    pub active: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub abandoned: bool,
    pub dungeon: u32,
    pub maze: u8,
    pub town: u32,
    pub area: u32,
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

    /// 先按角色取实际图号查档。记录只用于定位，是否能续局仍由 resume 核对。
    pub fn binding(&self, player: Participant) -> Result<Option<Binding>> {
        ensure!(
            self.account != 0
                && (self.account, self.week) == (player.account.0, player.week)
                && player.character != 0,
            "逆鳞周常账号、角色或周期不符"
        );
        ensure!(
            self.members.iter().all(|(&who, m)| who != 0
                && m.last_run != 0
                && m.dungeon != 0
                && self.issued.get(&m.last_run) == Some(&who)),
            "逆鳞周常战局归属不符"
        );
        Ok(self.members.get(&player.character).copied())
    }

    fn check(
        &self,
        player: Participant,
        dungeon: &SoloDungeon,
    ) -> Result<(u8, u8, Option<Binding>)> {
        let Mode::Weekly {
            characters,
            rewards,
        } = dungeon.storm().context("缺少逆鳞入口")?.mode
        else {
            anyhow::bail!("非周常不能使用逆鳞名额")
        };
        let bound = self.binding(player)?;
        ensure!(
            self.members.len() <= usize::from(characters)
                && self
                    .members
                    .values()
                    .all(|m| m.claims <= rewards
                        && (!m.active || !m.abandoned && m.claims < rewards)),
            "逆鳞周常记录无效"
        );
        Ok((characters, rewards, bound))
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
        let (characters, rewards, bound) = self.check(player, dungeon)?;
        entry.check(dungeon, id)?;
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
        let mut run = Run::new(id, now, dungeon);
        run.weekly_owner = Some(player.owner());
        self.issued.insert(id, player.character);
        self.members.insert(
            player.character,
            Binding {
                claims: bound.map_or(0, |m| m.claims),
                last_run: id,
                active: true,
                abandoned: false,
                dungeon: dungeon.id,
                maze: dungeon.maze,
                town: dungeon.town,
                area: dungeon.area,
            },
        );
        Ok((run, due))
    }

    fn current(&self, player: Participant, dungeon: &SoloDungeon, run: &Run) -> Result<()> {
        let (_, _, bound) = self.check(player, dungeon)?;
        let m = bound.context("未绑定周常名额")?;
        ensure!(
            run.weekly_owner == Some(player.owner()),
            "逆鳞周常战局账号、角色或周期不符"
        );
        ensure!(
            (m.last_run, m.dungeon, m.maze, m.town, m.area)
                == (run.id, dungeon.id, dungeon.maze, dungeon.town, dungeon.area),
            "逆鳞周常与当前战局不符"
        );
        check_route(run, dungeon)?;
        // 本周还有剩余次数时也能恢复上次结果。放弃新局不能借用此前的结算次数。
        ensure!(
            (m.active && !run.settled)
                || (!m.active && !m.abandoned && m.claims > 0 && run.settled_in_last_room(dungeon)),
            "逆鳞周常已放弃或结算状态不符"
        );
        Ok(())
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

    /// 普通走门不代表 ACT 已触发。DGN 定向机关只拦截声明方向，反向仍按原门网格检查。
    pub fn walk(
        &self,
        player: Participant,
        dungeon: &SoloDungeon,
        run: &mut Run,
        to: [u8; 2],
    ) -> Result<()> {
        self.current(player, dungeon, run)?;
        run.walk(dungeon, to)
    }

    /// 只消费已确认的传送动作，清怪和走近都不会自动传送。
    pub fn warp(
        &self,
        player: Participant,
        dungeon: &SoloDungeon,
        run: &mut Run,
        event: WarpTrigger,
    ) -> Result<Landing> {
        self.current(player, dungeon, run)?;
        let room = &dungeon.rooms[run.room];
        ensure!(
            run.id == event.run_id && run.current_map() == event.map && room.map == event.map,
            "风暴机关事件不属于当前战局或地图"
        );
        let warp = dungeon
            .storm()
            .context("缺少逆鳞入口")?
            .warps
            .iter()
            .find(|w| w.from == room.cell && w.gate == event.gate && w.to == event.to)
            .context("风暴传送机关、起点或终点不符")?;
        let landing = warp
            .landings
            .iter()
            .find(|l| l.action == event.action && (l.frame[0]..=l.frame[1]).contains(&event.frame))
            .context("风暴传送动作或触发帧不符")?;
        let limit = if let Some(id) = landing.following {
            ensure!(event.following == Some(id), "风暴传送缺少指定跟随对象");
            warp.following_distance.context("风暴机关缺少跟随距离")?
        } else {
            warp.distance
        };
        ensure!(event.distance <= limit, "风暴传送距离过远");
        ensure!(
            run.keys()
                .iter()
                .zip(&room.monsters)
                .all(|(key, actor)| actor.nonblocking
                    || !warp.monsters.contains(&actor.template)
                    || run.defeated_actor(*key)),
            "风暴守卫尚未清空"
        );
        run.move_through_exit(dungeon, warp.to)?;
        Ok(*landing)
    }

    pub fn abandon(&mut self, player: Participant, dungeon: &SoloDungeon, run: &Run) -> Result<()> {
        self.current(player, dungeon, run)?;
        ensure!(run.cleared.is_none(), "已清场的逆鳞不能放弃");
        let member = self.members.get_mut(&player.character).unwrap();
        member.active = false;
        member.abandoned = true;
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
        settle_once(run, dungeon)?;
        let m = self.members.get_mut(&player.character).unwrap();
        m.claims += 1;
        m.active = false;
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
    let rules = dungeon.storm().context("缺少逆鳞入口")?;
    let Mode::Daily { cost, tickets } = &rules.mode else {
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
            && rules.accepts_payment(i.template, entry.level, i.quantity)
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

/// 普通逆鳞给出开局用量。幽城在这里仅预检，首次加载每个房间时才产生用量。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Cost {
    Daily(DailyCost),
    Castle {
        fatigue: FatigueRule,
        check: FatigueCheck,
    },
}

/// 每次挑战都使用当时的角色和背包快照。通行证由服务端选择，续局不需要这些输入。
#[derive(Clone, Copy)]
pub struct Challenge<'a> {
    pub account: AccountId,
    pub assets: &'a Assets,
    pub entry: Entry<'a>,
    pub pass: Option<u32>,
}

/// 按原战局绑定准入和房间用量。离开过的房间必定已加载，断线时只需区分当前房是否已计入。
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
struct CastleVisit {
    run_id: u64,
    variable_fame: Option<(u32, u32)>,
    loads: usize,
}

/// 非周常战局的原始入口。Run 保存实际图、难度和迷宫，两个城镇共用战斗图时还要核对原门。
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Visit {
    account: u16,
    character: u16,
    town: u32,
    area: u32,
    root: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    castle: Option<CastleVisit>,
    #[serde(default)]
    closed: bool,
    pub run: Run,
}

impl Visit {
    /// 重装原路线时和 Run 中的实际图号、难度、迷宫一起使用。
    pub fn origin(&self) -> (u32, u32) {
        (self.town, self.area)
    }

    /// 只供预演，不作为扣费成功的凭据。
    pub fn prepare(
        dungeon: &SoloDungeon,
        challenge: Challenge<'_>,
        id: u64,
        now: u64,
    ) -> Result<(Self, Cost)> {
        let Challenge {
            account,
            assets,
            entry,
            pass,
        } = challenge;
        ensure!(
            account.0 != 0 && assets.character != 0,
            "缺少风暴账号或角色"
        );
        let rule = dungeon.storm().context("缺少风暴入口")?;
        let (run, cost) = match rule.mode {
            Mode::Daily { .. } => {
                let (run, due) = prepare_daily(dungeon, assets, entry, pass, id, now)?;
                (run, Cost::Daily(due))
            }
            Mode::Castle => {
                ensure!(pass.is_none(), "风暴幽城不能使用逆鳞通行证");
                entry.check(dungeon, id)?;
                let check = check_fatigue(dungeon, None, entry.fatigue, None)?;
                ensure!(
                    matches!(dungeon.fatigue, FatigueRule::PerRoom(1..))
                        && check == FatigueCheck::Sufficient,
                    "风暴幽城疲劳不足或未确认"
                );
                (
                    Run::new(id, now, dungeon),
                    Cost::Castle {
                        fatigue: dungeon.fatigue,
                        check,
                    },
                )
            }
            Mode::Weekly { .. } => anyhow::bail!("每周逆鳞必须核对周资格"),
        };
        Ok((
            Self {
                account: account.0,
                character: assets.character,
                town: dungeon.town,
                area: dungeon.area,
                root: rule.root,
                castle: (rule.mode == Mode::Castle).then_some(CastleVisit {
                    run_id: id,
                    variable_fame: entry.variable_fame,
                    loads: 0,
                }),
                closed: false,
                run,
            },
            cost,
        ))
    }

    fn check(&self, dungeon: &SoloDungeon, account: AccountId, character: u16) -> Result<()> {
        ensure!(!self.closed, "风暴战局已离场");
        let rule = dungeon.storm().context("缺少风暴入口")?;
        ensure!(
            account.0 != 0
                && character != 0
                && self.run.id != 0
                && self.run.weekly_owner.is_none()
                && (self.account, self.character) == (account.0, character)
                && (self.town, self.area, self.root) == (dungeon.town, dungeon.area, rule.root)
                && match self.castle.as_ref().and_then(|c| c.variable_fame) {
                    Some((id, minimum)) =>
                        rule.mode == Mode::Castle
                            && rule.variable_fame
                            && rule.minimum_fame.is_none()
                            && id == dungeon.id
                            && minimum > 0,
                    None => !rule.variable_fame && rule.minimum_fame.is_some(),
                }
                && !matches!(rule.mode, Mode::Weekly { .. }),
            "风暴战局角色或入口不符"
        );
        check_route(&self.run, dungeon)?;
        if rule.mode == Mode::Castle {
            let previous = self.run.visited.len();
            let castle = self.castle.as_ref().context("幽城缺少原局加载记录")?;
            ensure!(
                castle.run_id == self.run.id
                    && matches!(dungeon.fatigue, FatigueRule::PerRoom(1..))
                    && (castle.loads == previous + 1
                        || castle.loads == previous
                            && !self.run.loaded
                            && !self.run.dead
                            && self.run.killed.is_empty()
                            && self.run.cleared.is_none()),
                "幽城房间加载记录与路线不符"
            );
        } else {
            ensure!(self.castle.is_none(), "普通逆鳞混入幽城加载记录");
        }
        ensure!(
            !self.run.settled || self.run.settled_in_last_room(dungeon),
            "风暴结算现场不符"
        );
        Ok(())
    }

    pub fn resume(
        &mut self,
        dungeon: &SoloDungeon,
        account: AccountId,
        character: u16,
        now: u64,
    ) -> Result<()> {
        self.check(dungeon, account, character)?;
        self.run.resume(dungeon, now)
    }

    /// 幽城仅在每格第一次成功加载时预演扣费。已付首房的战局可在余额耗尽后继续。
    /// 同一次加载重报返回 None。折返与重新加载返回 Some(0)，调用方与战局一起提交。
    pub fn load_castle_room(
        &mut self,
        dungeon: &SoloDungeon,
        account: AccountId,
        character: u16,
        remaining: u16,
    ) -> Result<Option<u16>> {
        self.check(dungeon, account, character)?;
        let FatigueRule::PerRoom(cost) = dungeon.fatigue else {
            anyhow::bail!("当前副本不按房间消耗疲劳")
        };
        let castle = self.castle.as_mut().context("当前不在风暴幽城")?;
        if self.run.loaded {
            return Ok(None);
        }
        ensure!(castle.loads > 0 || remaining >= cost, "幽城首房疲劳不足");
        let due = if castle.loads == self.run.visited.len() {
            castle.loads += 1;
            remaining.min(cost)
        } else {
            0
        };
        self.run.confirm_loaded();
        Ok(Some(due))
    }

    pub fn settle(
        &mut self,
        dungeon: &SoloDungeon,
        account: AccountId,
        character: u16,
    ) -> Result<()> {
        self.check(dungeon, account, character)?;
        settle_once(&mut self.run, dungeon)
    }

    /// 主动离场或复活倒计时到期后结束原局。断线保留现场，不调用此方法。
    pub fn leave(
        &mut self,
        dungeon: &SoloDungeon,
        account: AccountId,
        character: u16,
    ) -> Result<()> {
        self.check(dungeon, account, character)?;
        self.closed = true;
        Ok(())
    }

    /// 再挑战从同门同档重新选迷宫。先按原路线复核结算，再按新路线核对费用。
    pub fn retry(
        &mut self,
        previous: &SoloDungeon,
        dungeon: &SoloDungeon,
        challenge: Challenge<'_>,
        id: u64,
        now: u64,
    ) -> Result<Cost> {
        self.check(previous, challenge.account, challenge.assets.character)?;
        ensure!(
            self.run.can_confirm_result()
                && self.run.id != id
                && previous.shares_entrance(dungeon)
                && previous.id == dungeon.id
                && dungeon
                    .storm()
                    .is_some_and(|r| r.root == self.root && r.difficulty == self.run.difficulty)
                && now >= self.run.checkpoint_at
                && self.run.cleared.is_some_and(|at| now >= at),
            "风暴战局不可再次挑战"
        );
        let (next, cost) = Self::prepare(dungeon, challenge, id, now)?;
        *self = next;
        Ok(cost)
    }
}

#[cfg(test)]
mod tests;

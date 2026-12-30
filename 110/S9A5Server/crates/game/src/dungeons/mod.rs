pub mod admission;
pub mod arbitrator;
pub mod asrahan;
pub mod benefits;
#[cfg(test)]
mod borderline;
pub mod experience;
pub mod harlem;
pub mod library;
pub mod scriptorium;
pub mod solidaris;
pub mod storm;
mod lifecycle;
#[cfg(test)]
mod story;
pub mod white_cloud;

use anyhow::{Context, Result, ensure};
use resources::dungeons::{
    MAX_ROOM_MONSTERS, MAX_ROOMS, Monster, OBJECT_REWARD_SCALE, Room, SoloDungeon,
};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

// Monster drops use only the low 24 bits. Room object keys retain their parent association.
const OBJECT_DROP_START: u32 = 0x0100_0000;
const OBJECT_DROP_END: u32 = 0x0200_0000;

#[derive(Debug, Copy, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Drop {
    pub key: u32,
    // The ground row uses template zero for loose gold.
    pub template: u32,
    pub quantity: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub durability: Option<u16>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub fixed_growth: Option<[u16; 4]>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub growth_exp: Option<u64>,
}

pub struct Defeat {
    pub boss: bool,
    pub cinematic_retirement: bool,
    pub retired_keys: Vec<u16>,
    pub collection_retirements: Vec<(u16, u32)>,
    pub template: u32,
    pub experience: u32,
    pub drops: Vec<Drop>,
    pub cleared: bool,
    pub cleared_map: Option<u32>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
struct ClearedRoom {
    map: u32,
    monsters: Vec<(u32, u32)>,
    killed: BTreeSet<u16>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    ground: BTreeMap<u32, Drop>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Run {
    pub id: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    weekly_owner: Option<storm::WeeklyOwner>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    borderline_route: Option<u32>,
    #[serde(default, skip_serializing_if = "experience::Experience::empty")]
    pub experience: experience::Experience,
    pub room: usize,
    pub loaded: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    layer_requested: bool,
    pub dead: bool,
    pub started: u64,
    pub cleared: Option<u64>,
    pub settled: bool,
    #[serde(default, skip_serializing_if = "difficulty_is_normal")]
    pub difficulty: u8,
    dungeon: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    maze: Option<u8>,
    map: u32,
    checkpoint_at: u64,
    keys: Vec<u16>,
    monsters: Vec<(u32, u32)>,
    killed: BTreeSet<u16>,
    // 展示首领只重放撤场通知，不登记为击杀。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    display_retirement: Option<u16>,
    ground: BTreeMap<u32, Drop>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    visited: BTreeMap<usize, ClearedRoom>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    suspended: Option<ClearedRoom>,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    restored: bool,
    // 新版首房切入演出时必存原图。旧版单向子图没有原图快照。
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    opening_return: bool,
}

fn difficulty_is_normal(difficulty: &u8) -> bool {
    *difficulty == 0
}

fn room_object_key(run: u64, room: usize, actor: usize) -> u16 {
    const HISTORICAL_ROOM_SIZE: usize = 32;
    // The first 32 slots keep the same keys as the old SQLite checkpoints.
    let bank = actor / HISTORICAL_ROOM_SIZE * MAX_ROOMS;
    let offset = (bank + room) * HISTORICAL_ROOM_SIZE + actor % HISTORICAL_ROOM_SIZE;
    let base = run % (u16::MAX as u64 + 1 - (MAX_ROOMS * MAX_ROOM_MONSTERS) as u64);
    ((base as usize + offset) % usize::from(u16::MAX) + 1) as u16
}

impl Run {
    pub fn new(id: u64, now: u64, dungeon: &SoloDungeon) -> Self {
        let mut run = Self {
            id,
            weekly_owner: None,
            borderline_route: dungeon.borderline().map(|rule| rule.route),
            experience: Default::default(),
            room: 0,
            loaded: false,
            layer_requested: false,
            dead: false,
            started: now,
            cleared: None,
            settled: false,
            difficulty: dungeon.designated_difficulty().unwrap_or(0),
            dungeon: dungeon.id,
            maze: Some(dungeon.maze),
            map: 0,
            checkpoint_at: now,
            keys: Vec::new(),
            monsters: Vec::new(),
            killed: BTreeSet::new(),
            display_retirement: None,
            ground: BTreeMap::new(),
            visited: BTreeMap::new(),
            suspended: None,
            restored: false,
            opening_return: false,
        };
        run.set_room(0, &dungeon.rooms[0]);
        run
    }

    fn set_room(&mut self, index: usize, room: &Room) {
        self.room = index;
        self.set_map(room.map, &room.monsters, 0);
        self.set_object_drops(room);
    }

    fn set_object_drops(&mut self, room: &Room) {
        let index = self.room;
        for reward in room.rewards(self.map) {
            for attempt in 0..reward.attempts {
                let key = OBJECT_DROP_START
                    | ((index as u32) << 16)
                    | (u32::from(reward.association) << 8)
                    | u32::from(attempt);
                let roll =
                    loot_draw(self.id, 0, u64::from(key))(u64::from(OBJECT_REWARD_SCALE)) as u32;
                if let Some(template) = reward.select(roll) {
                    self.ground.insert(
                        key,
                        Drop {
                            key,
                            template,
                            quantity: 1,
                            durability: None,
                            fixed_growth: None,
                            growth_exp: None,
                        },
                    );
                }
            }
        }
    }

    fn set_map(&mut self, map: u32, monsters: &[Monster], offset: usize) {
        self.map = map;
        self.layer_requested = false;
        self.loaded = false;
        self.keys = Self::room_keys(self.id, self.room, monsters.len(), offset).collect();
        self.monsters = room_monsters(monsters).collect();
        self.killed.clear();
        self.display_retirement = None;
        self.ground.clear();
    }

    fn room_keys(
        id: u64,
        index: usize,
        count: usize,
        offset: usize,
    ) -> impl Iterator<Item = u16> + Clone {
        (0..count).map(move |actor| room_object_key(id, index, actor + offset))
    }

    fn opening_layer(dungeon: &SoloDungeon, index: usize, map: u32) -> bool {
        let room = &dungeon.rooms[index];
        index == 0 && dungeon.rooms.len() > 1 && room.return_to_original && room.return_gate.is_none()
            && matches!(room.battle_layers(), [layer] if layer.map == map && !layer.monsters.is_empty()
                && layer.monsters.iter().all(|a| a.cinematic_retirement)
                && (layer.monsters.iter().all(|a| a.nonblocking)
                    || room.scripted_retirements.iter().any(|&(m, _)| m == map)))
    }

    // 旧战局已清完首图才会进子图。沿用该局的子图终态，不补造原图击杀或掉落。
    fn legacy_opening(&self, dungeon: &SoloDungeon, index: usize, map: u32) -> bool {
        !self.opening_return && Self::opening_layer(dungeon, index, map)
    }

    // 旧难度0的剧情中途子图没有保存原图。保持已通过的现场，不重建丢失的首访资产。
    fn legacy_middle_return(&self, dungeon: &SoloDungeon, index: usize, map: u32) -> bool {
        self.difficulty == 0 && dungeon.id == 100003885 && dungeon.story_quest() == Some(22572)
            && map == 100012321 && (self.room != index || self.suspended.is_none())
            && dungeon.rooms.get(index).is_some_and(|room| room.map == 100011616
                && room.return_to_original && room.return_gate == Some(1))
    }

    fn returning_from_opening(&self, dungeon: &SoloDungeon) -> bool {
        self.opening_return && self.suspended.is_some() && Self::opening_layer(dungeon, self.room, self.map)
    }

    fn adjacent_hunt_boss_key(&self, dungeon: &SoloDungeon) -> Option<u16> {
        let hunt = dungeon.adjacent_hunt()?;
        (self.room == hunt.boss_room && self.map == dungeon.rooms[hunt.boss_room].map)
            .then(|| room_object_key(self.id, hunt.boss_room, hunt.boss_index))
    }

    pub fn adjacent_hunt_ready(&self, dungeon: &SoloDungeon) -> bool {
        let Some(hunt) = dungeon.adjacent_hunt() else { return false };
        self.adjacent_hunt_boss_key(dungeon).is_some()
            && self.room_cleared(&dungeon.rooms[hunt.boss_room].monsters)
            && self.visited.get(&hunt.goal_room).is_some_and(|goal| {
                goal.map == dungeon.rooms[hunt.goal_room].map
                    && goal.killed.contains(&room_object_key(self.id, hunt.goal_room, 0))
            })
    }

    fn adjacent_hunt_complete(&self, dungeon: &SoloDungeon) -> bool {
        self.adjacent_hunt_ready(dungeon)
            && self.adjacent_hunt_boss_key(dungeon).is_some_and(|key| self.killed.contains(&key))
    }

    // 旧版以最后一格为清场目标。只接受原线性路线已通至目标格的真实检查点；
    // 其房间、怪物键、掉落和击杀记录仍由 validate_route 逐一复核。
    fn legacy_adjacent_hunt_goal(&self, dungeon: &SoloDungeon) -> bool {
        let Some(hunt) = dungeon.adjacent_hunt() else { return false };
        let ledger = &self.experience;
        self.room == hunt.goal_room
            && self.map == dungeon.rooms[hunt.goal_room].map
            && self.maze == Some(dungeon.maze)
            && self.cleared.is_some_and(|at| self.started <= at && at <= self.checkpoint_at)
            && !self.dead && !self.layer_requested && !self.restored && !self.opening_return
            && self.suspended.is_none() && self.display_retirement.is_none()
            && self.killed.len() == 1
            && self.killed.contains(&room_object_key(self.id, hunt.goal_room, 0))
            && self.visited.keys().copied().eq(0..hunt.goal_room)
            && self.visited.get(&hunt.boss_room).is_some_and(|boss| {
                boss.map == dungeon.rooms[hunt.boss_room].map
                    && !boss.killed.contains(&room_object_key(self.id, hunt.boss_room, hunt.boss_index))
            })
            && (self.settled || ledger.score.is_none() && [
                ledger.clear, ledger.rating, ledger.potion, ledger.adventure,
                ledger.black_diamond, ledger.avatar, ledger.creature, ledger.guild,
                ledger.returning, ledger.lucky_clear, ledger.lucky_party, ledger.event_clear,
            ].into_iter().all(|award| award == 0))
    }

    pub fn validate_route(&self, dungeon: &SoloDungeon) -> Result<()> {
        self.check_borderline_route(dungeon)?;
        ensure!(
            dungeon.allows_difficulty(self.difficulty),
            "已保存的难度不可用"
        );
        ensure!(
            self.maze.is_some() || dungeon.designated_difficulty().is_none(),
            "指定难度副本缺少原始迷宫"
        );
        let room = dungeon
            .rooms
            .get(self.room)
            .filter(|room| {
                dungeon.id == self.dungeon
                    && self.maze.is_none_or(|maze| maze == dungeon.maze)
                    && (room.map == self.map
                        || room.layers.iter().any(|layer| layer.map == self.map))
            })
            .context("存档副本或房间与当前配置不匹配")?;
        let actors = self.current_monsters(room);
        let legacy_middle = self.legacy_middle_return(dungeon, self.room, self.map);
        ensure!(
            self.keys.iter().copied().eq(Self::room_keys(
                self.id,
                self.room,
                actors.len(),
                room.layers
                    .iter()
                    .find(|layer| layer.map == self.map)
                    .map_or(0, |layer| layer.key_offset)
            )) && self.monsters.iter().copied().eq(room_monsters(actors)),
            "存档房间怪物与当前配置不匹配"
        );
        let hunt_complete = self.adjacent_hunt_complete(dungeon);
        let hunt_boss = self.adjacent_hunt_boss_key(dungeon).filter(|_| hunt_complete);
        ensure!(
            self.killed.iter().all(|key| self
                .keys
                .iter()
                .zip(actors)
                .any(|(current, monster)| current == key
                    && (!monster.nonblocking || legacy_middle && monster.cinematic_retirement
                        || hunt_boss == Some(*key)))),
            "存档中的击杀目标与当前配置不匹配"
        );
        if let Some(key) = self.display_retirement {
            ensure!(self.cleared.is_some() && self.map == room.map
                && self.keys.iter().zip(actors).any(|(&k, actor)| k == key && actor.boss
                    && actor.nonblocking && !actor.ai_character && actor.cinematic_retirement
                    && Some(actor.ordinal) == room.boss_display_retirement),
                "存档中的展示首领退场与当前配置不匹配");
        }
        ensure!(
            valid_ground(&self.ground, &self.killed, self.room, room, self.map),
            "存档掉落与当前房间不匹配"
        );
        // 回访子层结束时只能取回首访现场，重新生成原图会丢失已击杀对象和未拾取物。
        ensure!(
            self.suspended.is_some() == (room.return_to_original && self.map != room.map
                && !self.legacy_opening(dungeon, self.room, self.map) && !legacy_middle)
                && (!self.restored || room.return_to_original && self.map == room.map),
            "回访状态与地图不符"
        );
        if let Some(original) = &self.suspended {
            let actors = Self::room_keys(self.id, self.room, room.monsters.len(), 0)
                .zip(&room.monsters);
            ensure!(
                original.map == room.map
                    && original
                        .monsters
                        .iter()
                        .copied()
                        .eq(room_monsters(&room.monsters))
                    && actors
                        .filter(|(key, actor)| !actor.nonblocking && original.killed.contains(key))
                        .count()
                        == original.killed.len()
                    && valid_ground(&original.ground, &original.killed, self.room, room, original.map),
                "回访原图存档不符"
            );
        }
        if self.restored || self.suspended.is_some() {
            let killed = self.suspended.as_ref().map_or(&self.killed, |r| &r.killed);
            ensure!(self.reached_return_gate(room, killed), "回访原图缺少首访击杀记录");
        }
        for (&index, cleared) in &self.visited {
            let room = dungeon.rooms.get(index).context("存档中的已清房间不存在")?;
            let (monsters, offset) = room.actors(cleared.map).context("存档中的已清地图不存在")?;
            let legacy_middle = self.legacy_middle_return(dungeon, index, cleared.map);
            let actors = Self::room_keys(self.id, index, monsters.len(), offset).zip(monsters);
            let combatants = actors.clone().filter(|(_, monster)| !monster.nonblocking);
            ensure!(
                (room.allows_exit_from(cleared.map) || self.legacy_opening(dungeon, index, cleared.map) || legacy_middle)
                    && cleared.monsters.iter().copied().eq(room_monsters(monsters))
                    && combatants.clone().all(|(key, monster)| {
                        monster.deferred_parent.is_some() || cleared.killed.contains(&key)
                            // 剧情传送不击杀房内的演出对象。旧存档已登记的退场仍按原键验证。
                            || room.scripted_warp.is_some() && monsters.len() == 1 && monster.cinematic_retirement
                            // 旧版白云溪谷已经离开此房，保留当时已通过的房间。
                            || cleared.map == room.map && room.post_boss_retirement == Some(monster.ordinal)
                    })
                    && actors.filter(|(key, monster)| cleared.killed.contains(key)
                        && (!monster.nonblocking || legacy_middle && monster.cinematic_retirement))
                        .count()
                        == cleared.killed.len()
                    && valid_ground(&cleared.ground, &cleared.killed, index, room, cleared.map),
                "存档中的已清房间与当前配置不匹配"
            );
        }
        if dungeon.adjacent_hunt().is_some() {
            ensure!(self.cleared.is_some() == hunt_complete && (!self.settled || hunt_complete)
                && (!self.dead || !hunt_complete) || self.legacy_adjacent_hunt_goal(dungeon),
                "剧情回访首领通关状态与原局不符");
        }
        Ok(())
    }

    pub fn resume(&mut self, dungeon: &SoloDungeon, now: u64) -> Result<()> {
        self.validate_route(dungeon)?;
        if !self.settled && self.legacy_adjacent_hunt_goal(dungeon) {
            // 未结算的旧清场只恢复为等待回访首领。实际清场时再记录药剂有效档位。
            self.cleared = None;
            self.experience.clear_potion_bp = None;
        }
        self.maze = Some(dungeon.maze);
        if self.cleared.is_none() {
            self.started = self
                .started
                .saturating_add(now.saturating_sub(self.checkpoint_at));
        }
        self.loaded = false;
        self.layer_requested = false;
        self.mark_checkpoint(now);
        Ok(())
    }

    pub fn mark_checkpoint(&mut self, now: u64) {
        self.checkpoint_at = self.checkpoint_at.max(now);
    }

    pub fn keys(&self) -> &[u16] {
        &self.keys
    }

    pub fn defeated_actor(&self, key: u16) -> bool {
        self.killed.contains(&key)
    }

    pub fn display_retirement(&self) -> Option<u16> {
        self.display_retirement
    }

    pub fn object_drops(&self) -> impl Iterator<Item = (u8, &Drop)> {
        self.ground
            .range(OBJECT_DROP_START..OBJECT_DROP_END)
            .map(|(&key, drop)| ((key >> 8) as u8, drop))
    }

    pub fn dungeon_id(&self) -> u32 {
        self.dungeon
    }

    pub fn maze(&self) -> Option<u8> {
        self.maze
    }

    pub fn current_map(&self) -> u32 {
        self.map
    }

    /// 按地图格计数，同格切层和回访不重复增加。
    pub fn initialized_rooms(&self) -> usize {
        self.visited.len() + usize::from(self.loaded)
    }

    pub fn current_monsters<'a>(&self, room: &'a Room) -> &'a [Monster] {
        room.actors(self.map)
            .map_or(&room.monsters, |(monsters, _)| monsters)
    }

    pub fn quest_reward_roll(&self, key: u16, quest: u32, template: u32) -> u64 {
        let channel =
            (u64::from(quest) << 32 | u64::from(template)).wrapping_mul(0x9e37_79b9_7f4a_7c15);
        loot_draw(self.id, key, 0x5155_4553_5400_0000 ^ channel)(100)
    }

    pub fn defeated(&self) -> impl Iterator<Item = (u16, Vec<Drop>)> {
        self.killed.iter().map(|&key| {
            let first = u32::from(key) << 8;
            let uncollected = self
                .ground
                .range(first..first + 256)
                .map(|(_, drop)| *drop)
                .collect();
            (key, uncollected)
        })
    }

    fn check_borderline_route(&self, dungeon: &SoloDungeon) -> Result<()> {
        let rule = dungeon.borderline();
        ensure!(self.borderline_route == rule.map(|r| r.route), "异面边界原局路线不符");
        if let Some(rule) = rule {
            ensure!(
                self.difficulty == rule.difficulty && self.dungeon == dungeon.id
                    && self.maze == Some(dungeon.maze)
                    && dungeon.rooms.get(self.room).is_some_and(|r| r.map == self.map)
                    && self.visited.keys().copied().eq(0..self.room),
                "异面边界关卡顺序与原局不符"
            );
            let actors = &dungeon.rooms[self.room].monsters;
            let complete = self.room + 1 == dungeon.rooms.len()
                && self.keys.len() == actors.len()
                && self.keys.iter().zip(actors).any(|(key, m)| m.boss && self.killed.contains(key))
                && self.room_cleared(actors);
            ensure!(
                self.cleared.is_some() == complete
                    && (!self.settled || complete)
                    && (!self.dead || !complete),
                "异面边界通关状态与终点不符"
            );
        }
        Ok(())
    }

    pub fn walk(&mut self, dungeon: &SoloDungeon, cell: [u8; 2]) -> Result<()> {
        self.check_borderline_route(dungeon)?;
        if let Some(rules) = dungeon.storm() {
            let from = dungeon.rooms.get(self.room).context("风暴房间不存在")?.cell;
            ensure!(
                !rules.warps.iter().any(|w| w.from == from && w.to == cell),
                "该方向需要确认逆鳞传送动作"
            );
        }
        self.move_through_exit(dungeon, cell)
    }

    fn move_through_exit(&mut self, dungeon: &SoloDungeon, cell: [u8; 2]) -> Result<()> {
        ensure!(
            self.loaded && !self.dead && self.cleared.is_none(),
            "当前不能换房"
        );
        let current = &dungeon.rooms[self.room];
        ensure!(
            (current.allows_exit_from(self.map) && (!current.return_to_original || self.restored)
                || self.legacy_opening(dungeon, self.room, self.map)
                || self.legacy_middle_return(dungeon, self.room, self.map))
                && self.room_cleared(self.current_monsters(current)),
            "应先完成当前房间的演出和战斗"
        );
        self.enter_connected_room(dungeon, cell)
    }

    pub fn walk_after_loading(
        &mut self, dungeon: &SoloDungeon, cell: [u8; 2], elapsed_seconds: u64,
    ) -> Result<()> {
        let room = &dungeon.rooms[self.room];
        let Some(warp) = room.scripted_warp.filter(|warp| warp.to == cell) else {
            return self.walk(dungeon, cell);
        };
        ensure!(
            self.loaded && !self.dead && self.cleared.is_none() && self.map == room.final_map(),
            "当前不能换房"
        );
        // 两次请求的时钟都向下取整，差值要多一刻度才保证经过完整阶段。
        ensure!(
            elapsed_seconds > u64::from(warp.delay_ms).div_ceil(1000),
            "剧情传送尚未开放"
        );
        self.enter_connected_room(dungeon, cell)
    }

    fn enter_connected_room(&mut self, dungeon: &SoloDungeon, cell: [u8; 2]) -> Result<()> {
        let index = dungeon
            .destination(self.room, cell)
            .context("目标不在当前房间的出口")?;
        let saved = self.take_room();
        self.visited.insert(self.room, saved);
        self.restored = false;
        if let Some(cleared) = self.visited.remove(&index) {
            self.restore_room(index, &dungeon.rooms[index], cleared)?;
        } else {
            self.set_room(index, &dungeon.rooms[index]);
        }
        Ok(())
    }

    fn take_room(&mut self) -> ClearedRoom {
        ClearedRoom {
            map: self.map,
            monsters: std::mem::take(&mut self.monsters),
            killed: std::mem::take(&mut self.killed),
            ground: std::mem::take(&mut self.ground),
        }
    }

    fn restore_room(&mut self, index: usize, room: &Room, saved: ClearedRoom) -> Result<()> {
        let (actors, offset) = room.actors(saved.map).context("回访地图已变更")?;
        self.room = index;
        self.set_map(saved.map, actors, offset);
        // 从相邻房间折返时，已清的原图同样不再重播开场。
        self.restored = room.return_to_original && saved.map == room.map;
        self.killed = saved.killed;
        if saved.map == room.map && let Some(ordinal) = room.post_boss_retirement
            && let Some((key, _)) = self.keys.iter().zip(actors).find(|(_, actor)| actor.ordinal == ordinal)
        {
            // 回到旧版已通过的房间时只恢复无奖励退场记录，不再次结算首领或演出。
            self.killed.insert(*key);
        }
        self.ground = saved.ground;
        Ok(())
    }

    fn reached_return_gate(&self, room: &Room, killed: &BTreeSet<u16>) -> bool {
        Self::room_keys(self.id, self.room, room.monsters.len(), 0)
            .zip(&room.monsters)
            .all(|(key, actor)| !room.awaits_before_return(actor) || killed.contains(&key))
    }

    pub fn switch_layer(&mut self, dungeon: &SoloDungeon, cell: [u8; 2]) -> Result<bool> {
        let room = &dungeon.rooms[self.room];
        ensure!(
            room.cell == cell && !room.battle_layers().is_empty(),
            "当前房间没有目标分层"
        );
        let index = if self.map == room.map {
            0
        } else {
            room.layers
                .iter()
                .position(|layer| layer.map == self.map)
                .context("当前分层与迷宫不匹配")?
                + 1
        };
        let layer = room.battle_layers().get(index);
        if self.restored || layer.is_none() && self.suspended.is_none() {
            return Ok(false);
        }
        if !self.loaded && index != 0 {
            return Ok(false);
        }
        ensure!(
            self.loaded && !self.dead && self.cleared.is_none(),
            "当前不可切层"
        );
        let suspend = index == 0 && room.return_to_original;
        let ready = if suspend {
            self.reached_return_gate(room, &self.killed)
        } else {
            self.returning_from_opening(dungeon) || self.room_cleared(self.current_monsters(room))
        };
        if !ready {
            // 同格 C45 可能早于最后一条 C39，先保存请求，清场后再执行。
            self.layer_requested = true;
            return Ok(false);
        }
        if let Some(layer) = layer {
            if suspend {
                if self.room == 0 && dungeon.rooms.len() > 1 {
                    self.opening_return = true;
                }
                self.suspended = Some(self.take_room());
            }
            self.set_map(layer.map, &layer.monsters, layer.key_offset);
            self.set_object_drops(room);
        } else if let Some(saved) = self.suspended.take() {
            self.restore_room(self.room, room, saved)?;
        }
        Ok(true)
    }

    pub fn finish_requested_layer(&mut self, dungeon: &SoloDungeon) -> Result<bool> {
        if !self.layer_requested {
            return Ok(false);
        }
        self.switch_layer(dungeon, dungeon.rooms[self.room].cell)
    }

    fn room_cleared(&self, actors: &[Monster]) -> bool {
        self.keys.iter().zip(actors).all(|(key, monster)| {
            monster.nonblocking || monster.deferred_parent.is_some() || self.killed.contains(key)
        })
    }

    /// 旧局已提交首领击杀，影片移走的随从尚未登记。只补清场，不重算击杀收益。
    pub fn recover_story_retirements(&mut self, dungeon: &SoloDungeon, now: u64) -> bool {
        if !self.loaded || self.dead || self.settled || self.cleared.is_some()
            || dungeon.story_quest() != Some(5945) || dungeon.rooms.len().checked_sub(1) != Some(self.room)
        {
            return false;
        }
        let room = &dungeon.rooms[self.room];
        if self.map != room.map || room.boss_retirements.is_empty()
            || !self.keys.iter().zip(&room.monsters).any(|(key, m)| {
                m.boss && !m.nonblocking && self.killed.contains(key)
            })
            || !self.keys.iter().zip(&room.monsters).all(|(key, m)| {
                m.nonblocking || self.killed.contains(key) || room.boss_retirements.contains(&m.ordinal)
            })
        {
            return false;
        }
        self.killed.extend(self.keys.iter().zip(&room.monsters).filter_map(|(&key, m)| {
            room.boss_retirements.contains(&m.ordinal).then_some(key)
        }));
        self.cleared = Some(now);
        true
    }

    pub fn can_acknowledge_quest_object(&self, room: &Room, key: u16) -> bool {
        self.loaded && !self.dead && self.cleared.is_none() && !self.settled
            && self.map == room.map && room.quest_scene_dummy == Some(key)
            // 模板号可能与本局已分配的战斗对象键相同，真实对象始终按击杀规则校验。
            && !self.keys.contains(&key) && !self.room_cleared(&room.monsters)
    }

    pub fn kill(
        &mut self,
        dungeon: &SoloDungeon,
        key: u16,
        now: u64,
        grants_drops: bool,
        cinematic: bool,
    ) -> Result<Option<Defeat>> {
        self.check_borderline_route(dungeon)?;
        ensure!(self.loaded && !self.dead, "当前房间不可击杀");
        let index = self
            .keys
            .iter()
            .position(|&entry| entry == key)
            .context("当前房间没有此怪物")?;
        let room = &dungeon.rooms[self.room];
        let actors = self.current_monsters(room);
        let monster = &actors[index];
        if self.map == room.map && room.post_boss_retirement == Some(monster.ordinal) {
            ensure!(cinematic && !grants_drops && self.keys.iter().zip(actors).any(|(key, actor)| {
                actor.boss && !actor.nonblocking && self.killed.contains(key)
            }), "须在首领倒下后确认无奖励退场");
        }
        if !monster.ai_character && monster.nonblocking
            && room.scripted_retirements.contains(&(self.map, monster.ordinal))
        {
            // 联动末房的战后演员在结算后才由影片移除。切层前的原图则以清场为界。
            let before_result = !self.settled && self.map == room.map
                && !room.boss_retirements.is_empty() && room.layers.is_empty();
            let before_layer = self.map == room.map && !room.return_to_original
                && !room.battle_layers().is_empty() && !self.room_cleared(actors);
            ensure!(before_result || before_layer, "该对象由演出自行撤场");
        }
        let hunt_boss = grants_drops && !cinematic
            && self.adjacent_hunt_boss_key(dungeon) == Some(key) && self.adjacent_hunt_ready(dungeon);
        let nonblocking = (monster.nonblocking && !hunt_boss) || self.returning_from_opening(dungeon);
        if nonblocking || self.map == room.map && !monster.ai_character
            && room.epilogue_retirement == Some(monster.ordinal)
        {
            ensure!(
                monster.cinematic_retirement && cinematic && !grants_drops,
                "当前对象不参与战斗结算"
            );
            if nonblocking {
                return Ok(None);
            }
        }
        // 无首访门槛的原图可能只有一名首领，提前记为已击杀会让回访无法清场。
        if room.return_to_original && self.map == room.map && !self.restored {
            let sole_boss = room.return_gate.is_none() && actors.len() == 1
                && monster.boss && !monster.ai_character && !monster.cinematic_retirement
                && monster.deferred_parent.is_none();
            ensure!(!sole_boss && !room.is_return_boss(monster), "回访首领尚未进入结算阶段");
        }
        // 预定撤场的怪物也能先被击杀。奖励由本次死亡报告决定。
        if self.settled && monster.deferred_parent.is_some() {
            return Ok(None);
        }
        if !self.killed.insert(key) {
            return Ok(None);
        }
        let mut retired_keys = Vec::new();
        let mut collection_retirements = Vec::new();
        if monster.boss && !room.boss_retirements.is_empty() {
            let survivors = self
                .keys
                .iter()
                .zip(actors)
                .filter_map(|(&key, actor)| {
                    (!actor.ai_character
                        && !actor.nonblocking
                        && room.boss_retirements.contains(&actor.ordinal)
                        && !self.killed.contains(&key))
                    .then_some(key)
                })
                .collect::<Vec<_>>();
            if survivors.len() > room.boss_retirement_threshold {
                if grants_drops && !room.boss_collection_retirements.is_empty() {
                    collection_retirements = self.keys.iter().zip(actors)
                        .filter_map(|(&key, actor)| {
                            (survivors.contains(&key)
                                && room.boss_collection_retirements.contains(&actor.ordinal))
                                .then_some((key, actor.template))
                        }).collect();
                }
                self.killed.extend(survivors.iter().copied());
                retired_keys = survivors;
            }
        }
        let mut drops = Vec::new();
        // 回访首领的退出通知没有地面奖单，保留原生中立对象的无掉落属性。
        if grants_drops && !hunt_boss {
            let native = dungeon
                .material_drops
                .as_ref()
                .map_or_else(Vec::new, |pool| {
                    pool.select(
                        monster.template,
                        monster.level,
                        monster.boss,
                        loot_draw(self.id, key, 0),
                    )
                });
            let gold = dungeon.gold_drops.as_ref().and_then(|rules| {
                rules.select(
                    monster.template,
                    monster.level,
                    monster.boss,
                    loot_draw(self.id, key, 0x474f_4c44),
                )
            });
            let equipment = dungeon.equipment_drops.as_ref().and_then(|rules| {
                rules.select(
                    monster.template,
                    monster.level,
                    monster.boss,
                    loot_draw(self.id, key, 0x4551_5549),
                )
            });
            // 显式装备只抽实例词条，使用独立序列，不改变原生材料、金币、装备的抽取。
            let mut draw = loot_draw(self.id, key, 0x434f_4e46);
            let rewards = monster
                .drops
                .iter()
                .chain(&native)
                .map(|item| (item.template, item.quantity, None))
                .chain(gold.map(|amount| (0, amount, None)))
                .chain(equipment.map(|gear| (gear.template, 1, Some(gear))));
            for (index, (template, quantity, gear)) in rewards.enumerate() {
                let gear = if index < monster.drops.len() {
                    dungeon.configured_equipment(template, &mut draw)?
                } else {
                    gear
                };
                let drop = Drop {
                    key: (u32::from(key) << 8) | (index as u32 + 1),
                    template,
                    quantity,
                    durability: gear.map(|g| g.durability),
                    fixed_growth: gear.and_then(|g| g.fixed_growth),
                    growth_exp: gear.map(|g| g.growth_exp).filter(|&exp| exp != 0),
                };
                self.ground.insert(drop.key, drop);
                drops.push(drop);
            }
        }
        // The client releases the child through the map-owned parent. An unseen child
        // does not block the route, and its later death cannot repeat the clear event.
        let room_cleared = monster.deferred_parent.is_none()
            && self.room_cleared(actors)
            && (!room.return_to_original || self.map != room.map || self.restored);
        let cleared = if dungeon.adjacent_hunt().is_some() {
            hunt_boss && self.adjacent_hunt_complete(dungeon)
        } else {
            self.room == dungeon.rooms.len() - 1 && room_cleared && self.map == room.final_map()
        };
        if cleared {
            self.cleared = Some(now);
            if monster.boss && grants_drops && let Some(ordinal) = room.boss_display_retirement
                && let Some((key, _)) = self.keys.iter().zip(actors).find(|(_, actor)| {
                    actor.ordinal == ordinal && actor.boss && actor.nonblocking && !actor.ai_character
                        && actor.cinematic_retirement
                })
            {
                self.display_retirement = Some(*key);
                retired_keys.push(*key);
            }
        }
        Ok(Some(Defeat {
            boss: monster.boss,
            cinematic_retirement: cinematic && monster.cinematic_retirement,
            retired_keys,
            collection_retirements,
            template: monster.template,
            experience: if grants_drops { monster.experience } else { 0 },
            drops,
            cleared,
            // 原房在首访已完成普通清场，回访首领只完成整局。
            cleared_map: (room_cleared && !hunt_boss).then_some(self.map),
        }))
    }

    pub fn pickup(&self, key: u32) -> Result<Drop> {
        ensure!(self.loaded && !self.dead, "当前房间不可拾取");
        self.ground.get(&key).copied().context("当前房间没有此掉落")
    }

    pub fn collected(&mut self, key: u32) {
        self.ground.remove(&key);
    }
}

#[cfg(test)]
#[test]
fn scripted_boss_retirement_keeps_early_kills_and_awards_the_boss_once() {
    let items = resources::items::ItemCatalog::parse(b"[]").unwrap();
    let mut dungeon = SoloDungeon::parse(
        br#"{
        "id":5,"town":38,"area":2,"rooms":[{"cell":[0,0],"map":76136,"monsters":[
            {"ordinal":0,"template":109014859,"level":5},
            {"ordinal":1,"template":109014861,"level":5},
            {"ordinal":2,"template":109014850,"level":5,"boss":true},
            {"ordinal":3,"template":75099,"level":5,"boss":true,"nonblocking":true}]}]
    }"#,
        &items,
    )
    .unwrap();
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.boss_retirements = vec![0, 1];
    for actor in &mut room.monsters[..3] {
        actor.experience = 123;
    }
    room.monsters[3].cinematic_retirement = true;
    let mut run = Run::new(3129, 1, &dungeon);
    run.loaded = true;
    let keys = run.keys().to_vec();
    let early = run
        .kill(&dungeon, keys[0], 2, true, false)
        .unwrap()
        .unwrap();
    assert_eq!((early.experience, early.cleared_map), (123, None));
    assert!(!run.defeated_actor(keys[1]));
    let boss = run
        .kill(&dungeon, keys[2], 3, true, false)
        .unwrap()
        .unwrap();
    assert_eq!(
        (boss.experience, boss.cleared_map, boss.cleared),
        (123, Some(76136), true)
    );
    assert_eq!(boss.retired_keys, [keys[1]]);
    assert!(run.defeated_actor(keys[1]));
    assert!(!run.defeated_actor(keys[3]));
    assert!(
        run.kill(&dungeon, keys[1], 4, true, false)
            .unwrap()
            .is_none()
    );
    assert!(
        run.kill(&dungeon, keys[3], 4, false, true)
            .unwrap()
            .is_none()
    );
    run.resume(&dungeon, 5).unwrap();
    assert_eq!(run.cleared, Some(3));
}

#[cfg(test)]
#[test]
fn display_retirement_only_notifies_once_and_cannot_grant_another_kill() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":2,"town":1,"area":0,"rooms":[{"cell":[0,0],"map":9,"monsters":[
            {"ordinal":5,"template":11,"level":1,"boss":true},
            {"ordinal":8,"template":12,"level":1,"nonblocking":true}]}]}"#,
        &resources::items::ItemCatalog::default(),
    )?;
    let room = std::sync::Arc::make_mut(&mut dungeon.rooms[0]);
    room.monsters[1].boss = true;
    room.monsters[1].cinematic_retirement = true;
    room.boss_display_retirement = Some(8);
    let mut run = Run::new(1, 10, &dungeon);
    run.confirm_loaded();
    let keys = run.keys().to_vec();
    let clear = run.kill(&dungeon, keys[0], 11, true, false)?.unwrap();
    assert!(clear.cleared);
    assert_eq!(clear.retired_keys, vec![keys[1]]);
    assert_eq!(run.display_retirement(), Some(keys[1]));
    run.validate_route(&dungeon)?;
    let mut wrong = run.clone();
    wrong.display_retirement = Some(keys[0]);
    assert!(wrong.validate_route(&dungeon).is_err());
    let mut old = serde_json::to_value(&run)?;
    old.as_object_mut().unwrap().remove("display_retirement");
    let old: Run = serde_json::from_value(old)?;
    old.validate_route(&dungeon)?;
    assert!(old.display_retirement().is_none());
    let saved = run.clone();
    assert!(run.kill(&dungeon, keys[1], 12, true, false).is_err());
    assert!(run.kill(&dungeon, keys[0], 13, true, false)?.is_none());
    assert_eq!(run, saved);
    Ok(())
}

#[cfg(test)]
#[test]
fn verified_story_retirement_acknowledges_only_an_unrewarded_report() {
    let items = resources::items::ItemCatalog::parse(b"[]").unwrap();
    let mut dungeon = SoloDungeon::parse(
        br#"{
        "id": 3, "town": 38, "area": 2,
        "rooms": [{"cell":[0,0], "map":76126, "monsters":[
            {"ordinal":0, "template":75099, "level":3, "nonblocking":true},
            {"ordinal":1, "template":107000903, "level":3, "boss":true}
        ]}]
    }"#,
        &items,
    )
    .unwrap();
    let mut run = Run::new(1, 10, &dungeon);
    run.loaded = true;
    let key = run.keys()[0];
    let before = run.clone();
    assert!(run.kill(&dungeon, key, 11, false, true).is_err());

    std::sync::Arc::make_mut(&mut dungeon.rooms[0]).monsters[0].cinematic_retirement = true;
    assert!(run.kill(&dungeon, key, 11, true, false).is_err());
    assert!(run.kill(&dungeon, key, 11, false, false).is_err());
    assert!(run.kill(&dungeon, key, 11, false, true).unwrap().is_none());
    assert_eq!(run, before);
}

fn room_monsters(monsters: &[Monster]) -> impl Iterator<Item = (u32, u32)> {
    monsters
        .iter()
        .map(|monster| (monster.ordinal, monster.template))
}

fn valid_ground(
    ground: &BTreeMap<u32, Drop>,
    killed: &BTreeSet<u16>,
    index: usize,
    room: &Room,
    map: u32,
) -> bool {
    ground.iter().all(|(&key, drop)| {
        if key != drop.key {
            return false;
        }
        if key < OBJECT_DROP_START {
            // 怪物掉落低字节从 1 起，拾取后允许缺号，只认本层已击杀的对象键。
            return key as u8 != 0 && killed.contains(&((key >> 8) as u16));
        }
        key < OBJECT_DROP_END
            && ((key >> 16) as u8 as usize) == index
            && drop.quantity == 1
            && drop.durability.is_none()
            && drop.fixed_growth.is_none()
            && drop.growth_exp.is_none()
            && room.rewards(map).iter().any(|reward| {
                reward.association == (key >> 8) as u8
                    && (key as u8) < reward.attempts
                    && reward.pool.iter().any(|&(item, _)| item == drop.template)
            })
    })
}

fn loot_draw(run: u64, monster: u16, channel: u64) -> impl FnMut(u64) -> u64 {
    // The roll uses a separate stream per channel and is stable across checkpoint retries.
    let mut state = run ^ (u64::from(monster) << 32) ^ 0x534f_4c4f_4c4f_4f54 ^ channel;
    move |limit| {
        state = state.wrapping_add(0x9e37_79b9_7f4a_7c15);
        let value = (state ^ (state >> 30)).wrapping_mul(0xbf58_476d_1ce4_e5b9);
        let value = (value ^ (value >> 27)).wrapping_mul(0x94d0_49bb_1331_11eb);
        let value = value ^ (value >> 31);
        ((u128::from(value) * u128::from(limit)) >> 64) as u64
    }
}

#[test]
fn expanded_room_keys_do_not_overlap_and_keep_old_keys() {
    let run = 61_439;
    let mut keys = BTreeSet::new();
    for room in 0..MAX_ROOMS {
        for actor in 0..MAX_ROOM_MONSTERS {
            let key = room_object_key(run, room, actor);
            assert!(keys.insert(key));
            if actor < 32 {
                assert_eq!(key as usize, 61_440 + room * 32 + actor);
            }
        }
    }
    assert_eq!(keys.first(), Some(&61_440));
    assert_eq!(keys.last(), Some(&u16::MAX));
    for room in 0..MAX_ROOMS {
        for actor in MAX_ROOM_MONSTERS..(MAX_ROOM_MONSTERS * 2) {
            let key = room_object_key(run, room, actor);
            assert_ne!(key, 0);
            assert!(keys.insert(key));
        }
    }
}

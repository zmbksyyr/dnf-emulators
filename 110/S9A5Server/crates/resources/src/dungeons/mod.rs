mod entrance;
mod admission;
pub use admission::FatigueRule;
mod bonuses;
mod experience;
pub use bonuses::ExperienceTables;
pub(crate) use bonuses::basis_points;
mod loot;
mod pvf;

pub use experience::{ClearExperience, MonsterExperience};
pub use pvf::{DungeonLoader, advanced, arbitrator, death_movies, harlem, library, lost_land, scriptorium, stage, storm};
pub(crate) use pvf::decode_door_grid;

use crate::{items::ItemCatalog, quests::milestones::RewardItem};
use anyhow::{Context, Result, ensure};
use serde::Deserialize;
use std::collections::{BTreeMap, BTreeSet};
use std::sync::Arc;

pub const MAX_ROOMS: usize = 64;
pub const MAX_ROOM_MONSTERS: usize = 64;

// 单张 MAP 的对象数限制不变。同格多张 MAP 共享一组不重复的对象键。
fn room_key_capacity(base: &[Monster], layers: &[Layer]) -> Result<usize> {
    let count = base.len() + layers.iter().map(|l| l.monsters.len()).sum::<usize>();
    ensure!(count <= usize::from(u16::MAX) / MAX_ROOMS, "迷宫对象键超出协议范围");
    Ok(MAX_ROOM_MONSTERS.max(count))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct PvfDungeon {
    pub id: u32,
    pub town: u32,
    pub area: u32,
    #[serde(default)]
    pub selection: u32,
    #[serde(default)]
    pub maze: u8,
    #[serde(default)]
    pub drops: BTreeMap<String, Vec<RewardItem>>,
    #[serde(default)]
    pub clear_experience: Option<u32>,
}

#[derive(Clone, PartialEq, Eq, Deserialize)]
pub struct SoloDungeon {
    pub id: u32,
    pub town: u32,
    pub area: u32,
    #[serde(default)]
    pub selection: u32,
    #[serde(default)]
    pub minimum_level: u8,
    /// 由原生普通档名望表确认。选图许可和实际入场均需复核。
    #[serde(skip)]
    pub minimum_fame: u32,
    #[serde(default)]
    pub maze: u8,
    pub rooms: Vec<Arc<Room>>,
    #[serde(default)]
    pub clear_experience: u32,
    #[serde(skip)]
    higher_clear_experience: Option<[u32; 4]>,
    #[serde(skip)]
    pub tutorial: Option<crate::TownSpawn>,
    #[serde(skip)]
    story_return: Option<crate::TownSpawn>,
    #[serde(skip)]
    adjacent_hunt: Option<AdjacentHunt>,
    #[serde(skip)]
    entrance: entrance::Rules,
    #[serde(skip)]
    pub fatigue: FatigueRule,
    #[serde(skip)]
    circulation: bool,
    #[serde(skip)]
    minimum_before_town: u8,
    #[serde(default)]
    allow_backtracking: bool,
    #[serde(default)]
    difficulty_level_bonus: Vec<u8>,
    #[serde(skip)]
    pub material_drops: Option<Arc<loot::MaterialDrops>>,
    #[serde(skip)]
    pub gold_drops: Option<Arc<loot::GoldDrops>>,
    #[serde(skip)]
    pub equipment_drops: Option<Arc<loot::EquipmentDrops>>,
    #[serde(skip)]
    configured_equipment: BTreeMap<u32, loot::EquipmentChoice>,
}

/// 剧情先清任务目标房，再返回相邻房击败 DGN 指定的首领。
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct AdjacentHunt {
    pub goal_room: usize,
    pub boss_room: usize,
    pub boss_index: usize,
}

#[derive(Clone, PartialEq, Eq, Hash, Deserialize)]
pub struct Room {
    pub cell: [u8; 2],
    pub map: u32,
    #[serde(skip)]
    exits: Option<u8>,
    #[serde(skip)]
    warps: Vec<[u8; 2]>,
    #[serde(default)]
    pub monsters: Vec<Monster>,
    /// 单人武斗大会。显示签表与对战对象使用同一组 MAP 候选。
    #[serde(skip)]
    pub tournament: Option<Box<[u32; 15]>>,
    #[serde(skip)]
    pub layers: Vec<Layer>,
    /// 末层 CMT 回到原图，继续原有战斗，保留对象键和已击杀记录。
    #[serde(skip)]
    pub return_to_original: bool,
    #[serde(skip)]
    post_clear_scenes: bool,
    /// 中间房的进图动作要求立即回到原图，清场后可直接经相邻出口离开。
    #[serde(skip)]
    immediate_origin: bool,
    /// 原图等候的尾声演员，只接受电影指定的无奖励撤场。
    #[serde(skip)]
    pub epilogue_retirement: Option<u32>,
    /// 首领倒下后必须确认无奖励退场，才能离开当前剧情房间的演员序号。
    #[serde(skip)]
    pub post_boss_retirement: Option<u32>,
    /// 原图击杀此序号后进入演出，末层切回原图继续战斗。
    #[serde(skip)]
    pub return_gate: Option<u32>,
    /// 末层改变被动对象状态后，仅在原图回访时触发的过场。
    #[serde(skip)]
    pub return_movie: Option<Box<ReturnMovie>>,
    #[serde(skip)]
    pub boss_retirements: Vec<u32>,
    /// 原片明确给奖励、且已确认与本任务收集有关的联动序号。
    #[serde(skip)]
    pub boss_collection_retirements: Vec<u32>,
    #[serde(skip)]
    pub boss_retirement_threshold: usize,
    /// 战斗首领自身的死亡电影同时移除的展示首领。只补空掉落通知。
    #[serde(skip)]
    pub boss_display_retirement: Option<u32>,
    /// 只由影片移除的非阻塞演员。按地图和怪物序号登记，战后演员在结算后拒绝死亡报告。
    #[serde(skip)]
    pub scripted_retirements: Box<[(u32, u32)]>,
    #[serde(skip)]
    pub object_rewards: Vec<ObjectReward>,
    /// 当前剧情原图唯一摆放、按自身动作销毁的任务物件模板。
    #[serde(skip)]
    pub quest_scene_dummy: Option<u16>,
    /// MAP 被动对象在首领死亡后自行销毁的演出时长，供验收端等待画面。
    #[serde(skip)]
    pub scripted_clear_delay_ms: Option<u32>,
    /// 原图演出按阶段切换到指定格，不改变怪物的战斗或撤场身份。
    #[serde(skip)]
    pub scripted_warp: Option<StoryWarp>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct StoryWarp {
    pub to: [u8; 2],
    pub delay_ms: u32,
}

#[derive(Clone, PartialEq, Eq, Hash)]
pub struct ReturnMovie {
    pub id: u32,
    /// CMT 明确销毁的 MAP 怪物序号及其 IS REWARD。实际离场与奖励仍以死亡回执为准。
    pub monsters: BTreeMap<u32, bool>,
}

#[derive(Clone, PartialEq, Eq, Hash)]
pub struct ObjectReward {
    pub association: u8,
    pub attempts: u8,
    pub pool: Vec<(u32, u32)>,
}

pub const OBJECT_REWARD_SCALE: u32 = 10_000;

impl ObjectReward {
    pub fn select(&self, mut roll: u32) -> Option<u32> {
        for &(template, weight) in &self.pool {
            let Some(remaining) = roll.checked_sub(weight) else { return Some(template); };
            roll = remaining;
        }
        None
    }
}

#[derive(Clone, PartialEq, Eq, Hash)]
pub struct Layer {
    pub map: u32,
    pub monsters: Vec<Monster>,
    pub key_offset: usize,
    pub object_rewards: Vec<ObjectReward>,
}

impl Room {
    pub fn enemies(&self) -> impl Iterator<Item = &Monster> {
        self.monsters.iter().filter(|monster| !monster.nonblocking)
    }

    pub fn can_clear_map(&self, map: u32) -> bool {
        self.map == map && self.enemies().next().is_some()
            || self.battle_layers().iter().any(|layer| layer.map == map && layer.monsters.iter().any(|monster| !monster.nonblocking))
    }

    /// QST 指向原图清场、尾层仅有过场且没有回访动作时，尾层不产生第二个通关事件。
    pub fn battle_layers(&self) -> &[Layer] {
        if self.post_clear_scenes { &[] } else { &self.layers }
    }

    pub fn final_map(&self) -> u32 {
        if self.return_to_original { self.map }
        else { self.battle_layers().last().map_or(self.map, |layer| layer.map) }
    }

    /// 只判断可通行的地图，战局还需核对加载、清场与邻接关系。
    pub fn allows_exit_from(&self, map: u32) -> bool {
        map == self.final_map() || self.immediate_origin && map == self.map
    }

    /// 在进入回访演出前，只等待明确绑定的触发对象。其他原图敌人留到返回后。
    pub fn awaits_before_return(&self, actor: &Monster) -> bool {
        !self.return_to_original || !actor.ai_character && Some(actor.ordinal) == self.return_gate
    }

    /// 原图回访演出中明确带奖励、且不承担首访切层触发的怪物首领。
    pub fn is_return_boss(&self, actor: &Monster) -> bool {
        self.return_to_original && actor.boss && !actor.ai_character && !actor.nonblocking
            && !self.awaits_before_return(actor)
            && self.return_movie.as_ref().is_some_and(|movie| {
                movie.monsters.get(&actor.ordinal) == Some(&true)
            })
    }

    pub fn actors(&self, map: u32) -> Option<(&[Monster], usize)> {
        if self.map == map {
            return Some((&self.monsters, 0));
        }
        self.layers.iter().find(|layer| layer.map == map)
            .map(|layer| (layer.monsters.as_slice(), layer.key_offset))
    }

    pub fn rewards(&self, map: u32) -> &[ObjectReward] {
        if map == self.map {
            &self.object_rewards
        } else {
            self.layers.iter().find(|l| l.map == map).map_or(&[], |l| &l.object_rewards)
        }
    }
}

#[derive(Clone, PartialEq, Eq, Hash, Deserialize)]
pub struct Monster {
    pub ordinal: u32,
    pub template: u32,
    pub level: u8,
    #[serde(default)]
    pub boss: bool,
    /// 地图固定放置且没有附加效果的冠军怪。剧情具名怪保持原有投影。
    #[serde(skip)]
    pub champion: bool,
    #[serde(skip)]
    pub ai_character: bool,
    #[serde(default)]
    pub nonblocking: bool,
    #[serde(skip)]
    pub cinematic_retirement: bool,
    #[serde(skip)]
    pub experience: u32,
    #[serde(skip)]
    pub deferred_parent: Option<u8>,
    #[serde(default)]
    pub drops: Box<[RewardItem]>,
}

impl SoloDungeon {
    pub fn maximum_difficulty(&self) -> u8 {
        self.entrance.seon.map_or(self.difficulty_level_bonus.len() as u8, |(difficulty, _)| difficulty)
    }

    pub fn designated_difficulty(&self) -> Option<u8> {
        self.harlem().map(|rule| rule.difficulty)
            .or_else(|| self.arbitrator().map(|rule| rule.difficulty))
            .or_else(|| self.storm().map(|rule| rule.difficulty))
            .or_else(|| self.borderline().map(|rule| rule.difficulty))
            .or_else(|| self.entrance.seon.map(|(difficulty, _)| difficulty))
    }

    pub fn allows_difficulty(&self, difficulty: u8) -> bool {
        self.designated_difficulty().map_or_else(
            || difficulty <= self.maximum_difficulty(),
            |fixed| difficulty == fixed,
        )
    }

    pub fn clear_reward(&self, difficulty: u8) -> u32 {
        match (difficulty, &self.higher_clear_experience) {
            (0, _) | (_, None) => self.clear_experience,
            (d, Some(amounts)) => amounts.get(usize::from(d - 1)).copied().unwrap_or_default(),
        }
    }

    pub fn monster_level(&self, base: u8, difficulty: u8) -> u8 {
        let bonus = difficulty
            .checked_sub(1)
            .and_then(|index| self.difficulty_level_bonus.get(usize::from(index)))
            .copied()
            .unwrap_or(0);
        base + bonus
    }

    pub fn parse(bytes: &[u8], items: &ItemCatalog) -> Result<Self> {
        let mut value: Self = serde_json::from_slice(bytes)?;
        value.validate(items)?;
        Ok(value)
    }

    pub fn configured_equipment(
        &self,
        template: u32,
        draw: impl FnMut(u64) -> u64,
    ) -> Result<Option<loot::EquipmentDrop>> {
        self.configured_equipment.get(&template).map(|gear| gear.select(draw)).transpose()
    }

    pub fn destination(&self, from: usize, cell: [u8; 2]) -> Option<usize> {
        let here = self.rooms.get(from)?;
        if here.warps.contains(&cell) {
            return self.rooms.iter().position(|room| room.cell == cell);
        }
        if let Some(exits) = here.exits {
            let (outgoing, incoming) = exit_bits(here.cell, cell)?;
            return self.rooms.iter().position(|room| {
                room.cell == cell
                    && exits & outgoing != 0
                    && room.exits.is_some_and(|mask| mask & incoming != 0)
            });
        }
        if self.allow_backtracking
            && let Some(previous) = from.checked_sub(1)
            && self.rooms[previous].cell == cell
        {
            return Some(previous);
        }
        let next = from + 1;
        (self.rooms.get(next)?.cell == cell).then_some(next)
    }

    pub fn has_entry_quests(&self) -> bool {
        self.entrance.town_quests.has_quests()
            || !self.entrance.dungeon_quests.is_empty()
            || !self.entrance.active_quests.is_empty()
    }

    /// 未提供角色装备快照时，只能确认零名望门槛的路线。
    pub fn allows_entry(&self, level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.allows_entry_with_fame(level, completed, active, 0)
    }

    /// 神界普通菜单展示当前城镇门的全部已装配档位，入图仍另查本图任务与名望。
    pub fn visible_on_seon_menu(&self, level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.entrance.seon.is_some()
            && self.story_quest().is_none()
            && level >= self.minimum_level
            && self.entrance.town_quests.allows(completed, active)
    }

    pub fn allows_entry_with_fame(&self, level: u8, completed: &[u32], active: &[u32], fame: u32) -> bool {
        level >= self.minimum_level && fame >= self.minimum_fame
            && self.storm().is_none_or(|rule| rule.minimum_fame.is_some())
            && self.entrance.allows(completed, active)
    }

    /// 只供原结算现场恢复。交付后仍要按真实任务状态检查城镇门和选图前置。
    pub fn allows_quest_result(&self, level: u8, completed: &[u32], active: &[u32]) -> bool {
        self.tutorial.is_none()
            && level >= self.minimum_level
            && self.story_quest().is_some_and(|quest| completed.contains(&quest))
            && self.entrance.allows_bound_maze(completed, active)
    }

    pub fn matches_selection(&self, key: u32) -> bool {
        self.selection == key || self.entrance.gate != 0 && self.entrance.gate == key
    }

    pub fn shares_entrance(&self, other: &Self) -> bool {
        (self.town, self.area, self.selection, self.entrance.gate)
            == (other.town, other.area, other.selection, other.entrance.gate)
    }

    pub fn story_quest(&self) -> Option<u32> {
        self.entrance.maze_quest
    }

    pub fn shares_circulation(&self, other: &Self) -> bool {
        self.circulation && other.circulation && self.id == other.id
            && self.shares_entrance(other) && self.entrance == other.entrance
    }

    /// 当前剧情迷宫在 DGN 中指定的通关返城落点。
    pub fn story_return(&self) -> Option<crate::TownSpawn> {
        self.story_return
    }

    pub fn adjacent_hunt(&self) -> Option<AdjacentHunt> {
        self.adjacent_hunt
    }

    fn validate(&mut self, items: &ItemCatalog) -> Result<()> {
        let value = &*self;
        let mut equipment = BTreeMap::new();
        ensure!(
            self.difficulty_level_bonus.len() <= 4
                && self
                    .difficulty_level_bonus
                    .first()
                    .is_none_or(|&bonus| bonus > 0)
                && self
                    .difficulty_level_bonus
                    .windows(2)
                    .all(|pair| pair[0] < pair[1]),
            "副本难度加成应为最多四个递增值"
        );
        let maximum_bonus = self.difficulty_level_bonus.last().copied().unwrap_or(0);
        ensure!(
            value.id != 0
                && value.id != 5000
                && value.selection != 5000
                && (1..=MAX_ROOMS).contains(&value.rooms.len()),
            "单人副本编号、入口或房间数无效"
        );
        let mut cells = BTreeSet::new();
        for (index, room) in value.rooms.iter().enumerate() {
            ensure!(
                room.map > 0 && cells.insert(room.cell) && room.monsters.len() <= MAX_ROOM_MONSTERS,
                "单人副本地图、坐标或怪物数量无效"
            );
            if room.exits.is_none()
                && let Some(previous) = index.checked_sub(1).map(|i| value.rooms[i].cell)
            {
                let [x, y] = room.cell;
                ensure!(
                    u16::from(x.abs_diff(previous[0])) + u16::from(y.abs_diff(previous[1])) == 1,
                    "单人副本路线有不相邻房间"
                );
            }
            let mut ordinals = BTreeSet::new();
            for monster in &room.monsters {
                ensure!(
                    monster.template > 0
                        && monster.level > 0
                        && monster.level.checked_add(maximum_bonus).is_some()
                        && ordinals.insert((monster.ai_character, monster.deferred_parent, monster.ordinal))
                        && monster.deferred_parent.is_none_or(|parent| {
                            parent <= i8::MAX as u8 && !monster.boss && !monster.nonblocking && !monster.cinematic_retirement
                        }),
                    "单人副本怪物定义无效"
                );
            }
            for monster in room.monsters.iter().chain(room.layers.iter().flat_map(|l| &l.monsters)) {
                ensure!(monster.drops.len() <= 16 && (!monster.nonblocking || monster.drops.is_empty()),
                    "单人副本怪物掉落数量无效");
                for reward in &monster.drops {
                    let item = items.get(reward.template)?;
                    if let Some(choice) = loot::EquipmentChoice::new(item) {
                        ensure!(reward.quantity == 1, "普通装备每条掉落必须为单件");
                        equipment.insert(reward.template, choice);
                    } else {
                        ensure!(loot::fits_stack(item, reward.quantity), "副本掉落物无法入包或数量无效");
                    }
                }
            }
        }
        let last = value.rooms.last().unwrap();
        let layer = last.layers.last();
        ensure!(value.rooms[..value.rooms.len() - 1].iter().all(|room| room.boss_retirements.is_empty())
            && (last.boss_retirements.is_empty() || (self.entrance.maze_quest.is_some() && layer.is_none()
                && last.enemies().filter(|actor| actor.boss).count() == 1
                && last.boss_retirements.iter().all(|ordinal| {
                    last.enemies().any(|actor| actor.ordinal == *ordinal && !actor.boss
                        && !actor.cinematic_retirement && actor.deferred_parent.is_none())
                }))), "首领触发的撤场名单只能属于对应任务末房");
        ensure!(value.rooms[..value.rooms.len() - 1].iter().all(|room| room.boss_collection_retirements.is_empty())
            && (last.boss_collection_retirements.is_empty() || (self.id == 46
                && self.story_quest() == Some(3292) && last.map == 92046
                && last.boss_collection_retirements == [0, 2, 3]
                && last.boss_collection_retirements.iter().all(|ordinal| last.boss_retirements.contains(ordinal)))),
            "收集奖励联动只能属于已确认任务末房的撤场序号");
        for room in &value.rooms {
            let mut offset = room_key_capacity(&room.monsters, &room.layers)?;
            let mut maps = BTreeSet::from([room.map]);
            for stage in &room.layers {
                ensure!(self.entrance.maze_quest.is_some() && maps.insert(stage.map)
                    && stage.key_offset >= room.monsters.len() && stage.monsters.len() <= MAX_ROOM_MONSTERS
                    && stage.key_offset + stage.monsters.len() == offset
                    && stage.monsters.iter().all(|m| m.level > 0 && m.template > 0 && m.deferred_parent.is_none()),
                    "任务分层对象配置无效");
                offset = stage.key_offset;
            }
        }
        let (actors, _) = last.actors(last.final_map()).context("末房结算地图无效")?;
        // 教程和剧情依据末房实际清场，可没有首领，也可能同时有首领和占位首领。
        let valid_leaders = if self.tutorial.is_some() || self.entrance.maze_quest.is_some() {
            actors.iter().any(|actor| !actor.nonblocking && actor.deferred_parent.is_none()
                && (actor.ai_character || Some(actor.ordinal) != last.return_gate))
        } else {
            // 多首领普通末房沿用全清判定。单首领的专属撤场动作仍由 MAP 脚本核对。
            let mut leaders = actors.iter().filter(|a| a.boss && !a.nonblocking);
            match leaders.clone().count() {
                0 => false,
                1 => true,
                _ => leaders.all(|a| !a.cinematic_retirement && !a.ai_character && a.deferred_parent.is_none()),
            }
        };
        ensure!(
            valid_leaders
                && (self.entrance.maze_quest.is_some() || value.rooms[..value.rooms.len() - 1]
                    .iter()
                    .all(|room| room.enemies().all(|monster| !monster.boss))),
            "单人副本末房首领配置无效"
        );
        self.configured_equipment = equipment;
        Ok(())
    }
}

pub(crate) fn exit_bits(from: [u8; 2], to: [u8; 2]) -> Option<(u8, u8)> {
    let dx = i16::from(to[0]) - i16::from(from[0]);
    let dy = i16::from(to[1]) - i16::from(from[1]);
    match (dx, dy) {
        (1, 0) => Some((1, 4)),
        (0, -1) => Some((2, 8)),
        (-1, 0) => Some((4, 1)),
        (0, 1) => Some((8, 2)),
        _ => None,
    }
}

mod batch;
mod claim;
mod collection;
mod command;
mod consumable;
mod eligibility;
mod progress;
pub(crate) use progress::QuestState;
#[cfg(test)]
mod tests;

use crate::{
    App,
    handlers::dungeons::BattleProgress,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{
    Repository,
    dungeons::Run,
    inventory::{AssetRepository, Assets},
    quests::{Progress, ProgressRepository},
};
use resources::{
    quests::milestones::{Milestone, MonsterReward, RewardItem, SoloObjective},
    quests::{Objective, Quest},
};
use std::collections::BTreeMap;
use wire::{Packet, equipment, inventory, quests};

#[derive(Debug)]
pub(crate) struct QuestEquipmentBagFull;

impl std::fmt::Display for QuestEquipmentBagFull {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("主线装备奖励空间不足")
    }
}

fn earlier_battle_layer(room: &resources::dungeons::Room, current: u32, target: u32) -> bool {
    let layers = room.battle_layers();
    room.can_clear_map(target)
        && layers
            .iter()
            .position(|layer| layer.map == current)
            .is_some_and(|at| layers[..at].iter().any(|layer| layer.map == target))
}

fn delivery_inventory_request(quest: &Quest, op: u16, body: &[u8]) -> bool {
    op == 33
        && matches!(quest.objective, Objective::Deliver(_))
        && quest.meeting_guide.is_none()
        && quest.question_choices == 0
        && matches!(quests::delivery_trigger(body), Ok(quests::DeliveryTrigger::Inventory | quests::DeliveryTrigger::Reset))
}

impl App {
    fn cleared_story_room(&self, run: &Run, quest: &Quest) -> bool {
        let Some((dungeon, map)) = self.resources.quests.story_room(quest) else {
            return false;
        };
        run.loaded
            && !run.dead
            && run.cleared.is_some()
            && run.dungeon_id() == dungeon
            && self.resources.solo_dungeons[&dungeon].iter().any(|route| {
                Some(route.maze) == run.maze()
                    && route.story_quest() == quest.progress.client_quest.map(u32::from)
                    && route.rooms.last().is_some_and(|room| {
                        room.can_clear_map(map) && run.current_map() == room.final_map()
                    })
            })
    }

    pub(crate) fn quest_command(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if matches!(op, 1422 | 1449) {
            return self.quest_batch(s, op, b).map(Some);
        }
        if op == 33
            && s.scene == Scene::Solo
            && let Some(packet) = self.solo_clear_quest_ack(s, b)?
        {
            return Ok(Some(vec![packet]));
        }
        if matches!(op, 31..=34)
            && let Some(id) = s.selected
            && !self.resources.quests.client_quests.is_empty()
            && let Ok(quest) = quests::peek_id(b)
        {
            let native = self.resources.quests.native_quests.get(quest);
            if !(s.scene == Scene::Town
                || (s.scene != Scene::Selection
                    && s.role.as_ref().is_some_and(|role| role.id == id)
                    && native.is_some_and(|q| op == 32 || delivery_inventory_request(q, op, b)))
                || (s.scene == Scene::Solo
                    // A direct successor may be a town quest. Eligibility checks
                    // the cleared and claimed predecessor in the current run.
                    && (op == 31
                        || (matches!(op, 33 | 34) && native.is_some_and(|q| q.delivery_dungeon.is_some()))
                        || (op == 34
                            && native.is_some_and(|q| self.resources.quests.story_room(q).is_some()))))) {
                return Ok(None);
            }
            if let Some(entry) = native.map(|quest| &quest.progress).or_else(|| {
                self.resources
                    .milestones
                    .quest(quest)
                    .filter(|_| s.scene == Scene::Town)
            }) {
                return self.quest_request(s, id, op, b, entry, native).map(Some);
            }
        }
        Ok(None)
    }

    pub(crate) fn solo_clear_quest_ack(
        &self,
        session: &Session,
        body: &[u8],
    ) -> Result<Option<Packet>> {
        let Ok(id) = quests::peek_id(body) else {
            return Ok(None);
        };
        let Some(quest) = self.resources.quests.native_quests.get(id) else {
            return Ok(None);
        };
        if let Objective::Battle(SoloObjective::Kill { dungeon, .. }) = quest.objective {
            let run = session.solo.as_ref().context("缺少击杀任务的战局")?;
            ensure!(
                run.dungeon_id() == dungeon && (quests::is_range_confirmation(body)
                    || quests::delivery_trigger(body)? == quests::DeliveryTrigger::Inventory),
                "击杀任务不在目标战局或确认格式错误"
            );
            let character = session.selected.context("缺少击杀任务的角色")?;
            let progress = self.db.progress(character, quest.progress.id)?;
            ensure!(progress.accepted && !progress.claimed, "击杀任务未进行");
            // 确认只回显战局死亡事务实际登记的进度。
            return Ok(Some(quests::acknowledgment(
                33, id, quest.progress.target.saturating_sub(progress.completed),
            )));
        }
        let Objective::Battle(SoloObjective::ClearMap { dungeon, map }) = &quest.objective else {
            return Ok(None);
        };
        quests::clear_confirmation(body)?;
        let run = session.solo.as_ref().context("缺少清图任务的战局")?;
        if quest.dungeon_movie.is_some() {
            ensure!(
                run.loaded && !run.dead && run.dungeon_id() == *dungeon && run.current_map() == *map,
                "不在任务指定的副本过场地图"
            );
            let character = session.selected.context("缺少过场任务的角色")?;
            self.db.record_progress(character, quest.progress.id, |progress| {
                ensure!(progress.accepted && !progress.claimed, "过场任务未进行");
                progress.completed = quest.progress.target;
                Ok(())
            })?;
            return Ok(Some(quests::acknowledgment(33, id, 0)));
        }
        ensure!(
            run.loaded
                && !run.dead
                && run.dungeon_id() == *dungeon
                && ((run.cleared.is_some() && run.current_map() == *map)
                    || self.cleared_story_room(run, quest)
                    || self.frozen_solo_route(run).is_some_and(|route| {
                        if run.cleared.is_some()
                            || route.story_quest() != Some(u32::from(id))
                            || route.rooms.len().checked_sub(1) != Some(run.room)
                        {
                            return false;
                        }
                        earlier_battle_layer(&route.rooms[run.room], run.current_map(), *map)
                    })),
            "当前战局尚未通关任务指定地图"
        );
        let character = session.selected.context("缺少清图任务的角色")?;
        if run.cleared.is_none() && run.current_map() != *map {
            ensure!(
                session
                    .role
                    .as_ref()
                    .is_some_and(|role| role.id == character)
                    && self.db.solo_run(character, *dungeon)?.as_ref() == Some(run),
                "清图任务的剧情战局已变更"
            );
        }
        let progress = self.db.progress(character, quest.progress.id)?;
        ensure!(
            progress.accepted && !progress.claimed && progress.completed >= quest.progress.target,
            "清图任务目标尚未完成"
        );
        Ok(Some(quests::acknowledgment(33, id, 0)))
    }

    pub(crate) fn solo_quest_advances(
        &self,
        run: &Run,
        battle: &BattleProgress,
    ) -> Vec<(u32, u32, bool)> {
        if battle.killed.is_none() && battle.retired_actor.is_none()
            && battle.cleared_map.is_none() && !battle.cleared {
            return Vec::new();
        }
        let dungeon = run.dungeon_id();
        let objectives = [
            battle
                .killed
                .map(|(_, monster)| SoloObjective::Kill { dungeon, monster }),
            battle
                .cleared_map
                .map(|map| SoloObjective::ClearMap { dungeon, map }),
            battle.cleared.then_some(SoloObjective::Clear { dungeon }),
        ];
        let mut advances = Vec::new();
        // 剧情撤场只确认本迷宫 QST 明确指定的击杀目标，不走普通击杀、采集或奖励。
        if let Some(monster) = battle.retired_actor
            && let Some(id) = self.frozen_solo_route(run).and_then(|route| route.story_quest())
            && let Ok(id) = u16::try_from(id)
            && let Some(quest) = self.resources.quests.native_quests.get(id)
            && quest.progress.solo == Some(SoloObjective::Kill { dungeon, monster })
        {
            advances.push((quest.progress.id, quest.progress.target, true));
        }
        for objective in objectives.into_iter().flatten() {
            if let Some(matches) = self.resources.quests.solo_targets.get(&objective) {
                advances.extend(matches.iter().copied().filter(|&(id, _, _)| {
                    // [condition under clear] 11 不计初始房和缓存回访。
                    self.resources.quests.native_quests.by_progress_id(id).is_none_or(|quest| {
                        quest.minimum_room_transitions == 0
                            || run.initialized_rooms() > quest.minimum_room_transitions
                    })
                }));
            }
        }
        advances
    }
}

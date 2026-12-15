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
    quests::{Objective, Quest, quest_progress_id},
};
use std::collections::BTreeMap;
use wire::{Packet, equipment, inventory, quests};

pub(crate) fn story_dungeon(
    quest: &Quest,
    dungeons: &BTreeMap<u32, Vec<resources::dungeons::SoloDungeon>>,
) -> Option<(u32, u32)> {
    let Objective::Battle(SoloObjective::ClearMap { dungeon, map }) = quest.objective else {
        return None;
    };
    let id = u32::from(quest.progress.client_quest?);
    (quest.epic
        && quest.complete_npc.is_some()
        && dungeons.get(&dungeon)?.iter().any(|route| {
            route.story_quest() == Some(id)
                && route
                    .rooms
                    .last()
                    .is_some_and(|room| room.can_clear_map(map))
        }))
    .then_some((dungeon, map))
}

fn slot_unlock_progress_ids() -> impl Iterator<Item = u32> {
    equipment::SLOT_UNLOCK_QUESTS
        .iter()
        .map(|&(quest, _)| quest_progress_id(quest))
}

impl App {
    fn cleared_story_room(&self, run: &Run, quest: &Quest) -> bool {
        let Some((dungeon, map)) = story_dungeon(quest, &self.resources.solo_dungeons) else {
            return false;
        };
        run.loaded
            && !run.dead
            && run.cleared.is_some()
            && (run.dungeon_id(), run.current_map()) == (dungeon, map)
            && self.resources.solo_dungeons[&dungeon].iter().any(|route| {
                Some(route.maze) == run.maze()
                    && route.story_quest() == quest.progress.client_quest.map(u32::from)
                    && route
                        .rooms
                        .last()
                        .is_some_and(|room| room.can_clear_map(map))
            })
    }

    pub(crate) fn quest_command(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == 33
            && s.scene == Scene::Solo
            && let Some(packet) = self.solo_clear_quest_ack(s, b)?
        {
            return Ok(Some(vec![packet]));
        }
        if matches!(op, 31..=34)
            && let Some(id) = s.selected
            && !self.resources.quests.client_quests.is_empty()
            && let Ok(quest) = wire::u16at(b, 2)
            && (s.scene == Scene::Town
                || (s.scene == Scene::Solo
                    && matches!(op, 31 | 34)
                    && self
                        .resources
                        .quests
                        .native_quests
                        .get(quest)
                        .is_some_and(|quest| {
                            story_dungeon(quest, &self.resources.solo_dungeons).is_some()
                        })))
        {
            let native = self.resources.quests.native_quests.get(quest);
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
        let Ok(id) = wire::u16at(body, 2) else {
            return Ok(None);
        };
        let Some(quest) = self.resources.quests.native_quests.get(id) else {
            return Ok(None);
        };
        let Objective::Battle(SoloObjective::ClearMap { dungeon, map }) = &quest.objective else {
            return Ok(None);
        };
        quests::request_id(33, body)?;
        ensure!(
            body.len() == 9 && body[4..8] == [0; 4],
            "清图任务确认字段无效"
        );
        let run = session.solo.as_ref().context("缺少清图任务的战局")?;
        ensure!(
            run.loaded
                && run.cleared.is_some()
                && run.dungeon_id() == *dungeon
                && run.current_map() == *map,
            "当前战局尚未通关任务指定地图"
        );
        let character = session.selected.context("缺少清图任务的角色")?;
        let progress = self.db.progress(character, quest.progress.id)?;
        ensure!(
            progress.accepted && !progress.claimed && progress.completed >= quest.progress.target,
            "清图任务目标尚未完成"
        );
        Ok(Some(quests::acknowledgment(33, id, 0)))
    }

    pub(crate) fn quest_request(
        &self,
        session: &mut Session,
        character: u16,
        op: u16,
        body: &[u8],
        entry: &Milestone,
        native: Option<&Quest>,
    ) -> Result<Vec<Packet>> {
        let quest = quests::request_id(op, body)?;
        let mut gold = entry.gold;
        let mut experience = entry.experience;
        let awakening = native.and_then(|quest| quest.awakening);
        let mut awakened_reply = None;
        let mut character_rewards = Vec::new();
        if let Some(definition) = native.filter(|_| op != 32) {
            let dungeon_claim = session.scene == Scene::Solo && op == 34;
            if session.scene == Scene::Solo && !dungeon_claim {
                let run = session.solo.as_ref().context("缺少接续剧情的战局")?;
                let previous = self
                    .resources
                    .solo_dungeons
                    .get(&run.dungeon_id())
                    .into_iter()
                    .flatten()
                    .filter(|route| Some(route.maze) == run.maze())
                    .filter_map(|route| route.story_quest().and_then(|id| u16::try_from(id).ok()))
                    .filter_map(|id| self.resources.quests.native_quests.get(id))
                    .find(|previous| {
                        previous.related.contains(&quest)
                            && previous.complete_npc == Some(definition.accept_npc)
                            && previous
                                .progress
                                .client_quest
                                .is_some_and(|id| definition.requires_quest(id))
                            && self.cleared_story_room(run, previous)
                    })
                    .context("当前战局没有接续该任务")?;
                ensure!(
                    op == 31
                        && run.settled
                        && self.db.progress(character, previous.progress.id)?.claimed,
                    "先结算并领取当前剧情任务"
                );
            }
            if dungeon_claim {
                let run = session.solo.as_ref().context("缺少剧情领奖战局")?;
                ensure!(
                    self.cleared_story_room(run, definition),
                    "当前战局不满足剧情领奖条件"
                );
                let progress = self.db.progress(character, entry.id)?;
                ensure!(
                    progress.accepted && progress.completed >= entry.target,
                    "清图任务目标尚未完成"
                );
            }
            let role = self.db.get(character)?;
            let level = role.level;
            let (completed, active) = self.entry_quest_states(character)?;
            let npc = match op {
                // The native quest book can submit C31 from any town area.
                31 => None,
                33 => match definition.objective {
                    Objective::Meet(target) => Some(target),
                    Objective::Battle(_) | Objective::Collect { .. } => definition.complete_npc,
                    Objective::ReachTown(ref range) => {
                        ensure!(
                            body[4..] == [0; 5]
                                && range.contains(session.town_position().context("缺少任务位置")?)
                                && self.resources.town_shops.allows_region(
                                    session.town_region().context("城镇任务需要已入城角色")?,
                                    level,
                                    &completed,
                                    &active,
                                ),
                            "尚未进入任务指定的城镇范围"
                        );
                        None
                    }
                },
                34 if !dungeon_claim => {
                    if let Objective::ReachTown(ref range) = definition.objective {
                        let location = (range.town, range.area);
                        ensure!(
                            session.town_region() == Some(location)
                                && self
                                    .resources
                                    .town_shops
                                    .allows_region(location, level, &completed, &active),
                            "当前区域不是任务指定的领取区域"
                        );
                        definition.complete_npc.filter(|npc| {
                            self.resources
                                .town_shops
                                .places_npc_in(location, definition.npc(*npc, &completed))
                        })
                    } else {
                        definition.complete_npc
                    }
                }
                _ => None,
            };
            let claimed = op == 34 && self.db.progress(character, entry.id)?.claimed;
            if !claimed {
                ensure!(
                    self.native_quest_available(definition, &role, &completed),
                    "角色当前不满足任务条件"
                );
            }
            if op == 31 {
                ensure!(
                    definition
                        .accept_collision
                        .is_none_or(|other| !active.contains(&u32::from(other))),
                    "互斥任务正在进行"
                );
            }
            if claimed && awakening == Some(role.stage) {
                awakened_reply = Some(quests::awakened(quest, &role, 0)?);
            }
            if let Some(original) = npc {
                let location = session.town_region().context("城镇任务需要已入城角色")?;
                let here = |npc| {
                    self.resources.town_shops.has_quest_npc(
                        location,
                        level,
                        &completed,
                        &active,
                        definition.npc(npc, &completed),
                    )
                };
                let phase_completion = if op == 34
                    && !claimed
                    && definition.episode_town
                    && matches!(
                        definition.objective,
                        Objective::Battle(SoloObjective::ClearMap { .. })
                    ) {
                    let progress = self.db.progress(character, entry.id)?;
                    if progress.accepted && progress.completed >= entry.target {
                        let mut next_phase = completed.clone();
                        next_phase.push(u32::from(quest));
                        self.resources.town_shops.has_quest_npc(
                            location,
                            level,
                            &next_phase,
                            &active,
                            definition.npc(original, &next_phase),
                        )
                    } else {
                        false
                    }
                } else {
                    false
                };
                ensure!(
                    here(original)
                        || phase_completion
                        || (definition.episode_town && awakened_reply.is_some()),
                    "当前区域没有任务指定的 NPC"
                );
            }
            if op == 34 {
                character_rewards.extend(definition.rewards_for_character(role.job, role.grow));
                gold = self
                    .resources
                    .quests
                    .native_quests
                    .gold(definition, level)
                    .context("缺少任务金币配置")?;
                if !self.resources.catalog.experience.is_empty()
                    && usize::from(level) < self.resources.catalog.experience.len()
                {
                    experience = self
                        .resources
                        .quests
                        .native_quests
                        .experience(definition, level)
                        .unwrap_or(0);
                }
            }
        }
        let collection = self
            .collection_sources(entry.id)
            .map(|(required, _)| required);
        let mut reward = None;
        let mut growth = Vec::new();
        let mut collection_reply = collection
            .filter(|_| op == 34)
            .map(|_| quests::collection_claim(quest, &[]))
            .transpose()?;
        let saved = match op {
            31 => self.db.accept_quest(character, entry.id, entry.requires)?,
            32 => self
                .db
                .record_progress(character, entry.id, Progress::abandon)?,
            33 => {
                if native.is_some_and(|quest| {
                    matches!(
                        quest.objective,
                        Objective::Meet(_) | Objective::ReachTown(_)
                    )
                }) {
                    self.db.record_progress(character, entry.id, |progress| {
                        ensure!(progress.accepted && !progress.claimed, "任务未进行");
                        progress.advance(entry.target);
                        Ok(())
                    })?
                } else {
                    let saved = self.db.progress(character, entry.id)?;
                    ensure!(saved.accepted && !saved.claimed, "任务未进行");
                    saved
                }
            }
            34 => {
                let base = self.main_bag_template(character)?;
                let revision = self.db.assets(character)?.revision;
                let (saved, assets, updated) = self.db.claim_progress(
                    character,
                    entry.id,
                    revision,
                    |progress, assets| {
                        ensure!(progress.accepted, "任务尚未接取");
                        if let Some(required) = collection {
                            let consumed = game::quests::consume_collection(
                                assets,
                                &self.resources.items,
                                required,
                            )?;
                            collection_reply = Some(quests::collection_claim(quest, &consumed)?);
                            progress.completed = entry.target;
                        }
                        let before = assets.clone();
                        progress.claim_with_gold(entry, &self.resources.items, assets, gold)?;
                        for item in &character_rewards {
                            let definition = self.resources.items.get(item.template)?;
                            ensure!(
                                definition.client_material.is_some()
                                    || definition.ordinary_shop_equipment(),
                                "职业任务奖励无法投影到主背包"
                            );
                            assets.grant(definition, item.quantity, serde_json::Value::Null)?;
                        }
                        let rewards =
                            || entry.items.iter().chain(character_rewards.iter().copied());
                        for item in rewards() {
                            let prior = inventory::visible_bag_quantity(
                                &before,
                                &self.resources.items,
                                item.template,
                            );
                            let after = inventory::visible_bag_quantity(
                                assets,
                                &self.resources.items,
                                item.template,
                            );
                            let expected: u64 = rewards()
                                .filter(|reward| reward.template == item.template)
                                .map(|reward| u64::from(reward.quantity))
                                .sum();
                            ensure!(after == prior + expected, "有效背包格不足");
                        }
                        inventory::main_inventory(base, assets, &self.resources.items)?;
                        Ok(())
                    },
                    (experience != 0 || awakening.is_some()).then_some(
                        |role: &mut game::Role, assets: &Assets| {
                            let old_level = role.level;
                            let previous_experience = if experience == 0 {
                                0
                            } else {
                                role.cumulative_experience(&self.resources.catalog)?
                            };
                            if let Some(stage) = awakening {
                                ensure!(
                                    native.is_some_and(|native| native
                                        .matches_character(role.job, role.grow, role.stage)),
                                    "觉醒前的职业或阶段已更新"
                                );
                                role.set_awakening(&self.resources.catalog, stage)?;
                                role.points(&self.resources.catalog)?;
                            }
                            let mut packets = Vec::new();
                            if experience != 0 {
                                role.gain_experience(
                                    &self.resources.catalog,
                                    u64::from(experience),
                                )?;
                                packets = crate::projection::experience::experience(
                                    role,
                                    &self.resources.catalog,
                                    awakening.is_none() && old_level != role.level,
                                )?;
                            }
                            if awakening.is_some() {
                                let credited = if experience == 0 {
                                    0
                                } else {
                                    u32::try_from(
                                        role.cumulative_experience(&self.resources.catalog)?
                                            - previous_experience,
                                    )?
                                };
                                awakened_reply = Some(quests::awakened(quest, role, credited)?);
                                let mut projected = session.clone();
                                projected.refresh_role(role.clone());
                                let fame = role.fame(
                                    &self.resources.catalog,
                                    &self.resources.items,
                                    assets.fame_equipment(),
                                );
                                packets.extend(self.equipment_actors(&projected, assets, fame)?);
                                packets.push(wire::character::skill_book(
                                    role,
                                    &self.resources.catalog,
                                )?);
                            }
                            Ok::<_, anyhow::Error>(packets)
                        },
                    ),
                )?;
                if let Some((role, updates)) = updated {
                    session.refresh_role(role);
                    growth = updates;
                }
                reward = Some(inventory::main_inventory(
                    base,
                    &assets,
                    &self.resources.items,
                )?);
                saved
            }
            _ => anyhow::bail!("无效任务命令"),
        };
        let remaining = if let Some(required) = collection {
            if saved.claimed || !saved.accepted {
                0
            } else {
                game::quests::collection_remaining(
                    &self.db.assets(character)?,
                    &self.resources.items,
                    required,
                )?
            }
        } else {
            entry.target.saturating_sub(saved.completed)
        };
        let response = awakened_reply.or(collection_reply).unwrap_or_else(|| {
            if op == 34
                && native.is_some_and(|quest| matches!(quest.objective, Objective::ReachTown(_)))
            {
                quests::range_claim(quest)
            } else {
                quests::acknowledgment(op, quest, remaining)
            }
        });
        let mut packets = if awakening.is_some() && op == 34 {
            let mut packets = std::mem::take(&mut growth);
            packets.push(response);
            packets
        } else {
            vec![response]
        };
        packets.extend(reward);
        packets.extend(growth);
        if op != 33 || (native.is_some() && collection.is_none()) {
            packets.extend(self.quest_snapshots(character)?);
        }
        if op == 34
            && equipment::SLOT_UNLOCK_QUESTS
                .iter()
                .any(|&(id, _)| id == quest)
        {
            let flags = equipment::slot_unlocks(&self.completed_quests(character)?);
            if flags != session.equipment_slot_unlocks {
                let role = self.db.get(character)?;
                let assets = self.db.assets(character)?;
                let fame = role.fame(
                    &self.resources.catalog,
                    &self.resources.items,
                    assets.fame_equipment(),
                );
                let mut projected = session.clone();
                projected.equipment_slot_unlocks = flags;
                packets.extend(self.equipment_actors(&projected, &assets, fame)?);
                session.equipment_slot_unlocks = flags;
            }
        }
        if matches!(op, 31 | 32 | 34)
            && session.scene == Scene::Town
            && session.channel == 11
            && !self.resources.solo_dungeons.is_empty()
        {
            packets.push(self.solo_permissions(session)?);
        }
        Ok(packets)
    }

    pub(crate) fn quest_snapshots(&self, character: u16) -> Result<[Packet; 3]> {
        let states = self.db.quest_progress(
            character,
            self.resources.quests.client_quests.iter().copied(),
        )?;
        let role = self.db.get(character)?;
        let unlocks = self
            .db
            .quest_progress(character, slot_unlock_progress_ids())?;
        let assets = if states.iter().any(|(&id, progress)| {
            progress.accepted && !progress.claimed && self.collection_sources(id).is_some()
        }) {
            Some(self.db.assets(character)?)
        } else {
            None
        };
        self.project_quest_snapshots(&role, &states, &unlocks, assets.as_ref())
    }

    pub(crate) fn practice_return(&self, character: u16) -> Result<Option<[Packet; 3]>> {
        if self.resources.quests.practice_milestones.is_empty() {
            return (!self.resources.quests.client_quests.is_empty())
                .then(|| self.quest_snapshots(character))
                .transpose();
        }
        self.db.record_practice(
            character,
            &self.resources.quests.practice_milestones,
            &self.resources.quests.client_quests,
            slot_unlock_progress_ids(),
            |id| self.is_collection_quest(id),
            |role, states, unlocks, assets| {
                self.project_quest_snapshots(role, states, unlocks, assets)
            },
        )
    }

    fn project_quest_snapshots(
        &self,
        role: &game::Role,
        states: &BTreeMap<u32, Progress>,
        unlocks: &BTreeMap<u32, Progress>,
        assets: Option<&Assets>,
    ) -> Result<[Packet; 3]> {
        let completed = self.project_completed_quests(role, states, unlocks)?;
        let active = self.active_quest_rows(states, assets)?;
        let mut available = Vec::new();
        for (&id, progress) in states {
            let entry = self.client_quest_entry(id)?;
            let Some(quest) = entry.client_quest else {
                continue;
            };
            if progress.claimed || progress.accepted {
                continue;
            }
            let eligible = match self.resources.quests.native_quests.get(quest) {
                Some(quest) => {
                    self.native_quest_available(quest, role, &completed)
                        && quest
                            .accept_collision
                            .is_none_or(|other| active.iter().all(|&(id, _)| id != other))
                }
                None => entry
                    .requires
                    .is_none_or(|previous| states[&previous].claimed),
            };
            if eligible {
                available.push(quest);
            }
        }
        crate::projection::quests::snapshots(role.level, &completed, &active, &available)
    }

    fn native_quest_available(&self, quest: &Quest, role: &game::Role, completed: &[u32]) -> bool {
        let (min, max) = quest.level;
        let level = role.level;
        level >= min
            && u32::from(level) <= max
            && quest.matches_character(role.job, role.grow, role.stage)
            && quest.prerequisites_met(completed)
            && quest
                .progress
                .client_quest
                .is_none_or(|id| !completed.contains(&u32::from(id)))
            && self
                .resources
                .quests
                .native_quests
                .gold(quest, level)
                .is_some()
    }

    fn client_quest_entry(&self, id: u32) -> Result<&Milestone> {
        if let Some(dialogue) = self.resources.quests.native_quests.by_progress_id(id) {
            return Ok(&dialogue.progress);
        }
        self.resources.milestones.get(id)
    }

    pub(crate) fn completed_quests(&self, character: u16) -> Result<Vec<u32>> {
        let states = self.db.quest_progress(
            character,
            self.resources.quests.client_quests.iter().copied(),
        )?;
        self.completed_quests_from(character, &states)
    }

    pub(crate) fn entry_quest_states(&self, character: u16) -> Result<(Vec<u32>, Vec<u32>)> {
        let states = self.db.quest_progress(
            character,
            self.resources.quests.client_quests.iter().copied(),
        )?;
        let completed = self.completed_quests_from(character, &states)?;
        let mut active = Vec::new();
        for (id, progress) in states {
            if progress.accepted
                && !progress.claimed
                && let Some(quest) = self.client_quest_entry(id)?.client_quest
                && !completed.contains(&u32::from(quest))
            {
                active.push(quest.into());
            }
        }
        Ok((completed, active))
    }

    fn completed_quests_from(
        &self,
        character: u16,
        states: &BTreeMap<u32, Progress>,
    ) -> Result<Vec<u32>> {
        let role = self.db.get(character)?;
        let unlocks = self
            .db
            .quest_progress(character, slot_unlock_progress_ids())?;
        self.project_completed_quests(&role, states, &unlocks)
    }

    fn project_completed_quests(
        &self,
        role: &game::Role,
        states: &BTreeMap<u32, Progress>,
        unlocks: &BTreeMap<u32, Progress>,
    ) -> Result<Vec<u32>> {
        let mut completed = if role.created {
            Vec::new()
        } else {
            let base = self
                .wire
                .role_template(role)?
                .town
                .iter()
                .find(|p| p.kind == 0 && p.id == 342)
                .context("缺少基础任务完成列表")?;
            quests::known_completed(&base.body)?
        };
        for (&id, progress) in states {
            if progress.claimed
                && let Some(quest) = self.client_quest_entry(id)?.client_quest
            {
                completed.push(quest.into());
            }
        }
        // The slot completion flags also survive imports when the objective catalog lacks these quests.
        for (quest, _) in equipment::SLOT_UNLOCK_QUESTS {
            if !completed.contains(&u32::from(quest))
                && unlocks
                    .get(&quest_progress_id(quest))
                    .is_some_and(|progress| progress.claimed)
            {
                completed.push(quest.into());
            }
        }
        Ok(completed)
    }

    pub(crate) fn active_quest_rows(
        &self,
        states: &BTreeMap<u32, Progress>,
        assets: Option<&Assets>,
    ) -> Result<Vec<(u16, u32)>> {
        let mut active = Vec::new();
        for (&id, progress) in states {
            if progress.accepted && !progress.claimed {
                let entry = self.client_quest_entry(id)?;
                if let Some(quest) = entry.client_quest {
                    let remaining = if let Some((required, _)) = self.collection_sources(id) {
                        game::quests::collection_remaining(
                            assets.context("缺少任务道具背包快照")?,
                            &self.resources.items,
                            required,
                        )?
                    } else {
                        entry.target.saturating_sub(progress.completed)
                    };
                    active.push((quest, remaining));
                }
            }
        }
        Ok(active)
    }

    pub(crate) fn solo_quest_advances(
        &self,
        dungeon: u32,
        battle: &BattleProgress,
    ) -> Vec<(u32, u32, bool)> {
        if battle.killed.is_none() && battle.cleared_map.is_none() {
            return Vec::new();
        }
        self.resources
            .milestones
            .definitions()
            .chain(
                self.resources
                    .quests
                    .native_quests
                    .definitions()
                    .map(|(_, quest)| &quest.progress),
            )
            .filter(|entry| match entry.solo {
                Some(SoloObjective::Clear { dungeon: id }) => dungeon == id && battle.cleared,
                Some(SoloObjective::ClearMap { dungeon: id, map }) => {
                    dungeon == id && battle.cleared_map == Some(map)
                }
                Some(SoloObjective::Kill {
                    dungeon: id,
                    monster,
                }) => {
                    dungeon == id
                        && battle
                            .killed
                            .is_some_and(|(_, template)| template == monster)
                }
                None => false,
            })
            .map(|entry| (entry.id, entry.target, entry.client_quest.is_some()))
            .collect()
    }

    fn collection_sources(&self, id: u32) -> Option<(&[RewardItem], &[MonsterReward])> {
        if let Some(quest) = self.resources.quests.native_quests.by_progress_id(id) {
            return match &quest.objective {
                Objective::Collect { items, sources } => Some((items, sources)),
                Objective::Meet(_) | Objective::ReachTown(_) | Objective::Battle(_) => None,
            };
        }
        let objective = self
            .resources
            .milestones
            .get(id)
            .ok()?
            .collection
            .as_ref()?;
        Some((&objective.required, &objective.sources))
    }

    pub(crate) fn is_collection_quest(&self, id: u32) -> bool {
        self.collection_sources(id).is_some()
    }

    pub(crate) fn grant_collection_items(
        &self,
        run: &Run,
        key: u16,
        monster: u32,
        candidates: &[u32],
        states: &BTreeMap<u32, Progress>,
        assets: &mut Assets,
    ) -> Result<()> {
        for &id in candidates {
            if !states
                .get(&id)
                .is_some_and(|state| state.accepted && !state.claimed)
            {
                continue;
            }
            let (required, sources) = self.collection_sources(id).context("缺少收集任务定义")?;
            for source in sources.iter().filter(|source| {
                source.dungeon == run.dungeon_id()
                    && source.monster == monster
                    && source.percent > 0
            }) {
                let definition = self.resources.items.get(source.template)?;
                let required = required
                    .iter()
                    .find(|item| item.template == source.template)
                    .context("缺少收集任务道具目标")?
                    .quantity;
                let cap = required.min(source.max_held.unwrap_or(required));
                let amount = cap
                    .saturating_sub(game::quests::collection_held(assets, definition))
                    .min(source.quantity);
                if amount > 0
                    && run.quest_reward_roll(key, id, source.template) < u64::from(source.percent)
                {
                    assets.grant(definition, amount, serde_json::Value::Null)?;
                }
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Config, PvfConfig, SoloConfig, tests::login};
    use game::inventory::{BAG_QUEST_SLOTS, Container};
    use resources::dungeons::{PvfDungeon, SoloDungeon};
    use wire::a;

    #[test]
    fn practice_return_rolls_back_when_quest_projection_fails() {
        let mut app = App::fixture(std::path::Path::new(":memory:"), None).unwrap();
        app.resources.quests.client_quests.push(1);
        let (mut session, _) = login(&app, 11, 1);
        let mut entry = [0; 25];
        entry[..4].copy_from_slice(&5000u32.to_le_bytes());
        app.dispatch(&mut session, 15, &5000u32.to_le_bytes(), 1)
            .unwrap();
        app.dispatch(&mut session, 16, &entry, 1).unwrap();
        app.dispatch(&mut session, 37, &[], 1).unwrap();

        let town = &mut app.wire.characters[1].town;
        let index = town
            .iter()
            .position(|packet| (packet.kind, packet.id) == (0, 342))
            .unwrap();
        let saved = town.remove(index);
        let error = app.dispatch(&mut session, 42, &[], 2).unwrap_err();
        assert_eq!(error.to_string(), "缺少基础任务完成列表");
        assert_eq!(session.scene, Scene::Training);
        assert_eq!(app.db.progress(2, 1).unwrap().completed, 0);

        app.wire.characters[1].town.insert(index, saved);
        assert!(
            app.dispatch(&mut session, 42, &[], 2)
                .unwrap()
                .contains(&a(42, [1]))
        );
        assert_eq!(session.scene, Scene::Town);
        app.dispatch(&mut session, 42, &[], 2).unwrap();
        assert_eq!(app.db.progress(2, 1).unwrap().completed, 1);
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_solo_clear_quest_ack_uses_persisted_progress() {
        let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
        let database =
            std::env::temp_dir().join(format!("s9a5-solo-clear-ack-{}.sqlite", std::process::id()));
        let app = App::fixture_from_config(&Config {
            database: database.clone(),
            pvf: Some(PvfConfig { path }),
            solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
                id: 3,
                town: 38,
                area: 2,
                selection: 0,
                maze: 1,
                drops: BTreeMap::new(),
                clear_experience: None,
            })),
            ..Config::default()
        })
        .unwrap();
        let quest = app.resources.quests.native_quests.get(3145).unwrap();
        let (mut session, _) = login(&app, 11, 0);
        let run_at = |map| {
            let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
                "id": 3, "town": 38, "area": 2, "rooms": [{"cell": [0, 0], "map": map}]
            }))
            .unwrap();
            let mut run = Run::new(7, 100, &dungeon);
            run.loaded = true;
            run
        };
        session.scene = Scene::Solo;
        session.solo = Some(run_at(76126));
        let body = [33, 0, 0x49, 0x0c, 0, 0, 0, 0, 0];
        assert!(app.dispatch(&mut session, 33, &body, 101).is_err());
        session.solo.as_mut().unwrap().cleared = Some(102);
        assert!(app.dispatch(&mut session, 33, &body, 103).is_err());
        app.db.accept_quest(1, quest.progress.id, None).unwrap();
        let progress = app
            .db
            .record_progress(1, quest.progress.id, |progress| {
                progress.completed = quest.progress.target;
                Ok(())
            })
            .unwrap();
        let mut wrong_map = run_at(76125);
        wrong_map.cleared = Some(102);
        let mut wrong = session.clone();
        wrong.solo = Some(wrong_map);
        assert!(app.dispatch(&mut wrong, 33, &body, 104).is_err());
        let checkpoint = session.solo.clone();
        for now in [105, 106] {
            assert_eq!(
                app.dispatch(&mut session, 33, &body, now).unwrap(),
                [a(33, [1, 0x49, 0x0c, 0, 0, 0, 0])]
            );
        }
        assert_eq!(session.solo, checkpoint);
        assert_eq!(app.db.progress(1, quest.progress.id).unwrap(), progress);
        drop(app);
        std::fs::remove_file(database).unwrap();
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地 雾神版本原始 PVF"]
    fn v50_solo_quest_claim_is_scoped_and_replay_safe() {
        let path = std::env::var_os("S9A5_PVF_INPUT").unwrap().into();
        let app = App::fixture_from_config(&Config {
            database: ":memory:".into(),
            pvf: Some(PvfConfig { path }),
            solo_dungeon: Some(SoloConfig::Routes(
                [
                    (5, 0, 38, 2),
                    (6, 1, 38, 2),
                    (1000, 1, 38, 2),
                    (1000, 2, 38, 2),
                    (11, 3, 40, 7),
                    (12, 4, 40, 7),
                    (13, 2, 40, 7),
                ]
                .into_iter()
                .map(|(id, maze, town, area)| {
                    SoloConfig::Pvf(PvfDungeon {
                        id,
                        maze,
                        town,
                        area,
                        selection: 0,
                        drops: BTreeMap::new(),
                        clear_experience: None,
                    })
                })
                .collect(),
            )),
            ..Config::default()
        })
        .unwrap();
        assert_eq!(
            app.resources
                .quests
                .native_quests
                .get(3169)
                .unwrap()
                .complete_npc,
            Some(1250)
        );
        assert_eq!(
            app.resources
                .quests
                .native_quests
                .get(3170)
                .unwrap()
                .accept_npc,
            1250
        );
        for (slot, previous_id, id, dungeon_id, maze, map) in [
            (0, 3146, 3147, 6, 1, 76146),
            (1, 3151, 3154, 1000, 2, 76196),
            (2, 3160, 3168, 11, 3, 57894),
            (3, 21094, 3169, 12, 4, 57911),
        ] {
            let preceding = app.resources.quests.native_quests.get(previous_id).unwrap();
            let quest = app.resources.quests.native_quests.get(id).unwrap();
            let (mut session, _) = login(&app, 11, slot);
            let character = session.selected.unwrap();
            let role = app
                .db
                .change(character, |role| {
                    role.level = quest.level.0;
                    role.experience =
                        Some(app.resources.catalog.experience[usize::from(role.level - 1)]);
                    role.skills.clear();
                    Ok(role.clone())
                })
                .unwrap();
            session.refresh_role(role);
            app.db
                .record_progress(character, preceding.progress.id, |progress| {
                    progress.accepted = true;
                    progress.completed = preceding.progress.target;
                    Ok(())
                })
                .unwrap();
            let ending = |maze, map| {
                let dungeon: SoloDungeon = serde_json::from_value(serde_json::json!({
                    "id":dungeon_id, "town":38, "area":2, "maze":maze,
                    "rooms":[{"cell":[0,0],"map":map}],
                }))
                .unwrap();
                let mut run = Run::new(7, 100, &dungeon);
                run.loaded = true;
                run
            };
            let [low, high] = id.to_le_bytes();
            let body = [34, 0, low, high, 0xff, 0xff, 1, 0, 0xff, 0xff];
            session.scene = Scene::Solo;
            session.solo = Some(ending(maze, map));
            assert!(app.dispatch(&mut session, 34, &body, 101).is_err());
            session.solo.as_mut().unwrap().cleared = Some(102);
            assert!(app.dispatch(&mut session, 34, &body, 103).is_err());
            app.db
                .record_progress(character, quest.progress.id, |progress| {
                    progress.accepted = true;
                    progress.completed = quest.progress.target;
                    Ok(())
                })
                .unwrap();
            assert!(app.dispatch(&mut session, 34, &body, 104).is_err());
            app.db
                .record_progress(character, preceding.progress.id, |progress| {
                    progress.claimed = true;
                    Ok(())
                })
                .unwrap();
            for (wrong_maze, wrong_map) in [(maze, map - 1), (0, map)] {
                let mut wrong = session.clone();
                let mut wrong_room = ending(wrong_maze, wrong_map);
                wrong_room.cleared = Some(102);
                wrong.solo = Some(wrong_room);
                assert!(app.dispatch(&mut wrong, 34, &body, 104).is_err());
            }
            let mut unavailable = session.clone();
            unavailable.solo.as_mut().unwrap().loaded = false;
            assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
            unavailable.solo.as_mut().unwrap().loaded = true;
            unavailable.solo.as_mut().unwrap().dead = true;
            assert!(app.dispatch(&mut unavailable, 34, &body, 104).is_err());
            let before = app.db.assets(character).unwrap();
            let response = app.dispatch(&mut session, 34, &body, 105).unwrap();
            assert_eq!(response[0], quests::acknowledgment(34, id, 0));
            assert!(
                app.db
                    .progress(character, quest.progress.id)
                    .unwrap()
                    .claimed
            );
            let assets = app.db.assets(character).unwrap();
            if id == 3168 {
                for template in [100310840, 100310581, 100320649] {
                    assert_eq!(
                        inventory::visible_bag_quantity(&assets, &app.resources.items, template),
                        inventory::visible_bag_quantity(&before, &app.resources.items, template)
                            + 1
                    );
                }
            } else if id == 3169 {
                let heart_quantity = |assets: &Assets| {
                    assets
                        .items
                        .iter()
                        .filter(|item| {
                            item.template == 10164787
                                && item.position.container == Container::Bag
                                && BAG_QUEST_SLOTS.contains(&item.position.slot)
                        })
                        .map(|item| item.quantity)
                        .sum::<u32>()
                };
                assert_eq!(heart_quantity(&assets), heart_quantity(&before) + 1);
            }
            let role = app.db.get(character).unwrap();
            let response = app.dispatch(&mut session, 34, &body, 106).unwrap();
            assert_eq!(response[0], quests::acknowledgment(34, id, 0));
            assert_eq!(app.db.assets(character).unwrap(), assets);
            assert_eq!(app.db.get(character).unwrap().experience, role.experience);
        }
    }
}

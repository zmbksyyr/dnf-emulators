use anyhow::{Context, Result, ensure};
use resources::{
    dungeons::SoloDungeon,
    quests::milestones::{MilestoneCatalog, MonsterReward, RewardItem, SoloObjective},
    quests::{Objective, Quest},
};
use std::collections::{BTreeMap, BTreeSet};
use wire::{Templates, quests::known_completed};

pub(crate) struct QuestIndex {
    pub(crate) native_quests: resources::quests::Catalog,
    story_rooms: BTreeMap<u16, (u32, u32)>,
    pub(crate) solo_targets: BTreeMap<SoloObjective, Vec<(u32, u32, bool)>>,
    pub(crate) practice_milestones: Vec<(u32, u32, bool)>,
    pub(crate) client_quests: Vec<u32>,
    pub(crate) history_only: BTreeMap<u32, u16>,
    /// 最低等级、名望门槛和主线标记，按等级排序并合并相同条件。
    pub(crate) fame_requirements: BTreeSet<(u8, u32, bool)>,
    pub(crate) collection_kills: BTreeMap<(u32, u32), Vec<u32>>,
    /// 任务道具模板对应唯一发奖任务、携物交付任务和最低保留量。
    pub(crate) story_delivery_materials: BTreeMap<u32, (u16, u16, u32)>,
}

fn battle_enemies(route: &SoloDungeon) -> impl Iterator<Item = &resources::dungeons::Monster> {
    route.rooms.iter().flat_map(|room| {
        room.monsters.iter()
            .chain(room.battle_layers().iter().flat_map(|layer| &layer.monsters))
            .filter(|actor| !actor.nonblocking)
    })
}

pub(super) fn has_kill_target(routes: &[SoloDungeon], monster: u32) -> bool {
    routes.iter().flat_map(battle_enemies).any(|enemy| enemy.template == monster)
}

impl super::Resources {
    pub(crate) fn has_collection_source(&self, route: &SoloDungeon, quest: u32) -> bool {
        let Ok(quest) = u16::try_from(quest) else {
            return false;
        };
        let progress = match self.quests.native_quests.get(quest) {
            Some(entry) if self.quests.story_room(entry).is_none() => entry.progress.id,
            Some(_) => return false,
            None => match self.milestones.quest(quest) {
                Some(entry) => entry.id,
                None => return false,
            },
        };
        // 来源索引按副本和怪物登记，同编号的另一条迷宫未必有这只怪。
        battle_enemies(route).any(|enemy| {
            self.quests
                .collection_kills
                .get(&(route.id, enemy.template))
                .is_some_and(|ids| ids.contains(&progress))
        })
    }
}

fn retain_collection_sources(
    items: &[RewardItem],
    sources: &mut Vec<MonsterReward>,
    dungeons: &BTreeMap<u32, Vec<SoloDungeon>>,
) -> bool {
    sources.retain(|source| {
        source.percent > 0
            && source.max_held != Some(0)
            && dungeons.get(&source.dungeon).is_some_and(|routes| has_kill_target(routes, source.monster))
    });
    // 同一材料共享背包持有量。低上限来源仍可发放，但上限不能相加。
    items.iter().all(|item| {
        sources.iter().any(|source| {
            source.template == item.template
                && source.max_held.is_none_or(|limit| limit >= item.quantity)
        })
    })
}

fn story_dungeon(
    quest: &Quest,
    dungeons: &BTreeMap<u32, Vec<resources::dungeons::SoloDungeon>>,
) -> Option<(u32, u32)> {
    let id = u32::from(quest.progress.client_quest?);
    let finish = match &quest.objective {
        Objective::Battle(SoloObjective::Clear { dungeon }) if quest.epic => Some(*dungeon),
        Objective::Collect { sources, .. } if quest.epic => sources.iter().map(|s| s.dungeon)
            .find(|d| dungeons.get(d).is_some_and(|routes| routes.iter().any(|r| r.story_quest() == Some(id)))),
        _ => quest.delivery_dungeon,
    };
    if let Some(dungeon) = finish {
        let route = dungeons.get(&dungeon)?.iter().find(|route| route.story_quest() == Some(id))?;
        return Some((dungeon, route.rooms.last()?.final_map()));
    }
    if quest.epic
        && let Objective::Battle(SoloObjective::Kill { dungeon, monster }) = quest.objective
    {
        // 目标可能在中间房。击杀进度仍由死亡回执驱动，副本内交付绑定该任务迷宫的终房。
        let route = dungeons.get(&dungeon)?.iter().find(|route| {
            route.story_quest() == Some(id)
                && battle_enemies(route).any(|actor| !actor.ai_character && actor.template == monster)
        })?;
        return Some((dungeon, route.rooms.last()?.final_map()));
    }
    let Objective::Battle(SoloObjective::ClearMap { dungeon, map }) = quest.objective else {
        return None;
    };
    (quest.epic
        && dungeons.get(&dungeon)?.iter().any(|route| {
            route.story_quest() == Some(id)
                && route
                    .rooms
                    .last()
                    .is_some_and(|room| room.can_clear_map(map))
        }))
    .then_some((dungeon, map))
}

impl QuestIndex {
    pub(crate) fn story_room(&self, quest: &Quest) -> Option<(u32, u32)> {
        self.story_rooms.get(&quest.progress.client_quest?).copied()
    }

    pub(super) fn build(
        mut native_quests: resources::quests::Catalog,
        milestones: &MilestoneCatalog,
        solo_dungeons: &BTreeMap<u32, Vec<SoloDungeon>>,
        town_shops: &resources::shops::Catalog,
        wire: &Templates,
    ) -> Result<Self> {
        let practice_milestones = milestones
            .definitions()
            .filter(|entry| entry.track_practice)
            .map(|entry| (entry.id, entry.target, entry.client_quest.is_some()))
            .collect();
        let mut base_completed = std::collections::BTreeSet::new();
        for character in &wire.characters {
            let base = character
                .town
                .iter()
                .find(|p| p.kind == 0 && p.id == 342)
                .context("缺少基础任务完成列表")?;
            base_completed.extend(known_completed(&base.body)?);
        }
        for entry in milestones.definitions() {
            if let Some(id) = entry.client_quest {
                ensure!(
                    !base_completed.contains(&u32::from(id)),
                    "任务 {id} 与已有完成状态冲突"
                );
            }
        }
        let mut native_story_rooms = BTreeMap::new();
        native_quests.retain(|id, quest| {
            if let Objective::Collect { items, sources } = &mut quest.objective
                && !retain_collection_sources(items, sources, solo_dungeons)
            {
                return false;
            }
            if let Some(room) = story_dungeon(quest, solo_dungeons) {
                native_story_rooms.insert(*id, room);
            }
            let range = quest.npc_range.is_some() || matches!(quest.objective, Objective::ReachTown(_));
            // 主线可在任务书接取，接取人可能只在演出中出现。目标及交付人仍按实际场景判定。
            (quest.epic || native_story_rooms.contains_key(id)
                || town_shops.places_npc(quest.accept_npc))
                && match quest.objective {
                    Objective::Meet(target) => quest.meeting_guide.map_or_else(
                        || town_shops.places_npc(target),
                        |(town, area, npc)| town_shops.places_npc_in((town, area), npc)),
                    Objective::Cinematic { town, area, npc, .. } => town_shops.places_npc_in((town, area), npc),
                    Objective::Deliver(_) => quest.complete_npc.is_some()
                        && (quest.delivery_dungeon.is_none() || native_story_rooms.contains_key(id)),
                    Objective::UseItem(_) | Objective::UseStackable(_) | Objective::Collect { .. } => true,
                    resources::quests::Objective::ReachTown(ref range) => {
                        town_shops.has_region((range.town, range.area))
                    }
                    resources::quests::Objective::Battle(objective) => solo_dungeons
                        .get(&objective.dungeon())
                        .is_some_and(|variants| match objective {
                            SoloObjective::ClearMap { map, .. } => variants
                                .iter()
                                .flat_map(|dungeon| &dungeon.rooms)
                                .any(|room| room.can_clear_map(map)),
                            SoloObjective::Clear { .. } => true,
                            SoloObjective::Kill { monster, .. } => has_kill_target(variants, monster),
                        }),
                }
                && (range
                    || quest.meeting_guide.is_some()
                    || native_story_rooms.contains_key(id)
                    || quest
                        .complete_npc
                        .is_none_or(|npc| town_shops.places_npc(npc)))
        });
        let mut story_delivery_materials = native_quests.story_delivery_materials();
        // 本次装配额外指定了掉落或进度奖励时，该模板已有其他来源。
        if !story_delivery_materials.is_empty() {
            for actor in solo_dungeons.values().flatten().flat_map(battle_enemies) {
                for item in &actor.drops {
                    story_delivery_materials.remove(&item.template);
                }
            }
        }
        let mut collection_kills = BTreeMap::<_, Vec<_>>::new();
        let mut register = |id, sources: &[MonsterReward]| {
            for source in sources {
                let quests = collection_kills
                    .entry((source.dungeon, source.monster))
                    .or_default();
                if quests.last() != Some(&id) {
                    quests.push(id);
                }
            }
        };
        for entry in milestones.definitions() {
            for reward in &entry.items {
                story_delivery_materials.remove(&reward.template);
            }
            if let Some(collection) = &entry.collection {
                for source in &collection.sources {
                    story_delivery_materials.remove(&source.template);
                    ensure!(
                        solo_dungeons.get(&source.dungeon).is_some_and(|routes| has_kill_target(routes, source.monster)),
                        "进度 {} 的收集来源不在副本路线内",
                        entry.id
                    );
                }
                register(entry.id, &collection.sources);
            }
        }
        for (_, quest) in native_quests.definitions() {
            if let resources::quests::Objective::Collect { sources, .. } = &quest.objective {
                register(quest.progress.id, sources);
            }
        }
        let mut solo_targets = BTreeMap::<_, Vec<_>>::new();
        for entry in milestones.definitions().chain(
            native_quests
                .definitions()
                .filter(|(_, quest)| quest.dungeon_movie.is_none())
                .map(|(_, quest)| &quest.progress),
        ) {
            if let Some(objective) = entry.solo {
                solo_targets.entry(objective).or_default().push((
                    entry.id,
                    entry.target,
                    entry.client_quest.is_some(),
                ));
            }
        }
        let client_quests: Vec<_> = milestones
            .definitions()
            .filter_map(|entry| entry.client_quest.map(|_| entry.id))
            .chain(
                native_quests
                    .definitions()
                    .map(|(_, quest)| quest.progress.id),
            )
            .collect();
        // 只读取当前任务直接引用的历史。替代 NPC 也可能取决于本次未载入的已交任务。
        let mut history_only = BTreeMap::new();
        for (&id, quest) in native_quests.definitions() {
            let script = &native_quests.scripts()[&id];
            for previous in script
                .prerequisites
                .iter()
                .flatten()
                .chain(&script.collisions)
                .copied()
                .chain(script.required_answers.iter().map(|&(id, _)| i32::from(id)))
                .chain(quest.cascade_ids().map(i32::from))
                .chain(quest.alternative_quest_ids().map(i32::from))
            {
                if let Ok(previous) = u16::try_from(previous)
                    && native_quests.scripts().contains_key(&previous)
                    && native_quests.get(previous).is_none()
                    && !milestones.definitions().any(|m| {
                        m.id == resources::quests::quest_progress_id(previous)
                            || m.client_quest == Some(previous)
                    })
                {
                    history_only.insert(resources::quests::quest_progress_id(previous), previous);
                }
            }
        }
        for (id, _) in wire::equipment::SLOT_UNLOCK_QUESTS {
            let key = resources::quests::quest_progress_id(id);
            if !client_quests.contains(&key) {
                history_only.insert(key, id);
            }
        }
        for id in town_shops.town_history_quests() {
            let key = resources::quests::quest_progress_id(id);
            if native_quests.scripts().contains_key(&id)
                && native_quests.get(id).is_none()
                && !milestones.definitions().any(|m| m.id == key || m.client_quest == Some(id))
            {
                history_only.insert(key, id);
            }
        }
        let fame_requirements = native_quests
            .definitions()
            .filter(|(_, quest)| quest.minimum_fame > 0)
            .map(|(_, quest)| (quest.level.0, quest.minimum_fame, quest.epic))
            .collect();
        Ok(Self {
            native_quests,
            history_only,
            fame_requirements,
            story_rooms: native_story_rooms,
            solo_targets,
            practice_milestones,
            client_quests,
            collection_kills,
            story_delivery_materials,
        })
    }
}

#[cfg(test)]
mod tests;

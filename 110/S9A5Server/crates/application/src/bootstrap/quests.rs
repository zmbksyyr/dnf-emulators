use crate::handlers::quests::story_dungeon;
use anyhow::{Context, Result, ensure};
use resources::{
    dungeons::SoloDungeon,
    quests::milestones::{MilestoneCatalog, SoloObjective},
};
use std::collections::BTreeMap;
use wire::{Templates, quests::known_completed};

pub(crate) struct QuestIndex {
    pub(crate) native_quests: resources::quests::Catalog,
    pub(crate) practice_milestones: Vec<(u32, u32, bool)>,
    pub(crate) client_quests: Vec<u32>,
    pub(crate) collection_kills: BTreeMap<(u32, u32), Vec<u32>>,
}

impl QuestIndex {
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
        let native_story_rooms: BTreeMap<_, _> = native_quests
            .definitions()
            .filter_map(|(&id, quest)| story_dungeon(quest, solo_dungeons).map(|room| (id, room)))
            .collect();
        let battle_speakers: std::collections::BTreeSet<_> = native_story_rooms
            .keys()
            .filter_map(|&id| native_quests.get(id))
            .flat_map(|previous| {
                previous.related.iter().filter_map(|&id| {
                    let next = native_quests.get(id)?;
                    (native_story_rooms.contains_key(&id)
                        && previous.complete_npc == Some(next.accept_npc)
                        && previous
                            .progress
                            .client_quest
                            .is_some_and(|id| next.requires_quest(id)))
                    .then_some(id)
                })
            })
            .collect();
        native_quests.retain(|id, quest| {
            let range = matches!(quest.objective, resources::quests::Objective::ReachTown(_));
            (battle_speakers.contains(id) || town_shops.places_npc(quest.accept_npc))
                && match quest.objective {
                    resources::quests::Objective::Meet(target) => town_shops.places_npc(target),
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
                            _ => false,
                        }),
                    resources::quests::Objective::Collect { ref sources, .. } => {
                        sources.iter().any(|source| {
                            source.percent > 0
                                && solo_dungeons.get(&source.dungeon).is_some_and(|variants| {
                                    variants
                                        .iter()
                                        .flat_map(|dungeon| &dungeon.rooms)
                                        .any(|room| {
                                            room.enemies()
                                                .any(|monster| monster.template == source.monster)
                                        })
                                })
                        })
                    }
                }
                && (range
                    || native_story_rooms.contains_key(id)
                    || quest
                        .complete_npc
                        .is_none_or(|npc| town_shops.places_npc(npc)))
        });
        let mut collection_kills = BTreeMap::<_, Vec<_>>::new();
        let mut register = |id, sources: &[resources::quests::milestones::MonsterReward]| {
            for source in sources.iter().filter(|source| source.percent > 0) {
                let quests = collection_kills
                    .entry((source.dungeon, source.monster))
                    .or_default();
                if quests.last() != Some(&id) {
                    quests.push(id);
                }
            }
        };
        for entry in milestones.definitions() {
            if let Some(collection) = &entry.collection {
                for source in &collection.sources {
                    ensure!(
                        solo_dungeons.get(&source.dungeon).is_some_and(|variants| {
                            variants
                                .iter()
                                .flat_map(|dungeon| &dungeon.rooms)
                                .any(|room| {
                                    room.enemies()
                                        .any(|monster| monster.template == source.monster)
                                })
                        }),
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
        let client_quests: Vec<_> = milestones
            .definitions()
            .filter_map(|entry| entry.client_quest.map(|_| entry.id))
            .chain(
                native_quests
                    .definitions()
                    .map(|(_, quest)| quest.progress.id),
            )
            .collect();
        Ok(Self {
            native_quests,
            practice_milestones,
            client_quests,
            collection_kills,
        })
    }
}

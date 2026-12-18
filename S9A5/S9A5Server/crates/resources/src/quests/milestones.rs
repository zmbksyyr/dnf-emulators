use crate::items::{BagPage, ItemCatalog};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Debug, PartialEq, Deserialize, Serialize)]
pub struct Milestone {
    pub id: u32,
    pub name: String,
    pub target: u32,
    #[serde(default)]
    pub track_practice: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub solo: Option<SoloObjective>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub collection: Option<CollectionObjective>,
    #[serde(default)]
    pub client_quest: Option<u16>,
    #[serde(default)]
    pub requires: Option<u32>,
    #[serde(default)]
    pub gold: i64,
    #[serde(default, skip_serializing_if = "no_experience")]
    pub experience: u32,
    #[serde(default)]
    pub items: Vec<RewardItem>,
}

fn no_experience(value: &u32) -> bool {
    *value == 0
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Deserialize, Serialize)]
#[serde(tag = "kind", rename_all = "snake_case", deny_unknown_fields)]
pub enum SoloObjective {
    Clear { dungeon: u32 },
    ClearMap { dungeon: u32, map: u32 },
    Kill { dungeon: u32, monster: u32 },
}

impl SoloObjective {
    pub fn dungeon(self) -> u32 {
        match self {
            Self::Clear { dungeon } | Self::ClearMap { dungeon, .. } | Self::Kill { dungeon, .. } => dungeon,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Hash, Deserialize, Serialize)]
pub struct RewardItem {
    pub template: u32,
    pub quantity: u32,
}

#[derive(Debug, PartialEq, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct CollectionObjective {
    pub required: Vec<RewardItem>,
    pub sources: Vec<MonsterReward>,
}

#[derive(Debug, PartialEq, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct MonsterReward {
    pub dungeon: u32,
    pub monster: u32,
    pub template: u32,
    pub quantity: u32,
    pub percent: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub max_held: Option<u32>,
}

impl CollectionObjective {
    fn validate(&self, items: &ItemCatalog) -> Result<()> {
        ensure!((1..=32).contains(&self.required.len()), "收集任务目标数量超出范围");
        let mut targets = BTreeSet::new();
        for item in &self.required {
            let definition = items.get(item.template)?;
            ensure!(
                matches!(definition.bag_page, Some(BagPage::Quest))
                    && definition.client_material.is_some()
                    && item.quantity > 0
                    && targets.insert(item.template),
                "收集任务道具定义无效"
            );
        }
        let mut seen = BTreeSet::new();
        for source in &self.sources {
            ensure!(
                source.dungeon > 0
                    && source.monster > 0
                    && targets.contains(&source.template)
                    && source.quantity > 0
                    && (1..=100).contains(&source.percent)
                    && source.max_held != Some(0)
                    && seen.insert((source.dungeon, source.monster, source.template)),
                "收集任务发放来源无效"
            );
        }
        ensure!(
            self.required.iter().all(|target| self.sources.iter().any(|source| {
                source.template == target.template
                    && source.max_held.is_none_or(|limit| limit >= target.quantity)
            })),
            "收集任务目标缺少足量来源"
        );
        Ok(())
    }
}

#[derive(Default)]
pub struct MilestoneCatalog(BTreeMap<u32, Milestone>);

impl MilestoneCatalog {
    pub fn parse(bytes: &[u8], items: &ItemCatalog) -> Result<Self> {
        let mut milestones = BTreeMap::new();
        let mut client_quests = BTreeSet::new();
        for milestone in serde_json::from_slice::<Vec<Milestone>>(bytes)? {
            let id = milestone.id;
            ensure!(
                id > 0
                    && !milestone.name.trim().is_empty()
                    && milestone.target > 0
                    && milestone.gold >= 0
                    && (milestone.gold > 0 || milestone.experience > 0 || !milestone.items.is_empty()),
                "进度定义无效，编号 {id}"
            );
            if let Some(solo) = milestone.solo {
                ensure!(
                    !milestone.track_practice
                        && solo.dungeon() > 0
                        && !matches!(solo, SoloObjective::Kill { monster: 0, .. } | SoloObjective::ClearMap { map: 0, .. }),
                    "单人副本目标无效，进度 {id}"
                );
            }
            if let Some(collection) = &milestone.collection {
                ensure!(
                    milestone.client_quest.is_some()
                        && !milestone.track_practice
                        && milestone.solo.is_none(),
                    "收集任务须绑定客户端任务编号，进度 {id}"
                );
                collection.validate(items)
                    .with_context(|| format!("进度 {id} 的收集任务"))?;
            }
            if let Some(quest) = milestone.client_quest {
                ensure!(
                    (1..40000).contains(&quest)
                        && (milestone.track_practice
                            || milestone.solo.is_some()
                            || milestone.collection.is_some())
                        && client_quests.insert(quest),
                    "客户端任务编号无效或重复，进度 {id}"
                );
            }
            for reward in &milestone.items {
                let template = items
                    .get(reward.template)
                    .with_context(|| format!("进度 {id} 的奖励"))?;
                ensure!(reward.quantity > 0, "进度 {id} 的奖励数量无效");
                ensure!(
                    milestone.client_quest.is_none() || template.client_material.is_some(),
                    "客户端任务 {id} 的奖励缺少材料映射"
                );
            }
            ensure!(
                milestones.insert(id, milestone).is_none(),
                "进度定义重复，编号 {id}"
            );
        }
        for entry in milestones.values() {
            let mut seen = BTreeSet::from([entry.id]);
            let mut next = entry.requires;
            while let Some(id) = next {
                ensure!(seen.insert(id), "进度 {} 的前置存在循环", entry.id);
                let prerequisite = milestones.get(&id).context("前置进度不存在")?;
                ensure!(
                    entry.client_quest.is_none() || prerequisite.client_quest.is_some(),
                    "客户端任务的前置缺少客户端映射"
                );
                next = prerequisite.requires;
            }
        }
        Ok(Self(milestones))
    }

    pub fn get(&self, id: u32) -> Result<&Milestone> {
        self.0.get(&id).with_context(|| format!("未知进度 {id}"))
    }

    pub fn definitions(&self) -> impl ExactSizeIterator<Item = &Milestone> {
        self.0.values()
    }

    pub fn quest(&self, quest: u16) -> Option<&Milestone> {
        self.0
            .values()
            .find(|entry| entry.client_quest == Some(quest))
    }
}

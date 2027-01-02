use super::*;

impl App {
    pub(super) fn collection_sources(&self, id: u32) -> Option<(&[RewardItem], &[MonsterReward])> {
        if let Some(quest) = self.resources.quests.native_quests.by_progress_id(id) {
            return match &quest.objective {
                Objective::Collect { items, sources } => Some((items, sources)),
                Objective::Deliver(items) => Some((items, &[])),
                Objective::Meet(_) | Objective::Cinematic { .. } | Objective::ReachTown(_) | Objective::Battle(_) | Objective::UseItem(_) | Objective::UseStackable(_) => None,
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

    /// 只有 Q3292 本图奖励联动的三个来源可以复用原生固定收集奖励。
    pub(crate) fn linked_collection_quest(&self, run: &Run, monster: u32) -> Option<u32> {
        if run.dungeon_id() != 46 || run.current_map() != 92046
            || self.frozen_solo_route(run)?.story_quest() != Some(3292)
        {
            return None;
        }
        let expected: &[u32] = match monster {
            109015047 => &[10165048],
            109015211 => &[10165049],
            109015048 => &[10165048, 10165049],
            _ => return None,
        };
        let quest = self.resources.quests.native_quests.get(3292)?;
        let Objective::Collect { items, sources } = &quest.objective else { return None };
        let related: Vec<_> = sources.iter()
            .filter(|source| source.dungeon == 46 && source.monster == monster && source.percent > 0)
            .collect();
        if related.len() != expected.len() || !expected.iter().all(|&template| {
            items.iter().any(|item| item.template == template && item.quantity == 1)
                && related.iter().any(|source| source.template == template
                    && source.quantity == 1 && source.percent == 100 && source.max_held == Some(1))
        }) {
            return None;
        }
        self.resources.quests.collection_kills.get(&(46, monster))?
            .contains(&quest.progress.id).then_some(quest.progress.id)
    }

    pub(crate) fn check_story_material_discard(
        &self,
        role: &game::Role,
        states: &BTreeMap<u32, Progress>,
        assets: &Assets,
        discard: &wire::discard::DiscardRequest,
    ) -> Result<()> {
        let quests = &self.resources.quests;
        let mut checked = std::collections::BTreeSet::new();
        let mut history = None;
        for row in discard.rows() {
            if !game::inventory::BAG_QUEST_SLOTS.contains(&row.slot.saturating_sub(1)) {
                continue;
            }
            let Some(&(source, target, required)) =
                quests.story_delivery_materials.get(&row.template)
            else {
                continue;
            };
            // 整批扣减后按模板核一次余量。后续任务尚未可接或已放弃时仍需保留材料。
            if !checked.insert(row.template)
                || !quests.native_quests.get(target).is_some_and(|quest| {
                    u32::from(role.level) <= quest.level.1
                        && quest.matches_character(role.job, role.grow, role.stage)
                })
                || game::quests::collection_available(assets, self.resources.items.get(row.template)?)
                    >= required
            {
                continue;
            }
            let completed = match &history {
                Some(ids) => ids,
                None => history.insert(self.quest_lists(role, states)?.0),
            };
            ensure!(
                !completed.contains(&u32::from(source)) || completed.contains(&u32::from(target)),
                "剧情交付所需道具不能丢弃"
            );
        }
        Ok(())
    }

    pub(super) fn item_quest_remaining(
        &self,
        id: u32,
        progress: &Progress,
        assets: &Assets,
        required: &[RewardItem],
    ) -> Result<u32> {
        if self
            .resources
            .quests
            .native_quests
            .by_progress_id(id)
            .is_some_and(|q| matches!(q.objective, Objective::Deliver(_)))
        {
            let mut missing = 0u32;
            for item in required {
                let definition = self.resources.items.get(item.template)?;
                let held = game::quests::collection_available(assets, definition);
                missing = missing.saturating_add(item.quantity.saturating_sub(held));
            }
            return Ok(quests::delivery_remaining(missing, progress.completed != 0));
        }
        game::quests::collection_remaining(assets, &self.resources.items, required)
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

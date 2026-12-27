use super::*;

impl App {
    pub(super) fn collection_sources(&self, id: u32) -> Option<(&[RewardItem], &[MonsterReward])> {
        if let Some(quest) = self.resources.quests.native_quests.by_progress_id(id) {
            return match &quest.objective {
                Objective::Collect { items, sources } => Some((items, sources)),
                Objective::Deliver(items) => Some((items, &[])),
                Objective::Meet(_) | Objective::Cinematic { .. } | Objective::ReachTown(_) | Objective::Battle(_) | Objective::UseItem(_) => None,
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
                let held = game::quests::collection_held(assets, definition);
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

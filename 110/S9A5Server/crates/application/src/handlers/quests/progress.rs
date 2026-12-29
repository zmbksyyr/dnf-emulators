use super::*;

// 问答沿用进度事务，0 为未作答，正值为选项索引加一。交付后仍保留原选择。
pub(super) fn question_answer(
    states: &BTreeMap<u32, Progress>,
    id: u16,
    claiming: Option<u16>,
) -> Option<u8> {
    let progress = states.get(&resources::quests::quest_progress_id(id))?;
    // 只有本次交付预计算后继等级时，当前问题的答案还没有写入已交状态。
    if !progress.claimed && !(progress.accepted && claiming == Some(id)) {
        return None;
    }
    u8::try_from(progress.completed.checked_sub(1)?).ok()
}

pub(crate) struct QuestState {
    pub(crate) completed: Vec<u32>,
    pub(crate) active: Vec<u32>,
    pub(super) states: BTreeMap<u32, Progress>,
}

impl App {
    pub(crate) fn quest_progress_ids(&self) -> impl Iterator<Item = u32> + '_ {
        self.resources
            .quests
            .client_quests
            .iter()
            .copied()
            .chain(self.resources.quests.history_only.keys().copied())
    }

    pub(crate) fn character_quests(&self, role: &game::Role) -> Result<QuestState> {
        let states = self.db.quest_progress(role.id, self.quest_progress_ids())?;
        self.quest_state(role, states)
    }

    pub(crate) fn quest_fame_needed(&self, role: &game::Role) -> bool {
        self.resources
            .quests
            .fame_requirements
            .first()
            .is_some_and(|&(level, _, _)| role.level >= level)
    }

    pub(crate) fn quest_assets_needed(
        &self,
        role: &game::Role,
        states: &BTreeMap<u32, Progress>,
    ) -> bool {
        self.quest_fame_needed(role)
            || states.iter().any(|(&id, progress)| {
                progress.accepted && !progress.claimed && self.is_collection_quest(id)
            })
    }

    pub(crate) fn quest_snapshots(&self, character: u16) -> Result<[Packet; 3]> {
        let role = self.db.get(character)?;
        let quests = self.character_quests(&role)?;
        let assets = self
            .quest_assets_needed(&role, &quests.states)
            .then(|| self.db.assets(character))
            .transpose()?;
        self.project_quest_snapshots(&role, &quests, assets.as_ref())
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
            self.resources.quests.history_only.keys().copied(),
            |role, states| self.quest_assets_needed(role, states),
            |role, states, assets| {
                let quests = self.quest_state(role, states)?;
                self.project_quest_snapshots(role, &quests, assets)
            },
        )
    }

    pub(crate) fn project_quest_snapshots(
        &self,
        role: &game::Role,
        quests: &QuestState,
        assets: Option<&Assets>,
    ) -> Result<[Packet; 3]> {
        let active = self.active_quest_rows(&quests.states, assets)?;
        let available = self.available_quests(role, quests, assets)?;
        crate::projection::quests::snapshots(role.level, &quests.completed, &active, &available)
    }

    pub(crate) fn available_quests(
        &self,
        role: &game::Role,
        quests: &QuestState,
        assets: Option<&Assets>,
    ) -> Result<Vec<u16>> {
        let fame = if self.quest_fame_needed(role) {
            self.quest_fame(role, assets.context("缺少任务名望所需的装备快照")?)
        } else {
            0
        };
        self.available_at_fame(role, quests, fame)
    }

    pub(crate) fn equipment_quest_update(
        &self,
        role: &game::Role,
        before: u32,
        after: u32,
        read: impl FnOnce() -> Result<BTreeMap<u32, Progress>>,
    ) -> Result<Option<Packet>> {
        let (low, high) = (before.min(after), before.max(after));
        let thresholds = &self.resources.quests.fame_requirements;
        if before == after
            || !thresholds.iter().any(|&(level, required, epic)| {
                role.level >= level
                    && low < required
                    && required <= high
                    && !(epic && self.debug_epic_fame_top_up)
            })
        {
            return Ok(None);
        }
        let state = self.quest_state(role, read()?)?;
        // 可接集合随名望单调增加。只算一次较高名望的列表，降档时剔除刚失去资格的任务。
        let mut offers = self.available_at_fame(role, &state, high)?;
        let mut changed = false;
        offers.retain(|&id| {
            let crossed = self
                .resources
                .quests
                .native_quests
                .get(id)
                .is_some_and(|quest| {
                    low.max(self.epic_fame_requirement(quest)) < quest.minimum_fame
                });
            changed |= crossed;
            !crossed || after > before
        });
        changed
            .then(|| quests::available(role.level, &offers))
            .transpose()
    }

    fn available_at_fame(
        &self,
        role: &game::Role,
        quests: &QuestState,
        fame: u32,
    ) -> Result<Vec<u16>> {
        let QuestState {
            states,
            completed,
            active,
        } = quests;
        let mut available = Vec::new();
        for (&id, progress) in states {
            if progress.claimed || progress.accepted {
                continue;
            }
            let entry = self.client_quest_entry(id)?;
            let Some(quest) = entry.client_quest else {
                continue;
            };
            let eligible = match self.resources.quests.native_quests.get(quest) {
                Some(quest) => {
                    fame.max(self.epic_fame_requirement(quest)) >= quest.minimum_fame
                        && self.native_quest_available(quest, role, completed, states)
                        && !quest.conflicts_with_active(active)
                }
                None => entry
                    .requires
                    .is_none_or(|previous| states.get(&previous).is_some_and(|p| p.claimed)),
            };
            if eligible {
                available.push(quest);
            }
        }
        Ok(available)
    }

    fn client_quest_entry(&self, id: u32) -> Result<&Milestone> {
        if let Some(dialogue) = self.resources.quests.native_quests.by_progress_id(id) {
            return Ok(&dialogue.progress);
        }
        self.resources.milestones.get(id)
    }

    #[cfg(test)]
    pub(crate) fn completed_quests(&self, character: u16) -> Result<Vec<u32>> {
        Ok(self.character_quests(&self.db.get(character)?)?.completed)
    }

    pub(crate) fn entry_quest_states(&self, character: u16) -> Result<(Vec<u32>, Vec<u32>)> {
        let quests = self.character_quests(&self.db.get(character)?)?;
        Ok((quests.completed, quests.active))
    }

    pub(crate) fn quest_state(
        &self,
        role: &game::Role,
        mut states: BTreeMap<u32, Progress>,
    ) -> Result<QuestState> {
        let mut completed = self.base_quest_history(role)?;
        // 旧角色的基础历史优先于遗留的进行中记录。只调整本次任务书，不改写存档。
        for quest in completed.iter().filter_map(|&id| u16::try_from(id).ok()) {
            let key = resources::quests::quest_progress_id(quest);
            if states.get(&key).is_some_and(|p| p.accepted && !p.claimed) {
                states.remove(&key);
            }
        }
        let active = self.append_quest_progress(&mut completed, &states)?;
        for id in self.resources.quests.history_only.keys() {
            // 已交付问题的选项仍是后继凭据，历史行本身不进入可接和进行中列表。
            if !states.get(id).is_some_and(|p| p.claimed) {
                states.remove(id);
            }
        }
        Ok(QuestState {
            completed,
            active,
            states,
        })
    }

    fn base_quest_history(&self, role: &game::Role) -> Result<Vec<u32>> {
        if role.created {
            return Ok(Vec::new());
        }
        let base = self
            .wire
            .role_template(role)?
            .town
            .iter()
            .find(|p| p.kind == 0 && p.id == 342)
            .context("缺少基础任务完成列表")?;
        quests::known_completed(&base.body)
    }

    pub(super) fn quest_lists(
        &self,
        role: &game::Role,
        states: &BTreeMap<u32, Progress>,
    ) -> Result<(Vec<u32>, Vec<u32>)> {
        let mut completed = self.base_quest_history(role)?;
        let active = self.append_quest_progress(&mut completed, states)?;
        Ok((completed, active))
    }

    fn append_quest_progress(
        &self,
        completed: &mut Vec<u32>,
        states: &BTreeMap<u32, Progress>,
    ) -> Result<Vec<u32>> {
        let base_len = completed.len();
        let mut active = Vec::new();
        for (&id, progress) in states {
            if !progress.claimed && !progress.accepted {
                continue;
            }
            if let Some(&quest) = self.resources.quests.history_only.get(&id) {
                if progress.claimed && !completed.contains(&u32::from(quest)) {
                    completed.push(quest.into());
                }
                continue;
            }
            if let Some(quest) = self.client_quest_entry(id)?.client_quest
                && !completed[..base_len].contains(&u32::from(quest))
            {
                if progress.claimed {
                    completed.push(quest.into());
                } else {
                    active.push(quest.into());
                }
            }
        }
        active.retain(|quest| !completed.contains(quest));
        Ok(active)
    }

    pub(crate) fn active_quest_rows(
        &self,
        states: &BTreeMap<u32, Progress>,
        assets: Option<&Assets>,
    ) -> Result<Vec<(u16, u32)>> {
        let mut active = Vec::new();
        for (&id, progress) in states {
            if progress.accepted
                && !progress.claimed
                && !self.resources.quests.history_only.contains_key(&id)
            {
                let entry = self.client_quest_entry(id)?;
                if let Some(quest) = entry.client_quest {
                    let remaining = if let Some((required, _)) = self.collection_sources(id) {
                        self.item_quest_remaining(
                            id,
                            progress,
                            assets.context("缺少任务道具背包快照")?,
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
}

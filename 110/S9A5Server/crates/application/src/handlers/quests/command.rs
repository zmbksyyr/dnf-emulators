use super::*;

impl App {
    pub(super) fn quest_request(
        &self,
        session: &mut Session,
        character: u16,
        op: u16,
        body: &[u8],
        entry: &Milestone,
        native: Option<&Quest>,
    ) -> Result<Vec<Packet>> {
        let quest = crate::diagnostics::parsed(quests::request_id(op, body))?;
        crate::diagnostics::record(|f| f.quest = Some(quest));
        let revision = (op == 34)
            .then(|| self.db.asset_revision(character))
            .transpose()?;
        let mut next = session.clone();
        let packets = self.db.with_quest(character, |tx| {
            let mut role = tx.role()?;
            let mut states = tx.quest_progress(self.quest_progress_ids())?;
            let mut gold = entry.gold;
            let mut experience = entry.experience;
            let awakening = native.and_then(|quest| quest.awakening);
            let mut awakened_reply = None;
            let mut character_rewards = Vec::new();
            if let Some(definition) = native.filter(|_| op != 32) {
                if self
                    .validate_quest_request(session, &role, op, body, quest, definition, &states)?
                {
                    awakened_reply = Some(quests::awakened(quest, &role, 0)?);
                }
                let level = role.level;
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
            let mut inventory_state = None;
            let mut reward = None;
            let mut growth = Vec::new();
            let mut collection_reply = collection
                .filter(|_| op == 34)
                .map(|_| quests::collection_claim(quest, &[]))
                .transpose()?;
            let saved = match op {
                31 => tx.accept_quest(entry.id, entry.requires)?,
                32 => tx.record_progress(entry.id, Progress::abandon)?,
                33 => {
                    if native.is_some_and(|quest| {
                        matches!(
                            quest.objective,
                            Objective::Meet(_) | Objective::ReachTown(_)
                        )
                    }) {
                        tx.record_progress(entry.id, |progress| {
                            ensure!(progress.accepted && !progress.claimed, "任务未进行");
                            progress.advance(entry.target);
                            Ok(())
                        })?
                    } else {
                        let saved = *states.get(&entry.id).context("任务进度缺失")?;
                        ensure!(saved.accepted && !saved.claimed, "任务未进行");
                        saved
                    }
                }
                34 => {
                    let base = self.main_bag_template_for(&role)?;
                    let (saved, assets, updated) = tx.claim_progress(
                        entry.id,
                        revision.context("缺少任务资产版本")?,
                        |progress, assets| {
                            ensure!(progress.accepted, "任务尚未接取");
                            if let Some(required) = collection {
                                let consumed = game::quests::consume_collection(
                                    assets,
                                    &self.resources.items,
                                    required,
                                )?;
                                collection_reply =
                                    Some(quests::collection_claim(quest, &consumed)?);
                                progress.completed = entry.target;
                            }
                            self.grant_quest_reward(
                                entry,
                                progress,
                                assets,
                                gold,
                                &character_rewards,
                            )
                        },
                        (experience != 0 || awakening.is_some()).then_some(
                            |role: &mut game::Role, assets: &Assets| {
                                self.grant_quest_growth(
                                    session, role, assets, experience, native, quest,
                                )
                            },
                        ),
                    )?;
                    if let Some((updated_role, (updates, awakened))) = updated {
                        role = updated_role;
                        next.refresh_role(role.clone());
                        growth = updates;
                        awakened_reply = awakened;
                    }
                    reward = Some(inventory::main_inventory(
                        base,
                        &assets,
                        &self.resources.items,
                    )?);
                    inventory_state = Some(assets);
                    saved
                }
                _ => anyhow::bail!("无效任务命令"),
            };
            states.insert(entry.id, saved);
            if inventory_state.is_none() && self.quest_assets_needed(&states) {
                inventory_state = Some(tx.assets()?);
            }
            let assets = inventory_state.as_ref();
            let remaining = if let Some(required) = collection {
                if saved.claimed || !saved.accepted {
                    0
                } else {
                    game::quests::collection_remaining(
                        assets.context("缺少任务道具背包快照")?,
                        &self.resources.items,
                        required,
                    )?
                }
            } else {
                entry.target.saturating_sub(saved.completed)
            };
            let response = awakened_reply.or(collection_reply).unwrap_or_else(|| {
                if op == 34
                    && native
                        .is_some_and(|quest| matches!(quest.objective, Objective::ReachTown(_)))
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
            if op == 33 && (native.is_none() || collection.is_some()) {
                return Ok(packets);
            }
            let quests = self.quest_state(&role, states)?;
            packets.extend(self.project_quest_snapshots(&role, &quests, assets)?);
            if op == 34
                && equipment::SLOT_UNLOCK_QUESTS
                    .iter()
                    .any(|&(id, _)| id == quest)
            {
                let flags = equipment::slot_unlocks(&quests.completed);
                if flags != next.equipment_slot_unlocks {
                    let assets = assets.context("缺少解锁任务背包快照")?;
                    let fame = role.fame(
                        &self.resources.catalog,
                        &self.resources.items,
                        assets.fame_equipment(),
                    );
                    next.equipment_slot_unlocks = flags;
                    packets.extend(self.equipment_actors(&next, assets, fame)?);
                }
            }
            if matches!(op, 31 | 32 | 34)
                && session.scene == Scene::Town
                && session.channel == 11
                && !self.resources.solo_dungeons.is_empty()
            {
                packets.push(self.solo_permissions_with_quests(
                    &next,
                    &quests.completed,
                    &quests.active,
                )?);
            }
            Ok(packets)
        })?;
        *session = next;
        Ok(packets)
    }
}

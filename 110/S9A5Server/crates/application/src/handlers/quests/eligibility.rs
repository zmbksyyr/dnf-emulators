use super::*;

impl App {
    pub(super) fn quest_fame(&self, role: &game::Role, assets: &Assets) -> u32 {
        role.fame(
            &self.resources.catalog,
            &self.resources.items,
            assets.fame_equipment(),
        )
    }

    pub(super) fn native_quest_available(
        &self,
        quest: &Quest,
        role: &game::Role,
        completed: &[u32],
    ) -> bool {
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

    pub(super) fn validate_quest_request(
        &self,
        session: &Session,
        role: &game::Role,
        op: u16,
        body: &[u8],
        quest: u16,
        definition: &Quest,
        states: &BTreeMap<u32, Progress>,
    ) -> Result<bool> {
        let entry = &definition.progress;
        let progress = states.get(&entry.id).context("任务进度缺失")?;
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
                    previous.complete_npc == Some(definition.accept_npc)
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
                    && states.get(&previous.progress.id).is_some_and(|p| p.claimed),
                "先结算并领取当前剧情任务"
            );
        }
        if dungeon_claim {
            let run = session.solo.as_ref().context("缺少剧情领奖战局")?;
            ensure!(
                self.cleared_story_room(run, definition),
                "当前战局不满足剧情领奖条件"
            );
            ensure!(
                progress.accepted && progress.completed >= entry.target,
                "清图任务目标尚未完成"
            );
        }
        let level = role.level;
        let (completed, active) = self.quest_lists(role, states)?;
        let npc = match op {
            // The native quest book can submit C31 from any town area.
            31 => None,
            33 => match definition.objective {
                Objective::Meet(target) => Some(target),
                Objective::Cinematic {
                    town, area, npc, ..
                } => {
                    ensure!(
                        quests::is_range_confirmation(body)
                            && session.town_region() == Some((town, area)),
                        "城镇过场确认不在指定区域或格式错误"
                    );
                    Some(npc)
                }
                Objective::Deliver(_) => (quests::delivery_trigger(body)?
                    == quests::DeliveryTrigger::Meet)
                    .then_some(definition.complete_npc)
                    .flatten(),
                Objective::Battle(_) | Objective::Collect { .. } => definition.complete_npc,
                Objective::ReachTown(ref range) => {
                    ensure!(
                        quests::is_range_confirmation(body)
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
        let claimed = op == 34 && progress.claimed;
        if !claimed {
            ensure!(
                self.native_quest_available(definition, role, &completed),
                "角色当前不满足任务条件"
            );
        }
        if op == 31 {
            ensure!(
                !definition.conflicts_with_active(&active),
                "互斥任务正在进行"
            );
        }
        let awakened = claimed && definition.awakening == Some(role.stage);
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
                here(original) || phase_completion || (definition.episode_town && awakened),
                "当前区域没有任务指定的 NPC"
            );
        }
        Ok(awakened)
    }
}

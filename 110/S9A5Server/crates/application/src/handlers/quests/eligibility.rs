use super::*;

impl App {
    pub(crate) fn quest_fame(&self, role: &game::Role, assets: &Assets) -> u32 {
        role.fame(
            &self.resources.catalog,
            &self.resources.items,
            assets.fame_equipment(),
        )
    }

    pub(super) fn epic_fame_requirement(&self, quest: &Quest) -> u32 {
        if self.debug_epic_fame_top_up && quest.epic {
            quest.minimum_fame
        } else {
            0
        }
    }

    // 只计进行中的主线和当前可以接取的主线，不把未来章节的要求提前发给玩家。
    pub(crate) fn epic_fame_floor(&self, role: &game::Role, quests: &QuestState) -> u32 {
        if !self.debug_epic_fame_top_up || !self.quest_fame_needed(role) {
            return 0;
        }
        self.resources.quests.native_quests.definitions().filter_map(|(_, quest)| {
            let required = self.epic_fame_requirement(quest);
            if required == 0 {
                return None;
            }
            let state = quests.states.get(&quest.progress.id)?;
            if state.claimed {
                return None;
            }
            (state.accepted || (!quest.conflicts_with_active(&quests.active)
                && self.native_quest_available(quest, role, &quests.completed, &quests.states)))
                .then_some(required)
        }).max().unwrap_or_default()
    }

    pub(crate) fn refresh_epic_fame(
        &self,
        floor: &mut u32,
        role: &game::Role,
        quests: &QuestState,
        assets: Option<&Assets>,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let required = self.epic_fame_floor(role, quests);
        if required != *floor {
            let real = self.quest_fame(role, assets.context("缺少主线名望装备快照")?);
            if real.max(*floor) != real.max(required) {
                packets.push(wire::character::fame(role.id, real.max(required)));
            }
            *floor = required;
        }
        Ok(())
    }

    pub(super) fn native_quest_available(
        &self,
        quest: &Quest,
        role: &game::Role,
        completed: &[u32],
        states: &BTreeMap<u32, Progress>,
    ) -> bool {
        let (min, max) = quest.level;
        let level = role.level;
        level >= min
            && u32::from(level) <= max
            && quest.matches_character(role.job, role.grow, role.stage)
            && quest.prerequisites_with_answers(completed, |id| progress::question_answer(states, id, None))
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
        let dungeon_delivery = matches!(op, 33 | 34) && definition.delivery_dungeon.is_some();
        if dungeon_delivery {
            let trigger = (op == 33).then(|| quests::delivery_trigger(body)).transpose()?;
            if !matches!(trigger, Some(quests::DeliveryTrigger::Inventory | quests::DeliveryTrigger::Reset)) {
                let run = session.solo.as_ref().context("任务需在副本内交付")?;
                ensure!(
                    session.scene == Scene::Solo && run.loaded && !run.dead
                        && Some(run.dungeon_id()) == definition.delivery_dungeon
                        && definition.delivery_maps.contains(&run.current_map())
                        && self.frozen_solo_route(run).is_some_and(|route| route.story_quest() == Some(quest.into())),
                    "不在任务绑定的迷宫或交付 NPC 房间"
                );
            }
        } else if session.scene == Scene::Solo && !dungeon_claim && !delivery_inventory_request(definition, op, body) {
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
                    previous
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
            // 同版确认的两条觉醒授予接续须返回城镇后接取。
            ensure!(
                !matches!(
                    (previous.progress.client_quest, quest, definition.awakening),
                    (Some(3355), 21096, Some(1)) | (Some(22467), 22468, Some(3))
                ),
                "该觉醒任务须返回城镇后接取"
            );
        }
        if dungeon_claim && !dungeon_delivery {
            let run = session.solo.as_ref().context("缺少剧情领奖战局")?;
            ensure!(
                self.cleared_story_room(run, definition),
                "当前战局不满足剧情领奖条件"
            );
            ensure!(
                // 收集任务的数量来自背包，交付事务内核验并扣除。
                progress.accepted && (matches!(definition.objective, Objective::Collect { .. })
                    || progress.completed >= entry.target),
                "清图任务目标尚未完成"
            );
        }
        let level = role.level;
        let (completed, active) = self.quest_lists(role, states)?;
        let npc = match op {
            // The native quest book can submit C31 from any town area.
            31 => None,
            33 | 34 if dungeon_delivery => None,
            33 | 34 if definition.meeting_guide.is_some() => {
                let (town, area, guide) = definition.meeting_guide.context("缺少通讯引导")?;
                ensure!(session.town_region() == Some((town, area)), "不在任务通讯区域");
                Some(guide)
            }
            33 => match definition.objective {
                Objective::Meet(target) => {
                    if let Some([width, height]) = definition.npc_range {
                        let point = session.town_position().context("缺少任务位置")?;
                        let mut positions = self.resources.town_shops.quest_npc_positions(
                            (point.town, point.area),
                            definition.npc(target, &completed),
                            level,
                            &completed,
                            &active,
                        );
                        ensure!(
                            quests::is_range_confirmation(body) && positions.any(|[x, y]| {
                                i32::from(point.x).abs_diff(x) <= width && i32::from(point.y).abs_diff(y) <= height
                            }),
                            "尚未进入任务 NPC 的指定范围"
                        );
                    }
                    Some(target)
                }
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
                Objective::UseItem(template) => {
                    // 只核对首次确认。已登船的角色可能重登或在船内移动，冷却和精确坐标都不是进度凭据。
                    let towns = &self.resources.town_shops;
                    if progress.completed < entry.target
                        && let Some(item) = towns.airship_items.get(&template)
                    {
                        ensure!(
                            session.channel == 11 && level >= item.minimum_level
                                && towns.airship_arrival(level, &completed, &active)
                                    .is_some_and(|place| session.in_town_region(place.town, place.area)),
                            "尚未到达任务飞船区域"
                        );
                    }
                    None
                }
                Objective::UseStackable(_) => None,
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
                if let Objective::Meet(target) = definition.objective && definition.npc_range.is_some() {
                    Some(target)
                } else if let Objective::ReachTown(ref range) = definition.objective {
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
                self.native_quest_available(definition, role, &completed, states),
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
            // 普通主线清图后，任务书也能在对应的剧情入口交付。同城其他区域仍需交付人。
            let at_story_gate = || {
                let Objective::Battle(SoloObjective::ClearMap { dungeon, map }) = definition.objective
                else {
                    return false;
                };
                let towns = &self.resources.town_shops;
                op == 34
                    && definition.epic
                    && !definition.episode_town
                    && definition.dungeon_movie.is_none()
                    && definition.awakening.is_none()
                    && definition.npc_range.is_none()
                    && definition.question_choices == 0
                    && progress.accepted
                    && progress.completed >= entry.target
                    && self.solo_routes_here(session, None).iter().any(|route| {
                        route.id == dungeon
                            && route.story_quest() == Some(quest.into())
                            && route.rooms.last().is_some_and(|room| room.can_clear_map(map))
                    })
                    && towns.allows_region(location, level, &completed, &active)
                    && towns
                        .quest_npc_regions(definition.npc(original, &completed), level, &completed, &active)
                        .any(|(town, _)| town == location.0)
            };
            ensure!(
                here(original)
                    || phase_completion
                    || (definition.episode_town && awakened)
                    || at_story_gate()
                    || (op == 34 && session.channel == 11 && session.solo.is_none()
                        && location == resources::shops::STARTING_ROOM
                        && progress.accepted && progress.completed >= entry.target
                        && definition.fixed_story_accessories && self.resources.quests.story_room(definition).is_some()
                        && self.resources.town_shops.allows_region(location, level, &completed, &active)),
                "当前区域没有任务指定的 NPC"
            );
        }
        Ok(awakened)
    }
}

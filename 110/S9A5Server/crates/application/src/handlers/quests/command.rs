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
            let mut experience = u64::from(entry.experience);
            let awakening = native.and_then(|quest| quest.awakening);
            let mut awakened_reply = None;
            let mut character_rewards = Vec::new();
            let mut inventory_state = None;
            if let Some(definition) = native.filter(|_| op != 32) {
                if self
                    .validate_quest_request(session, &role, op, body, quest, definition, &states)?
                {
                    awakened_reply = Some(quests::awakened(quest, &role, 0)?);
                }
                let level = role.level;
                if op == 31 && definition.minimum_fame > 0 {
                    let assets = tx.assets()?;
                    ensure!(
                        self.quest_fame(&role, &assets).max(self.epic_fame_requirement(definition))
                            >= definition.minimum_fame,
                        "角色名望未达到任务要求"
                    );
                    inventory_state = Some(assets);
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
                            .map(u64::from)
                            .unwrap_or(0);
                        if self.debug_epic_level_top_up && definition.epic {
                            let stage = awakening.unwrap_or(role.stage);
                            let gap = self.epic_level_gap(&role, quest, stage, &states)?;
                            experience = experience.max(gap);
                        }
                    }
                }
            }
            let collection = self
                .collection_sources(entry.id)
                .map(|(required, _)| required);
            let delivery = native.is_some_and(|q| matches!(q.objective, Objective::Deliver(_)));
            let choices = native.map_or(0, |q| q.question_choices);
            let used_item = native.and_then(|q| match q.objective {
                Objective::UseItem(template) => Some(template),
                _ => None,
            });
            let town_delivery = delivery && session.scene == Scene::Town && native.is_some_and(|q| q.epic);
            let mut reward = Vec::new();
            let mut growth = Vec::new();
            let mut gold_update = None;
            let settled = session.at_solo_result();
            let ordinary_claim = op == 34
                && (session.scene == Scene::Town || settled)
                && awakening.is_none() && choices == 0
                && native.is_none_or(|q| q.npc_range.is_none() && q.dungeon_movie.is_none())
                && (matches!(entry.solo, Some(SoloObjective::ClearMap { .. }))
                    || (session.scene == Scene::Town
                        && native.is_some_and(|q| matches!(q.objective, Objective::Meet(_))
                            || q.fixed_story_special_equipment)));
            let range_target = session.scene == Scene::Town && native.is_some_and(|q| {
                q.npc_range.is_some() || matches!(q.objective, Objective::ReachTown(_))
            });
            let report_credit = ordinary_claim || (op == 34 && (range_target || town_delivery));
            let mut credited = 0;
            let mut consumed = Vec::new();
            let saved = match op {
                31 => tx.accept_quest(entry.id, entry.requires)?,
                32 => {
                    if session.scene != Scene::Town
                        && let Some(run) = &session.solo
                    {
                        let route = self.frozen_solo_route(run).context("缺少当前战局路线")?;
                        ensure!(route.story_quest() != Some(quest.into()), "当前剧情任务须先离场后放弃");
                        let (completed, mut active) = self.quest_lists(&role, &states)?;
                        // 仅比较任务许可变化，角色等级和名望与本次放弃无关。
                        if route.allows_entry_with_fame(u8::MAX, &completed, &active, u32::MAX) {
                            active.retain(|&id| id != u32::from(quest));
                            ensure!(route.allows_entry_with_fame(u8::MAX, &completed, &active, u32::MAX),
                                "放弃后无法恢复当前战局的任务条件");
                        }
                    }
                    tx.record_progress(entry.id, Progress::abandon)?
                }
                33 if used_item.is_some() => {
                    let template = used_item.context("缺少任务使用道具")?;
                    let assets = tx.assets()?;
                    ensure!(
                        inventory::visible_bag_quantity(&assets, &self.resources.items, template)
                            >= u64::from(entry.target),
                        "主背包缺少剧情使用道具"
                    );
                    inventory_state = Some(assets);
                    // [unlimited waste] 由客户端触发剧情，不按交付材料扣除。
                    tx.record_progress(entry.id, |progress| {
                        ensure!(progress.accepted && !progress.claimed, "任务未进行");
                        progress.completed = entry.target;
                        Ok(())
                    })?
                }
                33 if choices != 0 => {
                    let answer = quests::question_answer(body)?;
                    ensure!(answer < choices, "选项超出问答范围");
                    let selected = u32::from(answer) + 1;
                    tx.record_progress(entry.id, |progress| {
                        ensure!(progress.accepted && !progress.claimed, "任务未进行");
                        ensure!(progress.completed == 0 || progress.completed == selected, "问答已选择其他选项");
                        progress.completed = selected;
                        Ok(())
                    })?
                }
                33 if delivery => {
                    let trigger = quests::delivery_trigger(body)?;
                    let assets = tx.assets()?;
                    let enough = game::quests::collection_remaining(
                        &assets,
                        &self.resources.items,
                        collection.context("缺少交付材料")?,
                    )? == 0;
                    inventory_state = Some(assets);
                    tx.record_progress(entry.id, |progress| {
                        ensure!(progress.accepted && !progress.claimed, "任务未进行");
                        match trigger {
                            quests::DeliveryTrigger::Meet => {
                                ensure!(enough, "会面所需道具不足");
                                progress.completed = 1;
                            }
                            quests::DeliveryTrigger::Inventory if enough => (),
                            _ => progress.completed = 0,
                        }
                        Ok(())
                    })?
                }
                33 => {
                    if native.is_some_and(|quest| {
                        matches!(
                            quest.objective,
                            Objective::Meet(_) | Objective::ReachTown(_) | Objective::Cinematic { .. }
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
                    let town_bundle = session.scene == Scene::Town && collection.is_none()
                        && entry.target == 1 && choices == 0 && awakening.is_none()
                        && native.is_some_and(|q| q.epic && q.dungeon_movie.is_none()
                            && q.npc_range.is_none() && q.meeting_guide.is_none()
                            && (matches!(q.objective, Objective::ReachTown(_) | Objective::Meet(_))
                                || q.fixed_story_accessories || q.fixed_story_special_equipment));
                    let settled_supplies = settled && ordinary_claim && collection.is_none()
                        && entry.items.len() == 3 && native.is_some_and(|q| q.fixed_story_supplies);
                    let supplies = (settled_supplies || town_bundle && native.is_some_and(Quest::is_plain_epic_meeting))
                        && character_rewards.is_empty() && entry.items.len() > 1
                        && entry.items.iter().all(|r| self.resources.items.get(r.template).is_ok_and(|item|
                            matches!(item.bag_page, Some(resources::items::BagPage::Consumables))
                                && item.max_stack > 1 && item.client_material.is_some()
                                && item.epic_period_days.is_none() && item.shared_material_slot().is_none()));
                    let mut before_supplies = None;
                    let mut before_grant = None;
                    let (saved, assets, updated) = tx.claim_progress(
                        entry.id,
                        revision.context("缺少任务资产版本")?,
                        |progress, assets| {
                            ensure!(progress.accepted, "任务尚未接取");
                            if choices != 0 {
                                ensure!((1..=u32::from(choices)).contains(&progress.completed), "尚未选择有效答案");
                            }
                            if let Some(required) = collection {
                                ensure!(
                                    !delivery || progress.completed == entry.target,
                                    "尚未与交付 NPC 会面"
                                );
                                consumed = game::quests::consume_collection(
                                    assets,
                                    &self.resources.items,
                                    required,
                                )?;
                                progress.completed = entry.target;
                            }
                            before_grant = Some((assets.next_item_id, assets.gold));
                            before_supplies = supplies.then(|| assets.clone());
                            self.grant_quest_reward(
                                entry,
                                progress,
                                assets,
                                gold,
                                &character_rewards,
                                native.is_some_and(|q| q.force_trade_attach),
                                tx.now_secs(),
                            ).map_err(|err| {
                                if !err.is::<game::inventory::BagFull>() {
                                    return err;
                                }
                                // 到达城镇后按当前职业给一把武器和五件防具，缺一件或混有固定奖励均不匹配。
                                let class_gear = town_bundle && gold == 0 && entry.items.is_empty()
                                    && native.is_some_and(|q| !q.episode_town && matches!(q.objective, Objective::ReachTown(_)))
                                    && character_rewards.len() == 6
                                    && [0, 2, 3, 4, 5, 6].into_iter().all(|slot| character_rewards.iter().any(|reward| {
                                        reward.quantity == 1 && self.resources.items.get(reward.template)
                                            .is_ok_and(|item| item.ordinary_shop_equipment() && item.equipment_slot == Some(slot))
                                    }));
                                if class_gear || native.is_some_and(|q| q.fixed_story_special_equipment || q.fixed_story_accessories) {
                                    err.context(QuestEquipmentBagFull)
                                } else {
                                    err
                                }
                            })
                        },
                        (experience != 0 || awakening.is_some()).then_some(
                            |role: &mut game::Role, assets: &Assets| {
                                self.grant_quest_growth(
                                    session, role, assets, experience, native, quest,
                                )
                            },
                        ),
                    )?;
                    // 固定消耗品可叠到旧格。每种物品只变动一格时按实际背包顺序同步。
                    let mut reward_slots = false;
                    if let Some(before) = before_supplies {
                        let mut slots = BTreeMap::new();
                        for item in &entry.items {
                            let Ok((update, Some(slot))) = inventory::pickup_inventory(
                                &before, &assets, &self.resources.items, item.template, item.quantity,
                            ) else { break };
                            slots.insert(slot, update);
                        }
                        if slots.len() == entry.items.len() {
                            reward.extend(slots.into_values());
                            reward_slots = true;
                        }
                    } else if let Some((first_id, old_gold)) = before_grant {
                        // 装备只同步本次新建的实例，无法全部定位时保留背包快照。
                        let town = ordinary_claim && session.scene == Scene::Town
                            && matches!(entry.solo, Some(SoloObjective::ClearMap { .. }))
                            && native.is_none_or(|q| q.epic)
                            && entry.items.len() + character_rewards.len() == 1
                            && first_id.checked_add(1) == Some(assets.next_item_id);
                        let story = settled && assets.gold > old_gold && collection.is_none()
                            && choices == 0 && awakening.is_none()
                            && native.is_some_and(|q| q.epic && match q.objective {
                                Objective::Battle(SoloObjective::Clear { .. }) => q.minimum_room_transitions == 0
                                    && self.resources.quests.native_quests.scripts().get(&quest).is_some_and(|script| {
                                        script.condition == "[condition under clear]" && script.subtype == Some(11)
                                    }),
                                Objective::Battle(SoloObjective::Kill { .. }) => q.progress.target == 1,
                                Objective::Battle(SoloObjective::ClearMap { .. }) => q.dungeon_movie.is_some(),
                                _ => false,
                            });
                        if story || town_bundle {
                            let count = entry.items.iter().chain(character_rewards.iter().copied())
                                .map(|item| i64::from(item.quantity)).sum::<i64>();
                            reward_slots = (story || count > 1)
                                && first_id.checked_add(count) == Some(assets.next_item_id);
                        }
                        if town || reward_slots {
                            for id in first_id..assets.next_item_id {
                                if let Some(item) = assets.items.iter().find(|item| item.identity() == (character, id))
                                    && self.resources.items.get(item.template)?.ordinary_shop_equipment()
                                    && let Some(slot) = inventory::client_bag_slot(item)
                                {
                                    reward.push(inventory::bag_slot_update(
                                        slot, item.position, &assets, &self.resources.items,
                                    )?);
                                } else {
                                    reward.clear();
                                    reward_slots = false;
                                    break;
                                }
                            }
                        }
                    }
                    // 只在首次交付的同一事务内登记 QST 联动历史，不复发奖励或执行觉醒。
                    if let Some(definition) = native.filter(|_| !states[&entry.id].claimed) {
                        for linked in definition.cascade_for(role.grow, role.stage) {
                            let id = resources::quests::quest_progress_id(linked);
                            if !states.contains_key(&id) { continue; }
                            let history = tx.record_progress(id, |progress| {
                                if !progress.claimed {
                                    progress.claimed = true;
                                    progress.accepted = false;
                                }
                                Ok(())
                            })?;
                            states.insert(id, history);
                        }
                    }
                    if let Some((updated_role, (updates, awakened))) = updated {
                        if report_credit {
                            let catalog = &self.resources.catalog;
                            credited = u32::try_from(
                                updated_role.cumulative_experience(catalog)?
                                    .checked_sub(role.cumulative_experience(catalog)?)
                                    .context("任务交付后累计经验减少")?,
                            )?;
                        }
                        role = updated_role;
                        next.refresh_role(role.clone());
                        growth = updates;
                        awakened_reply = awakened;
                    }
                    // 城镇或已结算剧情内的纯收集交付，按实际扣料槽位同步余量。
                    let update_slots = (session.scene == Scene::Town || settled) && !consumed.is_empty()
                        && !delivery && native.is_none_or(|q| q.epic)
                        && entry.items.is_empty() && character_rewards.is_empty();
                    if (report_credit || update_slots || reward_slots) && gold > 0 && !states[&entry.id].claimed {
                        gold_update = Some(inventory::gold_update(&assets));
                    }
                    if update_slots {
                        for &(slot, _) in &consumed {
                            reward.push(inventory::bag_slot_update(
                                slot + 1, game::inventory::Position::bag(slot)?, &assets, &self.resources.items,
                            )?);
                        }
                    } else if reward.is_empty() && !reward_slots {
                        reward.push(inventory::main_inventory(
                            base,
                            &assets,
                            &self.resources.items,
                        )?);
                    }
                    inventory_state = Some(assets);
                    saved
                }
                _ => anyhow::bail!("无效任务命令"),
            };
            // 普通主线会面和单目标城镇演出只确认刚保存的进度，交付时再刷新任务列表。
            if op == 33 && session.scene == Scene::Town
                && quests::is_range_confirmation(body)
                && native.is_some_and(|q| q.is_plain_epic_meeting()
                    || (q.epic && entry.target == 1 && !range_target
                        && matches!(q.objective, Objective::Cinematic { .. })))
            {
                return Ok(vec![quests::acknowledgment(
                    op, quest, entry.target.saturating_sub(saved.completed),
                )]);
            }
            states.insert(entry.id, saved);
            let refresh_permissions = session.channel == 11
                && (!self.resources.solo_dungeons.is_empty() || self.resources.arbitrator_menu.is_some())
                && ((session.scene == Scene::Town && matches!(op, 31 | 32 | 34))
                    || (range_target && op == 33)
                    || (settled && matches!(op, 31 | 32 | 34)));
            let gate_fame = refresh_permissions
                && (self.arbitrator_menu_here(&next, None).is_some()
                    || self.solo_routes_here(&next, None).iter().any(|route| route.minimum_fame != 0));
            if inventory_state.is_none() && (gate_fame || self.quest_assets_needed(&role, &states)) {
                inventory_state = Some(tx.assets()?);
            }
            let assets = inventory_state.as_ref();
            let remaining = if let Some(required) = collection {
                if saved.claimed || !saved.accepted {
                    0
                } else {
                    self.item_quest_remaining(
                        entry.id,
                        &saved,
                        assets.context("缺少任务道具背包快照")?,
                        required,
                    )?
                }
            } else {
                entry.target.saturating_sub(saved.completed)
            };
            let collection_reply = if op != 34 || collection.is_none() {
                None
            } else if town_delivery {
                Some(quests::town_delivery_claim(quest, &consumed, credited)?)
            } else if delivery {
                Some(quests::delivery_claim(quest, &consumed)?)
            } else {
                Some(quests::collection_claim(quest, &consumed)?)
            };
            let response = awakened_reply.or(collection_reply).unwrap_or_else(|| {
                match (op, native.map(|definition| &definition.objective)) {
                    (34, _) if choices != 0 => quests::question_claim(quest),
                    (34, Some(Objective::UseItem(_))) => quests::use_item_claim(quest),
                    (34, _) if native.is_some_and(|q| q.dungeon_movie.is_some()) => quests::cinematic_claim(quest),
                    (34, _) if range_target => quests::range_claim(quest, credited),
                    (34, Some(Objective::Cinematic { .. })) => quests::cinematic_claim(quest),
                    (34, Some(Objective::Battle(SoloObjective::Kill { .. }))) => {
                        let script = &self.resources.quests.native_quests.scripts()[&quest];
                        quests::hunt_claim(quest, script.condition == "[hunt enemy]")
                    }
                    (34, _) if ordinary_claim => quests::ordinary_claim(quest, credited),
                    _ => quests::acknowledgment(op, quest, remaining),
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
            packets.extend(gold_update);
            packets.extend(growth);
            if op == 33 && (native.is_none() || collection.is_some()) {
                return Ok(packets);
            }
            let quests = self.quest_state(&role, states)?;
            self.refresh_epic_fame(&mut next.epic_fame_floor, &role, &quests, assets, &mut packets)?;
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
            if refresh_permissions {
                let fame = if gate_fame {
                    self.quest_fame(&role, assets.context("缺少副本名望装备快照")?)
                } else {
                    0
                };
                packets.push(self.solo_permissions_with_state(
                    &next,
                    &quests.completed,
                    &quests.active,
                    fame,
                    Some(role.level),
                )?);
            }
            if matches!(op, 31 | 32 | 34) {
                next.batch_offer = None;
                next.town_quests = Some((quests.completed, quests.active).into());
            }
            Ok(packets)
        })?;
        *session = next;
        Ok(packets)
    }
}

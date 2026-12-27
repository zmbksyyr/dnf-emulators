use super::*;

impl App {
    pub(super) fn grant_quest_reward(
        &self,
        entry: &Milestone,
        progress: &mut Progress,
        assets: &mut Assets,
        gold: i64,
        character_rewards: &[&RewardItem],
        force_trade_attach: bool,
        now_secs: u64,
    ) -> Result<()> {
        let mut amounts = BTreeMap::<u32, u64>::new();
        for item in entry.items.iter().chain(character_rewards.iter().copied()) {
            *amounts.entry(item.template).or_insert_with(|| {
                inventory::visible_bag_quantity(assets, &self.resources.items, item.template)
            }) += u64::from(item.quantity);
        }
        progress.claim_with_gold(entry, &self.resources.items, assets, gold)?;
        for item in character_rewards {
            let definition = self.resources.items.get(item.template)?;
            ensure!(
                definition.client_material.is_some() || definition.ordinary_shop_equipment(),
                "职业任务奖励无法投影到主背包"
            );
            let metadata = if let Some(days) = definition.epic_period_days {
                let expiry = now_secs.checked_add(u64::from(days.get()) * 86_400)
                    .context("主线奖励剩余期限溢出")?;
                serde_json::json!({"quest_expires_at": expiry})
            } else if force_trade_attach && definition.ordinary_shop_equipment() {
                serde_json::json!({"force_trade_attach":true})
            } else {
                serde_json::Value::Null
            };
            assets.grant(definition, item.quantity, metadata)?;
        }
        for (template, expected) in amounts {
            ensure!(
                inventory::visible_bag_quantity(assets, &self.resources.items, template)
                    == expected,
                "有效背包格不足"
            );
        }
        Ok(())
    }

    pub(super) fn epic_level_gap(
        &self,
        role: &game::Role,
        quest: u16,
        stage: u8,
        states: &BTreeMap<u32, Progress>,
    ) -> Result<u64> {
        let (mut completed, mut active) = self.quest_lists(role, states)?;
        completed.push(quest.into());
        active.retain(|&id| id != u32::from(quest));
        let catalog = &self.resources.catalog;
        let quests = &self.resources.quests.native_quests;
        let mut parents = vec![quest];
        if let Some(definition) = quests.get(quest) {
            for linked in definition.cascade_for(role.grow, role.stage) {
                // 旧档可能先有联动完成记录。该分支仍参与后继等级计算，不重复登记完成。
                parents.push(linked);
                if !completed.contains(&u32::from(linked)) {
                    completed.push(linked.into());
                    active.retain(|&id| id != u32::from(linked));
                }
            }
        }
        let target = parents.into_iter().filter_map(|parent| {
            quests.next_epic_level_with_answers(parent, role.job, role.grow, stage, &completed, &active, |id| {
                progress::question_answer(states, id, Some(quest))
            })
        }).min().and_then(|level| catalog.experience.get(usize::from(level.checked_sub(1)?)));
        match target {
            Some(&minimum) => Ok(minimum.saturating_sub(role.cumulative_experience(catalog)?)),
            None => Ok(0),
        }
    }

    pub(super) fn grant_quest_growth(
        &self,
        session: &Session,
        role: &mut game::Role,
        assets: &Assets,
        experience: u64,
        native: Option<&Quest>,
        quest: u16,
    ) -> Result<(Vec<Packet>, Option<Packet>)> {
        let awakening = native.and_then(|quest| quest.awakening);
        let mut awakened_reply = None;
        let old_level = role.level;
        let previous_experience = if experience == 0 {
            0
        } else {
            role.cumulative_experience(&self.resources.catalog)?
        };
        if let Some(stage) = awakening {
            ensure!(
                native
                    .is_some_and(|quest| quest.matches_character(role.job, role.grow, role.stage)),
                "觉醒前的职业或阶段已更新"
            );
            // 此回调只在首次交付写入成功后执行，此时角色仍处于上一觉醒阶段。
            if stage == 3 {
                role.claimed_milestones.push(resources::quests::quest_progress_id(quest));
            }
            role.set_awakening(&self.resources.catalog, stage)?;
            role.points(&self.resources.catalog)?;
        }
        let mut packets = Vec::new();
        if experience != 0 {
            role.gain_experience(&self.resources.catalog, experience)?;
            packets = crate::projection::experience::experience(
                role,
                &self.resources.catalog,
                awakening.is_none() && old_level != role.level,
            )?;
        }
        if awakening.is_some() {
            let credited = if experience == 0 {
                0
            } else {
                u32::try_from(
                    role.cumulative_experience(&self.resources.catalog)? - previous_experience,
                )?
            };
            awakened_reply = Some(quests::awakened(quest, role, credited)?);
            let mut projected = session.clone();
            projected.refresh_role(role.clone());
            let fame = role.fame(
                &self.resources.catalog,
                &self.resources.items,
                assets.fame_equipment(),
            );
            packets.extend(self.equipment_actors(&projected, assets, fame)?);
            packets.push(wire::character::skill_book(role, &self.resources.catalog)?);
        }
        Ok((packets, awakened_reply))
    }
}

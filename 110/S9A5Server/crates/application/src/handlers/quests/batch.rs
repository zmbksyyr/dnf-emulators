use super::*;

impl App {
    pub(super) fn quest_batch(&self, session: &mut Session, op: u16, body: &[u8]) -> Result<Vec<Packet>> {
        crate::diagnostics::parsed(quests::check_batch_request(op, body))?;
        ensure!(session.channel == 11 && session.scene == Scene::Town && session.solo.is_none(),
            "批量完成主线需在城镇");
        self.commit_quest_batch(session, op, |role, book, fame| {
            let catalog = &self.resources.quests.native_quests;
            let (quests, offer) = catalog.previous_epic_segment(
                role.level, role.job, role.grow, role.stage, &book.completed, &book.active,
                |id| progress::question_answer(&book.states, id, None),
            ).context("没有可按等级完成的连续主线")?;
            let mut keys = Vec::with_capacity(quests.len());
            for (id, answer) in quests {
                let quest = catalog.get(id).context("缺少主线定义")?;
                ensure!(fame.max(self.epic_fame_requirement(quest)) >= quest.minimum_fame
                    && !equipment::SLOT_UNLOCK_QUESTS.iter().any(|&(slot, _)| id == slot),
                    "主线资格不足或需要单独交付");
                keys.push((quest.progress.id, answer));
            }
            Ok((keys, offer))
        })
    }

    // 规划和写入共用事务中的角色、任务和装备快照；后继不可接时整段回滚。
    pub(super) fn commit_quest_batch(
        &self, session: &mut Session, op: u16,
        plan: impl FnOnce(&game::Role, &QuestState, u32) -> Result<(Vec<(u32, Option<u8>)>, u16)>,
    ) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少当前角色")?;
        ensure!(op == 1422 || session.batch_offer.is_some(), "没有可再次同步的主线进度");
        let mut next = session.clone();
        let packets = self.db.with_quest(character, |tx| {
            let role = tx.role()?;
            let states = tx.quest_progress(self.quest_progress_ids())?;
            let mut book = self.quest_state(&role, states)?;
            let assets = tx.assets()?;
            let fame = self.quest_fame(&role, &assets);
            let offer = if let Some(offer) = session.batch_offer {
                // 后续按钮和重发只从已提交状态重建，不再次推进主线。
                ensure!(session.town_quests.as_deref().is_some_and(|(done, active)| {
                    *done == book.completed && *active == book.active
                }),
                    "任务书已变更");
                offer
            } else {
                let (keys, offer) = plan(&role, &book, fame)?;
                for (key, answer) in keys {
                    let saved = tx.record_progress(key, |p| {
                        ensure!(!p.claimed, "任务历史已变更");
                        if let Some(index) = answer {
                            ensure!(!p.accepted && p.completed == 0, "不能覆盖已接问答或原有选择");
                            p.completed = u32::from(index) + 1;
                        }
                        p.claimed = true;
                        p.accepted = false;
                        Ok(())
                    })?;
                    book.states.insert(key, saved);
                }
                book = self.quest_state(&role, book.states)?;
                offer
            };
            let offers = self.available_quests(&role, &book, Some(&assets))?;
            ensure!(offers.contains(&offer), "本级后继主线不可接取");
            let rows = self.active_quest_rows(&book.states, Some(&assets))?;
            let [done, running, available] = crate::projection::quests::snapshots(
                role.level, &book.completed, &rows, &offers,
            )?;
            next.refresh_role(role.clone());
            let permissions = self.solo_permissions_with_state(&next, &book.completed, &book.active, fame, Some(role.level))?;
            let mut packets = vec![wire::a(op, [1]), done, available, running, permissions];
            self.refresh_epic_fame(&mut next.epic_fame_floor, &role, &book, Some(&assets), &mut packets)?;
            next.town_quests = Some((book.completed, book.active).into());
            next.batch_offer = Some(offer);
            Ok(packets)
        })?;
        *session = next;
        Ok(packets)
    }
}

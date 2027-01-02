use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::Repository;
use wire::{Packet, a, builders::accounts, u16at};

impl App {
    pub(crate) fn town_move_permissions(
        &self,
        previous: &Session,
        next: &mut Session,
        admission: Option<(&[u32], &[u32], u32)>,
    ) -> Result<Option<Packet>> {
        if next.scene != Scene::Town {
            return Ok(None);
        }
        if previous.scene == Scene::Town {
            if previous.town_region() == next.town_region() {
                return Ok(None);
            }
            next.solo_retry = None;
        }
        if next.channel != 11
            || (self.resources.solo_dungeons.is_empty() && self.resources.arbitrator_menu.is_none()) {
            return Ok(None);
        }
        match admission {
            Some((completed, active, fame)) => self.solo_permissions_with_state(next, completed, active, fame, next.level()),
            None => self.solo_permissions(next),
        }.map(Some)
    }

    pub(crate) fn dispatch_scene(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        // 教程末房已自动返城，迟到的首领确认只复述刚提交的对象。
        if op == 117 && s.scene == Scene::Town && let Some(key) = s.tutorial_boss {
            if s.selected.and_then(|id| wire::solo::boss_report_key(b, id)) == Some(key) {
                return Ok(vec![wire::solo::boss_status(key, true)]);
            }
            crate::diagnostics::reject("validate", "invalid_boss_report");
            return Ok(vec![]);
        }
        let mut guide_complete = false;
        let confirm_guide = op == 143 && b == [0, 31, 0, 0, 0, 1];
        if confirm_guide && let Some(character) = s.selected
        {
            if s.scene == Scene::Town
                && let Some(tutorial) = s.tutorial_skip
            {
                crate::diagnostics::route("tutorial_skip");
                let packets = vec![a(op, [1, 0])];
                let role = self.db.change(character, |role| {
                    role.complete_tutorial(tutorial)?;
                    Ok(role.clone())
                })?;
                s.refresh_role(role);
                s.tutorial_skip = None;
                return Ok(packets);
            }
            if let Some(tutorial) = self.db.get(character)?.pending_tutorial {
                ensure!(
                    s.solo
                        .as_ref()
                        .is_some_and(|run| run.dungeon_id() == tutorial
                            && run.loaded
                            && run.cleared.is_some()),
                    "需先完成职业教程"
                );
                guide_complete = true;
            }
        }
        let mut next = s.clone();
        if confirm_guide {
            next.tutorial_boss = None;
        }
        let mut grew_awakening = false;
        let entry = if op == 666
            && s.scene == Scene::Selection
            && let Some(id) = s.selected
        {
            let mut entry = self.town_entry(id)?;
            grew_awakening = s.channel == 11 && std::sync::Arc::make_mut(&mut entry.role)
                .grow_first_awakening(&self.resources.catalog)?;
            next.role = Some(entry.role.clone());
            Some(entry)
        } else {
            None
        };
        self.prepare_island(&mut next, op, b, entry.as_ref())?;
        let mut solo = self.prepare_solo(s, &mut next, op, b, now, guide_complete)?;
        let mut packets = match solo.packets.take() {
            Some(packets) => packets,
            None if op == 1 && next.account.is_none() => self.login(&mut next, b, now)?,
            None => next.character_and_town_request(op, b, self, now)?,
        };
        if let Some(entry) = &entry
            && next.scene == Scene::Town
            && (next.channel == 11 || next.mailbox_notice_character() == Some(entry.role.id))
            && let Some(alert) = self.with_mailbox_notice_read(&next, now, || self.mailbox_alarm(entry.role.id, now))? {
            packets.push(alert);
        }
        let tutorial_exit = s.solo.as_ref().and_then(|run| {
            if !(op == 42 || guide_complete) || !run.loaded {
                return None;
            }
            self.solo_tutorial(run.dungeon_id())?;
            let role = s.role.as_ref()?;
            let route = self.resources.tutorials.get(role.job, role.grow)?;
            (route.dungeon == run.dungeon_id()).then_some((run, route.destination))
        });
        // 跳过时先 C42 返城，期间可能同步城镇位置，随后才用 C143 确认。
        if next.scene != Scene::Town {
            next.seria_return_origin = None;
            next.tutorial_skip = None;
            next.tutorial_boss = None;
        } else if let Some((run, _)) = tutorial_exit
            && run.cleared.is_none()
        {
            next.tutorial_skip = Some(run.dungeon_id());
        }
        let tutorial_return = tutorial_exit.filter(|(run, _)| run.cleared.is_some());
        if let Some((_, destination)) = tutorial_return {
            crate::diagnostics::route("tutorial_complete");
            packets = if guide_complete {
                vec![wire::a(143, [1, 0])]
            } else {
                vec![wire::a(42, [1])]
            };
            packets.extend(next.finish_tutorial(destination, &self.resources.catalog)?);
        }
        self.project_character_transition(s, &mut next, op, now, entry.as_ref(), &mut packets)?;
        self.commit_island(s, &mut next, op, now, &mut packets)?;
        let admission = entry.as_ref().map(|entry| {
            (entry.quests.completed.as_slice(), entry.quests.active.as_slice(), entry.fame)
        });
        self.append_town_updates(s, &mut next, admission, tutorial_return.is_some(), &mut packets)?;
        self.commit_solo(s, &mut next, solo, tutorial_return, op, now, &mut packets)?;
        self.save_town_location(s, &mut next, op)?;
        if let Some(entry) = entry {
            // 入城通知预检完成后，旧角色只补已赠的固定主动，保留事务内的其余角色数据。
            if grew_awakening {
                self.db.change(entry.role.id, |role| {
                    role.grow_first_awakening(&self.resources.catalog)?;
                    ensure!(role.skills == entry.role.skills, "入城时技能已变更");
                    Ok(())
                })?;
            }
            next.batch_offer = None;
            next.town_quests = Some((entry.quests.completed, entry.quests.active).into());
        }
        *s = next;
        Ok(packets)
    }

    /// 主动退图和死亡超时共用返城投影。先准备显示结果，再提交战局变化。
    pub(crate) fn append_town_updates(
        &self,
        s: &Session,
        next: &mut Session,
        admission: Option<(&[u32], &[u32], u32)>,
        tutorial_return: bool,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let permissions = self.town_move_permissions(s, next, admission)?;
        if s.scene == Scene::Training && next.scene == Scene::Town {
            let role = next.selected.context("练习角色不存在")?;
            packets.extend(self.practice_return(role)?.into_iter().flatten());
        }
        if s.scene == Scene::Solo
            && next.scene == Scene::Town
            && !tutorial_return
            && !self.resources.quests.client_quests.is_empty()
        {
            let role = next.selected.context("副本返城角色不存在")?;
            packets.extend(self.quest_snapshots(role)?);
        }
        if let Some(allowed) = permissions {
            if let Some(packet) = packets.iter_mut().find(|p| p.kind == 0 && p.id == 5) {
                *packet = allowed;
            } else {
                packets.push(allowed);
            }
        }
        Ok(())
    }
}

impl Session {
    pub(crate) fn character_and_town_request(
        &mut self,
        op: u16,
        b: &[u8],
        app: &App,
        now: u64,
    ) -> Result<Vec<Packet>> {
        let db = &app.db;
        let c = &app.resources.catalog;
        let t = &app.wire;
        if op == 1554 {
            crate::diagnostics::route("fixed_reply");
            return Ok(vec![a(op, [1, 0, 0])]);
        }
        if self.account.is_none() {
            crate::diagnostics::reject("validate", "not_authenticated");
            return Ok(vec![]);
        }
        match op {
            3 | 7 => return Ok(self.leave_character(op)),
            4 if self.selected.is_none() => {
                crate::diagnostics::route("character_select");
                let role = db.role_at_slot(crate::diagnostics::parsed(u16at(b, 0))?)?;
                let packets = crate::projection::experience::selected(t, &role)?;
                self.selected = Some(role.id);
                self.role = Some(role.into());
                return Ok(packets);
            }
            637 | 143 => {
                crate::diagnostics::route("fixed_reply");
                return Ok(vec![a(op, [1, 0])]);
            }
            accounts::SERVER_TIME => return Ok(vec![accounts::server_time(now, 1)]),
            217 => return Ok(vec![]),
            _ => {}
        }
        let Some(id) = self.selected else {
            crate::diagnostics::reject("validate", "no_character");
            return Ok(vec![]);
        };
        if op == 666 {
            return self.enter_town(c, t);
        }
        if self.scene == Scene::Selection {
            crate::diagnostics::reject("validate", "wrong_scene");
            return Ok(vec![]);
        }
        let role = self.role.clone().context("尚未绑定角色")?;
        if self.channel == 91
            && let Some(v) = self.island_request(op, b, &role, c, now)?
        {
            return Ok(v);
        }
        match op {
            28 | 29 | 331 | 1421 | wire::character::SKILL_INIT | wire::character::SKILL_QUICK_SLOT_SORT => {
                self.skill_request(id, op, b, db, c)
            }
            35 | 623 | 36 | 237 | 1633 | 1418 => self.town_request(id, op, b, app),
            _ => {
                if let Some(out) = self.training_request(id, op, b, c)? {
                    return Ok(out);
                }
                // 已知命令的状态拒绝仍按原协议静默。只有分派链终点能判定未匹配。
                if matches!(op,1|4|12|13|15|16|18..=23|31..=34|37..=43|45|46|69..=72|117|132|166|439|449|450|863|1426|2043..=2046|2143)
                    || crate::diagnostics::already_rejected()
                {
                    crate::diagnostics::reject("validate", "wrong_scene");
                } else {
                    crate::diagnostics::reject("dispatch", "unhandled_packet");
                }
                Ok(vec![])
            }
        }
    }
}

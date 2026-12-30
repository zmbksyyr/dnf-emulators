use crate::session::{Scene, Session};
use anyhow::Result;
use game::Repository;
use resources::Catalog;
use wire::{
    Packet,
    builders::skills,
    parsers::skills::{changes, reset, shortcut, shortcut_refresh, switch_selection},
};

impl Session {
    pub(crate) fn recheck_switch_skill(&mut self, c: &Catalog) {
        self.switch_skill = self.switch_skill.filter(|skill| {
            self.role.as_ref().is_some_and(|role| role.allows_switch_skill(c, *skill))
        });
    }

    pub(crate) fn can_reset_skills(&self) -> bool {
        self.channel == 11 && self.scene == Scene::Town && self.solo.is_none()
            && self.role.as_ref().is_some_and(|role| self.selected == Some(role.id))
    }

    pub(crate) fn skill_request(
        &mut self,
        id: u16,
        op: u16,
        b: &[u8],
        db: &impl Repository,
        c: &Catalog,
    ) -> Result<Vec<Packet>> {
        let out = match op {
            28 => {
                let (from, to) = crate::diagnostics::parsed(shortcut(b))?;
                self.role = Some(db.change(id, |r| {
                    r.bind(c, from, to)?;
                    Ok(r.clone().into())
                })?);
                self.recheck_switch_skill(c);
                vec![skills::moved(from, to)]
            }
            29 => {
                let (changes, batch) = crate::diagnostics::parsed(changes(b))?;
                let (packets, role) = db.change(id, |r| {
                    r.learn(c, &changes)?;
                    let mut reply = vec![skills::learned(r, c, &changes, batch)?, skills::book(r, c)?];
                    if !c.experience.is_empty() {
                        reply.push(wire::character::experience(r, c)?);
                    }
                    Ok((reply, r.clone().into()))
                })?;
                self.role = Some(role);
                self.recheck_switch_skill(c);
                packets
            }
            1421 => {
                crate::diagnostics::route("skill_switch_selection");
                if !self.can_reset_skills() {
                    crate::diagnostics::reject("validate", "wrong_scene");
                    return Ok(Vec::new());
                }
                let skill = crate::diagnostics::parsed(switch_selection(b))?;
                let selected = db.get(id)?.allows_switch_skill(c, skill).then_some(skill);
                if selected.is_none() {
                    crate::diagnostics::reject("validate", "switch_skill_unavailable");
                }
                let packets = skills::switch_selection(selected);
                self.switch_skill = selected;
                packets
            }
            wire::character::SKILL_INIT => {
                if !self.can_reset_skills() {
                    crate::diagnostics::reject("validate", "wrong_scene");
                    return Ok(Vec::new());
                }
                crate::diagnostics::parsed(reset(b))?;
                let (packets, role) = db.change(id, |r| {
                    r.reset_skills(c)?;
                    let reply = vec![
                        skills::book(r, c)?,
                        wire::character::experience(r, c)?,
                        skills::reset_done(),
                    ];
                    Ok((reply, r.clone().into()))
                })?;
                self.role = Some(role);
                self.recheck_switch_skill(c);
                packets
            }
            wire::character::SKILL_QUICK_SLOT_SORT => {
                if !self.can_reset_skills()
                    || self.selected != Some(id)
                    || self.account.is_none()
                    || self.tutorial_skip.is_some()
                {
                    crate::diagnostics::reject("validate", "wrong_scene");
                    return Ok(Vec::new());
                }
                crate::diagnostics::parsed(shortcut_refresh(b))?;
                let role = db.get(id)?;
                if role.pending_tutorial.is_some() {
                    crate::diagnostics::reject("validate", "wrong_scene");
                    return Ok(Vec::new());
                }
                // 已证形态只读回当前技能页，重复请求也重新读取持久状态。
                let packets = vec![skills::book(&role, c)?, skills::shortcut_refreshed()];
                self.refresh_role(role);
                self.recheck_switch_skill(c);
                packets
            }
            _ => unreachable!(),
        };
        Ok(out)
    }
}

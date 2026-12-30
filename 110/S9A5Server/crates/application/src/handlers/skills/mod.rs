use crate::session::{Scene, Session};
use anyhow::Result;
use game::Repository;
use resources::Catalog;
use wire::{
    Packet,
    builders::skills,
    parsers::skills::{changes, reset, shortcut, switch_selection},
};

impl Session {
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
                self.switch_skill = self.switch_skill.filter(|skill| {
                    self.role.as_ref().is_some_and(|role| role.allows_switch_skill(c, *skill))
                });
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
                self.switch_skill = self.switch_skill.filter(|skill| {
                    self.role.as_ref().is_some_and(|role| role.allows_switch_skill(c, *skill))
                });
                packets
            }
            _ => unreachable!(),
        };
        Ok(out)
    }
}

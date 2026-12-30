use crate::{App, session::{Scene, Session}};
use anyhow::{Context, Result, ensure};
use game::Repository;
use wire::{Packet, settings};
impl App {
    pub(crate) fn settings_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == settings::OFFER_SKILL_GUIDE_CHANGE {
            crate::diagnostics::route("offer_skill_guide");
            let (skill, _) = crate::diagnostics::parsed(settings::parse_offer_skill_guide(b))?;
            ensure!(s.account.is_some() && s.channel == 11 && s.scene == Scene::Town,
                "技能推荐引导需要已选角色的普通城镇状态");
            let id = s.selected.context("还未选角")?;
            ensure!(s.role.as_ref().is_some_and(|role| role.id == id), "技能推荐引导角色绑定不符");
            let catalog = &self.resources.catalog;
            let mut saved = self.db.get(id)?;
            if saved.record_offer_skill_guide(catalog, skill)? {
                saved = self.db.change(id, |current| {
                    current.record_offer_skill_guide(catalog, skill)?;
                    settings::offer_skill_guides(&current.offer_skill_guides)?;
                    Ok(current.clone())
                })?;
            }
            s.refresh_role(saved);
            return Ok(Some(vec![]));
        }
        if op == 197 && s.account.is_some() {
            self.db
                .save_account_options(crate::diagnostics::parsed(settings::parse_account(b))?)?;
            return Ok(Some(vec![]));
        }
        if op == 368 && s.account.is_some() {
            let (slot, account, content) =
                crate::diagnostics::parsed(settings::parse_quick_chat(b))?;
            let character = if account {
                None
            } else {
                Some(s.selected.context("还未选角")?)
            };
            self.db.save_quick_chat(character, slot, content)?;
            return Ok(Some(vec![]));
        }
        if op == 1417
            && s.account.is_some()
            && let Some(role) = &s.role
            && s.selected == Some(role.id)
        {
            let scene = crate::diagnostics::parsed(settings::parse_cinematic_skip(b))?;
            if !role.skipped_cinematics.contains(&scene) {
                let updated = self.db.change(role.id, |saved| {
                    saved.skipped_cinematics.insert(scene);
                    Ok(saved.clone())
                })?;
                s.refresh_role(updated);
            }
            return Ok(Some(vec![]));
        }
        if op == 439
            && s.account.is_some()
            && let Some(character) = s.selected
        {
            self.db.save_character_options(
                character,
                crate::diagnostics::parsed(settings::parse_character(b))?,
            )?;
            return Ok(Some(vec![]));
        }
        Ok(None)
    }
}

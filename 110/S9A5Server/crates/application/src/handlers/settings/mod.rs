use crate::{App, session::{Scene, Session}};
use anyhow::{Context, Result};
use game::Repository;
use wire::{Packet, settings};
impl App {
    pub(crate) fn settings_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == wire::CmdPacketType::STORY_DIGEST_UPDATE as u16 {
            crate::diagnostics::route("story_digest");
            let Some(character) = s.selected.filter(|id| {
                s.account.is_some() && s.scene == Scene::Town
                    && s.role.as_ref().is_some_and(|role| role.id == *id)
            }) else {
                crate::diagnostics::reject("validate", "story_digest_wrong_scene");
                return Ok(Some(vec![]));
            };
            crate::diagnostics::parsed(settings::parse_story_digest_update(b))?;
            let current = self.db.get(character)?;
            if current.story_digest_level != Some(current.level) {
                let updated = self.db.change(character, |saved| {
                    saved.story_digest_level = Some(saved.level);
                    Ok(saved.clone())
                })?;
                s.refresh_role(updated);
            }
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

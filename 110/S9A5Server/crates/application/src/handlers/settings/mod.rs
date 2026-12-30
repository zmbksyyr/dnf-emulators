use crate::{
    App,
    session::{Scene, Session},
};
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
        if op == wire::CmdPacketType::DUNGEON_AND_LIFE_TUTORIAL as u16 {
            crate::diagnostics::route("dungeon_life_opening");
            let Some(id) = s.selected.filter(|&id| {
                s.account.is_some()
                    && s.scene == Scene::Town
                    && s.solo.is_none()
                    && s.role.as_ref().is_some_and(|role| role.id == id)
            }) else {
                crate::diagnostics::reject("validate", "wrong_scene");
                return Ok(Some(vec![]));
            };
            crate::diagnostics::parsed(settings::parse_dungeon_life_opening(b))?;
            let role = self.db.get(id)?;
            let updated = if role.dungeon_life_opening_seen {
                role
            } else {
                self.db.change(id, |saved| {
                    saved.dungeon_life_opening_seen = true;
                    Ok(saved.clone())
                })?
            };
            s.refresh_role(updated);
            return Ok(Some(vec![
                wire::a(op, [1]),
                settings::dungeon_life_opening(),
            ]));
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

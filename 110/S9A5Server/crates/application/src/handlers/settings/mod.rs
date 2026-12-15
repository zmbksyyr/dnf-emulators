use crate::{App, session::Session};
use anyhow::{Context, Result};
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

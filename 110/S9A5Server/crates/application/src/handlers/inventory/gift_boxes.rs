use crate::{App, session::Session};
use anyhow::{Context, Result};
use game::inventory::BagFull;
use wire::{Packet, gift_boxes, inventory};

impl App {
    pub(crate) fn gift_box_request(
        &self,
        s: &Session,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        crate::diagnostics::route("gift_box_open");
        self.check_account(s)?;
        let id = super::inventory_character(s).context("礼盒需要已进入角色")?;
        let request = crate::diagnostics::parsed(gift_boxes::Request::parse(body))?;
        let source = inventory::position(0, request.slot)?;
        match self.edit_player_assets(id, |base, assets, role| {
            let (template, rewards) = assets.open_gift_box(
                &self.resources.items,
                &self.resources.gift_boxes,
                role,
                source,
                request.choice,
                now,
            )?;
            Ok(vec![
                gift_boxes::accepted(template, request.slot, &rewards)?,
                inventory::main_inventory(base, assets, &self.resources.items)?,
            ])
        }) {
            Err(error) if error.is::<BagFull>() => {
                crate::diagnostics::reject("validate", "gift_box_full");
                Ok(vec![gift_boxes::rejected(true)])
            }
            result => result,
        }
    }

    pub(crate) fn restore_gift_box_retry(&self, s: &Session) -> Result<Vec<Packet>> {
        self.check_account(s)?;
        let mut packets = vec![gift_boxes::rejected(false)];
        if let Some(id) = super::inventory_character(s) {
            let (role, assets, _) = self.db.town_snapshot(id, [])?;
            packets.push(inventory::main_inventory(
                self.main_bag_template_for(&role)?,
                &assets,
                &self.resources.items,
            )?);
        }
        Ok(packets)
    }
}

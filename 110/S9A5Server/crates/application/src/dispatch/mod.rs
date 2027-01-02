mod scene;
use crate::{
    App,
    handlers::inventory::AssetRoute,
    session::{Scene, Session},
};
use anyhow::{Result, ensure};
use wire::Packet;

impl App {
    pub(crate) fn check_account(&self, s: &Session) -> Result<()> {
        ensure!(
            s.account.is_none_or(|account| {
                account == self.db.account_id()
                    && s.instance.as_ref().is_some_and(|instance| {
                        std::sync::Arc::ptr_eq(instance, &self.instance)
                    })
            }),
            "账号与存档不匹配"
        );
        ensure!(
            s.selected.is_none() || s.account.is_some(),
            "缺少角色所属账号"
        );
        Ok(())
    }

    pub(crate) fn dispatch(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        self.check_account(s)?;
        self.dispatch_routed(s, op, b, now, self.asset_route(op, b))
    }

    pub(crate) fn dispatch_routed(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
        asset: Option<AssetRoute>,
    ) -> Result<Vec<Packet>> {
        if let Some(route) = asset {
            let operation = match route {
                AssetRoute::Gear => Some("equipment_upgrade"),
                AssetRoute::Shop if op == 21 => Some("shop_buy"),
                AssetRoute::Shop if op == 22 => Some("shop_sell"),
                AssetRoute::Crafting if op == wire::reinforcement::USE_TICKET => {
                    Some("equipment_reinforce")
                }
                AssetRoute::Crafting if op == wire::forging::FORGE => Some("equipment_forge"),
                AssetRoute::Crafting if op == wire::quality_box::USE => Some("equipment_quality_box"),
                AssetRoute::Crafting => Some("equipment_craft"),
                AssetRoute::Repair => Some("equipment_repair"),
                AssetRoute::Discard => Some("item_discard"),
                AssetRoute::Inventory if op == wire::consumables::USE => Some("item_use"),
                AssetRoute::Inventory => Some("inventory_change"),
                _ => None,
            };
            if let Some(name) = operation {
                crate::diagnostics::route(name);
            }
        }
        match asset {
            Some(AssetRoute::Gear) => return self.gear_request(s, op, b, now),
            Some(AssetRoute::Shop) => return self.shop_request(s, op, b, now),
            Some(AssetRoute::Crafting) => return self.crafting_request(s, op, b, now),
            Some(_) => return self.inventory_request(s, op, b, now),
            None => {}
        }
        if matches!(op, wire::mailbox::OPEN | wire::mailbox::REMOVE | wire::mailbox::EXTRACT
            | wire::mailbox::QUERY_RECIPIENT | wire::mailbox::SEND | wire::mailbox::MULTI_SEND) {
            return self.mailbox_request(s, op, b, now);
        }
        if op == wire::CmdPacketType::SELECT_COLLECTBOX as u16 {
            return self.collection_box_request(s, b, now);
        }
        if op == wire::gift_boxes::OPEN {
            return self.gift_box_request(s, b, now);
        }
        if op == wire::asrahan::COST_QUERY
            && s.channel == resources::dungeons::advanced::asrahan::CHANNEL
        {
            return self.asrahan_cost_request(s, b, now);
        }
        if let Some(packets) = self.settings_request(s, op, b)? {
            return Ok(packets);
        }
        if let Some(packets) = self.character_request(s, op, b)? {
            return Ok(packets);
        }
        if op == 43 && s.scene == Scene::Solo {
            return self.pickup_solo(s, b, now);
        }
        if op == 507 {
            return self.use_airship_item(s, b, now);
        }
        if let Some(packets) = self.quest_command(s, op, b)? {
            return Ok(packets);
        }
        if op == wire::CmdPacketType::SET_PARTY_INFO as u16
            && let Some(packets) = self.advanced_party_mismatch(s, b)?
        {
            return Ok(packets);
        }
        if op == wire::CmdPacketType::SELECT_HIGHER_DUNGEON_BUFF as u16
            && let Some(packets) = self.borderline_buff_request(s, b)?
        {
            return Ok(packets);
        }
        self.dispatch_scene(s, op, b, now)
    }
}

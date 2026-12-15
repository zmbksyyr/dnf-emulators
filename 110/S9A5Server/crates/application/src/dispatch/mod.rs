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
            s.account
                .is_none_or(|account| account == self.db.account_id()),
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
        match asset {
            Some(AssetRoute::Gear) => return self.gear_request(s, op, b, now),
            Some(AssetRoute::Shop) => return self.shop_request(s, op, b, now),
            Some(AssetRoute::Crafting) => return self.crafting_request(s, op, b, now),
            Some(_) => return self.inventory_request(s, op, b, now),
            None => {}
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
        if let Some(packets) = self.quest_command(s, op, b)? {
            return Ok(packets);
        }
        self.dispatch_scene(s, op, b, now)
    }
}

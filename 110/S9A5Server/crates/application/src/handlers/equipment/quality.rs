use crate::{App, session::Session};
use anyhow::{Context, Result, ensure};
use wire::{Packet, inventory, quality_box};

impl App {
    pub(super) fn quality_box_request(&self, session: &Session, body: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = session.selected.context("缺少使用黄金品级箱的角色")?;
        ensure!(session.account.is_some() && session.town_region().is_some()
            && session.role.as_ref().is_some_and(|role| role.id == character), "黄金品级箱需要已绑定城镇角色");
        let request = crate::diagnostics::parsed(quality_box::Request::parse(body))?;
        let items = &self.resources.items;
        // 所有实物变化及两个 N14 构包均在同一资产事务内，错误由外层在回滚后应答。
        self.edit_player_assets(character, |_, assets, role| {
            assets.expire_trade_locks(now);
            let remaining = assets.adjust_golden_weapon_quality(items, role, request.source, request.target, request.template)?;
            Ok(vec![
                inventory::slot_update(request.target_list, request.target_slot, request.target, assets, items)?,
                request.applied(remaining),
                inventory::bag_slot_update(request.source_slot, request.source, assets, items)?,
            ])
        })
    }
}

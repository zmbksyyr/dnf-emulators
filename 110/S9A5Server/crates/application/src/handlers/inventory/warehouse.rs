use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::inventory::Assets;
use wire::{Packet, inventory};

impl App {
    pub(super) fn check_account_warehouse_stage(&self, assets: &Assets) -> Result<()> {
        self.resources
            .account_warehouse_rules
            .as_ref()
            .and_then(|rules| rules.stage(assets.account_warehouse.capacity))
            .context("账号金库未开通或档位不可用")?;
        Ok(())
    }

    pub(super) fn account_warehouse_request(
        &self,
        session: &Session,
        op: u16,
        body: &[u8],
    ) -> Result<Vec<Packet>> {
        ensure!(
            session.account.is_some() && session.scene == Scene::Town,
            "账号金库需要已入城角色"
        );
        let id = session.selected.context("缺少账号金库角色")?;
        let rules = self
            .resources
            .account_warehouse_rules
            .as_ref()
            .context("缺少账号金库档位资源")?;
        if matches!(op, 305 | 306) {
            ensure!(body.is_empty(), "账号金库开通或升级请求长度无效");
            self.edit_player_assets(id, |base, assets, role| {
                let before = assets.shared_materials.then(|| assets.clone());
                assets.upgrade_account_warehouse(role, rules, &self.resources.items, op == 305)?;
                let mut packets = vec![
                    wire::a(op, [1]),
                    inventory::main_inventory(base, assets, &self.resources.items)?,
                    inventory::account_warehouse(assets, &self.resources.items)?,
                ];
                if let Some(before) = &before {
                    packets.extend(crate::projection::containers::changed_shared_materials(
                        before,
                        assets,
                        &self.resources.items,
                    )?);
                }
                Ok(packets)
            })
        } else {
            ensure!(body.len() == 4, "账号金库金币请求长度无效");
            let amount = wire::u32at(body, 0)?;
            self.edit_player_assets(id, |_, assets, role| {
                assets.transfer_account_gold(role, rules, op == 307, amount)?;
                let mut acknowledgment = vec![1];
                acknowledgment.extend(amount.to_le_bytes());
                Ok(vec![
                    wire::a(op, acknowledgment),
                    inventory::gold_update(assets),
                    inventory::account_warehouse(assets, &self.resources.items)?,
                ])
            })
        }
    }
}

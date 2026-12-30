//! 当前普通城镇角色和账号收集箱之间的实物存取。
use crate::{App, ClientSession, session::Scene};
use anyhow::{Context, Result, ensure};
use game::{
    Repository,
    collection_box::{Slot, Snapshot},
    inventory::StackOffer,
};

impl ClientSession {
    fn collection_character(&self, app: &App) -> Result<u16> {
        let s = &self.session;
        app.check_account(s)?;
        let id = s.selected.context("还未选角")?;
        ensure!(
            s.channel == 11 && s.scene == Scene::Town && s.solo.is_none()
                && s.tutorial_skip.is_none()
                && s.role.as_ref().is_some_and(|r| r.id == id && r.pending_tutorial.is_none()),
            "收集箱实物存取需要当前角色位于普通城镇"
        );
        Ok(id)
    }

    fn collection_slot(&self, app: &App, box_id: u8, position: u16) -> Result<Slot> {
        let catalog = app.resources.collection_boxes.as_ref().context("缺少收集箱目录")?;
        let item = catalog.storage_definition(box_id, position, &app.resources.items)
            .context("收集箱格位或实物模板无效")?;
        Ok(Slot { box_id, position, template: item.template })
    }

    /// 物品按账号共享，当前选中箱号不参与存取资格判断。
    pub fn collection_box(&self, app: &App) -> Result<Snapshot> {
        let id = self.collection_character(app)?;
        ensure!(app.db.get(id)?.pending_tutorial.is_none(), "角色正在进行教程");
        app.db.collection_box()
    }

    pub fn deposit_collection_item(
        &self,
        app: &App,
        box_id: u8,
        position: u16,
        revision: i64,
        offer: StackOffer,
        now: u64,
    ) -> Result<Snapshot> {
        let id = self.collection_character(app)?;
        ensure!(offer.character == id, "收集箱来源与当前角色不符");
        let slot = self.collection_slot(app, box_id, position)?;
        app.db.deposit_collection_item(
            slot, revision, offer, now,
            |assets, role, slot, offer| {
                ensure!(role.pending_tutorial.is_none(), "角色正在进行教程");
                assets.escrow_collection_item(&app.resources.items, slot, offer, now)
            },
            |_, _, saved| Ok(saved.clone()),
        )
    }

    pub fn withdraw_collection_item(
        &self,
        app: &App,
        box_id: u8,
        position: u16,
        revision: i64,
        asset_revision: i64,
        now: u64,
    ) -> Result<Snapshot> {
        let id = self.collection_character(app)?;
        let slot = self.collection_slot(app, box_id, position)?;
        app.db.withdraw_collection_item(
            id, asset_revision, revision, slot, now,
            |assets, role, slot, item| {
                ensure!(role.pending_tutorial.is_none(), "角色正在进行教程");
                assets.receive_collection_item(&app.resources.items, slot, item, now)
            },
            |_, _, saved| Ok(saved.clone()),
        )
    }
}

mod custody;

use crate::{App, diagnostics, session::{Scene, Session}};
use anyhow::{Result, ensure};
use game::Role;
use resources::collection_box::Catalog;
use wire::{Packet, settings};

// 据本版共同 UI 剩秒与服务器时钟反算的兼容基准，仅用于空箱展示。
const EMPTY_BOX_UI_END: u64 = 2_082_722_400;

fn rows(catalog: &Catalog, active: u8, now: u64) -> impl Iterator<Item = Packet> + '_ {
    let seconds = EMPTY_BOX_UI_END.saturating_sub(now) as u32;
    catalog.indexes().iter().rev().copied().filter(move |&id| id != active)
        .chain(std::iter::once(active))
        .map(move |id| settings::empty_collection_box(id, id == active, seconds))
}

impl App {
    pub(crate) fn append_collection_boxes(&self, role: &Role, now: u64, out: &mut Vec<Packet>) -> Result<()> {
        if let Some(catalog) = &self.resources.collection_boxes
            && self.db.collection_box_is_empty()?
        {
            let active = role.selected_collection_box.filter(|&id| catalog.contains(id))
                .unwrap_or_else(|| catalog.latest());
            out.extend(rows(catalog, active, now));
        }
        Ok(())
    }

    pub(crate) fn collection_box_request(&self, s: &mut Session, b: &[u8], now: u64) -> Result<Vec<Packet>> {
        diagnostics::route("collection_box_choice");
        let Some(character) = s.selected.filter(|id| {
            s.account.is_some() && s.channel == 11 && s.scene == Scene::Town && s.solo.is_none()
                && s.role.as_ref().is_some_and(|role| role.id == *id)
        }) else {
            diagnostics::reject("validate", "wrong_scene");
            return Ok(vec![]);
        };
        let Some(catalog) = &self.resources.collection_boxes else {
            diagnostics::reject("validate", "collection_box_catalog_missing");
            return Ok(vec![]);
        };
        let selected = diagnostics::parsed(settings::parse_collection_choice(b))?;
        if !catalog.contains(selected) {
            diagnostics::reject("validate", "collection_box_unknown_index");
            anyhow::bail!("收集箱编号未登记");
        }
        let (role, packets) = self.db.select_collection_box_view(character, selected, now, |role, assets, empty| {
            let mut next = s.clone();
            next.refresh_role(role.clone());
            // 尚无非空列表的可靠布局。选择仍可保存，不能以空行覆盖账号实物。
            let mut packets = Vec::new();
            if empty {
                packets.extend(rows(catalog, selected, now));
            }
            packets.push(settings::collection_choice(selected));
            let actors = self.equipment_actors(&next, assets, self.quest_fame(role, assets))?;
            ensure!(matches!(actors.as_slice(), [own, detail, fame] if own.kind == 0 && own.id == 2
                && own.body.first() == Some(&0) && detail.kind == 0 && detail.id == 2
                && detail.body.first() == Some(&1) && fame.kind == 0 && fame.id == 2265),
                "收集箱选择缺少当前角色外观与名望投影");
            packets.extend(actors);
            Ok(packets)
        })?;
        s.refresh_role(role);
        Ok(packets)
    }
}

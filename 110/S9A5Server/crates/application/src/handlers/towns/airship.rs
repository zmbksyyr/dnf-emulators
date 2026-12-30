use super::{App, Location, Packet, Scene, Session};
use anyhow::{Context, Result, ensure};
use game::inventory::AssetRepository;

impl App {
    pub(crate) fn use_airship_item(
        &self,
        s: &mut Session,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        let source = crate::diagnostics::parsed(wire::parsers::towns::airship_source(body))?;
        ensure!(
            s.account.is_some() && s.scene == Scene::Town && s.channel == 11,
            "飞船道具需要在普通频道城镇使用"
        );
        let id = s.selected.context("缺少登船角色")?;
        let (completed, active) = self.entry_quest_states(id)?;
        let towns = &self.resources.town_shops;
        let mut next = s.clone();
        let revision = self.db.asset_revision(id)?;
        let (_, packets) = self.db.use_consumable(id, revision, |assets, role| {
            let item = assets
                .items
                .iter()
                .find(|item| item.position == source)
                .context("飞船道具槽为空")?;
            let template = item.template;
            crate::diagnostics::record(|f| f.item = Some(template));
            let action = towns
                .airship_items
                .get(&template)
                .context("该道具不能登船")?;
            ensure!(role.level >= action.minimum_level, "未达到飞船道具使用等级");
            ensure!(
                assets
                    .cooldowns
                    .get(&template)
                    .is_none_or(|&until| until <= now),
                "飞船道具仍在冷却"
            );
            let destination = towns
                .airship_arrival(role.level, &completed, &active)
                .context("当前任务阶段没有可用的飞船落点")?;
            if role.created {
                role.remember_town(destination);
            }
            // [unlimited waste] 不扣除数量，冷却与位置共同提交。主线使用确认仍走 C33。
            assets.cooldowns.retain(|_, until| *until > now);
            assets
                .cooldowns
                .insert(template, now.saturating_add(action.cooldown_seconds.into()));
            next.refresh_role(role.clone());
            next.seria_return_origin = None;
            next.loc = Location {
                town: destination.town,
                area: destination.area,
                x: destination.x,
                y: destination.y,
                movement: 5,
            };
            let mut packets = vec![wire::town::stackable_action_success(body)];
            packets.extend(crate::projection::towns::location(next.loc, id));
            let fame = role.fame(
                &self.resources.catalog,
                &self.resources.items,
                assets.fame_equipment(),
            );
            packets.extend(self.town_move_permissions(
                s,
                &mut next,
                Some((&completed, &active, fame)),
            )?);
            Ok(packets)
        })?;
        *s = next;
        Ok(packets)
    }
}

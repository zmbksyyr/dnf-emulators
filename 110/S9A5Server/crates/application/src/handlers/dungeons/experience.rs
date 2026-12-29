use crate::{AccountId, App, DungeonBenefits};
use anyhow::Result;
use game::{
    Role,
    dungeons::experience::{Experience, Reward, Rules},
};
use wire::Packet;

impl App {
    /// 接入服务端已确定的角色权益。只读本次快照，不从回调重入仓储。
    pub fn set_dungeon_benefits(
        &mut self,
        lookup: impl Fn(AccountId, u16, u64) -> DungeonBenefits + Send + Sync + 'static,
    ) {
        self.dungeon_benefits = Some(Box::new(lookup));
    }

    // 权益只取一次，读档、实际入账和回包预检由击杀与结算共用。
    pub(super) fn battle_award<'a>(
        &'a self,
        character: u16,
        at: u64,
        capture_clear_potion: bool,
        epic_fame_floor: &'a mut u32,
        result_routes: Option<Vec<&'a resources::dungeons::SoloDungeon>>,
        rewards: impl IntoIterator<Item = Reward> + Clone + 'a,
    ) -> (
        bool,
        impl FnOnce(
            &mut Role,
            &mut Experience,
            &[(u8, u32)],
            store::BattleQuests<'_>,
        ) -> Result<Vec<Packet>>
        + 'a,
    ) {
        let benefits = self
            .dungeon_benefits
            .as_ref()
            .filter(|_| rewards.clone().into_iter().next().is_some())
            .map(|lookup| lookup(self.db.account_id(), character, at))
            .unwrap_or_default();
        let inspect = rewards.clone().into_iter().any(|reward| match reward {
            Reward::Kill { .. } => self.resources.equipment_experience,
            Reward::Clear { .. } => benefits.avatar_bp != 0 || benefits.creature_bp != 0,
        });
        (inspect, move |role, ledger, worn, quests| {
            if capture_clear_potion {
                ledger.capture_clear_potion(role, at);
            }
            let old_level = role.level;
            let mut refresh = false;
            // 武斗大会末轮同时结算击杀与通关，只投影一次最终成长。
            for reward in rewards {
                let rules = Rules {
                    catalog: &self.resources.catalog,
                    items: &self.resources.items,
                    tables: &self.resources.experience,
                };
                let amount = ledger.credit(role, rules, reward, benefits, worn, at)?;
                refresh |= amount != 0 || matches!(reward, Reward::Clear { .. });
            }
            if !refresh {
                return Ok(Vec::new());
            }
            let mut packets = crate::projection::experience::experience(
                role,
                &self.resources.catalog,
                old_level != role.level,
            )?;
            if old_level == role.level {
                return Ok(packets);
            }
            let has_quests = !self.resources.quests.client_quests.is_empty();
            if !has_quests && let Some(routes) = &result_routes
                && !routes.iter().any(|route| route.has_entry_quests() || route.minimum_fame != 0)
            {
                packets.push(self.route_permissions(Some(role.level), routes, &[], &[], 0)?);
            } else if has_quests || result_routes.is_some() {
                let states = quests.progress(self.quest_progress_ids())?;
                let need_assets = result_routes.as_ref().map_or_else(
                    || self.quest_fame_needed(role),
                    |routes| self.quest_assets_needed(role, &states)
                        || routes.iter().any(|route| route.minimum_fame != 0),
                );
                let state = self.quest_state(role, states)?;
                let assets = need_assets.then(|| quests.assets()).transpose()?;
                self.refresh_epic_fame(epic_fame_floor, role, &state, assets.as_ref(), &mut packets)?;
                if let Some(routes) = result_routes {
                    // 首次通关升级在交付前刷新任务书和原入口，使用事务内的新等级。
                    if has_quests {
                        packets.extend(self.project_quest_snapshots(role, &state, assets.as_ref())?);
                    }
                    let fame = assets.as_ref().map_or(0, |items| self.quest_fame(role, items));
                    packets.push(self.route_permissions(
                        Some(role.level), &routes, &state.completed, &state.active, fame,
                    )?);
                } else {
                    let available = self.available_quests(role, &state, assets.as_ref())?;
                    packets.push(wire::quests::available(role.level, &available)?);
                }
            }
            Ok(packets)
        })
    }
}

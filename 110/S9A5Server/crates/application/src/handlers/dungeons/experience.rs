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
    pub(super) fn battle_award(
        &self,
        character: u16,
        at: u64,
        reward: Reward,
    ) -> (
        bool,
        impl FnOnce(&mut Role, &mut Experience, &[(u8, u32)]) -> Result<Vec<Packet>> + '_,
    ) {
        let benefits = self
            .dungeon_benefits
            .as_ref()
            .map(|lookup| lookup(self.db.account_id(), character, at))
            .unwrap_or_default();
        let inspect = match reward {
            Reward::Kill { .. } => self.resources.equipment_experience,
            Reward::Clear { .. } => benefits.avatar_bp != 0 || benefits.creature_bp != 0,
        };
        (inspect, move |role, ledger, worn| {
            let rules = Rules {
                catalog: &self.resources.catalog,
                items: &self.resources.items,
                tables: &self.resources.experience,
            };
            let old_level = role.level;
            let amount = ledger.credit(role, rules, reward, benefits, worn, at)?;
            if amount == 0 && matches!(reward, Reward::Kill { .. }) {
                return Ok(Vec::new());
            }
            crate::projection::experience::experience(
                role,
                &self.resources.catalog,
                old_level != role.level,
            )
        })
    }
}

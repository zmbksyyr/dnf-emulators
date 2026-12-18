use anyhow::{Context, Result};
use resources::{
    equipment::{forging, fusion, gear_growth, gear_upgrade, inheritance, reinforcement},
    items::ItemCatalog,
    pvf::Archive,
};

#[derive(Default)]
pub(crate) struct EquipmentRules {
    pub(crate) npc_reinforcement: Option<reinforcement::Rules>,
    pub(crate) npc_amplification: Option<reinforcement::Rules>,
    pub(crate) npc_forging: Option<forging::Rules>,
    pub(crate) npc_inheritance: Option<inheritance::Rules>,
    pub(crate) gear_growth: Option<gear_growth::Rules>,
    pub(crate) gear_upgrade: Option<gear_upgrade::Rules>,
    pub(crate) gear_fusion: Option<fusion::Rules>,
}

impl EquipmentRules {
    pub(super) fn load(archive: Option<&mut Archive>, items: &mut ItemCatalog) -> Result<Self> {
        let Some(archive) = archive else {
            return Ok(Self::default());
        };
        let rules = Self {
            npc_reinforcement: reinforcement::Rules::load(archive, items)
                .context("读取 PVF 普通强化规则")?,
            npc_amplification: reinforcement::Rules::load_amplification(archive, items)
                .context("读取 PVF 普通增幅规则")?,
            npc_forging: forging::Rules::load(archive, items).context("读取 PVF 锻造规则")?,
            npc_inheritance: inheritance::Rules::load(archive, items)
                .context("读取 PVF 装备继承规则")?,
            gear_growth: gear_growth::Rules::load(archive, items)
                .context("读取 PVF 装备成长规则")?,
            gear_upgrade: gear_upgrade::Rules::load(archive, items)
                .context("读取 PVF 神装备升级规则")?,
            gear_fusion: fusion::Rules::load(archive, items).context("读取 PVF 装备融合规则")?,
        };
        if let Some(fusion) = &rules.gear_fusion {
            items.set_fusion_fame(fusion.source_fame_table());
        }
        Ok(rules)
    }
}

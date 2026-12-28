use crate::{
    items::{ItemCatalog},
    pvf::tokens::{integer, resource_path, sections},
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

pub struct Rules {
    targets: BTreeMap<u32, u32>,
    required_exp: u64,
    costs: Vec<(u32, u32)>,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        const PATH: &str = "etc/newrandomoption/equipmentupgrade.etc";
        if !archive.contains(PATH)? {
            return Ok(None);
        }
        let rules = Self::parse(&archive.read_tokens(PATH)?)?;
        let stackable = archive.shared_list("list/stackable.lst")?;
        let mut materials = BTreeMap::new();
        for &(template, _) in rules.costs() {
            if template != 0 {
                let path = stackable.get(&i32::try_from(template)?)
                    .context("神装备升级材料未登记")?;
                materials.insert(template, resource_path("stackable", path));
            }
        }
        items.prepare_drop_materials(archive, &materials)?;
        for template in materials.into_keys() {
            ensure!(items.get(template)?.client_material == Some(template), "神装备升级材料不可投影");
        }
        Ok(Some(rules))
    }

    pub fn parse(tokens: &[Token]) -> Result<Self> {
        let fields: Vec<_> = sections(tokens).collect();
        let [
            ("[equipment upgrade group]", [group]),
            ("[upgrade list]", upgrades),
            ("[/upgrade list]", []),
            ("[required option exp]", [required_exp]),
            ("[required item]", costs),
            ("[/required item]", []),
            ("[/equipment upgrade group]", []),
        ] = fields.as_slice() else {
            anyhow::bail!("神装备升级资源字段无效");
        };
        ensure!(integer(Some(group)) == Some(110), "神装备升级资源等级组无效");
        let number = |token| {
            integer(Some(token)).and_then(|value| u32::try_from(value).ok())
                .context("神装备升级参数必须是非负整数")
        };
        let required_exp = u64::from(number(required_exp)?);
        let (pairs, tail) = upgrades.as_chunks::<2>();
        ensure!(tail.is_empty() && !pairs.is_empty(), "神装备升级映射行无效");
        let mut targets = BTreeMap::new();
        for [source, target] in pairs {
            let source = number(source)?;
            let target = number(target)?;
            ensure!(source > 1 && target > 1 && source != target && targets.insert(source, target).is_none(),
                "神装备升级模板无效或重复");
        }
        let (rows, tail) = costs.as_chunks::<2>();
        ensure!(tail.is_empty() && !rows.is_empty(), "神装备升级消耗行无效");
        let mut seen = BTreeSet::new();
        let mut costs = Vec::with_capacity(rows.len());
        for [template, quantity] in rows {
            let template = number(template)?;
            let quantity = number(quantity)?;
            ensure!(quantity > 0 && seen.insert(template), "神装备升级消耗无效或重复");
            costs.push((template, quantity));
        }
        Ok(Self { targets, required_exp, costs })
    }

    pub fn target(&self, source: u32) -> Option<u32> {
        self.targets.get(&source).copied()
    }

    pub fn required_exp(&self) -> u64 {
        self.required_exp
    }

    pub fn costs(&self) -> &[(u32, u32)] {
        &self.costs
    }
}

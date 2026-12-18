use crate::{
    items::{ItemCatalog, ItemDefinition},
    pvf::tokens::{integer, resource_path, sections},
    pvf::Archive,
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

pub struct Rules {
    costs: BTreeMap<u32, u32>,
    levels: Vec<[u8; 4]>,
    source_rarities: Vec<u8>,
    target_rarities: Vec<u8>,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        const PATH: &str = "etc/equipmentupgradesystem.etc";
        if !archive.contains(PATH)? {
            return Ok(None);
        }
        let tokens = archive.read_tokens(PATH)?;
        let fields: Vec<_> = sections(&tokens).collect();
        let Some(begin) = fields.iter().position(|(tag, _)| *tag == "[equip inherit]") else {
            return Ok(None);
        };
        let end = fields
            .iter()
            .position(|(tag, _)| *tag == "[/equip inherit]")
            .context("装备继承资源缺少结束字段")?;
        ensure!(
            begin < end
                && !fields[end + 1..]
                    .iter()
                    .any(|(tag, _)| *tag == "[equip inherit]"),
            "装备继承资源块无效或重复"
        );
        let mut values = BTreeMap::new();
        for &(tag, row) in &fields[begin + 1..end] {
            match tag {
                "[/material]"
                | "[check condition info]"
                | "[/check condition info]"
                | "[/level range]"
                | "[/material rarity list]"
                | "[/result rarity list]"
                    if row.is_empty() =>
                {
                    ()
                }
                "[material]"
                | "[level range]"
                | "[material rarity list]"
                | "[result rarity list]" => {
                    let row = row
                        .iter()
                        .map(|token| {
                            integer(Some(token))
                                .and_then(|value| u32::try_from(value).ok())
                                .context("装备继承资源需要非负整数")
                        })
                        .collect::<Result<Vec<_>>>()?;
                    ensure!(values.insert(tag, row).is_none(), "装备继承资源字段重复");
                }
                _ => anyhow::bail!("装备继承资源包含未识别字段 {tag}"),
            }
        }
        let field = |name| {
            values
                .get(name)
                .map(Vec::as_slice)
                .with_context(|| format!("装备继承缺少 {name}"))
        };
        let (rows, tail) = field("[material]")?.as_chunks::<2>();
        ensure!(tail.is_empty() && !rows.is_empty(), "装备继承支付行无效");
        let mut costs = BTreeMap::new();
        let mut materials = BTreeMap::new();
        let stackable = archive.shared_list("list/stackable.lst")?;
        for &[id, count] in rows {
            ensure!(
                count != 0 && costs.insert(id, count).is_none(),
                "装备继承支付数量无效或重复"
            );
            if id != 0 {
                let path = stackable
                    .get(&i32::try_from(id)?)
                    .context("装备继承材料未登记")?;
                materials.insert(id, resource_path("stackable", path));
            }
        }
        items.prepare_drop_materials(archive, &materials)?;
        for &id in materials.keys() {
            ensure!(
                items.get(id)?.client_material == Some(id),
                "装备继承材料无法投影至背包"
            );
        }
        let (rows, tail) = field("[level range]")?.as_chunks::<4>();
        ensure!(tail.is_empty() && !rows.is_empty(), "装备继承等级行无效");
        let mut levels = Vec::new();
        for &[source_min, source_max, target_min, target_max] in rows {
            ensure!(
                source_min > 0
                    && source_min <= source_max
                    && target_min > 0
                    && target_min <= target_max,
                "装备继承等级区间无效"
            );
            levels.push([
                u8::try_from(source_min)?,
                u8::try_from(source_max)?,
                u8::try_from(target_min)?,
                u8::try_from(target_max)?,
            ]);
        }
        let rarities = |tag| -> Result<Vec<u8>> {
            let values = field(tag)?
                .iter()
                .map(|&rarity| u8::try_from(rarity))
                .collect::<std::result::Result<Vec<_>, _>>()?;
            ensure!(
                !values.is_empty() && values.iter().all(|&value| value <= 8),
                "装备继承稀有度无效"
            );
            Ok(values)
        };
        Ok(Some(Self {
            costs,
            levels,
            source_rarities: rarities("[material rarity list]")?,
            target_rarities: rarities("[result rarity list]")?,
        }))
    }

    pub fn check(&self, donor: &ItemDefinition, target: &ItemDefinition) -> Result<()> {
        ensure!(
            donor
                .inheritance_rarity
                .is_some_and(|rarity| self.source_rarities.contains(&rarity))
                && target
                    .inheritance_rarity
                    .is_some_and(|rarity| self.target_rarities.contains(&rarity))
                && donor.same_inheritance_category(target)
                && self
                    .levels
                    .iter()
                    .any(
                        |&[low_source, high_source, low_target, high_target]| (low_source
                            ..=high_source)
                            .contains(&donor.minimum_level)
                            && (low_target..=high_target).contains(&target.minimum_level)
                    ),
            "两件装备不符合继承资源要求"
        );
        Ok(())
    }

    pub fn cost(&self, currency: u32) -> Result<u32> {
        self.costs
            .get(&currency)
            .copied()
            .context("装备继承不支持该支付项目")
    }
}

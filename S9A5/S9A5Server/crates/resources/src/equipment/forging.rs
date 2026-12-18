use crate::{
    items::{ItemCatalog, ItemDefinition},
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
    equipment::reinforcement::factor,
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

pub struct Rules {
    stages: Vec<(u32, f32)>,
    materials: BTreeMap<u8, (u32, u32)>,
    modern_materials: BTreeMap<u8, (u32, u32)>,
    rarity: Vec<f32>,
    modern_rarity: Vec<f32>,
}

pub struct Quote {
    pub material: u32,
    pub count: u32,
    pub success: u32,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        const PATH: &str = "etc/upgrade_separate.etc";
        if !archive.contains(PATH)? {
            return Ok(None);
        }
        let rules = Self::parse(&archive.read_tokens(PATH)?)?;
        let stackable = archive.shared_list("list/stackable.lst")?;
        let mut paths = BTreeMap::new();
        for &(material, _) in rules
            .materials
            .values()
            .chain(rules.modern_materials.values())
        {
            let path = stackable
                .get(&(material as i32))
                .context("锻造材料未登记")?;
            paths
                .entry(material)
                .or_insert_with(|| resource_path("stackable", path));
        }
        items.prepare_drop_materials(archive, &paths)?;
        for &material in paths.keys() {
            let item = items.get(material)?;
            ensure!(
                item.client_material == Some(material)
                    && item.equipment_slot.is_none()
                    && !matches!(item.bag_page, Some(crate::items::BagPage::Quest)),
                "锻造材料无法从主背包使用"
            );
        }
        Ok(Some(rules))
    }

    fn parse(tokens: &[Token]) -> Result<Self> {
        let fields: Vec<_> = sections(tokens).collect();
        let one = |tag| -> Result<&[Token]> {
            let mut entries = fields.iter().filter(|(name, _)| *name == tag);
            let rows = entries
                .next()
                .with_context(|| format!("锻造表缺少 {tag}"))?
                .1;
            ensure!(
                !rows.is_empty() && entries.next().is_none(),
                "锻造表字段无效 {tag}"
            );
            Ok(rows)
        };
        let [maximum] = one("[separate upgrade max]")? else {
            anyhow::bail!("锻造上限字段无效");
        };
        let maximum = usize::try_from(integer(maximum)?)?;
        let (rows, rest) = one("[table]")?.as_chunks::<4>();
        ensure!(
            (1..=8).contains(&maximum) && maximum <= rows.len() && rest.is_empty(),
            "锻造档位无效"
        );
        let mut stages = Vec::new();
        for [_, _, success, weight] in &rows[..maximum] {
            let success = integer(success)?;
            let weight = factor(weight)?;
            ensure!(success <= 10_000 && weight > 0.0, "锻造概率或材料倍率无效");
            stages.push((success, weight));
        }
        let grades = |tag| -> Result<BTreeMap<u8, (u32, u32)>> {
            let (rows, rest) = one(tag)?.as_chunks::<3>();
            ensure!(rest.is_empty(), "锻造材料表行宽无效");
            let mut materials = BTreeMap::new();
            for [grade, item, count] in rows {
                let grade = u8::try_from(integer(grade)?)?;
                let item = integer(item)?;
                ensure!(
                    item > 0 && materials.insert(grade, (item, integer(count)?)).is_none(),
                    "锻造材料行无效"
                );
            }
            Ok(materials)
        };
        let factors = |tag| one(tag)?.iter().map(factor).collect::<Result<Vec<_>>>();
        Ok(Self {
            stages,
            materials: grades("[item weights by grade]")?,
            modern_materials: grades("[item weights by grade 100lv]")?,
            rarity: factors("[item weights by rarity]")?,
            modern_rarity: factors("[item weights by rarity 100lv]")?,
        })
    }

    pub fn quote(&self, item: &ItemDefinition, rank: u8) -> Result<Quote> {
        ensure!(
            item.equipment_slot == Some(0) && !item.forging_blocked,
            "目标不支持锻造"
        );
        let grade = item.enhancement_grade.context("缺少锻造装备品级")?;
        let rarity = usize::from(item.enhancement_fame_rarity.context("缺少锻造装备稀有度")?);
        let &(success, stage) = self
            .stages
            .get(usize::from(rank))
            .context("锻造已到可用等级上限")?;
        let (row, weight) = if item.minimum_level >= 96 {
            (
                self.modern_materials.get(&item.minimum_level),
                self.modern_rarity.get(rarity),
            )
        } else {
            (self.materials.get(&grade), self.rarity.get(rarity))
        };
        let &(material, base) = row.context("缺少装备锻造材料行")?;
        let count = base as f32 * (*weight.context("缺少装备锻造稀有度倍率")? * stage + 0.0000001);
        ensure!(
            count.is_finite() && count >= 0.0 && count < i32::MAX as f32,
            "锻造材料费用超出范围"
        );
        Ok(Quote {
            material,
            count: (count as u32).max(1),
            success,
        })
    }
}

fn integer(token: &Token) -> Result<u32> {
    ensure!(token.kind == 0 && token.value >= 0, "锻造表需要非负整数");
    Ok(token.value as u32)
}

pub(crate) fn fame_ranks(tokens: &[Token]) -> Result<BTreeMap<u8, u8>> {
    let fields: Vec<_> = sections(tokens).collect();
    let label = |tokens: &[Token], name| matches!(tokens, [token] if token.kind == 6 && token.text.as_deref() == Some(name));
    let mut result = BTreeMap::new();
    for rows in fields.split(|(tag, _)| *tag == "[correspond list]").skip(1) {
        let mut rows = rows
            .iter()
            .take_while(|(tag, _)| *tag != "[/correspond list]");
        let Some(("[type]", source)) = rows.next() else {
            continue;
        };
        if !label(source, "separate upgrade") {
            continue;
        }
        let Some(("[correspond type]", target)) = rows.next() else {
            anyhow::bail!("锻造名望缺少目标类型")
        };
        ensure!(
            label(target, "normal upgrade"),
            "尚未支持此锻造名望目标类型"
        );
        let Some(("[formula]", formula)) = rows.next() else {
            anyhow::bail!("锻造名望缺少档位映射")
        };
        let (pairs, extra) = formula.as_chunks::<2>();
        ensure!(
            !pairs.is_empty() && extra.is_empty(),
            "锻造名望档位格式无效"
        );
        for [source, rank] in pairs {
            let source = u8::try_from(integer(source)?)?;
            let rank = u8::try_from(integer(rank)?)?;
            ensure!(
                (1..=8).contains(&source)
                    && (1..=31).contains(&rank)
                    && result.insert(source, rank).is_none(),
                "锻造名望档位无效或重复"
            );
        }
    }
    Ok(result)
}

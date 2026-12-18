use crate::{
    items::{ItemCatalog, ItemDefinition},
    pvf::tokens::{integer, resource_path, sections},
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

const FUSION_GROUP: u32 = 23;

pub struct Rules {
    targets: BTreeSet<u32>,
    sources: BTreeSet<u32>,
    costs: Vec<(u32, u32)>,
    source_fame: BTreeMap<u32, u32>,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        const RULES: &str = "etc/equipmentupgradesystem.etc";
        const GROUPS: &str = "etc/equipmentgrouping.etc";
        const FAME: &str = "etc/famevalueinfo.etc";
        if !archive.contains(RULES)? || !archive.contains(GROUPS)? {
            return Ok(None);
        }
        let rules = archive.read_tokens(RULES)?;
        let groups = archive.read_tokens(GROUPS)?;
        let fame = if archive.contains(FAME)? { archive.read_tokens(FAME)? } else { Vec::new() };
        let Some(rules) = Self::parse(&rules, &groups, &fame)? else { return Ok(None) };
        if rules.costs.iter().any(|&(template, _)| template != 0) {
            let stackable = archive.shared_list("list/stackable.lst")?;
            let mut materials = BTreeMap::new();
            for &(template, _) in rules.costs.iter().filter(|row| row.0 != 0) {
                let path = stackable.get(&i32::try_from(template)?).context("装备融合材料未登记")?;
                materials.insert(template, resource_path("stackable", path));
            }
            items.prepare_drop_materials(archive, &materials)?;
            for template in materials.into_keys() {
                ensure!(items.get(template)?.client_material == Some(template), "装备融合材料无法投影");
            }
        }
        Ok(Some(rules))
    }

    fn parse(rules: &[Token], groups: &[Token], fame: &[Token]) -> Result<Option<Self>> {
        let rule_fields: Vec<_> = sections(rules).collect();
        let mut candidates = group_blocks(&rule_fields, "[amalgamation group]", "[/amalgamation group]")
            .filter(|block| group_index(block) == Some(FUSION_GROUP));
        let Some(rule) = candidates.next() else { return Ok(None) };
        ensure!(candidates.next().is_none(), "装备融合规则重复");
        ensure!(field(rule, "[part type check]")?.is_empty()
            && field(rule, "[equipment texture ignore]")?.is_empty(), "装备融合部位规则无效");

        let targets = numbers(field(rule, "[designate item group]")?)?;
        let sources = numbers(field(rule, "[amalgamation item group]")?)?;
        let cost_values = numbers(field(rule, "[need item]")?)?;
        let (rows, tail) = cost_values.as_chunks::<2>();
        ensure!(tail.is_empty(), "装备融合费用行无效");
        let mut costs = BTreeMap::new();
        for &[template, amount] in rows {
            ensure!(amount != 0 && costs.insert(template, amount).is_none(), "装备融合费用无效或重复");
        }

        let group_fields: Vec<_> = sections(groups).collect();
        let mut templates = BTreeMap::new();
        for block in group_blocks(&group_fields, "[ability group]", "[/ability group]") {
            let index = group_index(block).context("装备融合模板组编号无效")?;
            if sources.contains(&index) || targets.contains(&index) {
                let ids = numbers(field(block, "[list]")?)?;
                ensure!(!ids.is_empty() && ids.iter().all(|&id| id > 1)
                    && templates.insert(index, ids).is_none(), "装备融合模板组无效或重复");
            }
        }
        let resolve = |indices: &[u32]| -> Result<BTreeSet<u32>> {
            ensure!(!indices.is_empty(), "装备融合模板分组为空");
            let mut result = BTreeSet::new();
            for index in indices {
                result.extend(templates.get(index).with_context(|| format!("缺少装备融合模板组 {index}"))?);
            }
            Ok(result)
        };
        let source_fame = source_fame(fame, &sources, &templates)?;
        Ok(Some(Self {
            targets: resolve(&targets)?,
            sources: resolve(&sources)?,
            costs: costs.into_iter().collect(),
            source_fame,
        }))
    }

    pub fn check(&self, source: &ItemDefinition, target: &ItemDefinition) -> Result<()> {
        ensure!(source.client_equipment.is_some_and(|gear| self.sources.contains(&gear.template))
            && target.client_equipment.is_some_and(|gear| self.targets.contains(&gear.template))
            && source.matches_fusion_target(target), "两件装备不符合融合资源要求");
        Ok(())
    }

    pub fn costs(&self) -> &[(u32, u32)] { &self.costs }

    pub fn source_fame(&self, client_template: u32) -> u32 {
        self.source_fame.get(&client_template).copied().unwrap_or_default()
    }

    pub fn source_fame_table(&self) -> &BTreeMap<u32, u32> { &self.source_fame }
}

type Field<'a> = (&'a str, &'a [Token]);

fn group_blocks<'a>(fields: &'a [Field<'a>], start: &'static str, end: &'static str)
    -> impl Iterator<Item = &'a [Field<'a>]> {
    fields.split(move |(tag, _)| *tag == start).skip(1).filter_map(move |block| {
        let end = block.iter().position(|(tag, _)| *tag == end)?;
        Some(&block[..end])
    })
}

fn group_index(fields: &[Field<'_>]) -> Option<u32> {
    let [index] = field(fields, "[index]").ok()? else { return None };
    u32::try_from(integer(Some(index))?).ok()
}

fn field<'a>(fields: &[Field<'a>], name: &str) -> Result<&'a [Token]> {
    let mut rows = fields.iter().filter(|(tag, _)| *tag == name);
    let (_, row) = rows.next().with_context(|| format!("装备融合资源缺少 {name}"))?;
    ensure!(rows.next().is_none(), "装备融合资源字段 {name} 重复");
    Ok(row)
}

fn numbers(tokens: &[Token]) -> Result<Vec<u32>> {
    tokens.iter().map(|token| {
        integer(Some(token)).and_then(|value| u32::try_from(value).ok())
            .context("装备融合参数必须为非负整数")
    }).collect()
}

fn source_fame(
    tokens: &[Token], sources: &[u32], templates: &BTreeMap<u32, Vec<u32>>,
) -> Result<BTreeMap<u32, u32>> {
    let fields: Vec<_> = sections(tokens).collect();
    let mut result = BTreeMap::new();
    for table in group_blocks(&fields, "[add equiped value]", "[/add equiped value]") {
        for row in group_blocks(table, "[equiped info]", "[/equiped info]") {
            if !row.iter().any(|(tag, _)| *tag == "[target amalgam group]") {
                continue;
            }
            let groups = numbers(field(row, "[target amalgam group]")?)?;
            if !groups.iter().any(|group| sources.contains(group)) {
                continue;
            }
            let [base] = field(row, "[base fame value]")? else { anyhow::bail!("装备融合基础名望无效") };
            let base = integer(Some(base)).and_then(|value| u32::try_from(value).ok())
                .context("装备融合基础名望无效")?;
            for group in groups.into_iter().filter(|group| sources.contains(group)) {
                for &template in templates.get(&group).context("装备融合名望缺少来源模板组")? {
                    ensure!(result.insert(template, base).is_none_or(|previous| previous == base),
                        "装备融合来源模板 {template} 的基础名望冲突");
                }
            }
        }
    }
    Ok(result)
}

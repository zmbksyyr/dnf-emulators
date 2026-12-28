use crate::{
    items::{ItemCatalog, ItemDefinition},
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

pub struct Rules {
    stages: Vec<Stage>,
    costs: Vec<u32>,
    modern_costs: Vec<u32>,
    types: Vec<f32>,
    rarity: Vec<f32>,
    modern_rarity: Vec<f32>,
    levels: BTreeMap<u8, [f32; 2]>,
    destroy_levels: BTreeMap<usize, u8>,
    maximum_levels: BTreeMap<usize, u8>,
}

struct Stage {
    material: u32,
    count: u32,
    failure: [u32; 2],
    penalties: [Penalty; 2],
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Penalty {
    Keep,
    Lose(u8),
    Destroy,
}

pub struct Quote {
    pub gold: u32,
    pub material: u32,
    pub count: u32,
    pub success: u32,
    pub penalty: Penalty,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        Self::load_table(archive, items, "etc/upgrade.etc", "normal")
    }

    pub fn load_amplification(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        Self::load_table(archive, items, "etc/amplifyupgrade.etc", "amplify")
    }

    fn load_table(archive: &mut Archive, items: &mut ItemCatalog, path: &str, table: &str) -> Result<Option<Self>> {
        if !archive.contains(path)? {
            return Ok(None);
        }
        let rules = Self::parse(&archive.read_tokens(path)?, table)?;
        let stackable = archive.shared_list("list/stackable.lst")?;
        let mut material_paths = BTreeMap::new();
        for stage in rules.stages.iter().filter(|stage| table != "normal" || stage.penalties.contains(&Penalty::Keep)) {
            let path = stackable
                .get(&(stage.material as i32))
                .context("普通强化材料未登记")?;
            material_paths.insert(stage.material, resource_path("stackable", path));
        }
        items.prepare_drop_materials(archive, &material_paths)?;
        for &material in material_paths.keys() {
            let item = items.get(material)?;
            ensure!(
                item.client_material == Some(material)
                    && item.equipment_slot.is_none()
                    && !matches!(item.bag_page, Some(crate::items::BagPage::Quest)),
                "普通强化材料无法从主背包使用"
            );
        }
        Ok(Some(rules))
    }

    pub fn parse(tokens: &[Token], table: &str) -> Result<Self> {
        ensure!(matches!(table, "normal" | "amplify"), "未知强化费用表");
        let fields: Vec<_> = sections(tokens).collect();
        let optional = |tag| -> Result<Option<&[Token]>> {
            let mut entries = fields.iter().filter(|(name, _)| *name == tag);
            let rows = entries.next().map(|entry| entry.1);
            ensure!(entries.next().is_none(), "强化表重复 {tag}");
            Ok(rows)
        };
        let one = |tag| optional(tag)?.with_context(|| format!("强化表缺少 {tag}"));
        let mut normal = fields.windows(3).filter_map(|fields| match fields {
            [
                ("[table]", []),
                ("[table type]", [name, rows @ ..]),
                ("[/table]", []),
            ] if name.kind == 6 && name.text.as_deref() == Some(table) => Some(rows),
            _ => None,
        });
        let raw = normal.next().context("缺少普通强化表")?;
        ensure!(normal.next().is_none(), "普通强化表重复");
        let (rows, tail) = raw.as_chunks::<24>();
        ensure!(tail.is_empty() && !rows.is_empty(), "普通强化表行宽无效");
        let mut stages = Vec::new();
        for row in rows.iter().take(31) {
            let failure = [int(&row[8])?, int(&row[9])?];
            let penalty = |kind, loss| match int(&row[kind])? {
                1 => Ok(Penalty::Keep),
                2 if table == "amplify" => Ok(Penalty::Lose(u8::try_from(int(&row[loss])?)?)),
                2 => Ok(Penalty::Lose(0)),
                3 => Ok(Penalty::Destroy),
                _ => anyhow::bail!("普通打造失败类型无效"),
            };
            ensure!(failure.iter().all(|&weight| weight <= 100000), "普通打造概率无效");
            let material = int(&row[14])?;
            let count = int(&row[15])?;
            ensure!(material > 0 && count > 0, "普通强化材料无效");
            stages.push(Stage {
                material,
                count,
                failure,
                penalties: [penalty(10, 11)?, penalty(12, 13)?],
            });
        }
        let raw_levels = if table == "normal" {
            one("[cost weight by upgrade level]")?
        } else {
            optional("[cost weight by upgrade level]")?.unwrap_or_default()
        };
        let mut levels = BTreeMap::new();
        let (rows, tail) = raw_levels.as_chunks::<5>();
        ensure!(tail.is_empty(), "雾神版本强化等级费用行需要五个字段");
        for [level, weapon, other, safe_weapon, safe_other] in rows {
            let level = u8::try_from(int(level)?)?;
            let factors = [factor(weapon)?, factor(other)?];
            for extra in [safe_weapon, safe_other] {
                factor(extra)?;
            }
            ensure!(
                levels.insert(level, factors).is_none(),
                "强化等级费用行重复"
            );
        }
        let integers = |tag| one(tag)?.iter().map(int).collect::<Result<Vec<_>>>();
        let factors = |tag| one(tag)?.iter().map(factor).collect::<Result<Vec<_>>>();
        let limits = |tag| -> Result<BTreeMap<usize, u8>> {
            let mut limits = BTreeMap::new();
            let (rows, tail) = optional(tag)?.unwrap_or_default().as_chunks::<2>();
            ensure!(tail.is_empty(), "增幅稀有度限制行宽无效");
            for [name, level] in rows {
                let rarity = match (name.kind, name.text.as_deref()) {
                    (6, Some("common")) => 0,
                    (6, Some("uncommon")) => 1,
                    _ => anyhow::bail!("增幅稀有度限制无效"),
                };
                if level.kind == 0 && level.value == -1 {
                    continue;
                }
                ensure!(limits.insert(rarity, u8::try_from(int(level)?)?).is_none(), "增幅稀有度限制重复");
            }
            Ok(limits)
        };
        Ok(Self {
            stages,
            costs: integers("[cost]")?,
            modern_costs: integers("[cost 100lv]")?,
            types: factors("[type]")?,
            rarity: factors("[cost weights by rarity]")?,
            modern_rarity: factors("[cost weights by rarity 100lv]")?,
            levels,
            destroy_levels: if table == "amplify" { limits("[destroy level by rarity]")? } else { BTreeMap::new() },
            maximum_levels: if table == "amplify" { limits("[max upgrade level by rarity]")? } else { BTreeMap::new() },
        })
    }

    pub fn quote(&self, item: &ItemDefinition, rank: u8, discounts: [f32; 2]) -> Result<Quote> {
        ensure!(!item.reinforcement_blocked, "此装备不能强化");
        let quote = self.quote_enhancement(item, rank, discounts)?;
        ensure!(quote.penalty == Penalty::Keep, "该强化档位需要降级或保护流程");
        Ok(quote)
    }

    pub fn quote_enhancement(&self, item: &ItemDefinition, rank: u8, discounts: [f32; 2]) -> Result<Quote> {
        let kind = match item.equipment_slot {
            Some(slot @ (0 | 2..=11)) => usize::from(slot),
            Some(13) => 12,
            _ => anyhow::bail!("目标不支持普通强化"),
        };
        ensure!(item.minimum_level <= 110, "超出普通强化装备等级范围");
        let rarity = usize::from(item.enhancement_fame_rarity.context("缺少强化装备稀有度")?);
        let grade = usize::from(item.enhancement_grade.context("缺少普通强化装备品级")?);
        ensure!(self.maximum_levels.get(&rarity).is_none_or(|&maximum| rank < maximum), "装备已到增幅上限");
        let stage = self
            .stages
            .get(usize::from(rank))
            .context("强化已到可用等级上限")?;
        let side = usize::from(kind != 0);
        let penalty = if self.destroy_levels.get(&rarity).is_some_and(|&threshold| rank >= threshold) {
            Penalty::Destroy
        } else {
            stage.penalties[side]
        };
        let (cost, rarity) = if item.minimum_level >= 96 {
            (
                self.modern_costs.get(usize::from(item.minimum_level - 96)),
                self.modern_rarity.get(rarity),
            )
        } else {
            (self.costs.get(grade), self.rarity.get(rarity))
        };
        let kind_factor = *self.types.get(kind).context("缺少装备种类费用倍率")?;
        let mut gold = round(*cost.context("缺少装备强化费用")? as f32 * kind_factor)?;
        gold = round(gold as f32 * rarity.context("缺少稀有度费用倍率")?)?;
        if let Some(level) = self.levels.get(&rank.min(18)) {
            gold = round(gold as f32 * level[side])?;
        }
        for discount in discounts {
            let amount = discount * 0.01f32 * gold as f32;
            ensure!(
                amount >= 0.0 && amount <= gold as f32,
                "装备强化折扣超出范围"
            );
            gold = (gold as f32 - amount) as u32;
        }
        Ok(Quote {
            gold,
            material: stage.material,
            count: stage.count,
            success: 100000 - stage.failure[side],
            penalty,
        })
    }
}

fn int(token: &Token) -> Result<u32> {
    ensure!(token.kind == 0 && token.value >= 0, "强化表需要非负整数");
    Ok(token.value as u32)
}

pub(crate) fn factor(token: &Token) -> Result<f32> {
    let value = match token.kind {
        0 => token.value as f32,
        2 => f32::from_bits(token.value as u32),
        _ => anyhow::bail!("强化表需要费用倍率"),
    };
    ensure!(value.is_finite() && value >= 0.0, "强化费用倍率无效");
    Ok(value)
}

fn round(value: f32) -> Result<u32> {
    let value = value + 0.5;
    ensure!(
        value.is_finite() && value >= 0.0 && value < i32::MAX as f32,
        "强化费用超出范围"
    );
    Ok(value as u32)
}

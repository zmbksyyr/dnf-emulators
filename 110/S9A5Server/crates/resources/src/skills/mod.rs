use crate::pvf::{script::{ScriptSource, number, sections, tag, vals}, tokens::resource_path};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Skill {
    #[serde(default)]
    pub command: Vec<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub command_customizing: Option<bool>,
    pub id: u16,
    pub passive: bool,
    pub fixed: bool,
    pub tp: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub offer_skill_guide: bool,
    pub required: i32,
    pub step: i32,
    pub max: i32,
    pub grow: Vec<i32>,
    pub awake: Vec<i32>,
    pub fitness: Vec<i32>,
    pub second: Vec<i32>,
    pub prices: Vec<i32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub discount_quest: Option<u16>,
    pub discounts: Vec<i32>,
    pub needs: Vec<(u16, u8)>,
}
impl Skill {
    pub fn can_customize_command(&self) -> bool {
        !self.passive && !self.tp
            && self.command_customizing.unwrap_or(!self.command.is_empty())
    }

    pub fn limit(&self, g: u8, s: u8) -> i32 {
        let base = if !self.grow.is_empty() {
            *self.grow.get(g as usize).unwrap_or(&0)
        } else if self.fitness.contains(&(g as i32))
            || self.fitness.is_empty() && self.awake.is_empty()
        {
            self.max
        } else {
            0
        };
        let extra = if s == 0 {
            0
        } else {
            *self
                .awake
                .get((s as usize - 1) * 6 + g as usize)
                .unwrap_or(&0)
        };
        base.max(extra).min(self.max)
    }
    pub fn price(&self, rank: u8, eligible: bool) -> Result<i32> {
        ensure!(rank > 0, "invalid rank");
        let i = usize::from(rank - 1);
        let price = *self
            .prices
            .get(i)
            .or(self.prices.last())
            .context("missing skill price")?;
        let discount = if !self.tp && eligible {
            self.discounts
                .get(i)
                .or(self.discounts.last())
                .copied()
                .unwrap_or(0)
        } else {
            0
        };
        ensure!(discount >= 0, "技能 SP 减免不能为负");
        Ok(price.saturating_sub(discount).max(0))
    }
}

/// 自定义操作指令沿用原生方向键、持续方向及最后一个动作键。
pub fn valid_command_keys(keys: &[u8]) -> bool {
    let Some((&last, directions)) = keys.split_last() else { return true };
    keys.len() <= 5
        && matches!(last, 4 | 5 | 6 | 8)
        && !(directions.is_empty() && matches!(last, 5 | 6))
        && directions.iter().all(|&key| matches!(key, 0..=3 | 9..=12))
}

fn command_keys(source: &impl ScriptSource, text: &str) -> Vec<u8> {
    let mut keys = Vec::new();
    for (index, token) in text.split_whitespace().enumerate() {
        let Some((ty, value)) = token.trim_matches(['{', '}']).split_once(",value:") else {
            return vec![];
        };
        let Some(symbol) = value
            .parse()
            .ok()
            .and_then(|value| source.command_symbol(value))
        else {
            return vec![];
        };
        if index % 2 == 0 {
            if ty != "type:5" {
                return vec![];
            }
            keys.push(match symbol.as_str() {
                "(UP)" => 0,
                "(DOWN)" => 1,
                "(LEFT)" => 2,
                "(RIGHT)" => 3,
                "(SKILL)" => 4,
                "(ATTACK)" => 5,
                "(JUMP)" => 6,
                "(BUFF)" => 8,
                _ => return vec![],
            });
        } else {
            if ty != "type:7" {
                return vec![];
            }
            match symbol.as_str() {
                "," => {}
                "&" if keys.last().is_some_and(|k| *k < 4) => *keys.last_mut().unwrap() += 9,
                _ => return vec![],
            }
        }
    }
    if keys.len() > 5
        || !matches!(keys.last(), Some(4 | 5 | 6 | 8))
        || matches!(keys.as_slice(), [5 | 6])
    {
        return vec![];
    }
    keys
}

pub(crate) fn skill_paths(list: &str) -> Result<Vec<(u16, String)>> {
    let parts: Vec<_> = list.split('`').collect();
    parts
        .as_chunks::<2>()
        .0
        .iter()
        .map(|[code, path]| {
            let id = code
                .split_whitespace()
                .last()
                .context("缺少技能编号")?
                .parse()?;
            Ok((id, resource_path("skill", path)))
        })
        .collect()
}

fn sp_discount(rows: &[(String, String)]) -> Result<(Option<u16>, Vec<i32>)> {
    let mut definitions = rows.iter().filter(|(key, _)| key == "[sp discount quest]");
    let Some((_, value)) = definitions.next() else {
        return Ok((None, vec![]));
    };
    // 部分技能重复声明同一项，既不叠加减免，也不把冲突条件当作等价。
    ensure!(
        definitions.all(|(_, other)| other.split_whitespace().eq(value.split_whitespace())),
        "SP 折扣任务定义冲突"
    );
    // 首项是任务编号，不能跳过无效字段后将减免额当作编号。
    let mut fields = value.split_whitespace();
    let quest = fields
        .next()
        .context("缺少 SP 折扣任务编号")?
        .parse::<u16>()?;
    ensure!((1..40000).contains(&quest), "SP 折扣任务编号越界");
    let amounts = fields.map(str::parse).collect::<Result<Vec<i32>, _>>()?;
    ensure!(
        !amounts.is_empty() && amounts.iter().all(|&n| n >= 0),
        "无效的 SP 减免额"
    );
    Ok((Some(quest), amounts))
}

pub(crate) fn load(source: &mut impl ScriptSource, skill_list: &str) -> Result<BTreeMap<u16, Skill>> {
    let mut skills = BTreeMap::new();
    for (id, path) in source.skill_paths(skill_list)? {
        let rows = sections(&source.text(&path)?);
        let mut closed = String::new();
        let ordinary: Vec<_> = rows
            .into_iter()
            .filter(|(key, _)| {
                if key == &closed {
                    closed.clear();
                    return false;
                }
                if !closed.is_empty() {
                    return false;
                }
                if matches!(
                    key.as_str(),
                    "[dungeon]" | "[pvp]" | "[dnfaos]" | "[arad royal rumble]"
                ) {
                    closed = format!("[/{}", &key[1..]);
                    return false;
                }
                true
            })
            .collect();
        let rows = ordinary.as_slice();
        let ints = |key| vals(tag(rows, key));
        let tp = number(rows, "[feature skill type]", 0) != 0;
        let (discount_quest, discounts) = sp_discount(rows)
            .with_context(|| format!("技能 {id} 的 SP 折扣定义无效，来源 {path}"))?;
        let mut guides = rows.iter().filter(|(key, _)| key == "[offer skill guide]");
        let offer_skill_guide = guides.next().is_some_and(|(_, value)| value.trim().is_empty())
            && guides.next().is_none();
        let passive = tag(rows, "[type]").eq_ignore_ascii_case("`[passive]`");
        let command_customizing = number(rows, "[command customizing]", 1) == 1 && !passive;
        let skill = Skill {
            command: if command_customizing {
                command_keys(source, tag(rows, "[command]"))
            } else {
                vec![]
            },
            command_customizing: Some(command_customizing),
            id,
            passive,
            fixed: rows.iter().any(|r| r.0 == "[fixed level skill]"),
            tp,
            offer_skill_guide,
            required: number(rows, "[required level]", 1),
            step: number(rows, "[required level range]", 0),
            max: number(rows, "[maximum level]", 1),
            grow: ints("[growtype maximum level]"),
            awake: ints("[awakening maximum level]"),
            fitness: ints("[skill fitness growtype]"),
            second: ints("[skill fitness second growtype]"),
            prices: ints(if tp {
                "[special purchase cost]"
            } else {
                "[purchase cost]"
            }),
            discount_quest,
            discounts,
            needs: ints("[pre required skill]")
                .as_chunks::<2>()
                .0
                .iter()
                .map(|v| (v[0] as u16, v[1] as u8))
                .collect(),
        };
        skills.insert(id, skill);
    }
    Ok(skills)
}

#[cfg(test)]
mod tests;

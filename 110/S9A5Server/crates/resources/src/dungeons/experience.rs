use crate::{
    pvf::tokens::sections,
    pvf::{Archive, Token},
    quests,
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

const PARAMETERS: &str = "etc/(r)serverparameter.etc";
const MONSTER_TABLE: &str = "monster/monsterexp.tbl";
const WEIGHT: &str = "[experience increasing point]";

pub struct MonsterExperience {
    base: BTreeMap<i32, u32>,
    normal_rate: f64,
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum MonsterRank {
    Normal,
    Named,
    Champion,
    Boss,
}

pub(super) struct MonsterExperienceRoute<'a> {
    rules: &'a MonsterExperience,
    rank_rates: [f64; 4],
}

impl MonsterExperience {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains(MONSTER_TABLE)? || !archive.contains(PARAMETERS)? {
            return Ok(None);
        }
        let tokens = archive.read_tokens(PARAMETERS)?;
        let fields: BTreeMap<_, _> = sections(&tokens).collect();
        let (Some([difficulty, ..]), Some([monster])) = (
            fields.get("[dungeon difficulty exp bonusrate]").copied(),
            fields.get("[monster exp bonusrate]").copied(),
        ) else {
            return Ok(None);
        };
        let normal_rate = factor(difficulty).filter(|rate| *rate >= 0.0)
            .context("怪物经验的普通难度倍率无效")?
            * factor(monster).filter(|rate| *rate >= 0.0).context("全局怪物经验倍率无效")?;
        let table = archive.read_tokens(MONSTER_TABLE)?;
        let (rows, rest) = table.as_chunks::<2>();
        ensure!(!rows.is_empty() && rest.is_empty(), "怪物经验表行不完整");
        let mut base = BTreeMap::new();
        for [level, experience] in rows {
            ensure!(level.kind == 0 && level.value > 0 && experience.kind == 0 && experience.value >= 0,
                "怪物经验表等级或经验无效");
            ensure!(base.insert(level.value, experience.value as u32).is_none(), "怪物经验表等级重复");
        }
        Ok(Some(Self { base, normal_rate }))
    }

    pub(super) fn route<'a>(
        &'a self, header: &[(&str, &[Token])], maze: &[(&str, &[Token])], story: bool,
    ) -> Result<Option<MonsterExperienceRoute<'a>>> {
        let no_experience = header.iter().chain(maze)
            .any(|(tag, _)| matches!(*tag, "[no experience monster and result]" | "[disable exp]"));
        if no_experience {
            return Ok(None);
        }
        let mut rank_rates = [1.0; 4];
        let mut story_rate = 1.0;
        let mut in_story_mode = false;
        let mut in_monster_rate = false;
        for &(tag, values) in header {
            match tag {
                "[story mode]" => in_story_mode = true,
                "[/story mode]" => in_story_mode = false,
                "[increase exp rate]" if story && in_story_mode => story_rate = percent(values)?,
                "[monster exp rate]" => in_monster_rate = true,
                "[/monster exp rate]" => in_monster_rate = false,
                "[NORMAL]" | "[NAMED]" | "[CHAMPION]" | "[BOSS]"
                    if in_monster_rate && (story || !in_story_mode) => {
                    let rank = match tag {
                        "[NAMED]" => MonsterRank::Named,
                        "[CHAMPION]" => MonsterRank::Champion,
                        "[BOSS]" => MonsterRank::Boss,
                        _ => MonsterRank::Normal,
                    };
                    rank_rates[rank as usize] = percent(values)?;
                }
                _ => (),
            }
        }
        Ok(Some(MonsterExperienceRoute { rules: self, rank_rates: rank_rates.map(|rate| rate * story_rate) }))
    }
}

impl MonsterExperienceRoute<'_> {
    pub(super) fn amount(&self, level: u8, rank: MonsterRank) -> Result<u32> {
        let base = *self.rules.base.get(&i32::from(level)).with_context(|| format!("缺少 {level} 级怪物经验"))?;
        // Match the declared PVF rates. Level-gap and party calculations still need verification.
        let amount = (f64::from(base) * self.rules.normal_rate * self.rank_rates[rank as usize]).floor();
        ensure!(amount <= f64::from(u32::MAX), "怪物经验超出奖励范围");
        Ok(amount as u32)
    }
}

fn percent(values: &[Token]) -> Result<f64> {
    let (rows, rest) = values.as_chunks::<2>();
    let [normal, ..] = rows else { anyhow::bail!("副本怪物经验百分比字段无效") };
    ensure!(rest.is_empty() && rows.iter().all(|[rate, increment]| {
        rate.kind == 0 && rate.value >= 0 && increment.kind == 0 && increment.value == 0
    }),
        "副本怪物经验百分比配置超出已核实格式");
    Ok(f64::from(normal[0].value) / 100.0)
}

#[test]
fn champion_experience_uses_its_own_rate_and_default() -> Result<()> {
    let table = MonsterExperience { base: BTreeMap::from([(8, 100)]), normal_rate: 1.0 };
    let percent = |value| [value, 0].map(|value| Token { kind: 0, value, text: None });
    let fields: [(&str, &[Token]); 5] = [
        ("[monster exp rate]", &[]),
        ("[NORMAL]", &percent(75)),
        ("[NAMED]", &percent(125)),
        ("[BOSS]", &percent(200)),
        ("[CHAMPION]", &percent(150)),
    ];
    let route = table.route(&fields[..4], &[], false)?.unwrap();
    assert_eq!(route.amount(8, MonsterRank::Champion)?, 100);
    let route = table.route(&fields, &[], false)?.unwrap();
    assert_eq!(route.amount(8, MonsterRank::Normal)?, 75);
    assert_eq!(route.amount(8, MonsterRank::Named)?, 125);
    assert_eq!(route.amount(8, MonsterRank::Champion)?, 150);
    assert_eq!(route.amount(8, MonsterRank::Boss)?, 200);
    Ok(())
}

pub struct ClearExperience {
    base: BTreeMap<u8, u32>,
    rates: Vec<f64>,
    weights: BTreeMap<u32, f64>,
}

impl ClearExperience {
    pub fn load(archive: &mut Archive, quests: &quests::Catalog) -> Result<Option<Self>> {
        if !archive.contains(PARAMETERS)? {
            return Ok(None);
        }
        let tokens = archive.read_tokens(PARAMETERS)?;
        let fields: BTreeMap<_, _> = sections(&tokens).collect();
        let (Some(difficulties), Some(clear)) = (
            fields.get("[dungeon difficulty exp bonusrate]"),
            fields.get("[clear exp bonusrate]"),
        ) else {
            return Ok(None);
        };
        ensure!(!difficulties.is_empty(), "副本经验缺少普通难度倍率");
        let [clear] = *clear else {
            anyhow::bail!("副本经验缺少通关倍率")
        };
        let clear_rate = factor(clear)
            .filter(|rate| *rate >= 0.0)
            .context("副本通关经验倍率无效")?;
        let rates = difficulties.iter().map(|token| {
            factor(token).filter(|rate| *rate >= 0.0).map(|v| v * clear_rate)
                .context("副本难度经验倍率无效")
        }).collect::<Result<_>>()?;
        let (rows, rest) = fields
            .get(WEIGHT)
            .copied()
            .unwrap_or_default()
            .as_chunks::<2>();
        ensure!(rest.is_empty(), "副本全局经验权重缺少倍率");
        let mut weights = BTreeMap::new();
        for [dungeon, rate] in rows {
            ensure!(
                dungeon.kind == 0 && dungeon.value > 0,
                "副本全局经验权重编号无效"
            );
            weights.insert(
                dungeon.value as u32,
                factor(rate)
                    .filter(|rate| *rate >= 0.0)
                    .context("副本全局经验权重倍率无效")?,
            );
        }
        let base = (1..=u8::MAX)
            .filter_map(|level| quests.base_experience(level).map(|exp| (level, exp)))
            .collect();
        Ok(Some(Self {
            base,
            rates,
            weights,
        }))
    }

    pub(super) fn amounts(&self, dungeon: u32, basis: u8, header: &[(&str, &[Token])]) -> [u32; 5] {
        let mut declarations = header
            .iter()
            .filter_map(|(tag, values)| (*tag == WEIGHT).then_some(*values));
        let explicit = match declarations.next() {
            None => None,
            Some([value]) if declarations.next().is_none() => match factor(value) {
                Some(value) => Some(value).filter(|value| *value >= 0.0),
                None => return [0; 5],
            },
            _ => return [0; 5],
        };
        let weight = explicit
            .or_else(|| self.weights.get(&dungeon).copied())
            .unwrap_or(1.0);
        let base = f64::from(self.base.get(&basis).copied().unwrap_or_default());
        std::array::from_fn(|i| {
            let value = (base * self.rates.get(i).copied().unwrap_or_default() * weight).floor();
            if value <= f64::from(u32::MAX) { value as u32 } else { 0 }
        })
    }
}

pub(super) fn factor(token: &Token) -> Option<f64> {
    let value = match token.kind {
        0 => f64::from(token.value),
        2 => f32::from_bits(token.value as u32)
            .to_string()
            .parse()
            .ok()?,
        _ => return None,
    };
    value.is_finite().then_some(value)
}

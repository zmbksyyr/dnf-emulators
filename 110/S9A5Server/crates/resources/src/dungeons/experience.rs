use crate::{
    pvf::tokens::sections,
    pvf::{Archive, Token},
    quests,
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

#[cfg(test)]
mod penalty;

const PARAMETERS: &str = "etc/(r)serverparameter.etc";
const MONSTER_TABLE: &str = "monster/monsterexp.tbl";
const WEIGHT: &str = "[experience increasing point]";

// 仅在倍率能由整数基点原样还原时转整数，不能把更细的资源倍率近似到相邻基点。
fn rate_product(left: f64, right: f64) -> Option<u64> {
    let points = |rate: f64| {
        let bp = (rate * 10_000.0).round() as u32;
        (f64::from(bp) / 10_000.0 == rate).then_some(u64::from(bp))
    };
    points(left)?.checked_mul(points(right)?)
}

fn combine_rates(left: f64, right: f64) -> f64 {
    if let Some(product) = rate_product(left, right)
        && product.is_multiple_of(10_000)
        && let Ok(bp) = u32::try_from(product / 10_000)
    {
        return f64::from(bp) / 10_000.0;
    }
    left * right
}

fn scaled_experience(base: u32, rate: f64, weight: f64) -> Option<u32> {
    if let Some(product) = rate_product(rate, weight) {
        let total = u128::from(base).checked_mul(u128::from(product))?;
        return u32::try_from(total / 100_000_000).ok();
    }
    let value = (f64::from(base) * rate * weight).floor();
    (value >= 0.0 && value <= f64::from(u32::MAX)).then_some(value as u32)
}

pub struct MonsterExperience {
    base: BTreeMap<i32, u32>,
    rates: Vec<Option<f64>>,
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
    difficulty_rate: f64,
    rank_rates: [f64; 4],
}

impl MonsterExperience {
    pub fn load(archive: &mut Archive) -> Result<Option<Self>> {
        if !archive.contains(MONSTER_TABLE)? || !archive.contains(PARAMETERS)? {
            return Ok(None);
        }
        let tokens = archive.read_tokens(PARAMETERS)?;
        let fields: BTreeMap<_, _> = sections(&tokens).collect();
        let (Some(difficulty), Some([monster])) = (
            fields.get("[dungeon difficulty exp bonusrate]").copied(),
            fields.get("[monster exp bonusrate]").copied(),
        ) else {
            return Ok(None);
        };
        if difficulty.is_empty() {
            return Ok(None);
        }
        let monster = factor(monster).filter(|rate| *rate >= 0.0).context("全局怪物经验倍率无效")?;
        let rates = difficulty.iter().map(|value| {
            factor(value).filter(|rate| *rate >= 0.0).map(|rate| combine_rates(rate, monster))
        }).collect::<Vec<_>>();
        ensure!(rates[0].is_some(), "怪物经验的普通难度倍率无效");
        let table = archive.read_tokens(MONSTER_TABLE)?;
        let (rows, rest) = table.as_chunks::<2>();
        ensure!(!rows.is_empty() && rest.is_empty(), "怪物经验表行不完整");
        let mut base = BTreeMap::new();
        for [level, experience] in rows {
            ensure!(level.kind == 0 && level.value > 0 && experience.kind == 0 && experience.value >= 0,
                "怪物经验表等级或经验无效");
            ensure!(base.insert(level.value, experience.value as u32).is_none(), "怪物经验表等级重复");
        }
        Ok(Some(Self { base, rates }))
    }

    pub(super) fn route<'a>(
        &'a self, header: &[(&str, &[Token])], maze: &[(&str, &[Token])], story: bool, difficulty: u8,
    ) -> Result<Option<MonsterExperienceRoute<'a>>> {
        let no_experience = header.iter().chain(maze)
            .any(|(tag, _)| matches!(*tag, "[no experience monster and result]" | "[disable exp]"));
        if no_experience {
            return Ok(None);
        }
        let difficulty_rate = self.rates.get(usize::from(difficulty)).copied().flatten()
            .context("所选难度的怪物经验倍率无效")?;
        let mut rank_rates = [1.0; 4];
        let mut story_rate = 1.0;
        let mut in_story_mode = false;
        let mut in_monster_rate = false;
        for &(tag, values) in header {
            match tag {
                "[story mode]" => in_story_mode = true,
                "[/story mode]" => in_story_mode = false,
                "[increase exp rate]" if story && in_story_mode => story_rate = percent(values, difficulty)?,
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
                    rank_rates[rank as usize] = percent(values, 0)?;
                }
                _ => (),
            }
        }
        Ok(Some(MonsterExperienceRoute { rules: self, difficulty_rate, rank_rates: rank_rates.map(|rate| combine_rates(rate, story_rate)) }))
    }
}

impl MonsterExperienceRoute<'_> {
    pub(super) fn amount(&self, level: u8, rank: MonsterRank) -> Result<u32> {
        let base = *self.rules.base.get(&i32::from(level)).with_context(|| format!("缺少 {level} 级怪物经验"))?;
        // Match the declared PVF rates. Level-gap and party calculations still need verification.
        scaled_experience(base, self.difficulty_rate, self.rank_rates[rank as usize])
            .context("怪物经验超出奖励范围")
    }
}

fn percent(values: &[Token], difficulty: u8) -> Result<f64> {
    let (rows, rest) = values.as_chunks::<2>();
    let [rate, _] = rows.get(usize::from(difficulty)).context("副本怪物经验百分比缺少选中档位")?;
    ensure!(rest.is_empty() && rows.iter().all(|[rate, increment]| {
        rate.kind == 0 && rate.value >= 0 && increment.kind == 0 && increment.value == 0
    }),
        "副本怪物经验百分比配置超出已核实格式");
    Ok(f64::from(rate.value) / 100.0)
}

#[test]
fn champion_experience_uses_its_own_rate_and_default() -> Result<()> {
    let table = MonsterExperience { base: BTreeMap::from([(8, 100)]), rates: vec![Some(1.0)] };
    let percent = |value| [value, 0].map(|value| Token { kind: 0, value, text: None });
    let fields: [(&str, &[Token]); 5] = [
        ("[monster exp rate]", &[]),
        ("[NORMAL]", &percent(75)),
        ("[NAMED]", &percent(125)),
        ("[BOSS]", &percent(200)),
        ("[CHAMPION]", &percent(150)),
    ];
    let route = table.route(&fields[..4], &[], false, 0)?.unwrap();
    assert_eq!(route.amount(8, MonsterRank::Champion)?, 100);
    let route = table.route(&fields, &[], false, 0)?.unwrap();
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
            factor(token).filter(|rate| *rate >= 0.0).map(|v| combine_rates(v, clear_rate))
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

    pub(super) fn amounts(&self, dungeon: u32, basis: u8, header: &[(&str, &[Token])], story_rates: Option<[u32; 5]>) -> [u32; 5] {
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
        let base = self.base.get(&basis).copied().unwrap_or_default();
        std::array::from_fn(|i| {
            let weight = story_rates.map_or(weight, |rates| combine_rates(weight, f64::from(rates[i]) / 100.0));
            scaled_experience(base, self.rates.get(i).copied().unwrap_or_default(), weight)
                .unwrap_or_default()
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

#[test]
fn solo_experience_floors_once_for_monsters_and_clear_weights() -> Result<()> {
    let number = |value| Token { kind: 0, value, text: None };
    let decimal = |value: f32| Token { kind: 2, value: value.to_bits() as i32, text: None };
    let normal_rate = factor(&decimal(1.3)).unwrap();
    let kills = MonsterExperience {
        base: BTreeMap::from([(1, 500), (2, 499), (3, u32::MAX)]),
        rates: vec![Some(normal_rate), Some(2.0), Some(2.5), None],
    };
    let header: &[(&str, &[Token])] = &[
        ("[monster exp rate]", &[]),
        ("[NORMAL]", &[number(70), number(0)]),
        ("[/monster exp rate]", &[]),
        ("[story mode]", &[]),
        ("[increase exp rate]", &[number(80), number(0)]),
        ("[/story mode]", &[]),
    ];
    let route = kills.route(header, &[], false, 0)?.unwrap();
    // 500 × 1.3 × 70% = 455，直接浮点连乘会得到 454.99999999999994。
    assert_eq!(route.amount(1, MonsterRank::Normal)?, 455);
    assert_eq!(route.amount(2, MonsterRank::Normal)?, 454);
    assert!(route.amount(3, MonsterRank::Boss).is_err());
    for (difficulty, value) in [(1, 700), (2, 875)] {
        let route = kills.route(header, &[], false, difficulty)?.unwrap();
        assert_eq!(route.amount(1, MonsterRank::Normal)?, value);
    }
    assert!(kills.route(header, &[], false, 3).is_err());
    assert!(kills.route(header, &[], false, 4).is_err());
    let story = kills.route(header, &[], true, 0)?.unwrap();
    assert_eq!(story.amount(1, MonsterRank::Normal)?, 364);
    assert!(kills.route(header, &[("[disable exp]", &[])], true, 0)?.is_none());

    let clear = ClearExperience {
        base: BTreeMap::from([(1, 500), (2, u32::MAX)]),
        rates: vec![normal_rate, 2.0],
        weights: BTreeMap::from([(9, factor(&decimal(0.7)).unwrap())]),
    };
    assert_eq!(clear.amounts(9, 1, &[], None), [455, 700, 0, 0, 0]);
    assert_eq!(clear.amounts(9, 1, &[(WEIGHT, &[number(-1)])], None)[0], 455);
    assert_eq!(clear.amounts(9, 1, &[(WEIGHT, &[number(0)])], None), [0; 5]);
    assert_eq!(clear.amounts(9, 1, &[(WEIGHT, &[decimal(0.69999)])], None)[0], 454);
    assert_eq!(clear.amounts(8, 2, &[], None), [0; 5]);
    assert_eq!(scaled_experience(100_000, combine_rates(0.0001, 0.5), 1.0), Some(5));
    assert_eq!(scaled_experience(u32::MAX, 1.0, 1.0), Some(u32::MAX));
    assert_eq!(scaled_experience(10_000, 429_496.7296, 1.0), None);
    assert_eq!(scaled_experience(u32::MAX, 100_000.0, 100_000.0), None);
    Ok(())
}

#[test]
fn seon_story_experience_reads_native_difficulty_percentages() -> Result<()> {
    let num = |value| Token { kind: 0, value, text: None };
    let rows = [100, 0, 70, 0, 60, 0, 52, 0].map(num);
    let header = [("[story mode]", &[][..]), ("[increase exp rate]", &rows[..]), ("[/story mode]", &[])];
    let kills = MonsterExperience { base: BTreeMap::from([(110, 499)]), rates: vec![Some(1.0); 5] };
    for (difficulty, amount) in [499, 349, 299, 259].into_iter().enumerate() {
        let route = kills.route(&header, &[], true, difficulty as u8)?.unwrap();
        assert_eq!(route.amount(110, MonsterRank::Normal)?, amount);
    }
    assert!(kills.route(&header, &[], true, 4).is_err());
    assert_eq!(kills.route(&header, &[], false, 3)?.unwrap().amount(110, MonsterRank::Normal)?, 499);
    let clear = ClearExperience { base: BTreeMap::from([(110, 499)]), rates: vec![1.0; 5], weights: BTreeMap::new() };
    assert_eq!(clear.amounts(100003391, 110, &[], Some([100, 70, 60, 52, 0])), [499, 349, 299, 259, 0]);
    assert_eq!(clear.amounts(100003391, 110, &[], None), [499; 5]);
    Ok(())
}

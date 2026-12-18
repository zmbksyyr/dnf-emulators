use crate::{
    items::{ItemCatalog, ItemDefinition},
    pvf::tokens::{integer, resource_path, sections},
    pvf::Archive,
};
use anyhow::{Context, Result, ensure};
use std::collections::BTreeMap;

#[derive(Default)]
struct Stone {
    template: u32,
    experience: u64,
    costs: [u32; 3],
}

const RATE_SCALE: u32 = 1_000;
const MAX_STONES: u32 = 300;

struct CriticalTier {
    animation: u32,
    weight: u32,
    extra_rate: u32,
}

#[derive(Default)]
struct Critical {
    rate: u32,
    tiers: Vec<CriticalTier>,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct GrowthBonus {
    pub experience: u64,
    pub animation: u32,
    pub super_success: bool,
}

pub struct Rules {
    stones: [Stone; 4],
    materials: [u32; 3],
    limits: BTreeMap<i32, u64>,
    weapon_limits: BTreeMap<i32, u64>,
    critical: Critical,
}

impl Rules {
    pub fn load(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Option<Self>> {
        const PATH: &str = "etc/newrandomoption/newrandomoptiongrowthsystem.cos";
        if !archive.contains(PATH)? {
            return Ok(None);
        }
        let source = archive.read_text(PATH)?;
        let Some((_, table)) = source.split_once("[new growth required materials]") else {
            return Ok(None);
        };
        let (table, _) = table.split_once("[/new growth required materials]")
            .context("成长材料缺少结束字段")?;
        let mut stones = Vec::new();
        let mut stone = None;
        let mut materials = None;
        for line in table.lines().map(str::trim).filter(|line| !line.is_empty()) {
            if line == "[stone]" {
                ensure!(stone.is_none(), "成长石条件重复");
                stone = Some(Stone::default());
            } else if line == "[/stone]" {
                let value = stone.take().context("成长石缺少开始字段")?;
                ensure!(value.template != 0 && value.experience != 0 && value.costs != [0; 3],
                    "成长石缺少编号、经验或费用");
                stones.push(value);
            } else if let Some(raw) = line.strip_prefix("[default material]") {
                ensure!(stone.is_none() && materials.is_none(), "成长费用材料字段重复");
                materials = Some(triple(raw)?);
            } else {
                let value = stone.as_mut().context("成长石字段不在配置块内")?;
                if let Some(raw) = line.strip_prefix("[index]") {
                    ensure!(value.template == 0, "成长石编号重复");
                    value.template = raw.trim().parse()?;
                } else if let Some(raw) = line.strip_prefix("[exp]") {
                    ensure!(value.experience == 0, "成长石经验重复");
                    value.experience = raw.trim().parse()?;
                } else if let Some(raw) = line.strip_prefix("[material count]") {
                    ensure!(value.costs == [0; 3], "成长石费用重复");
                    value.costs = triple(raw)?;
                } else {
                    anyhow::bail!("未识别的成长石字段 {line}");
                }
            }
        }
        ensure!(stone.is_none(), "成长石缺少结束字段");
        let stones: [Stone; 4] = stones.try_into().map_err(|_| anyhow::anyhow!("雾神版本成长石须有四种"))?;
        let materials = materials.context("缺少成长费用材料")?;
        let list = archive.shared_list("list/stackable.lst")?;
        let mut paths = BTreeMap::new();
        for template in stones.iter().map(|stone| stone.template).chain(materials).filter(|&id| id != 0) {
            let path = list.get(&i32::try_from(template)?).context("成长道具未登记")?;
            ensure!(paths.insert(template, resource_path("stackable", path)).is_none(), "成长道具重复");
        }
        items.prepare_drop_materials(archive, &paths)?;
        for &id in paths.keys() {
            ensure!(items.get(id)?.client_material == Some(id), "成长道具无法投影至背包");
        }

        let levels = archive.read_tokens("etc/newrandomoption/randomoptionleveldesign.etc")?;
        let mut limits = BTreeMap::new();
        let mut weapon_limits = BTreeMap::new();
        for (tag, row) in sections(&levels) {
            match tag {
                "[random option limit exp]" => {
                    let (entries, tail) = row.as_chunks::<2>();
                    ensure!(tail.is_empty(), "装备成长上限格式无效");
                    for [group, cap] in entries {
                        let group = integer(Some(group)).context("装备成长上限分组无效")?;
                        let cap = u64::try_from(integer(Some(cap)).context("装备成长上限无效")?)?;
                        ensure!(cap > 0 && limits.insert(group, cap).is_none(), "装备成长上限重复或无效");
                    }
                }
                "[equip random option limit exp]" => {
                    let (entries, tail) = row.as_chunks::<3>();
                    ensure!(tail.is_empty(), "装备部位成长上限格式无效");
                    for [group, part, cap] in entries {
                        ensure!(part.text.as_deref() == Some("weapon"), "装备成长部位上限尚未识别");
                        let group = integer(Some(group)).context("武器成长上限分组无效")?;
                        let cap = u64::try_from(integer(Some(cap)).context("武器成长上限无效")?)?;
                        ensure!(cap > 0 && weapon_limits.insert(group, cap).is_none(), "武器成长上限重复或无效");
                    }
                }
                _ => {}
            }
        }
        ensure!(limits.contains_key(&0) && limits.contains_key(&110), "缺少雾神版本装备经验上限");
        let critical = Critical::parse(&source)?;
        Ok(Some(Self { stones, materials, limits, weapon_limits, critical }))
    }

    pub fn limit(&self, gear: &ItemDefinition) -> Result<u64> {
        ensure!(gear.minimum_level >= 105 && gear.has_growth_options(), "该装备没有雾神版本成长词条");
        let group = if gear.minimum_level >= 110 { 110 } else { 0 };
        let weapon = gear.equipment_slot == Some(0);
        if weapon && let Some(&cap) = self.weapon_limits.get(&group) {
            return Ok(cap);
        }
        self.limits.get(&group).copied().context("缺少装备经验上限")
    }

    pub fn quote(&self, counts: [u32; 4]) -> Result<(u64, Vec<(u32, u32)>)> {
        ensure!(counts.iter().all(|&count| count <= MAX_STONES), "成长石选择数量超限");
        let mut experience = 0u64;
        let mut cost = Vec::new();
        for (stone, count) in self.stones.iter().zip(counts).filter(|&(_, count)| count != 0) {
            experience = experience.checked_add(stone.experience.checked_mul(u64::from(count))
                .context("成长经验溢出")?).context("成长经验溢出")?;
            cost.push((stone.template, count));
            for (template, units) in self.materials.into_iter().zip(stone.costs).filter(|&(_, units)| units != 0) {
                cost.push((template, units.checked_mul(count).context("成长费用溢出")?));
            }
        }
        ensure!(experience > 0, "没有选择成长石");
        Ok((experience, cost))
    }

    pub fn critical_bonus(&self, counts: [u32; 4], draw: impl FnMut(u32) -> Result<u32>) -> Result<GrowthBonus> {
        ensure!(counts.iter().all(|&count| count <= MAX_STONES), "成长石选择数量超限");
        self.critical.roll(&self.stones, counts, draw)
    }
}

impl Critical {
    fn parse(source: &str) -> Result<Self> {
        let Some(rate) = source.lines().map(str::trim)
            .find_map(|line| line.strip_prefix("[great success probability]")) else {
            return Ok(Self::default());
        };
        let rate: u32 = rate.trim().parse()?;
        ensure!(rate <= RATE_SCALE, "装备成长大成功概率无效");
        if rate == 0 { return Ok(Self::default()); }
        let (_, detail) = source.split_once("[detail great success probability]")
            .context("缺少装备成长大成功倍率表")?;
        let (detail, _) = detail.split_once("[/detail great success probability]")
            .context("缺少装备成长大成功倍率表结束字段")?;
        let mut tiers = Vec::new();
        let mut weight_sum = 0u32;
        for line in detail.lines().map(str::trim).filter(|line| !line.is_empty()) {
            let fields = line.split_ascii_whitespace().map(str::parse)
                .collect::<std::result::Result<Vec<u32>, _>>()?;
            let [animation, weight, extra_rate, _parameter] = fields.as_slice() else {
                anyhow::bail!("装备成长大成功倍率行无效");
            };
            ensure!(*animation > 0 && *weight > 0 && *extra_rate > 0
                && !tiers.iter().any(|tier: &CriticalTier| tier.animation == *animation), "装备成长大成功档位无效");
            weight_sum = weight_sum.checked_add(*weight).context("装备成长大成功权重溢出")?;
            tiers.push(CriticalTier { animation: *animation, weight: *weight, extra_rate: *extra_rate });
        }
        ensure!(weight_sum == RATE_SCALE, "装备成长大成功权重合计无效");
        Ok(Self { rate, tiers })
    }

    fn roll(&self, stones: &[Stone; 4], counts: [u32; 4], mut draw: impl FnMut(u32) -> Result<u32>) -> Result<GrowthBonus> {
        let mut bonus = GrowthBonus::default();
        if self.rate == 0 { return Ok(bonus); }
        for (kind, (stone, count)) in stones.iter().zip(counts).enumerate() {
            for _ in 0..count {
                let roll = draw(RATE_SCALE)?;
                ensure!(roll < RATE_SCALE, "装备成长概率抽样越界");
                if roll >= self.rate { continue; }
                let mut weight = draw(RATE_SCALE)?;
                ensure!(weight < RATE_SCALE, "装备成长倍率抽样越界");
                let tier = self.tiers.iter().find(|tier| {
                    if weight < tier.weight { return true; }
                    weight -= tier.weight;
                    false
                }).context("装备成长大成功档位不存在")?;
                let extra = stone.experience.checked_mul(u64::from(tier.extra_rate))
                    .context("装备成长大成功经验溢出")? / u64::from(RATE_SCALE);
                bonus.experience = bonus.experience.checked_add(extra).context("装备成长大成功经验溢出")?;
                bonus.animation = bonus.animation.max(tier.animation);
                bonus.super_success |= kind >= 2 && tier.animation >= 3;
            }
        }
        Ok(bonus)
    }
}

fn triple(value: &str) -> Result<[u32; 3]> {
    let values = value.split_ascii_whitespace().map(str::parse).collect::<std::result::Result<Vec<_>, _>>()?;
    values.try_into().map_err(|_| anyhow::anyhow!("成长材料行须有三列"))
}

#[test]
fn critical_growth_rolls_each_stone_and_reports_the_highest_tier() -> Result<()> {
    let critical = Critical::parse("[great success probability] 50\n\
        [growth item great success probability] 100\n\
        [detail great success probability]\n1 700 1000 1\n2 200 4000 1\n3 100 9000 1\n[/detail great success probability]")?;
    let stones = [500, 20_000, 500_000, 3_000_000].map(|experience| Stone {
        experience, ..Default::default()
    });
    let mut draws = [50, 49, 699, 0, 700, 0, 900].into_iter();
    assert_eq!(critical.roll(&stones, [1; 4], |_| Ok(draws.next().unwrap()))?, GrowthBonus {
        experience: 29_020_000, animation: 3, super_success: true,
    });
    assert!(draws.next().is_none());

    let mut draws = [0, 999, 60].into_iter();
    assert_eq!(critical.roll(&stones, [1, 0, 1, 0], |_| Ok(draws.next().unwrap()))?, GrowthBonus {
        experience: 4_500, animation: 3, super_success: false,
    });
    Ok(())
}

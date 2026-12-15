use super::{Monster, MonsterExperienceRoute, MonsterRank, resource_path, sections, word};
use crate::{
    items::{BagPage, ItemCatalog},
    pvf::{Archive, Token},
    dungeons::{OBJECT_REWARD_SCALE, ObjectReward},
};
use anyhow::{Context, Result, bail, ensure};
use std::collections::{BTreeMap, BTreeSet};

const REWARDS: &str = "[special passive object item]";

#[derive(Default)]
pub(super) struct Preparation {
    passives: BTreeSet<i32>,
    consumables: Option<BTreeMap<u32, u32>>,
}

impl Preparation {
    fn consumable(&mut self, items: &ItemCatalog, client: u32) -> Option<u32> {
        // Drop preparation only adds materials and quest items. Preserve the first matching template.
        let index = self.consumables.get_or_insert_with(|| {
            let mut index = BTreeMap::new();
            for item in items.definitions() {
                if let (Some(id), Some(BagPage::Consumables)) = (item.client_material, item.bag_page) {
                    index.entry(id).or_insert(item.template);
                }
            }
            index
        });
        index.get(&client).copied()
    }
}

pub(super) struct Pools<'a>(Option<&'a [Token]>);

impl<'a> Pools<'a> {
    pub fn new(maze: &[(&str, &'a [Token])], dungeon: &[(&str, &'a [Token])]) -> Self {
        let mut local = maze.iter().filter(|(tag, _)| *tag == REWARDS);
        if let Some((_, pool)) = local.next() {
            return Self(local.next().is_none().then_some(pool));
        }
        let mut shared = dungeon.iter().filter(|(tag, _)| *tag == REWARDS);
        Self(
            shared
                .next()
                .and_then(|(_, table)| shared.all(|(_, other)| other == table).then_some(*table)),
        )
    }

    fn pool(&self, group: i32, items: &ItemCatalog, prep: &mut Preparation) -> Result<Vec<(u32, u32)>> {
        let mut table = self.0.context("副本缺少可确定的场景物品组")?;
        let mut found = None;
        while !table.is_empty() {
            let [id, level, count, tail @ ..] = table else {
                bail!("场景物品组字段不全")
            };
            let [id, level, count] = [id, level, count].map(integer);
            let count = usize::try_from(count?)?;
            let (rows, remainder) = tail
                .split_at_checked(count.checked_mul(2).context("场景物品组过大")?)
                .context("场景物品组长度无效")?;
            table = remainder;
            if id? != group {
                continue;
            }
            ensure!(
                found.is_none() && (level? == -1 || rows.is_empty()),
                "场景物品组含未支持的等级或重复条件"
            );
            let grants = rows
                .as_chunks::<2>()
                .0
                .iter()
                .map(|[template, weight]| {
                    let client = u32::try_from(integer(template)?)?;
                    let template = prep.consumable(items, client)
                        .with_context(|| format!("场景物品 {client} 不能作为已支持的消耗品掉落"))?;
                    let weight = u32::try_from(integer(weight)?)?;
                    ensure!(
                        (1..=OBJECT_REWARD_SCALE).contains(&weight),
                        "场景物品权重无效"
                    );
                    Ok((template, weight))
                })
                .collect::<Result<Vec<_>>>()?;
            ensure!(
                grants
                    .iter()
                    .map(|&(_, weight)| u64::from(weight))
                    .sum::<u64>()
                    <= u64::from(OBJECT_REWARD_SCALE),
                "场景物品权重超过原资源尺度"
            );
            found = Some(grants);
        }
        found.with_context(|| format!("场景物品组 {group} 未声明"))
    }
}

pub(super) fn read(
    archive: &mut Archive,
    map: &[Token],
    pools: &Pools<'_>,
    items: &ItemCatalog,
    monsters: &BTreeMap<i32, String>,
    experience: Option<&MonsterExperienceRoute<'_>>,
    actors: &mut Vec<Monster>,
    prep: &mut Preparation,
    tutorial: bool,
) -> Result<Vec<ObjectReward>> {
    let mut association = 0;
    let mut rewards = Vec::new();
    for (_, mut rows) in sections(map).filter(|(tag, _)| *tag == "[special passive object]") {
        let passives = archive.shared_list("list/passiveobject.lst")?;
        while !rows.is_empty() {
            let [id, x, y, z, children, tail @ ..] = rows else {
                bail!("场景对象声明不完整")
            };
            let template = integer(id)?;
            let count = u8::try_from(integer(children)?)?;
            let parent = u8::try_from(association)?;
            association += 1;
            // 教程内未登记的空父对象和地狱派对占位不生成实例，仍占用原始序号。
            if tutorial && !passives.contains_key(&template) {
                ensure!([x, y, z].into_iter().all(|t| t.kind == 0), "教程场景对象坐标无效");
                rows = match (template, count, tail) {
                    (0, 0, _) => tail,
                    (1.., 1, [open, group, weight, amount, close, rest @ ..])
                        if word(open) == Some("[hellparty]") && word(close) == Some("[/hellparty]")
                            && [group, weight, amount].into_iter().all(|t| t.kind == 0) => rest,
                    _ => bail!("未登记的教程场景对象"),
                };
                continue;
            }
            read_passive(archive, &passives, template, &mut prep.passives)?;
            rows = tail;
            for child in 0..count {
                let [kind, a, b, c, d, e, tail @ ..] = rows else {
                    bail!("场景对象的子行不完整")
                };
                let [a, b, c, d, e] = [a, b, c, d, e].map(integer);
                let (a, b, c, d, e) = (a?, b?, c?, d?, e?);
                rows = tail;
                ensure!(e == -1, "未支持的场景对象条件");
                match word(kind) {
                    Some("[item]") => {
                        ensure!(
                            d == -1 && (b > 0 && c == -1 || b == -1 && c > 0),
                            "未支持的场景物品抽取方式"
                        );
                        // 教程保留地图自带的箱子，不生成普通副本的可拾取奖励。
                        if tutorial {
                            continue;
                        }
                        let pool = pools.pool(a, items, prep)?;
                        if !pool.is_empty() {
                            ensure!(
                                b > 0
                                    && rewards
                                        .iter()
                                        .all(|reward: &ObjectReward| reward.association != parent),
                                "同一对象有多个或未支持的物品抽取组"
                            );
                            rewards.push(ObjectReward {
                                association: parent,
                                attempts: u8::try_from(b)?,
                                pool,
                            });
                        }
                    }
                    Some("[trap]") => {
                        ensure!(b > 0 && c > 0 && d >= 0, "被动陷阱参数无效");
                        read_passive(archive, &passives, a, &mut prep.passives)?;
                    }
                    Some("[monster]") => {
                        let level = u8::try_from(b)?;
                        ensure!(
                            monsters.contains_key(&a) && level > 0 && c >= 0 && d >= 0,
                            "延迟怪物声明无效"
                        );
                        actors.push(Monster {
                            ordinal: u32::from(child),
                            template: u32::try_from(a)?,
                            level,
                            boss: false,
                            ai_character: false,
                            nonblocking: false,
                            cinematic_retirement: false,
                            experience: experience
                                .map(|rules| rules.amount(level, MonsterRank::Normal))
                                .transpose()?
                                .unwrap_or(0),
                            deferred_parent: Some(parent),
                            drops: Box::default(),
                        });
                    }
                    _ => bail!("未支持的场景对象子行"),
                }
            }
        }
    }
    Ok(rewards)
}

fn read_passive(
    archive: &mut Archive,
    catalog: &BTreeMap<i32, String>,
    id: i32,
    validated: &mut BTreeSet<i32>,
) -> Result<()> {
    if validated.contains(&id) {
        return Ok(());
    }
    let path = resource_path(
        "passiveobject",
        catalog.get(&id).context("场景对象模板未登记")?,
    );
    archive.read_tokens(&path)?;
    validated.insert(id);
    Ok(())
}

fn integer(token: &Token) -> Result<i32> {
    (token.kind == 0)
        .then_some(token.value)
        .context("场景对象字段需要整数")
}

#[cfg(test)]
#[test]
fn object_rewards_use_client_aliases_and_only_consumables() -> Result<()> {
    let items = ItemCatalog::parse(br#"[
        {"template":11,"name":"food","max_stack":10,"client_material":101,"bag_page":"consumables"},
        {"template":12,"name":"ore","max_stack":10,"client_material":102,"bag_page":"materials"}
    ]"#)?;
    let mut prep = Preparation::default();
    assert_eq!(prep.consumable(&items, 101), Some(11));
    assert_eq!(prep.consumable(&items, 102), None);
    assert_eq!(prep.consumable(&items, 11), None);
    Ok(())
}

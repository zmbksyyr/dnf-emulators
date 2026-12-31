use super::{Monster, MonsterExperienceRoute, MonsterRank, resource_path, sections, word};
use crate::{
    dungeons::{OBJECT_REWARD_SCALE, ObjectReward},
    items::{BagPage, ItemCatalog},
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, bail, ensure};
use std::collections::{BTreeMap, BTreeSet, HashMap};

const REWARDS: &str = "[special passive object item]";

/// 任务物件以摆放的模板号上报。只识别唯一的定时自毁物件，不把同目录装饰物视为任务目标。
pub(super) fn quest_scene_dummy(scene: &mut super::maps::SceneScripts<'_>, map: &[Token]) -> Option<u16> {
    const DUMMY: &str = "passiveobject/actionobject/map/timegate/questscene/dummy_quest.obj";
    let catalog = scene.archive.shared_list("list/passiveobject.lst").ok()?;
    let mut found = None;
    for (_, values) in sections(map).filter(|(tag, _)| *tag == "[passive object]") {
        let (rows, []) = values.as_chunks::<4>() else { return None };
        for [id, x, y, z] in rows {
            let name = catalog.get(&integer(id).ok()?)?;
            if resource_path("passiveobject", name) == DUMMY {
                if found.is_some() || [x, y, z].iter().any(|v| v.kind != 0) { return None; }
                found = Some(u16::try_from(super::positive(id)?).ok()?);
            }
        }
    }
    let template = found?;
    let object = scene.read(DUMMY).ok()?;
    let fields = sections(&object).filter(|(tag, _)| matches!(*tag,
        "[etc action]" | "[object destroy condition]" | "[reward type]" | "[quest type]")).collect::<Vec<_>>();
    let [
        ("[etc action]", []),
        ("[object destroy condition]", [condition, timer, delay]),
        ("[reward type]", [reward]),
        ("[quest type]", [quest]),
    ] = fields.as_slice() else { return None };
    if word(condition) != Some("[destroy condition]") || word(timer) != Some("[time limite]")
        || super::positive(delay).is_none() || word(reward) != Some("[quest item]")
        || word(quest) != Some("[must be destroyed]")
    {
        return None;
    }
    let action = scene.read(&super::cinematic::action_path(DUMMY, &object).ok()?).ok()?;
    let fields = sections(&action).collect::<Vec<_>>();
    matches!(fields.as_slice(), [.., ("[BEHAVIOR]", []), ("[DESTROY]", []), ("[/BEHAVIOR]", [])])
        .then_some(template)
}

/// [destroy object] 的剧情哨兵在指定领主消失后切到销毁动作。
/// 返回脚本轮询间隔与进入销毁帧之前的动画延迟之和（毫秒）。
pub(super) fn scripted_object_clear(
    archive: &mut Archive,
    map: &[Token],
    object_id: u32,
    boss_id: u32,
) -> Result<u32> {
    let count = sections(map)
        .filter(|(tag, _)| *tag == "[passive object]")
        .flat_map(|(_, values)| values.chunks_exact(4))
        .filter(|row| super::positive(&row[0]) == Some(object_id))
        .count();
    ensure!(count == 1, "清场对象未在终房唯一摆放");
    let objects = archive.shared_list("list/passiveobject.lst")?;
    let path = resource_path(
        "passiveobject",
        objects.get(&(object_id as i32)).context("缺少清场对象")?,
    );
    let directory = path.rsplit_once('/').context("缺少清场对象目录")?.0;
    let object = archive.read_tokens(&path)?;
    let main = archive.read_tokens(&super::cinematic::action_path(&path, &object)?)?;
    let main_fields: Vec<_> = sections(&main)
        .skip_while(|(tag, _)| *tag != "[TRIGGER]")
        .collect();
    let [
        ("[TRIGGER]", []),
        ("[CHECK TIME]", [interval]),
        ("[WHICH MONSTER]", []),
        ("[CHECKUP]", []),
        ("[IS INDEX]", [boss]),
        ("[/IS INDEX]", []),
        ("[/CHECKUP]", []),
        ("[CHECKED NO]", []),
        ("[==]", [remaining]),
        ("[DO BEHAVIOR]", [target, index]),
        ("[/TRIGGER]", []),
        ("[BEHAVIOR]", []),
        ("[SET CUSTOM ACTION]", [custom]),
        ("[/BEHAVIOR]", []),
    ] = main_fields.as_slice()
    else {
        bail!("未知的清场对象触发条件")
    };
    ensure!(
        super::positive(boss) == Some(boss_id)
            && integer(remaining)? == 0
            && word(target) == Some("ME")
            && integer(index)? == 0,
        "清场对象没有监听当前领主"
    );
    let actions = sections(&object)
        .find(|(tag, _)| *tag == "[etc action]")
        .context("缺少清场后续动作")?
        .1;
    let name = actions
        .get(usize::try_from(integer(custom)?)?)
        .and_then(word)
        .context("清场动作序号无效")?;
    let action = archive.read_tokens(&format!(
        "{directory}/{}",
        name.replace('\\', "/").to_ascii_lowercase()
    ))?;
    let fields: Vec<_> = sections(&action).collect();
    let [
        ("[MOTION]", []),
        ("[BASE ANI]", [ani]),
        ("[/MOTION]", []),
        ("[TRIGGER]", []),
        ("[FRAME]", [start, end]),
        ("[DO BEHAVIOR]", [owner, behavior]),
        ("[/TRIGGER]", []),
        ("[BEHAVIOR]", []),
        ("[DESTROY]", []),
        ("[/BEHAVIOR]", []),
    ] = fields.as_slice()
    else {
        bail!("未知的清场对象销毁动作")
    };
    let frame = super::positive(start).context("清场对象销毁帧无效")?;
    ensure!(
        super::positive(end) == Some(frame) && word(owner) == Some("ME") && integer(behavior)? == 0,
        "清场对象销毁时机不确定"
    );
    let ani = word(ani)
        .context("缺少清场对象动画")?
        .replace('\\', "/")
        .to_ascii_lowercase();
    let ani = ani.strip_prefix("../").context("清场动画相对路径无效")?;
    let animation = archive.read_tokens(&format!("{directory}/{ani}"))?;
    let mut elapsed = super::positive(interval).context("清场对象检查间隔无效")?;
    let mut next = 0u32;
    let mut delay = None;
    for (tag, values) in sections(&animation) {
        if tag.starts_with("[FRAME") && tag != "[FRAME MAX]" {
            ensure!(tag == format!("[FRAME{next:03}]"), "清场动画帧缺失");
            if next > 0 {
                elapsed = elapsed
                    .checked_add(delay.take().context("缺少动画帧时长")?)
                    .context("清场延迟溢出")?;
            }
            if next == frame {
                return Ok(elapsed);
            }
            next += 1;
        } else if let ("[DELAY]", [value]) = (tag, values) {
            delay = super::positive(value);
        }
    }
    bail!("清场动画未到达销毁帧")
}

// 主怪一行对应一个触发序号。客户端按地图内的原始摆放顺序触发，
// 被动对象子怪和协助角色属于独立的摆放表。
pub(super) fn validate_creation_triggers(map: &[Token], monster_count: usize) -> Result<()> {
    let mut seen = false;
    let mut fields = sections(map);
    while let Some((tag, values)) = fields.next() {
        if tag == "[monster create trigger]" {
            ensure!(
                !seen && values.len() == monster_count,
                "怪物创建触发器与主怪摆放数量不符"
            );
            ensure!(
                values.iter().all(|v| v.kind == 0),
                "怪物创建触发序号需要整数"
            );
            ensure!(
                matches!(fields.next(), Some(("[/monster create trigger]", []))),
                "怪物创建触发器未闭合"
            );
            seen = true;
        } else if tag == "[/monster create trigger]" {
            bail!("多余的怪物创建触发器结束标记");
        }
    }
    Ok(())
}

#[derive(Default)]
pub(super) struct Preparation {
    passives: BTreeSet<i32>,
    rewards: Option<BTreeMap<u32, u32>>,
    names: Option<HashMap<String, String>>,
}

impl Preparation {
    fn reward(&mut self, items: &ItemCatalog, client: u32) -> Option<u32> {
        let index = self.rewards.get_or_insert_with(|| {
            let mut index = BTreeMap::new();
            for item in items.definitions() {
                if item.epic_period_days.is_none()
                    && let (Some(id), Some(BagPage::Consumables | BagPage::Materials)) =
                        (item.client_material, item.bag_page)
                {
                    index.entry(id).or_insert(item.template);
                }
            }
            index
        });
        index.get(&client).copied().or_else(|| {
            // 按需装载的原生模板在首次构建别名索引之后也可能出现。
            let item = items.get(client).ok()?;
            (item.client_material == Some(client)
                && item.epic_period_days.is_none()
                && matches!(
                    item.bag_page,
                    Some(BagPage::Consumables | BagPage::Materials)
                ))
            .then_some(client)
        })
    }
}

pub(super) struct Pools<'a>(Vec<&'a [Token]>);

impl<'a> Pools<'a> {
    pub fn new(maze: &[(&str, &'a [Token])], dungeon: &[(&str, &'a [Token])]) -> Self {
        let source = if maze.iter().any(|(tag, _)| *tag == REWARDS) {
            maze
        } else {
            dungeon
        };
        Self(
            source
                .iter()
                .filter_map(|(tag, table)| (*tag == REWARDS).then_some(*table))
                .collect(),
        )
    }

    fn group(&self, group: i32) -> Result<&'a [[Token; 2]]> {
        let mut found = None;
        // 不同迷宫可在相同基础池之后声明额外组，只核对当前对象引用的那一组。
        for mut table in self.0.iter().copied() {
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
                    level? == -1 || rows.is_empty(),
                    "场景物品组含未支持的等级条件"
                );
                let rows = rows.as_chunks::<2>().0;
                ensure!(
                    found.replace(rows).is_none_or(|prev| prev == rows),
                    "场景物品组定义冲突"
                );
            }
        }
        found.with_context(|| format!("场景物品组 {group} 未声明"))
    }

    fn pool(
        &self,
        group: i32,
        archive: &mut Archive,
        items: &mut ItemCatalog,
        prep: &mut Preparation,
    ) -> Result<Vec<(u32, u32)>> {
        let rows = self.group(group)?;
        let missing: BTreeSet<_> = rows
            .iter()
            .filter_map(|[template, _]| {
                let client = u32::try_from(template.value).ok()?;
                (template.kind == 0 && prep.reward(items, client).is_none()).then_some(client)
            })
            .collect();
        if !missing.is_empty()
            && rows
                .iter()
                .all(|[v, _]| missing.contains(&(v.value as u32)))
            && field_recovery_pool(archive, &missing)?
        {
            // 地面即时恢复不是背包掉落，保留客户端场景对象，不伪造可拾取道具。
            return Ok(Vec::new());
        }
        items.prepare_reward_items(archive, missing, &mut prep.names, false)?;
        let grants = rows
            .iter()
            .map(|[template, weight]| {
                let client = u32::try_from(integer(template)?)?;
                let template = prep.reward(items, client).with_context(|| {
                    format!("场景物品 {client} 不能作为已支持的消耗品或材料掉落")
                })?;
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
        Ok(grants)
    }
}

fn field_recovery_pool(archive: &mut Archive, ids: &BTreeSet<u32>) -> Result<bool> {
    let stackables = archive.shared_list("list/stackable.lst")?;
    for id in ids {
        let Some(path) = stackables.get(&(*id as i32)) else {
            return Ok(false);
        };
        let path = resource_path("stackable", path);
        if !archive.contains(&path)? {
            return Ok(false);
        }
        let tokens = archive.read_tokens(&path)?;
        if !sections(&tokens).any(|row| {
            matches!(row, ("[stackable type]", [kind, mode])
            if word(kind) == Some("[virtual]") && mode.kind == 0 && mode.value == 1)
        }) || !sections(&tokens).any(|row| {
            matches!(row, ("[hp recovery]" | "[mp recovery]", [_, amount, _, target])
            if amount.kind == 0 && amount.value > 0 && word(target) == Some("myself"))
        }) {
            return Ok(false);
        }
    }
    Ok(true)
}

pub(super) fn read(
    archive: &mut Archive,
    map: &[Token],
    pools: &Pools<'_>,
    items: &mut ItemCatalog,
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
                ensure!(
                    [x, y, z].into_iter().all(|t| t.kind == 0),
                    "教程场景对象坐标无效"
                );
                rows = match (template, count, tail) {
                    (0, 0, _) => tail,
                    (1.., 1, [open, group, weight, amount, close, rest @ ..])
                        if word(open) == Some("[hellparty]")
                            && word(close) == Some("[/hellparty]")
                            && [group, weight, amount].into_iter().all(|t| t.kind == 0) =>
                    {
                        rest
                    }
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
                let kind = word(kind);
                // 单个延迟怪物可有尾标记 1。只登记原父子关系，不据此立即生成或计入清场。
                let delayed = kind == Some("[monster]")
                    && (e < 0 || (count, c, d, e) == (1, -1, -1, 1));
                ensure!(e == -1 || delayed, "未支持的场景对象条件");
                match kind {
                    Some("[item]") => {
                        ensure!(
                            d == -1 && (b > 0 && c == -1 || b == -1 && c > 0),
                            "未支持的场景物品抽取方式"
                        );
                        // 教程保留地图自带的箱子，不生成普通副本的可拾取奖励。
                        if tutorial {
                            continue;
                        }
                        let pool = pools.pool(a, archive, items, prep)?;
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
                        // 陷阱可将后两个参数同时留空。仍核对登记模板和上方的末列条件。
                        ensure!(
                            (b == -1 || b > 0) && ((c > 0 && d >= 0) || (c, d) == (-1, -1)),
                            "被动陷阱参数无效"
                        );
                        read_passive(archive, &passives, a, &mut prep.passives)?;
                    }
                    Some("[monster]") => {
                        let level = u8::try_from(b)?;
                        ensure!(
                            monsters.contains_key(&a) && level > 0 && c >= -1 && d >= -1,
                            "延迟怪物声明无效"
                        );
                        actors.push(Monster {
                            ordinal: u32::from(child),
                            template: u32::try_from(a)?,
                            level,
                            boss: false,
                            champion: false,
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
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_story_object_clear_follows_boss_action_and_animation() -> Result<()> {
    let source = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&source)?;
    let maps = archive.shared_list("list/map.lst")?;
    let map = archive.read_tokens(&resource_path("map", &maps[&500194]))?;
    assert_eq!(
        scripted_object_clear(&mut archive, &map, 109050205, 109009933)?,
        5100
    );
    assert!(scripted_object_clear(&mut archive, &map, 109050205, 1).is_err());
    assert!(field_recovery_pool(
        &mut archive,
        &BTreeSet::from([10158893, 10158901])
    )?);
    assert!(!field_recovery_pool(
        &mut archive,
        &BTreeSet::from([10158700])
    )?);
    Ok(())
}

#[cfg(test)]
#[test]
fn object_rewards_use_client_aliases_for_consumables_and_materials() -> Result<()> {
    let items = ItemCatalog::parse(
        br#"[
        {"template":11,"name":"food","max_stack":10,"client_material":101,"bag_page":"consumables"},
        {"template":12,"name":"ore","max_stack":10,"client_material":102,"bag_page":"materials"},
        {"template":13,"name":"quest","max_stack":10,"client_material":103,"bag_page":"quest"}
    ]"#,
    )?;
    let mut prep = Preparation::default();
    assert_eq!(prep.reward(&items, 101), Some(11));
    assert_eq!(prep.reward(&items, 102), Some(12));
    assert_eq!(prep.reward(&items, 103), None);
    assert_eq!(prep.reward(&items, 11), None);
    Ok(())
}

#[cfg(test)]
#[test]
fn scene_groups_match_per_group_and_triggers_follow_monster_order() -> Result<()> {
    let int = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let tag = |s: &str| Token {
        kind: 3,
        value: 0,
        text: Some(s.into()),
    };
    let mut rows = [0, -1, 1, 3341, 1500, 1, -1, 1, 3339, 6000].map(int);
    let first = rows[..5].to_vec();
    let pools = Pools::new(&[], &[(REWARDS, &first), (REWARDS, &rows)]);
    assert_eq!(pools.group(0)?[0][0].value, 3341);
    rows[3] = int(3342);
    assert!(
        Pools::new(&[], &[(REWARDS, &first), (REWARDS, &rows)])
            .group(0)
            .is_err()
    );
    let triggers = [
        tag("[monster create trigger]"),
        int(-1),
        int(1),
        tag("[/monster create trigger]"),
    ];
    validate_creation_triggers(&triggers, 2)?;
    assert!(validate_creation_triggers(&triggers, 1).is_err());
    assert!(validate_creation_triggers(&triggers[..3], 2).is_err());
    Ok(())
}

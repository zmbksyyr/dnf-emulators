//! 风暴逆鳞与风暴幽城的独立选图。入口档位来自原生映射，不能用目标图编号绕过父图条件。
use super::*;
use crate::dungeons::FatigueRule;

mod castle;
mod warp;
pub use warp::{Landing, Warp};

const WEEKLY: &str = "outrage of storm";
const DAILY: &str = "outrage of storm normal";
const CASTLE: &str = "storm in castle";

// 周常仍有普通收集任务入口。普通逆鳞和幽城的类型可能声明在最后一个迷宫之后。
pub(super) fn dedicated(fields: Fields<'_>) -> bool {
    fields.iter().any(|(tag, row)| {
        *tag == "[dungeon type]"
            && row
                .iter()
                .filter_map(word)
                .any(|name| name.eq_ignore_ascii_case(DAILY) || name.eq_ignore_ascii_case(CASTLE))
    })
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Pass {
    pub quantity: u32,
    pub consumable: bool,
    pub free_fatigue: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Tickets {
    pub stones: BTreeSet<u32>,
    pub passes: BTreeMap<u32, Pass>,
    // 保留原生券表，另列能仅凭背包快照核验的材料。
    permanent: BTreeSet<u32>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Mode {
    Weekly { characters: u8, rewards: u8 },
    Daily { cost: u32, tickets: Arc<Tickets> },
    Castle,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Requirements {
    pub root: u32,
    pub difficulty: u8,
    /// 本图本档的静态门槛。动态幽城须由服务端单独确认当期门槛。
    pub minimum_fame: Option<u32>,
    pub variable_fame: bool,
    pub mode: Mode,
    pub stage: stage::StageRules,
    pub warps: Vec<Warp>,
    shared_owners: BTreeSet<u32>,
    payment_limits: BTreeMap<u32, (u8, u32)>,
}

impl SoloDungeon {
    pub fn storm(&self) -> Option<&Requirements> {
        self.entrance.storm.as_deref()
    }

    /// 服务端提供当期战斗图编号及其名望门槛。不能用推荐值或根图门槛替代。
    pub fn allows_variable_fame_entry(
        &self,
        level: u8,
        completed: &[u32],
        active: &[u32],
        fame: u32,
        (dungeon, minimum): (u32, u32),
    ) -> bool {
        self.id == dungeon
            && self.storm().is_some_and(|rule| {
                rule.mode == Mode::Castle && rule.variable_fame && rule.minimum_fame.is_none()
            })
            && minimum > 0
            && fame >= minimum
            && level >= self.minimum_level
            && self.entrance.allows(completed, active)
    }
}

impl Requirements {
    pub fn accepts_payment(&self, template: u32, level: u8, quantity: u32) -> bool {
        self.payment_limits
            .get(&template)
            .is_some_and(|&(minimum, limit)| level >= minimum && (1..=limit).contains(&quantity))
    }

    pub(super) fn map_owner(&self, tokens: &[Token], dungeon: u32, boss: bool) -> Result<u32> {
        if !boss && self.mode != Mode::Castle || self.shared_owners.is_empty() {
            return Ok(dungeon);
        }
        let fields = sections(tokens).collect::<Vec<_>>();
        let owners = values(&fields, "[dungeon]")?;
        if let [owner] = owners
            && let Some(shared) = positive(owner)
            && self.shared_owners.contains(&shared)
        {
            return Ok(shared);
        }
        Ok(dungeon)
    }
}

impl Tickets {
    fn load(archive: &mut Archive) -> Result<Self> {
        let tokens = archive.read_tokens("etc/detectionstone.etc")?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let row = values(&fields, "[outrage of storm stone list]")?;
        let stones = row
            .iter()
            .map(positive)
            .collect::<Option<BTreeSet<_>>>()
            .context("逆鳞材料编号无效")?;
        ensure!(
            stones.len() == row.len()
                && stones.contains(&number(&fields, "[default outrage of storm stone index]")?),
            "逆鳞材料重复或缺少默认材料"
        );
        let tokens = archive.read_tokens("etc/freepassitem.etc")?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let mut passes = BTreeMap::new();
        for (name, free_fatigue) in [
            ("[fatigue free outrage of storm freepass item]", true),
            ("[outrage of storm freepass item]", false),
        ] {
            let (rows, tail) = values(&fields, name)?.as_chunks::<3>();
            ensure!(tail.is_empty(), "逆鳞通行证行不完整");
            for [id, qty, flag] in rows {
                let id = positive(id).context("逆鳞通行证编号无效")?;
                let quantity = positive(qty).context("逆鳞通行证数量无效")?;
                ensure!(
                    flag.kind == 0 && matches!(flag.value, 0 | 1),
                    "逆鳞通行证消耗标记无效"
                );
                let pass = Pass {
                    quantity,
                    consumable: flag.value == 1,
                    free_fatigue,
                };
                ensure!(
                    !stones.contains(&id) && passes.insert(id, pass).is_none(),
                    "逆鳞通行证重复"
                );
            }
        }
        let stackables = archive.shared_list("list/stackable.lst")?;
        let mut permanent = BTreeSet::new();
        for &id in stones.iter().chain(passes.keys()) {
            let path = stackables
                .get(&i32::try_from(id)?)
                .context("逆鳞材料未登记")?;
            let tokens = archive.read_tokens(&resource_path("stackable", path))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            ensure!(
                matches!(values(&fields, "[stackable type]")?, [name, sub]
                    if word(name) == Some("[material]") && sub.kind == 0 && sub.value == 0),
                "逆鳞入场物品 {id} 不是普通材料"
            );
            if !fields.iter().any(|(tag, row)| match *tag {
                "[expiration date]"
                | "[daily delete item]"
                | "[weekly delete item]"
                | "[monthly delete]"
                | "[fatiguetime monthly delete]" => true,
                "[usable period]" => !matches!(*row, [n] if n.kind == 0 && n.value == 0),
                _ => false,
            }) {
                permanent.insert(id);
            }
        }
        Ok(Self {
            stones,
            passes,
            permanent,
        })
    }
}

pub struct Guide {
    weekly: u32,
    characters: u8,
    rewards: u8,
    tickets: Arc<Tickets>,
    fame: BTreeMap<u32, Option<[Option<u32>; 5]>>,
}

impl Guide {
    fn weekly_limits(text: &str) -> Result<(u32, u8, u8)> {
        let fields = text_fields(text)?;
        let read = |tag: &str| -> Result<u32> {
            let mut rows = fields.iter().filter(|(name, _)| name == tag);
            let value = rows
                .next()
                .with_context(|| format!("逆鳞周常缺少 {tag}"))?
                .1
                .trim()
                .parse()
                .with_context(|| format!("逆鳞周常 {tag} 需要单个正整数"))?;
            ensure!(
                rows.next().is_none() && value > 0,
                "逆鳞周常 {tag} 重复或无效"
            );
            Ok(value)
        };
        Ok((
            read("[dungeon index]")?,
            u8::try_from(read("[max charac count]")?)?,
            u8::try_from(read("[max reward count]")?)?,
        ))
    }

    pub fn load(archive: &mut Archive) -> Result<Self> {
        let text = archive.read_text("etc/dungeonetc/outrageofstormdungeoninfo.cos")?;
        let (weekly, characters, rewards) = Self::weekly_limits(&text)?;
        let tokens = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let fame = grid::read_fame(&tokens, Some);
        Ok(Self {
            weekly,
            characters,
            rewards,
            tickets: Arc::new(Tickets::load(archive)?),
            fame,
        })
    }
}

fn kind<'a>(fields: Fields<'a>) -> Result<&'a str> {
    let [kind] = values(fields, "[dungeon type]")? else {
        bail!("风暴副本类型无效")
    };
    word(kind).context("缺少风暴副本类型")
}

fn destination(fields: Fields<'_>, root: u32, difficulty: u8) -> Result<u32> {
    let open = values(fields, "[difficulty level]")?;
    let routes = values(fields, "[difficulty another dungeon]")?;
    let mut seen = BTreeSet::new();
    ensure!(
        open.len() == routes.len()
            && open.len() <= 5
            && routes.first().and_then(positive) == Some(root)
            && open.iter().zip(routes).all(|(flag, route)| flag.kind == 0
                && route.kind == 0
                && matches!((flag.value, route.value), (0, 0) | (1, 1..))
                && (route.value == 0 || seen.insert(route.value))),
        "风暴难度表不完整或目标重复"
    );
    routes
        .get(usize::from(difficulty))
        .and_then(positive)
        .context("该风暴难度未开放")
}

// 通用掉落装配读取首组。这里只裁剪本次战斗 DGN 的字段视图，保留原档、迷宫和其他声明。
fn select_drop_group(fields: &mut Vec<(&str, &[Token])>, difficulty: u8) -> Result<()> {
    const START: &str = "[difficulty dropitem group list]";
    const END: &str = "[/difficulty dropitem group list]";
    ensure!(
        values(fields, START)?.is_empty() && values(fields, END)?.is_empty(),
        "风暴掉落组列表标记无效"
    );
    let begin = fields.iter().position(|(k, _)| *k == START).unwrap() + 1;
    let end = fields.iter().position(|(k, _)| *k == END).unwrap();
    let list = fields.get(begin..end).context("风暴掉落组列表顺序错误")?;
    let mut selected = None;
    let mut cursor = begin;
    for (i, group) in list
        .split_inclusive(|(tag, _)| *tag == "[/group info]")
        .enumerate()
    {
        let [("[group info]", []), rows @ .., ("[/group info]", [])] = group else {
            bail!("风暴掉落组未正确闭合")
        };
        ensure!(
            !rows.iter().any(|(k, _)| *k == "[group info]"),
            "风暴掉落组嵌套"
        );
        if i == usize::from(difficulty) {
            ensure!(
                !values(rows, "[item index]")?.is_empty()
                    && !values(rows, "[normal group index]")?.is_empty(),
                "风暴所选掉落组不完整"
            );
            selected = Some((cursor, cursor + group.len()));
        }
        cursor += group.len();
    }
    let (from, to) = selected.context("风暴副本缺少所选难度掉落组")?;
    fields.drain(to..end);
    fields.drain(begin..from);
    Ok(())
}

// 根图决定去哪个 DGN；子图若也声明了开关或指定档位，不能忽略其中的禁用条件。
fn check_difficulty(fields: Fields<'_>, family: &str, child: bool, difficulty: u8) -> Result<()> {
    let declared = |name| fields.iter().any(|(tag, _)| *tag == name);
    if child && declared("[difficulty level]") {
        let open = values(fields, "[difficulty level]")?;
        ensure!(
            open.len() <= 5
                && open.iter().all(|v| v.kind == 0 && matches!(v.value, 0 | 1))
                && open.get(usize::from(difficulty)).and_then(positive) == Some(1),
            "风暴子图未开放所选难度"
        );
    }
    for (tag, required) in [
        ("[difficulty]", family != CASTLE),
        ("[designate dungeon difficulty]", child && family != CASTLE),
    ] {
        if required || declared(tag) {
            ensure!(
                number(fields, tag)? == u32::from(difficulty),
                "风暴图指定难度不符"
            );
        }
    }
    Ok(())
}

impl DungeonLoader<'_> {
    /// 按原迷宫号装配已选路线，续局不重新抽取。
    pub fn storm(
        &mut self,
        guide: &Guide,
        source: &PvfDungeon,
        difficulty: u8,
        items: &mut ItemCatalog,
    ) -> Result<SoloDungeon> {
        self.choose_storm(guide, source, difficulty, items, |_| source.maze)
    }

    /// 新局仅从所选档位的原生迷宫中选一次。由服务端按传入的迷宫数返回从 0 开始的序号。
    pub fn choose_storm(
        &mut self,
        guide: &Guide,
        source: &PvfDungeon,
        difficulty: u8,
        items: &mut ItemCatalog,
        choose: impl FnOnce(u8) -> u8,
    ) -> Result<SoloDungeon> {
        ensure!(
            source.drops.is_empty() && source.clear_experience.is_none(),
            "风暴路线不接受奖励覆盖"
        );
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = |id: u32| -> Result<String> {
            let raw = list.get(&i32::try_from(id)?).context("风暴副本未登记")?;
            // 不能让尚未实现准入的 Live/Event 活动进入公共的普通副本扫描。
            let path = raw.replace('\\', "/").to_ascii_lowercase();
            Ok(if path.starts_with("live/event/") {
                path
            } else {
                resource_path("dungeon", raw)
            })
        };
        let requested = self.archive.read_tokens(&path(source.id)?)?;
        let request = sections(&requested).collect::<Vec<_>>();
        let family = kind(&request)?;
        let root = match family {
            WEEKLY => guide.weekly,
            DAILY | CASTLE => {
                if request
                    .iter()
                    .any(|(tag, _)| *tag == "[difficulty another dungeon parent]")
                {
                    number(&request, "[difficulty another dungeon parent]")?
                } else {
                    source.id
                }
            }
            _ => bail!("不属于风暴指南"),
        };
        let base = self.archive.read_tokens(&path(root)?)?;
        let header = sections(&base).collect::<Vec<_>>();
        let id = destination(&header, root, difficulty)?;
        ensure!(
            kind(&header)? == family && (source.id == root || source.id == id),
            "风暴请求与难度不匹配"
        );
        let current = self.archive.read_tokens(&path(id)?)?;
        let mut fields = sections(&current).collect::<Vec<_>>();
        ensure!(
            kind(&fields)? == family
                && values(&fields, "[enter limit anti evil]")?.is_empty()
                && number(&fields, "[minimum required level]")?
                    == number(&header, "[minimum required level]")?,
            "风暴档位类型、等级或名望声明不一致"
        );
        if id != root
            && (family != WEEKLY
                || fields
                    .iter()
                    .any(|(tag, _)| *tag == "[difficulty another dungeon parent]"))
        {
            ensure!(
                number(&fields, "[difficulty another dungeon parent]")? == root,
                "风暴子图归属不符"
            );
        }
        check_difficulty(&fields, family, id != root, difficulty)?;
        let config = |id| PvfDungeon {
            id,
            town: source.town,
            area: source.area,
            maze: source.maze,
            // 保留区域默认选号。显式门号由城镇资源提供，两种请求恢复同一条路线。
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let root_rules = Rules::load(self.archive, &config(root), &mut self.worlds)?;
        let mut entrance = Rules::load(self.archive, &config(id), &mut self.worlds)?;
        ensure!(
            root_rules == entrance
                && entrance.maze_quest.is_none()
                && (source.selection == 0 || source.selection == entrance.gate),
            "风暴入口条件不一致"
        );
        let mut shared_owners = BTreeSet::new();
        let mut payment_limits = BTreeMap::new();
        let mode = match family {
            WEEKLY => {
                ensure!(
                    number(&fields, "[use fatigue only first enter]")?
                        == number(&header, "[use fatigue only first enter]")?,
                    "风暴周常首入疲劳不一致"
                );
                Mode::Weekly {
                    characters: guide.characters,
                    rewards: guide.rewards,
                }
            }
            DAILY => {
                let [alias, count] = values(&fields, "[hell party required item count add]")?
                else {
                    bail!("逆鳞材料声明不完整")
                };
                ensure!(alias.kind == 0 && alias.value == -4, "逆鳞材料别名不符");
                let cost = positive(count).context("逆鳞材料数量无效")?;
                items.prepare_reward_items(
                    self.archive,
                    guide.tickets.permanent.clone(),
                    &mut None,
                    false,
                )?;
                for &template in &guide.tickets.permanent {
                    if let Ok(item) = items.get(template)
                        && matches!(item.bag_page, Some(crate::items::BagPage::Materials))
                        && item.epic_period_days.is_none()
                    {
                        payment_limits.insert(template, (item.minimum_level, item.max_stack));
                    }
                }
                ensure!(!payment_limits.is_empty(), "逆鳞没有可核验的入场材料");
                // 普通图末房可指向同一目录、同档周常图。只接受周常难度表明确给出的归属。
                let weekly = self.archive.read_tokens(&path(guide.weekly)?)?;
                let table = sections(&weekly).collect::<Vec<_>>();
                ensure!(kind(&table)? == WEEKLY, "周常根图类型不符");
                if let Ok(owner) = destination(&table, guide.weekly, difficulty) {
                    let other = self.archive.read_tokens(&path(owner)?)?;
                    let related = sections(&other).collect::<Vec<_>>();
                    if path(id)?.rsplit_once('/').map(|v| v.0)
                        == path(owner)?.rsplit_once('/').map(|v| v.0)
                        && kind(&related)? == WEEKLY
                        && number(&related, "[difficulty]")? == u32::from(difficulty)
                    {
                        shared_owners.insert(owner);
                    }
                }
                Mode::Daily {
                    cost,
                    tickets: guide.tickets.clone(),
                }
            }
            _ => {
                // 幽城两档会直接引用同一组事件 MAP，包括末房。不能借用其它活动图。
                let origin = path(root)?;
                let directory = origin.rsplit_once('/').context("幽城目录无效")?.0;
                ensure!(directory.starts_with("live/event/"), "幽城活动目录不符");
                for owner in values(&header, "[difficulty another dungeon]")?
                    .iter()
                    .filter_map(positive)
                {
                    let other = self.archive.read_tokens(&path(owner)?)?;
                    let related = sections(&other).collect::<Vec<_>>();
                    ensure!(
                        path(owner)?.rsplit_once('/').map(|v| v.0) == Some(directory)
                            && kind(&related)? == CASTLE
                            && (owner == root
                                || number(&related, "[difficulty another dungeon parent]")?
                                    == root),
                        "幽城子图归属不符"
                    );
                    shared_owners.insert(owner);
                }
                Mode::Castle
            }
        };
        let variable_fame = fields.iter().any(|(k, _)| *k == "[variable fame dungeon]");
        ensure!(
            !variable_fame || values(&fields, "[variable fame dungeon]")?.is_empty(),
            "风暴动态名望声明不符"
        );
        // 普通逆鳞根图明确忽略难度检查且同表存在其它有效档位时，省略的首档按零处理。
        let minimum_fame = guide
            .fame
            .get(&id)
            .copied()
            .flatten()
            .filter(|_| !variable_fame)
            .and_then(|row| {
                row[usize::from(difficulty)].or_else(|| {
                    (family == DAILY
                        && id == root
                        && difficulty == 0
                        && row[1..].iter().any(Option::is_some)
                        && values(&fields, "[ignore check difficulty]").is_ok_and(|v| v.is_empty()))
                    .then_some(0)
                })
            });
        entrance.storm = Some(Box::new(Requirements {
            root,
            difficulty,
            minimum_fame,
            variable_fame,
            mode,
            stage: stage::StageRules::read(&fields)?,
            warps: Vec::new(),
            shared_owners,
            payment_limits,
        }));
        let count = u8::try_from(
            fields
                .iter()
                .filter(|(tag, _)| *tag == "[maze info]")
                .count(),
        )?;
        ensure!(
            count > 0
                && !fields.iter().any(|(tag, _)| {
                    matches!(*tag, "[difficulty maze]" | "[difficulty random maze]")
                }),
            "风暴迷宫为空或需要单独的难度选择规则"
        );
        let maze = choose(count);
        ensure!(maze < count, "风暴迷宫序号越界");
        // 风暴每个迷宫只有一组完整声明。遇到多入口或同格候选时不能默取第一项。
        let selected = fields
            .split(|(k, _)| *k == "[maze info]")
            .nth(usize::from(maze) + 1)
            .context("风暴迷宫不存在")?;
        let (maps, tail) = values(selected, "[map specification]")?.as_chunks::<4>();
        ensure!(
            pair(values(selected, "[size]")?).is_some()
                && pair(values(selected, "[start map]")?).is_some()
                && pair(values(selected, "[boss map]")?).is_some()
                && values(selected, "[greed]")?.len() == 1
                && tail.is_empty()
                && maps
                    .iter()
                    .all(|[kind, _, _, _]| matches!(word(kind), Some("map" | "boss"))),
            "风暴迷宫的入口、门或固定地图声明不符"
        );
        select_drop_group(&mut fields, difficulty)?;
        let mut dungeon = SoloDungeon::read_pvf(
            self.archive,
            &PvfDungeon { maze, ..config(id) },
            items,
            &mut self.preparation,
            None,
            entrance,
            Some(&fields),
        )?;
        ensure!(
            dungeon.story_quest().is_none()
                && matches!(
                    (family, dungeon.fatigue),
                    (WEEKLY, FatigueRule::FirstEntry(1..))
                        | (
                            DAILY,
                            FatigueRule::Start {
                                minimum: Some(1..),
                                cost: 1..
                            }
                        )
                        | (CASTLE, FatigueRule::Unknown)
                ),
            "风暴路线不适用于该疲劳或任务规则"
        );
        if family == CASTLE {
            let text = self.archive.read_text(castle::GUIDE)?;
            let cost = castle::room_cost(&text, id, difficulty, &header, &fields)?;
            dungeon.fatigue = FatigueRule::PerRoom(cost);
        }
        if family == WEEKLY {
            let warps = warp::load(self.archive, &dungeon)?;
            dungeon.entrance.storm.as_deref_mut().unwrap().warps = warps;
        }
        Ok(dungeon)
    }
}

#[cfg(test)]
mod tests;

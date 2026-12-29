//! 风暴逆鳞与风暴幽城的独立选图。入口档位来自原生映射，不能用目标图编号绕过父图条件。
use super::*;
use crate::{dungeons::FatigueRule, pvf::script};

const WEEKLY: &str = "outrage of storm";
const DAILY: &str = "outrage of storm normal";
const CASTLE: &str = "storm in castle";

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
    /// 未注明本图本档位的门槛时只可读取布局。
    pub minimum_fame: Option<u32>,
    pub mode: Mode,
    shared_owners: BTreeSet<u32>,
}

impl SoloDungeon {
    pub fn storm(&self) -> Option<&Requirements> {
        self.entrance.storm.as_deref()
    }
}

impl Requirements {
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
        Ok(Self { stones, passes })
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
        // 原始 COS 的整数可紧跟标签。归档脚本转出的文本会把整数单独放在下一行。
        let mut clean = String::new();
        // 原始 UTF-16 文本末字段后保留字符串结束符。数字中间出现的空字符仍须拒绝。
        let mut rest = text.trim_end_matches('\0');
        while let Some((before, comment)) = rest.split_once("/*") {
            clean.push_str(before);
            clean.push(' ');
            rest = comment.split_once("*/").context("逆鳞周常注释未闭合")?.1;
        }
        clean.push_str(rest);
        let lines = clean
            .lines()
            .map(|line| line.split("//").next().unwrap())
            .collect::<Vec<_>>();
        let fields = script::sections(&lines.join("\n").replace(']', "]\n"));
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

impl DungeonLoader<'_> {
    /// 预先装配一条已选定的路线，不把条目加入普通副本目录。
    pub fn storm(
        &mut self,
        guide: &Guide,
        source: &PvfDungeon,
        difficulty: u8,
        items: &mut ItemCatalog,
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
        let fields = sections(&current).collect::<Vec<_>>();
        ensure!(
            kind(&fields)? == family
                && values(&fields, "[enter limit anti evil]")?.is_empty()
                && number(&fields, "[minimum required level]")?
                    == number(&header, "[minimum required level]")?,
            "风暴档位类型、等级或名望声明不一致"
        );
        if id != root && family != WEEKLY {
            ensure!(
                number(&fields, "[difficulty another dungeon parent]")? == root,
                "风暴子图归属不符"
            );
        }
        if family != CASTLE {
            ensure!(
                number(&fields, "[difficulty]")? == u32::from(difficulty)
                    && (id == root
                        || number(&fields, "[designate dungeon difficulty]")?
                            == u32::from(difficulty)),
                "逆鳞子图难度不符"
            );
        }
        let config = |id| PvfDungeon {
            id,
            town: source.town,
            area: source.area,
            maze: source.maze,
            selection: source.selection,
            drops: Default::default(),
            clear_experience: None,
        };
        let root_rules = Rules::load(self.archive, &config(root), &mut self.worlds)?;
        let mut entrance = Rules::load(self.archive, &config(id), &mut self.worlds)?;
        ensure!(
            root_rules == entrance && entrance.maze_quest.is_none(),
            "风暴入口条件不一致"
        );
        let mut shared_owners = BTreeSet::new();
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
        // 普通逆鳞根图明确忽略难度检查且同表存在其它有效档位时，省略的首档按零处理。
        let minimum_fame = guide.fame.get(&id).copied().flatten().and_then(|row| {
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
            mode,
            shared_owners,
        }));
        let dungeon = SoloDungeon::read_pvf(
            self.archive,
            &config(id),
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
                        | (CASTLE, _)
                ),
            "风暴路线不适用于该疲劳或任务规则"
        );
        Ok(dungeon)
    }
}

#[cfg(test)]
mod tests;

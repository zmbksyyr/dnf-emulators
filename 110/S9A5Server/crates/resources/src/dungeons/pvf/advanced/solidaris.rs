//! 索利达里斯普通高级地下城的原生候选航路。这里只确定可复核的布局，不执行战斗或随机抽取。
use super::*;

pub type Cell = [u8; 2];
type TextFields<'a> = &'a [(String, String)];

#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum ShipKind {
    Normal,
    Named,
    Boss,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Ship {
    pub map: u32,
    pub ship_type: u8,
    pub kind: ShipKind,
    pub monsters: Vec<u32>,
    /// 原主怪的创建触发序号，暂不解释触发时机。
    pub creation_triggers: Vec<i32>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Stage {
    pub candidate: u32,
    pub flag: char,
    pub minimum: usize,
    pub maximum: usize,
    pub cells: Vec<Cell>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Timing {
    pub fatigue: u32,
    pub clear_limit: u32,
    pub map_limit: u32,
    pub start: u32,
    pub reward: u32,
    pub retry: [u32; 2],
    pub disconnected: u32,
    pub revival_coins: u32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Buff {
    pub ship_type: u8,
    pub level: u8,
    pub state_index: u32,
    pub cooltime: u32,
    pub server_cooltime: u32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct BuffRules {
    pub object: u32,
    pub yujin: u32,
    pub default_levelup: u32,
    pub yujin_levelup: u32,
    pub start_random_levelup: u32,
    pub maximum_level: u8,
    pub jump: [u32; 3],
    pub levels: Vec<Buff>,
}

pub struct Route {
    pub entrance: Entrance,
    pub ships: BTreeMap<Cell, Ship>,
    pub stages: Vec<Stage>,
    pub start: Cell,
    pub boss: Cell,
    pub boss_target: u32,
    pub linked_clear_cell: Cell,
    pub timing: Timing,
    pub buffs: BuffRules,
}

impl Route {
    /// 校验可信调用方已给出的整局候选布局，保留其阶段和组内顺序。
    pub fn validate_candidates(&self, candidates: &[Vec<Cell>]) -> Result<()> {
        ensure!(
            candidates.len() == self.stages.len(),
            "索利达里斯候选阶段数量不符"
        );
        for (stage, cells) in self.stages.iter().zip(candidates) {
            ensure!(
                (stage.minimum..=stage.maximum).contains(&cells.len())
                    && cells.iter().copied().collect::<BTreeSet<_>>().len() == cells.len()
                    && cells.iter().all(|cell| stage.cells.contains(cell)),
                "索利达里斯候选坐标、数量或阶段不符"
            );
        }
        Ok(())
    }
}

fn blocks<'a>(fields: TextFields<'a>, start: &str, end: &str) -> Result<Vec<TextFields<'a>>> {
    let mut begin = None;
    let mut result = Vec::new();
    for (i, (tag, value)) in fields.iter().enumerate() {
        if tag == start {
            ensure!(
                begin.replace(i + 1).is_none() && value.trim().is_empty(),
                "索利达里斯配置块嵌套或带参数"
            );
        } else if tag == end {
            let first = begin.take().context("索利达里斯配置块缺少开始标签")?;
            ensure!(value.trim().is_empty(), "索利达里斯配置块结束标签带参数");
            result.push(&fields[first..i]);
        }
    }
    ensure!(
        begin.is_none() && !result.is_empty(),
        "索利达里斯配置块缺少或未闭合"
    );
    Ok(result)
}

fn row<'a>(fields: TextFields<'a>, tag: &str) -> Result<&'a str> {
    let mut values = fields.iter().filter(|(key, _)| key == tag);
    let value = values
        .next()
        .with_context(|| format!("索利达里斯缺少 {tag}"))?
        .1
        .trim();
    ensure!(values.next().is_none(), "索利达里斯重复 {tag}");
    Ok(value)
}

fn grid(fields: TextFields<'_>) -> Result<Vec<&str>> {
    ensure!(
        row(fields, "[/grid]")?.is_empty(),
        "索利达里斯坐标块未正确闭合"
    );
    Ok(row(fields, "[grid]")?.split_whitespace().collect())
}

fn block_tags(fields: TextFields<'_>, tags: &[&str]) -> bool {
    fields
        .iter()
        .map(|(tag, _)| tag.as_str())
        .eq(tags.iter().copied())
}

fn layout(
    fields: TextFields<'_>,
    difficulty: u8,
) -> Result<(BTreeMap<Cell, (u8, ShipKind)>, Vec<Stage>)> {
    let mut ships = BTreeMap::new();
    let mut types = BTreeSet::new();
    for block in blocks(fields, "[ship config]", "[/ship config]")? {
        let ship_type = u8::try_from(scalar(block, "[type]")?)?;
        ensure!(
            (1..=4).contains(&ship_type)
                && types.insert(ship_type)
                && block_tags(block, &["[type]", "[grid]", "[/grid]"]),
            "索利达里斯船型重复或字段无效"
        );
        let cells = grid(block)?;
        let (rows, tail) = cells.as_chunks::<3>();
        ensure!(
            tail.is_empty() && !rows.is_empty(),
            "索利达里斯船型坐标组无效"
        );
        for [x, y, kind] in rows {
            let cell = [x.parse()?, y.parse()?];
            let kind = match *kind {
                "`_`" => ShipKind::Normal,
                "`N`" => ShipKind::Named,
                "`B`" => ShipKind::Boss,
                _ => bail!("索利达里斯未知船种"),
            };
            ensure!(
                ships.insert(cell, (ship_type, kind)).is_none(),
                "索利达里斯船型坐标重复"
            );
        }
    }
    ensure!(types.len() == 4, "索利达里斯船型不完整");
    let mut candidates = BTreeMap::new();
    for block in blocks(fields, "[candidate grid]", "[/candidate grid]")? {
        let id = scalar(block, "[id]")?;
        let cells = grid(block)?;
        let (rows, tail) = cells.as_chunks::<2>();
        ensure!(
            tail.is_empty()
                && !rows.is_empty()
                && block_tags(block, &["[id]", "[grid]", "[/grid]"]),
            "索利达里斯候选坐标组无效"
        );
        let mut seen = BTreeSet::new();
        let mut group = Vec::new();
        for [x, y] in rows {
            let cell = [x.parse()?, y.parse()?];
            ensure!(
                ships.contains_key(&cell) && seen.insert(cell),
                "索利达里斯候选不在船型表中或重复"
            );
            group.push(cell);
        }
        ensure!(
            candidates.insert(id, group).is_none(),
            "索利达里斯候选组重复"
        );
    }
    let mut layouts = BTreeMap::new();
    for block in blocks(fields, "[layout gen]", "[/layout gen]")? {
        let [diff] = *integers(block, "[diff]")?.as_slice() else {
            bail!("索利达里斯难度声明不完整")
        };
        ensure!(
            diff <= 2
                && block_tags(block, &["[diff]", "[layout]", "[/layout]"])
                && row(block, "[/layout]")?.is_empty(),
            "索利达里斯布局声明无效"
        );
        let line: Vec<_> = row(block, "[layout]")?.split_whitespace().collect();
        let (rows, tail) = line.as_chunks::<4>();
        ensure!(tail.is_empty() && !rows.is_empty(), "索利达里斯阶段行缺列");
        let mut stages = Vec::new();
        for [id, flag, minimum, maximum] in rows {
            let candidate = id.parse()?;
            let flag = match *flag {
                "y" => 'y',
                "_" => '_',
                _ => bail!("索利达里斯未知布局标记"),
            };
            let cells = candidates
                .get(&candidate)
                .context("索利达里斯候选组未登记")?
                .clone();
            let minimum = minimum.parse()?;
            let maximum = maximum.parse()?;
            ensure!(
                minimum > 0 && minimum <= maximum && maximum <= cells.len(),
                "索利达里斯候选数量超出坐标组"
            );
            stages.push(Stage {
                candidate,
                flag,
                minimum,
                maximum,
                cells,
            });
        }
        ensure!(
            layouts.insert(diff, stages).is_none(),
            "索利达里斯同档布局重复"
        );
    }
    ensure!(layouts.len() == 3, "索利达里斯三档布局不完整");
    Ok((
        ships,
        layouts
            .remove(&u32::from(difficulty))
            .context("索利达里斯难度未开放")?,
    ))
}

fn buffs(fields: TextFields<'_>) -> Result<BuffRules> {
    let maximum_level = u8::try_from(scalar(fields, "[max buff level]")?)?;
    let mut states = BTreeSet::new();
    let mut levels = Vec::new();
    let mut keys = BTreeSet::new();
    for block in blocks(fields, "[buff data]", "[/buff data]")? {
        let ship_type = u8::try_from(scalar(block, "[ship type]")?)?;
        let level = u8::try_from(scalar(block, "[level]")?)?;
        let [state_index] = *integers(block, "[state index]")?.as_slice() else {
            bail!("索利达里斯增益状态编号不符")
        };
        ensure!(
            (1..=4).contains(&ship_type)
                && (1..=maximum_level).contains(&level)
                && states.insert(state_index)
                && keys.insert((ship_type, level)),
            "索利达里斯增益重复或范围无效"
        );
        levels.push(Buff {
            ship_type,
            level,
            state_index,
            cooltime: scalar(block, "[cooltime]")?,
            server_cooltime: scalar(block, "[server cooltime]")?,
        });
    }
    ensure!(
        keys.len() == 4 * usize::from(maximum_level)
            && states.iter().copied().eq(0..states.len() as u32),
        "索利达里斯增益档位不完整"
    );
    let jump = integers(fields, "[jump info]")?
        .try_into()
        .map_err(|_| anyhow::anyhow!("索利达里斯跳转参数不完整"))?;
    Ok(BuffRules {
        object: scalar(fields, "[buff object index]")?,
        yujin: scalar(fields, "[yujin monster index]")?,
        default_levelup: scalar(fields, "[default buff levelup]")?,
        yujin_levelup: scalar(fields, "[yujin buff levelup]")?,
        start_random_levelup: scalar(fields, "[start grid random buff levelup]")?,
        maximum_level,
        jump,
        levels,
    })
}

impl DungeonLoader<'_> {
    pub fn solidaris(&mut self, difficulty: u8) -> Result<Route> {
        let entrance = self.advanced_entrance(Kind::Solidaris, difficulty)?;
        let (_, path) = Kind::Solidaris.source();
        let fields = text_fields(&self.archive.read_text(path)?)?;
        // 均按普通块的精确名称查找。超世界使用完全不同的块名和图号。
        let (mut ship_types, stages) = layout(&fields, difficulty)?;
        let buffs = buffs(&fields)?;
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list
            .get(&i32::try_from(entrance.dungeon)?)
            .context("索利达里斯未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let dgn = sections(&tokens).collect::<Vec<_>>();
        let mut mazes = dgn.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        let maze = mazes.next().context("索利达里斯缺少迷宫")?;
        ensure!(mazes.next().is_none(), "索利达里斯迷宫声明重复");
        let [width, height] = pair(values(maze, "[size]")?).context("索利达里斯迷宫尺寸无效")?;
        let start = pair(values(maze, "[start map]")?).context("索利达里斯入口格无效")?;
        let boss = pair(values(maze, "[boss map]")?).context("索利达里斯首领格无效")?;
        ensure!(
            stages.first().is_some_and(|stage| stage.cells == [start])
                && stages.last().is_some_and(|stage| stage.cells == [boss]),
            "索利达里斯布局首尾与迷宫不符"
        );
        let basis = u8::try_from(number(header, "[basis level]")?)?;
        let maps = self.archive.shared_list("list/map.lst")?;
        let monsters = self.archive.shared_list("list/monster.lst")?;
        let passives = self.archive.shared_list("list/passiveobject.lst")?;
        ensure!(
            monsters.contains_key(&i32::try_from(buffs.yujin)?)
                && passives.contains_key(&i32::try_from(buffs.object)?),
            "索利达里斯增益对象未登记"
        );
        let (rows, tail) = values(maze, "[map specification]")?.as_chunks::<4>();
        ensure!(
            tail.is_empty() && !rows.is_empty(),
            "索利达里斯地图行不完整"
        );
        let mut ships = BTreeMap::new();
        let mut ids = BTreeSet::new();
        let mut boss_link = None;
        let mut boss_target = None;
        for [kind, x, y, id] in rows {
            let cell = coordinates(x, y).context("索利达里斯地图坐标无效")?;
            let [x, y] = cell;
            let map = positive(id).context("索利达里斯地图编号无效")?;
            ensure!(
                x < width
                    && y < height
                    && ids.insert(map)
                    && word(kind) == Some(if cell == boss { "boss" } else { "map" }),
                "索利达里斯地图类型、坐标或编号冲突"
            );
            let (ship_type, kind) = ship_types
                .remove(&cell)
                .context("索利达里斯地图未配置船型")?;
            let path = maps
                .get(&i32::try_from(map)?)
                .context("索利达里斯地图未登记")?;
            let tokens = self.archive.read_tokens(&crate::towns::map_path(path))?;
            let actors = read_monsters(&tokens, Some(entrance.dungeon), basis, &monsters, None)?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            let mut leaders = actors
                .iter()
                .filter(|actor| actor.boss && !actor.nonblocking);
            if cell == boss {
                ensure!(kind == ShipKind::Boss, "索利达里斯首领船型不符");
                let leader = leaders.next().context("索利达里斯末房缺少首领")?;
                boss_target = Some(leader.template);
                boss_link = Some(number(&fields, "[map index]")?);
            }
            ensure!(leaders.next().is_none(), "索利达里斯出现额外首领");
            let creation_triggers = field(&fields, "[monster create trigger]")
                .iter()
                .map(|v| v.value)
                .collect();
            ships.insert(
                cell,
                Ship {
                    map,
                    ship_type,
                    kind,
                    monsters: actors.into_iter().map(|actor| actor.template).collect(),
                    creation_triggers,
                },
            );
        }
        ensure!(ship_types.is_empty(), "索利达里斯船型坐标缺少地图");
        let boss_target = boss_target.context("索利达里斯首领目标缺失")?;
        let boss_link = boss_link.context("索利达里斯首领关联图缺失")?;
        let (&linked_clear_cell, _) = ships
            .iter()
            .find(|(cell, ship)| {
                **cell != boss
                    && ship.map == boss_link
                    && ship.kind == ShipKind::Boss
                    && ship.monsters.is_empty()
            })
            .context("索利达里斯关联图不符")?;
        ensure!(
            stages
                .iter()
                .all(|stage| !stage.cells.contains(&linked_clear_cell)),
            "索利达里斯关联图不能作为战斗节点"
        );
        let timing = Timing {
            fatigue: scalar(&fields, "[need fatigue]")?,
            clear_limit: scalar(&fields, "[dungeon clear limit time]")?,
            map_limit: number(maze, "[max time]")?,
            start: scalar(&fields, "[start time]")?,
            reward: scalar(&fields, "[reward time]")?,
            retry: integers(&fields, "[retry dungeon time]")?
                .try_into()
                .map_err(|_| anyhow::anyhow!("索利达里斯再次挑战参数不完整"))?,
            disconnected: scalar(&fields, "[disconn member wait time]")?,
            revival_coins: number(header, "[coin limit]")?,
        };
        Ok(Route {
            entrance,
            ships,
            stages,
            start,
            boss,
            boss_target,
            linked_clear_cell,
            timing,
            buffs,
        })
    }
}

#[cfg(test)]
mod tests;

use super::entrance::Rules;
use super::experience::{MonsterExperienceRoute, MonsterRank};
use super::{ClearExperience, Layer, MAX_ROOMS, Monster, MonsterExperience, PvfDungeon, Room, SoloDungeon, loot};
mod cinematic;
mod death;
pub use death::death_movies;
mod actions;
mod objects;
mod return_movie;
mod story_warp;
mod tournament;
mod maps;
mod grid;
mod seon;
mod seon_story;
mod sudden;
pub mod advanced;
pub mod arbitrator;
pub mod harlem;
pub mod lost_land;
pub mod library;
pub mod scriptorium;
pub mod stage;
pub mod storm;
#[cfg(test)]
mod ordinary_actors;
#[cfg(test)]
mod champion;
#[cfg(test)]
mod encounters;
#[cfg(test)]
mod variants;
#[cfg(test)]
mod skycastle;
#[cfg(test)]
mod ordinary;
use crate::{
    items::ItemCatalog,
    pvf::tokens::{resource_path, sections},
    pvf::{Archive, Token}, tutorial,
};
use anyhow::{Context, Result, bail, ensure};
use std::collections::{BTreeMap, BTreeSet, HashSet, VecDeque};
use std::io::Write;
use std::sync::Arc;

/// 只在同一个归档及物品目录的装配期间复用，发布目录前释放。
pub struct DungeonLoader<'a> {
    archive: &'a mut Archive,
    preparation: Preparation<'a>,
    worlds: Option<super::entrance::Worlds>,
    skipped: usize,
}

#[derive(Default)]
struct Preparation<'a> {
    experience: Option<&'a ClearExperience>,
    monster_experience: Option<&'a MonsterExperience>,
    loot: loot::Preparation,
    maps: maps::MapCache,
    objects: objects::Preparation,
    allies: BTreeSet<i32>,
    normal_fame: Option<BTreeMap<u32, Option<u32>>>,
    seon_fame: Option<BTreeMap<u32, Option<[u32; 5]>>>,
}

impl<'a> DungeonLoader<'a> {
    pub fn new(
        archive: &'a mut Archive,
        experience: Option<&'a ClearExperience>,
        monster_experience: Option<&'a MonsterExperience>,
    ) -> Self {
        Self {
            archive,
            preparation: Preparation { experience, monster_experience, ..Default::default() },
            worlds: None,
            skipped: 0,
        }
    }

    pub fn archive(&mut self) -> &mut Archive {
        self.archive
    }

    /// 最近一次自动发现时入口、迷宫规则与独立布局解析失败的次数。
    pub fn skipped_count(&self) -> usize {
        self.skipped
    }

    /// 追加离线物品后，按新目录重新建立掉落和场景消耗品映射。
    pub fn reset_items(&mut self) {
        self.preparation.loot = Default::default();
        self.preparation.objects = Default::default();
    }

    pub fn configured(&mut self, config: &PvfDungeon, items: &mut ItemCatalog) -> Result<SoloDungeon> {
        let entrance = Rules::load(self.archive, config, &mut self.worlds)?;
        SoloDungeon::read_pvf(self.archive, config, items, &mut self.preparation, None, entrance, None)
    }

    pub fn discover(&mut self, items: &mut ItemCatalog) -> Result<Vec<SoloDungeon>> {
        let mut accepted = Vec::<SoloDungeon>::new();
        let mut layouts = BTreeMap::<_, Option<usize>>::new();
        let mut rooms = HashSet::<Arc<Room>>::new();
        self.skipped = 0;
        let trace = std::env::var("DNF_RESOURCE_TRACE").as_deref() == Ok("1");
        let paths = trace.then(|| self.archive.shared_list("list/dungeon.lst")).transpose()?;
        let mut details = Vec::new();
        let mut skipped_layouts = 0;
        let skipped_entries = super::entrance::discover(self.archive, &mut self.worlds, trace, |archive, source, rules, sections, direct_story| {
            let variants = if seon::dedicated(sections) {
                match seon::requirements(archive, &source, rules, sections, &mut self.preparation.seon_fame) {
                    Ok(variants) => variants,
                    Err(error) => {
                        skipped_layouts += 1;
                        if trace { details.push(format!("跳过神界副本 {}: {error:#}", source.id)); }
                        return;
                    }
                }
            } else {
                let mut variants = vec![rules.clone()];
                match seon_story::requirements(archive, &source, &rules, sections, direct_story) {
                    Ok(extra) => variants.extend(extra),
                    Err(error) => {
                        skipped_layouts += 1;
                        if trace { details.push(format!("保留神界剧情 {} 的原档，追加档不可用: {error:#}", source.id)); }
                    }
                }
                variants
            };
            for rules in variants {
                let key = (source.id, source.maze, rules.maze_quest, rules.seon.map(|(difficulty, _)| difficulty));
                // 只为已经能够正确装配的原有剧情迷宫追加难度，不靠新档旁路原布局校验。
                if rules.maze_quest.is_some() && rules.seon.is_some()
                    && !matches!(layouts.get(&(source.id, source.maze, rules.maze_quest, None)), Some(Some(_))) {
                    continue;
                }
                if let Some(index) = layouts.get(&key) {
                    if let Some(index) = index {
                        let mut route = accepted[*index].clone();
                        route.town = source.town;
                        route.area = source.area;
                        route.selection = source.selection;
                        route.minimum_level = route.minimum_before_town.max(rules.minimum_level);
                        route.entrance = rules;
                        accepted.push(route);
                    }
                    continue;
                }
                match SoloDungeon::read_pvf(
                    archive, &source, items, &mut self.preparation, None, rules, Some(sections),
                ) {
                    Ok(mut dungeon) => {
                        // The same map can have different exits, levels, actors or rewards per maze and difficulty.
                        for room in &mut dungeon.rooms {
                            if let Some(shared) = rooms.get(room.as_ref()) {
                                *room = shared.clone();
                            } else {
                                rooms.insert(room.clone());
                            }
                        }
                        layouts.insert(key, Some(accepted.len()));
                        accepted.push(dungeon);
                    }
                    Err(error) => {
                        layouts.insert(key, None);
                        skipped_layouts += 1;
                        if let Some(paths) = &paths {
                            details.push(format!(
                                "跳过 PVF 副本 {} ({}) 迷宫 {} 入口 {}:{} 难度 {:?}: {error:#}",
                                source.id, paths.get(&(source.id as i32)).map_or("", String::as_str), source.maze, source.town, source.area, key.3,
                            ));
                        }
                    }
                }
            }
        })?;
        // N5 公布最高连续可选档位。普通五档不齐保持关闭，剧情追加三档不齐保留原 d0。
        let mut installed = BTreeMap::<_, u8>::new();
        for route in &accepted {
            if let Some((difficulty, _)) = route.entrance.seon {
                *installed.entry((route.id, route.town, route.area, route.maze, route.story_quest())).or_default() |= 1 << difficulty;
            }
        }
        accepted.retain(|route| route.entrance.seon.is_none()
            || installed[&(route.id, route.town, route.area, route.maze, route.story_quest())]
                == if route.story_quest().is_some() { 0b1110 } else { 0b1_1111 });
        skipped_layouts += installed.iter().filter(|(key, mask)| **mask != if key.4.is_some() { 0b1110 } else { 0b1_1111 }).count();
        self.skipped = skipped_entries + skipped_layouts;
        // Keep entrance diagnostics ahead of route diagnostics even when reading each DGN once.
        for message in details {
            let _ = writeln!(std::io::stderr(), "{message}");
        }
        Ok(accepted)
    }

    pub fn tutorial(&mut self, route: tutorial::Route, items: &mut ItemCatalog) -> Result<SoloDungeon> {
        let config = PvfDungeon { id: route.dungeon, town: route.destination.town, area: route.destination.area,
            selection: tutorial::GATE, maze: 0, drops: BTreeMap::new(), clear_experience: Some(0) };
        SoloDungeon::read_pvf(
            self.archive, &config, items, &mut self.preparation,
            Some(route), Rules::default(), None,
        )
    }
}

impl SoloDungeon {
    pub fn from_pvf(
        archive: &mut Archive,
        config: &PvfDungeon,
        items: &mut ItemCatalog,
        experience: Option<&ClearExperience>,
        monster_experience: Option<&MonsterExperience>,
    ) -> Result<Self> {
        DungeonLoader::new(archive, experience, monster_experience).configured(config, items)
    }

    pub fn discover(
        archive: &mut Archive,
        items: &mut ItemCatalog,
        experience: Option<&ClearExperience>,
        monster_experience: Option<&MonsterExperience>,
    ) -> Result<Vec<Self>> {
        DungeonLoader::new(archive, experience, monster_experience).discover(items)
    }

    pub fn from_tutorial(archive: &mut Archive, route: tutorial::Route, items: &mut ItemCatalog) -> Result<Self> {
        DungeonLoader::new(archive, None, None).tutorial(route, items)
    }

    fn read_pvf(
        archive: &mut Archive,
        config: &PvfDungeon,
        items: &mut ItemCatalog,
        preparation: &mut Preparation<'_>,
        tutorial: Option<tutorial::Route>,
        mut entrance: Rules,
        discovered: Option<&[(&str, &[Token])]>,
    ) -> Result<Self> {
        let mut drops = BTreeMap::new();
        for (key, items) in &config.drops {
            let template = key
                .parse::<u32>()
                .with_context(|| format!("怪物编号 {key} 无效"))?;
            ensure!(
                drops.insert(template, items.as_slice()).is_none(),
                "掉落怪物编号重复"
            );
        }
        let maps = archive.shared_list("list/map.lst")?;
        let monsters = archive.shared_list("list/monster.lst")?;
        // 入口扫描已对整个 DGN 分段，所有迷宫和掉落组共用这份只读视图。
        let (tokens, fields);
        let sections = if let Some(fields) = discovered {
            fields
        } else {
            let dungeons = archive.shared_list("list/dungeon.lst")?;
            let path = dungeons.get(&i32::try_from(config.id)?).context("PVF 副本编号不存在")?;
            tokens = archive.read_tokens(&resource_path("dungeon", path))?;
            fields = sections(&tokens).collect::<Vec<_>>();
            &fields
        };
        let selected;
        let sections = if let Some((difficulty, _)) = entrance.seon {
            ensure!(seon::dedicated(sections) == entrance.maze_quest.is_none(), "神界难度与原生类型不符");
            selected = seon::select_drop_group(sections, difficulty)?;
            selected.as_slice()
        } else {
            ensure!(!seon::dedicated(sections), "神界普通本需要按实际开放档位装配");
            sections
        };
        if advanced::dedicated(sections) {
            bail!("高级图需要专用入口，不能按普通迷宫装配");
        }
        ensure!(!sections.iter().any(|(tag, row)| *tag == "[dungeon type]"
            && row.iter().any(|v| word(v) == Some("lost land"))), "遗忘之地需要专用入口");
        let mut mazes = sections.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        let minimum = level(field(header, "[minimum required level]"), 1)?;
        let basis = level(field(header, "[basis level]"), minimum)?;
        let maze = mazes
            .nth(usize::from(config.maze))
            .context("PVF 迷宫不存在")?;
        if entrance.harlem.is_none() && (harlem::dedicated(header) || harlem::dedicated(maze)) {
            bail!("该地下城需要专用入口，不能按普通迷宫装配");
        }
        let arbitrator = entrance.arbitrator.is_some();
        if !arbitrator && field(maze, "[quest connection]").is_empty()
            && matches!(field(header, "[dungeon type]"), [kind] if word(kind)==Some("arbitrator"))
        {
            bail!("均衡仲裁者需要专用入口");
        }
        let story_quests = field(header, "[quest list]");
        if tutorial.is_some() {
            ensure!(header.iter().chain(maze).any(|(tag, values)| *tag == "[tutorial dungeon]"
                && matches!(values, [token] if positive(token) == Some(1))), "资源未声明为职业教程副本");
        } else if entrance.maze_quest.is_none() {
            entrance.bind_maze(archive, config.id, field(maze, "[quest connection]"), story_quests)?;
        }
        if entrance.storm.is_none() && entrance.maze_quest.is_none() && storm::dedicated(sections) {
            bail!("风暴副本需要专用入口");
        }
        if matches!(config.id, 100002511 | 100002512)
            && tutorial.is_none() && entrance.maze_quest.is_none()
            && header.iter().chain(maze).any(|(tag, row)| {
                *tag == "[dungeon type]" && row.iter().any(|token| word(token) == Some("guidance of wisdom"))
            })
        {
            bail!("裂缝副本需要专用入口");
        }
        let borderline = entrance.borderline.is_some();
        if !borderline && entrance.maze_quest.is_none()
            && sections.iter().any(|(k, row)| *k == "[dungeon type]"
                && row.iter().any(|t| word(t) == Some("the borderline")))
        {
            bail!("异面边界需要专用入口");
        }
        let pools = objects::Pools::new(maze, sections);
        // 风暴的全图禁经验标记可能位于最后一个迷宫之后，不能只检查抽中的那段。
        let storm_no_exp = entrance.storm.as_ref().is_some_and(|s|
            s.stage.disable_exp || s.stage.no_experience_monster_and_result);
        let difficulty = entrance.seon.map_or_else(|| entrance.storm.as_ref().map_or(0, |s| s.difficulty), |(difficulty, _)| difficulty);
        let monster_experience = preparation.monster_experience
            .filter(|_| tutorial.is_none() && !storm_no_exp && !borderline && !arbitrator)
            .map(|rules| rules.route(header, maze, entrance.maze_quest.is_some(), difficulty))
            .transpose()?.flatten();
        let (starts, rest) = field(maze, "[start map]").as_chunks::<2>();
        ensure!(rest.is_empty(), "迷宫入口坐标不完整");
        let start = starts.first().and_then(|row| pair(row)).context("迷宫缺少有效入口")?;
        let boss = pair(field(maze, "[boss map]")).context("迷宫需要一个固定首领格")?;
        // 有的迷宫在门网格前重新声明尺寸，后一次覆盖前一次。
        let [width, height] = maze.iter().rev().find(|(tag, _)| *tag == "[size]")
            .and_then(|(_, v)| pair(v)).context("迷宫尺寸字段无效")?;
        // 教程中的双向传送仅在与现有房门重合时可用，装配完迷宫后再核对两端。
        let tutorial_warp = tutorial.and_then(|_| {
            let mut warps = maze.iter().enumerate().filter(|(_, (tag, _))| *tag == "[warp map condition]");
            let (i, _) = warps.next()?;
            let [("[warp map condition]", []), ("[source grid pos]", a), ("[dest grid pos]", b),
                ("[source grid pos]", c), ("[dest grid pos]", d), ("[/warp map condition]", [])]
                = maze.get(i..i + 6)? else { return None };
            (a == d && b == c && warps.next().is_none()).then_some((pair(a)?, pair(b)?))
        });
        let clear = maze.iter().position(|(tag, _)| *tag == "[clear condition]")
            .map(|i| match maze.get(i..i+3) {
                Some([("[clear condition]", []), (kind @ ("[hunt boss]" | "[clear map]" | "[destroy object]"), [id, count]),
                      ("[/clear condition]", [])]) if positive(count) == Some(1) => {
                    let target = positive(id).context("清场目标无效")?;
                    if entrance.maze_quest.is_none() && !(arbitrator && *kind == "[hunt boss]") {
                        let dungeon_type = field(maze, "[dungeon type]").first()
                            .or_else(|| field(header, "[dungeon type]").first())
                            .and_then(|t| t.text.as_deref()).unwrap_or("未声明");
                        bail!("非剧情迷宫未支持清场条件，类型 {dungeon_type}，目标 {kind} {target}");
                    }
                    Ok((*kind, target))
                }
                _ => bail!("未支持的剧情清场条件"),
            }).transpose()?;
        let weekly_storm = entrance.storm.as_ref().is_some_and(|s| matches!(s.mode, storm::Mode::Weekly { .. }));
        let dedicated_warps = weekly_storm || borderline;
        ensure!(
            maze.iter().filter(|(tag, _)| *tag == "[clear condition]").count() <= 1
            && !maze.iter().any(|(tag, values)| match *tag {
                "[move map even enemy]" => !values.is_empty() && !matches!(*values, [flag] if flag.kind == 0 && flag.value == 0),
                "[warp map condition]" => !dedicated_warps && entrance.maze_quest.is_none() && tutorial_warp.is_none(),
                "[hell entrance]" => true,
                _ => false,
            }),
            "PVF 迷宫需要传送、特殊清图或带怪移动"
        );
        let specification = maze.iter().find(|(tag,v)| *tag == "[map specification]" && !v.is_empty())
            .map_or(&[][..], |(_,v)| *v);
        // layered 可夹在任意两行之间，地图编号一直读到下一行的类型标记。
        let mut placements = Vec::new();
        // 大会 DGN 只给入口格与任务连接，场地图由该 QST 的清图目标和 MAP 归属共同确定。
        let tournament = matches!(field(maze, "[tournament dungeon]"), [flag] if positive(flag) == Some(1));
        if tournament && specification.is_empty() {
            let quest = entrance.maze_quest.context("缺少武斗大会任务连接")?;
            let map = quest_target_map(archive, quest)?.context("武斗大会任务缺少场地图")?;
            let path = maps.get(&i32::try_from(map)?).context("未登记武斗大会地图")?;
            placements.push((crate::towns::map_path(path).to_lowercase(), start, map));
        }
        let mut layered = BTreeMap::<[u8;2], Vec<(String, u32)>>::new();
        let mut rows = specification;
        let mut has_candidates = false;
        let mut fixed_boss = false;
        while let [kind, x, y, map, tail @ ..] = rows {
            let (extra, rest) = tail.split_at(tail.iter().take_while(|v| v.kind == 0).count());
            rows = rest;
            let cell = coordinates(x, y).context("地图坐标无效")?;
            let [x, y] = cell;
            ensure!(x < width && y < height, "地图坐标超出迷宫");
            if word(kind) == Some("layered") {
                ensure!(entrance.maze_quest.is_some(), "分层需要剧情入口");
                let stages = layered.entry(cell).or_default();
                for token in std::iter::once(map).chain(extra) {
                    let id = positive(token).context("剧情分层编号无效")?;
                    let path = maps.get(&i32::try_from(id)?).context("剧情分层未登记")?;
                    stages.push((crate::towns::map_path(path).to_lowercase(), id));
                }
                ensure!(stages.len() <= MAX_ROOMS, "剧情层数过多");
                continue;
            }
            // map 和 boss 同行的多个编号是同格候选，按声明取首项。重复声明仅沿用剧情规则。
            if entrance.maze_quest.is_some() {
                if let Some(index) = placements.iter().position(|(_, pos, _)| *pos == cell) {
                    if cell == boss && word(kind) == Some("boss") {
                        placements.remove(index);
                    } else {
                        continue;
                    }
                }
            } else if !extra.is_empty() {
                ensure!(extra.iter().all(|id| positive(id).is_some()),
                    "普通候选地图声明无效");
                has_candidates = true;
            }
            let map = positive(map).context("地图编号无效")?;
            let path = maps
                .get(&i32::try_from(map)?)
                .context("PVF 地图编号不存在")?;
            let path = crate::towns::map_path(path);
            let path = if path.is_ascii() { path } else { path.to_lowercase() };
            ensure!(word(kind) == Some(if cell == boss { "boss" } else { "map" })
                || (tutorial.is_some() || entrance.maze_quest.is_some()) && word(kind) == Some("map"),
                "迷宫存在未支持的地图声明");
            if cell == boss {
                fixed_boss = word(kind) == Some("boss") && extra.is_empty();
            }
            placements.push((path, cell, map));
        }
        ensure!(rows.is_empty() && (1..=MAX_ROOMS).contains(&placements.len()), "迷宫地图表长度无效");
        let cells: BTreeSet<_> = placements.iter().map(|(_, cell, _)| *cell).collect();
        if has_candidates || starts.len() > 1 {
            ensure!(tutorial.is_none() && entrance.maze_quest.is_none() && !tournament,
                "多入口仅用于普通迷宫");
            ensure!(starts.iter().all(|row| pair(row).is_some_and(|cell| cells.contains(&cell))),
                "迷宫入口候选不在地图表中");
        }
        let doors = field(maze, "[greed]");
        let used_height = cells.iter().map(|[_, y]| y + 1).max().unwrap_or(height);
        let grid = if entrance.maze_quest.is_some() && used_height < height
            && matches!(doors, [grid] if word(grid).is_some_and(|s|
                s.bytes().filter(|b| !b.is_ascii_whitespace()).count() == 2 * usize::from(width) * usize::from(used_height))) {
            door_grid(doors, width, used_height)?
        } else {
            door_grid(doors, width, height)?
        };
        if entrance.storm.is_some() || entrance.seon.is_some() && entrance.maze_quest.is_none() {
            check_door_cells(&grid, width, &cells)?;
        }
        let sudden = placements.iter().any(|(path, _, _)| path.contains("/suddendungeonmissionsystem/"));
        let minimum_fame = if sudden {
            let mut modes = sections.iter().filter(|(tag, _)| *tag == "[dungeon mode script]");
            ensure!(tutorial.is_none() && entrance.maze_quest.is_none() && !tournament
                && !has_candidates && starts.len() == 1
                && matches!(modes.next(), Some((_, [mode])) if word(mode) == Some("110LvNormalDungeon"))
                && modes.next().is_none()
                && sections.iter().any(|(tag, _)| *tag == "[enter limit anti evil]"),
                "突发任务占位图不属于已确认的普通迷宫");
            let fame = grid::normal_requirement(archive, &mut preparation.normal_fame, config.id, sections)?;
            sudden::detach(archive, config.id, &mut placements, width, &grid, start, boss)?;
            fame
        } else if let Some(rule) = entrance.borderline.as_ref() {
            rule.minimum_fame
        } else {
            entrance.seon.map(|(_, fame)| fame)
                .or_else(|| entrance.storm.as_ref().and_then(|s| s.minimum_fame))
                .unwrap_or(0)
        };
        ensure!(layered.keys().all(|cell| cells.contains(cell)), "分层缺少基础地图");
        let mut warps = BTreeMap::<_, Vec<_>>::new();
        if entrance.maze_quest.is_some() || dedicated_warps {
            for block in maze.split(|(tag, _)| *tag == "[warp map condition]").skip(1) {
                let end = block.iter().position(|(tag, _)| *tag == "[/warp map condition]").context("未闭合的传送配置")?;
                let (pairs, rest) = block[..end].as_chunks::<2>();
                ensure!(rest.is_empty(), "缺少传送目标");
                ensure!(!dedicated_warps || !pairs.is_empty(), "专用副本传送表为空");
                for row in pairs {
                    let [("[source grid pos]", from), ("[dest grid pos]", to)] = row else { bail!("传送条件不受支持") };
                    let from = pair(from).context("传送起点无效")?;
                    let to = pair(to).context("传送终点无效")?;
                    // 个别剧情迷宫沿用了其它布局的传送表，只有本迷宫真实存在的两端才能连接。
                    if from != to && cells.contains(&from) && cells.contains(&to) {
                        warps.entry(from).or_default().push(to);
                    } else if dedicated_warps {
                        bail!("专用副本传送目标不在当前迷宫");
                    }
                }
            }
        }
        // 一觉等迷宫的 Boss 格只是途中演出，明确的清图条件决定实际结算房。
        let finish = if let Some(("[clear map]", target)) = clear {
            let mut candidates = placements.iter().filter(|(_, cell, map)| {
                layered.get(cell).and_then(|stages| stages.last()).map_or(*map, |(_, id)| *id) == target
            });
            let cell = candidates.next().context("剧情清图目标不在迷宫")?.1;
            ensure!(candidates.next().is_none(), "剧情清图目标不唯一");
            cell
        } else { boss };
        if let Some(map) = tutorial.and_then(|route| route.start_map)
            && start == [0, 0] && !placements.iter().any(|(_, cell, _)| *cell == start)
        {
            let path = maps.get(&i32::try_from(map)?).context("时空之门缺少首图")?;
            placements.push((crate::towns::map_path(path), start, map));
        }
        let paths = placements.iter().map(|(path, _, _)| path)
            .chain(layered.values().flatten().map(|(path, _)| path));
        let scripts = preparation.maps.load(archive, paths)?;
        let finish_map = placements.iter().find_map(|(_, cell, map)| (*cell == finish).then_some(*map));
        let mut rooms = BTreeMap::new();
        let mut off_map_door = false;
        let mut ordinary_apc = false;
        for (path, cell, map) in placements {
            let [x, y] = cell;
            let tokens = &scripts[path.as_str()];
            // 已绑定的剧情迷宫会直接借用其它副本的 MAP，包含末房和分层。
            let owner = if let Some(storm) = entrance.storm.as_deref() {
                Some(storm.map_owner(tokens, config.id, cell == boss)?)
            } else {
                (tournament || entrance.maze_quest.is_none()).then_some(config.id)
            };
            let place_actors = tutorial.is_none() && entrance.maze_quest.is_none() && !tournament
                && actions::ordinary_actor_rows(archive, tokens, &mut preparation.allies)
                    .with_context(|| format!("PVF 地图 {map} 的协助角色"))?;
            let mut actors = read_monsters(tokens, owner, basis, &monsters, monster_experience.as_ref())
                .with_context(|| format!("PVF 地图 {map}"))?;
            let bracket = if tournament {
                Some(tournament::opponents(tokens, &monsters, basis, monster_experience.as_ref(), &mut actors)?)
            } else { None };
            let room_object_rewards = if let Some(rule) = entrance.arbitrator.as_ref().filter(|_| cell == finish) {
                // 专用装配已核对末房唯一的深渊柱及两阶段分组。
                rule.pillar.place(map, basis, &monsters, &mut actors)?;
                Vec::new()
            } else {
                objects::read(archive, tokens, &pools, items, &monsters, monster_experience.as_ref(),
                    &mut actors, &mut preparation.objects, tutorial.is_some())
                    .with_context(|| format!("PVF 地图 {map} 的场景对象"))?
            };
            let mut scene = maps::SceneScripts { archive, cache: &mut preparation.maps };
            if place_actors {
                actions::characters(&mut scene, tokens, &mut actors, false)
                    .with_context(|| format!("PVF 地图 {map} 的普通战斗角色"))?;
                ordinary_apc = true;
            }
            let mut layers = Vec::new();
            let mut return_gate = None;
            let mut return_movie = None;
            let mut return_to_original = false;
            let mut post_clear_scenes = false;
            let mut epilogue_retirement = None;
            if let Some(stages) = layered.get(&cell) {
                // QST 目标与末层切换动作共同区分线性切层、演出回访和战斗回访。
                let end = &stages.last().unwrap().0;
                let original_goal = cell == finish && clear.is_none()
                    && quest_target_map(scene.archive, entrance.maze_quest.unwrap())? == Some(map);
                return_to_original = original_goal && cinematic::changes_map(&mut scene, end, &scripts[end.as_str()])?;
                if return_to_original {
                    return_gate = cinematic::cycle_gate(&mut scene, &path, map, tokens, &mut actors)?
                        .map(|(gate, _)| gate);
                } else if cell == finish && clear.is_some() {
                    actions::characters(&mut scene, tokens, &mut actors, false)?;
                    // 一觉的切层条件来自 DGN 和职业演出，入口房本身可无 MAP 动作。
                    if cell == boss {
                        cinematic::story_stage(&mut scene, &path, map, tokens, &mut actors, false)?;
                    } else {
                        actions::story_encounter(&mut scene, &path, tokens, &mut actors, true)?;
                    }
                } else {
                    cinematic::validate_layer_entry(&mut scene, &path, map, tokens, &mut actors)?;
                }
                for (i, (layer_path, layer_map)) in stages.iter().enumerate() {
                    let layer_tokens = &scripts[layer_path.as_str()];
                    let mut group = read_monsters(layer_tokens, owner, basis, &monsters, monster_experience.as_ref())?;
                    let object_rewards = objects::read(scene.archive, layer_tokens, &pools, items, &monsters,
                        monster_experience.as_ref(), &mut group, &mut preparation.objects, false)
                        .with_context(|| format!("分层地图 {layer_map} 的场景对象"))?;
                    let last = i + 1 == stages.len();
                    if return_gate.is_some() && last {
                        let (gate, exit) = cinematic::cycle_gate(&mut scene, layer_path, *layer_map, layer_tokens, &mut group)?
                            .context("镜像返回缺少死亡门槛")?;
                        ensure!(group.iter().all(|a| a.nonblocking || a.ordinal == gate), "镜像演出尚有其他敌人");
                        return_movie = return_movie::read(&mut scene, &exit, layer_tokens, map, tokens, &mut actors)?;
                    } else if (!last || return_to_original) && return_gate.is_none() && clear.is_none() {
                        cinematic::validate_layer_entry(&mut scene, layer_path, *layer_map, layer_tokens, &mut group)?;
                    } else if !last {
                        cinematic::story_stage(&mut scene, layer_path, *layer_map, layer_tokens, &mut group, false)?;
                    } else if let Some((kind, target)) = clear.filter(|_| cell == finish) {
                        cinematic::story_stage(&mut scene, layer_path, *layer_map, layer_tokens, &mut group, last)
                            .with_context(|| format!("剧情分层 {layer_map}"))?;
                        if kind == "[hunt boss]" {
                            let boss = group.iter_mut().find(|m| m.template == target && m.boss)
                                .context("剧情末层未声明清场指定首领")?;
                            boss.nonblocking = false;
                        } else {
                            ensure!(*layer_map == target, "剧情清场条件与末层不符");
                        }
                    } else {
                        actions::interpret(&mut scene, layer_path, *layer_map, layer_tokens, &mut group, cell == finish, true)?;
                    }
                    actions::characters(&mut scene, layer_tokens, &mut group, false)?;
                    cinematic::opening_retirements(&mut scene, layer_path, *layer_map, layer_tokens, &mut group)?;
                    layers.push(Layer {map:*layer_map, monsters:group, key_offset:0, object_rewards});
                }
                if original_goal && !return_to_original && let [layer] = layers.as_mut_slice()
                    && layer.monsters.iter().any(|a| !a.nonblocking && a.cinematic_retirement)
                    && matches!(cinematic::changes_map(&mut scene, &path, tokens), Ok(false))
                {
                    epilogue_retirement = cinematic::story_epilogue(
                        &mut scene, &path, map, tokens, &mut actors, layer, (end, &scripts[end.as_str()]),
                    )?;
                }
                post_clear_scenes = original_goal && !return_to_original
                    && layers.iter().all(|layer| layer.monsters.iter().all(|a| a.nonblocking));
            }
            let (boss_retirements, boss_retirement_threshold) = if tutorial.is_some() {
                cinematic::classify_tutorial_objects(&mut scene, &path, tokens, &monsters, &mut actors)
                    .with_context(|| format!("PVF 地图 {map} 的教程对象"))?;
                cinematic::validate_tutorial_retirements(&mut scene, &path, map, tokens, &mut actors, false)?;
                actions::characters(&mut scene, tokens, &mut actors, true)
                    .with_context(|| format!("PVF 地图 {map} 的教程角色"))?;
                (Vec::new(), 0)
            } else if tournament {
                // 竞赛对手由签表生成，不使用普通地图的演出撤场名单。
                (Vec::new(), 0)
            } else if layers.is_empty() && finish != boss && cell != finish {
                actions::story_encounter(&mut scene, &path, tokens, &mut actors, false)?;
                (Vec::new(), 0)
            } else if layers.is_empty() {
                actions::interpret(&mut scene, &path, map, tokens, &mut actors, cell == finish, entrance.maze_quest.is_some())
                    .with_context(|| format!("PVF 地图 {map} 的动作"))?
            } else {
                (Vec::new(), 0)
            };
            if tutorial.is_none() && entrance.maze_quest.is_some() {
                if !actors.iter().any(|m| m.ai_character) {
                    actions::characters(&mut scene, tokens, &mut actors, false)
                        .with_context(|| format!("剧情地图 {map} 的协助角色"))?;
                }
                cinematic::opening_retirements(&mut scene, &path, map, tokens, &mut actors)?;
            }
            // 从末尾向前分配，旧版单对象分层的键保持不变。
            let mut remaining = super::room_key_capacity(&actors, &layers)?;
            for layer in &mut layers {
                remaining -= layer.monsters.len();
                layer.key_offset = remaining;
            }
            let offset = usize::from(y) * usize::from(width) + usize::from(x);
            let mut exits = if tournament || entrance.maze_quest.is_some() && cells.len() == 1 { 0 } else { grid[offset] };
            if !off_map_door && y > 0 && exits & 2 != 0 && grid[offset - usize::from(width)] == 8
                && entrance.maze_quest.is_some()
                && !cells.contains(&[cell[0], cell[1] - 1])
                && north_gate_outside(tokens)
                && !actors.is_empty() && actors.iter().all(|actor| actor.nonblocking)
            {
                cinematic::validate(&mut scene, &path, map, tokens, &actors)
                    .with_context(|| format!("PVF 地图 {map} 的演出门"))?;
                exits &= !2;
                off_map_door = true;
            }
            for actor in actors.iter_mut().chain(layers.iter_mut().flat_map(|l| &mut l.monsters))
                .filter(|actor| !actor.nonblocking && !actor.ai_character) {
                if let Some(items) = drops.get(&actor.template) {
                    actor.drops = (*items).into();
                }
            }
            actors.shrink_to_fit();
            let scripted_clear_delay_ms = if let Some(("[destroy object]", object)) = clear.filter(|_| cell == finish) {
                let mut bosses = actors.iter().filter(|m| m.boss && !m.nonblocking && !m.ai_character);
                let boss = bosses.next().context("场景清场缺少战斗首领")?;
                ensure!(bosses.next().is_none() && layers.is_empty(), "场景清场需要唯一战斗首领");
                Some(objects::scripted_object_clear(scene.archive, tokens, object, boss.template)?)
            } else { None };
            let room_warps = warps.remove(&cell).unwrap_or_default();
            let scripted_warp = if tutorial.is_none() && !tournament && cell != finish
                && layers.is_empty() && !return_to_original && let Some(quest) = entrance.maze_quest
                && room_warps.as_slice() == [finish]
                && maze.iter().filter(|(tag, _)| *tag == "[source grid pos]").count() == 1
            {
                story_warp::read(&mut scene, quest, &path, map, tokens, &actors, finish)
            } else { None };
            let mut room = Room {
                cell,
                map,
                exits: Some(exits),
                warps: room_warps,
                scripted_warp,
                monsters: actors,
                tournament: bracket,
                layers,
                return_to_original,
                immediate_origin: false,
                post_clear_scenes,
                epilogue_retirement,
                post_boss_retirement: None,
                return_gate,
                return_movie,
                boss_retirements,
                boss_collection_retirements: Vec::new(),
                boss_retirement_threshold,
                boss_display_retirement: None,
                scripted_retirements: Box::new([]),
                quest_scene_dummy: None,
                object_rewards: room_object_rewards,
                scripted_clear_delay_ms,
            };
            if entrance.maze_quest == Some(21180) && config.id == 100003349 && map == 100009061
                && death::cloud_scene_exit(&mut scene, &path, tokens, &room).unwrap_or(false)
            {
                let actor = &mut room.monsters[6];
                actor.nonblocking = false;
                actor.experience = 0;
                room.post_boss_retirement = Some(actor.ordinal);
            }
            if entrance.maze_quest.is_some() && tutorial.is_none() && !tournament
                && room.layers.is_empty() && room.object_rewards.is_empty() && scripted_clear_delay_ms.is_none()
                && room.enemies().count() == 1 && room.monsters.iter().any(|m| m.nonblocking && m.cinematic_retirement)
            {
                room.quest_scene_dummy = objects::quest_scene_dummy(&mut scene, tokens);
            }
            let mut result_actors = Vec::new();
            if config.id == 46 && cell == finish && entrance.maze_quest == Some(3292)
                && room.map == 92046 && room.layers.is_empty() && room.boss_retirements.is_empty()
                && actions::quest_3292_collection_retirements(&mut scene, &path, tokens, &room)
            {
                room.boss_retirements = vec![0, 2, 3];
                room.boss_collection_retirements = vec![0, 2, 3];
            }
            if config.id == 291100293 && config.maze == 1 && cell == finish && entrance.maze_quest == Some(5945)
                && room.layers.is_empty() && room.warps.is_empty() && room.boss_retirements.is_empty()
                && matches!(quest_target_map(scene.archive, 5945), Ok(Some(target)) if target == map)
                && actions::quest_5945_retirements(&mut scene, &path, tokens, &room)
                && death::no_death_movies(&mut scene, &room.monsters[7..8], &monsters).unwrap_or(false)
            {
                room.boss_retirements = (0..7).collect();
            }
            // 仅在确认首领与随从联动的剧情中登记，外观相似的地图仍可要求逐个击败。
            if cell == boss && fixed_boss && clear.is_none() && !tournament && tutorial.is_none()
                && let Some(quest) = entrance.maze_quest
                && matches!(story_quests, [id] if positive(id) == Some(quest))
                && room.layers.is_empty() && room.warps.is_empty() && room.object_rewards.is_empty()
                && room.boss_retirements.is_empty()
                && let Some(first_follower) = (match (quest, map) {
                    (13132, 100004817) | (13133, 100004825) | (13134, 100004833)
                    | (13146, 100004913) | (13439, 100005577)
                    | (13147, 100004921) | (13155, 100004969)
                    | (13438, 100005569) | (13441, 100005593)
                    | (13462, 100005737) | (13480, 100005881)
                    | (13473, 100005825) | (13483, 100005905) =>
                        death::escort_room(&mut scene, config.id, &path, tokens, &room, &mut result_actors)
                            .unwrap_or(false).then_some(match quest {
                                13462 => 3,
                                13480 => 5,
                                13473 => 17,
                                13483 => 13,
                                _ => 0,
                            }),
                    (13124, 100004753) => death::staged_boss_room(&mut scene, config.id, &path, tokens, &room)
                        .unwrap_or(false).then_some(0),
                    _ => death::fixed_followers(quest, config.id, tokens, &room),
                })
                // 补充资料不可读时保持逐个击败，不能让联动识别淘汰整条路线。
                && if quest == 13130 {
                    quest_tokens(scene.archive, quest).is_ok_and(|q| route_clear_goal(&q, config.id, cells.len()))
                } else {
                    matches!(quest_target_map(scene.archive, quest), Ok(Some(target)) if target == map)
                }
                && death::no_death_movies(&mut scene, &room.monsters, &monsters).unwrap_or(false)
            {
                room.boss_retirements = room.enemies().filter(|m| !m.boss && m.ordinal >= first_follower)
                    .map(|m| m.ordinal).collect();
                room.scripted_retirements = result_actors.into_boxed_slice();
            }
            if cell == finish && entrance.maze_quest.is_some() && tutorial.is_none()
                && room.boss_retirements.is_empty()
            {
                death::link_display_retirement(&mut scene, &mut room, &monsters)?;
            }
            if cell == finish && clear.is_none() && fixed_boss && !tournament && tutorial.is_none()
                && let Some(quest) = entrance.maze_quest
                && room.scripted_retirements.is_empty() && room.epilogue_retirement.is_none()
                && room.boss_display_retirement.is_none() && room.warps.is_empty()
                && let Some([(layer_path, layer_map)]) = layered.get(&cell).map(Vec::as_slice)
                && let Some((gate, ordinal)) = cinematic::retiring_before_switch(
                    &mut scene, config.id, &room, (&path, tokens), (layer_path, &scripts[layer_path.as_str()]),
                )
                && matches!(quest_target_map(scene.archive, quest), Ok(Some(target)) if target == *layer_map)
            {
                room.monsters[gate].cinematic_retirement = false;
                room.scripted_retirements = Box::new([(map, ordinal)]);
            }
            if room.quest_scene_dummy.is_some() && room.boss_display_retirement.is_none()
                && room.boss_retirements.is_empty() && room.scripted_retirements.is_empty()
            {
                cinematic::quest_scene_retirements(&mut scene, &path, tokens, &mut room);
            }
            if cell != finish && starts.len() == 1 && clear.is_none()
                && tutorial.is_none() && !tournament && entrance.maze_quest.is_some() && room.warps.is_empty()
                && let Some([(layer_path, _)]) = layered.get(&cell).map(Vec::as_slice)
            {
                let child = (layer_path.as_str(), &scripts[layer_path.as_str()][..]);
                if cell == start {
                    room.return_to_original = cinematic::opening_return(&mut scene, &mut room, (&path, tokens), child);
                } else if config.id == 100003885 && entrance.maze_quest == Some(22572)
                    && cinematic::asrahan_middle_return(&mut scene, &room, (&path, tokens), child).unwrap_or(false)
                {
                    room.return_to_original = true;
                    room.return_gate = Some(1);
                    let actor = &mut room.layers[0].monsters[0];
                    actor.nonblocking = true;
                    actor.experience = 0;
                } else if let Some(goal) = finish_map {
                    room.immediate_origin = cinematic::immediate_origin(&mut scene, &room, (&path, tokens), child, goal);
                }
            }
            ensure!(rooms.insert(cell, room).is_none(), "同一迷宫格重复声明地图");
        }
        ensure!(
            rooms.contains_key(&start) && rooms.contains_key(&boss),
            "迷宫没有入口或首领房"
        );
        let mut ordered = Vec::with_capacity(rooms.len());
        if start != finish {
            ordered.push(rooms.remove(&start).unwrap());
        }
        let last = rooms.remove(&finish).context("缺少结算房间")?;
        if !sudden && tutorial.is_none() && entrance.maze_quest.is_none()
            && (ordinary_apc || has_candidates || starts.len() > 1
                || last.enemies().filter(|m| m.boss).nth(1).is_some())
        {
            ensure!(entrance.seon.is_none(), "该神界迷宫含未确认的协助角色、多入口或多首领");
            grid::require_normal(archive, &mut preparation.normal_fame, config.id, sections)?;
        }
        ordered.extend(rooms.into_values());
        ordered.push(last);
        let adjacent_hunt = if (config.id, config.maze, entrance.maze_quest) == (291100374, 0, Some(6209)) {
            // QST 的清图目标在标记首领格，DGN 的猎杀目标在其左侧原房。
            ensure!(clear == Some(("[hunt boss]", 107009977))
                && quest_target_map(archive, 6209)? == Some(292106195)
                && ordered.iter().map(|room| (room.cell, room.map)).eq((0u8..5).map(|x| ([x, 0], 292106191 + u32::from(x)))),
                "Q6209 目标或猎杀首领路线不符");
            let hunt = &ordered[3];
            let goal = &ordered[4];
            ensure!(hunt.layers.is_empty() && goal.layers.is_empty()
                && hunt.monsters.len() == 10 && hunt.enemies().count() == 9
                && hunt.monsters.iter().enumerate().all(|(i, actor)| actor.ordinal == i as u32
                    && actor.boss == (i == 6) && actor.nonblocking == (i == 6)
                    && !actor.ai_character && actor.deferred_parent.is_none())
                && hunt.monsters.iter().map(|actor| actor.template).eq([107009970, 107009970, 107009971,
                    107009971, 107009970, 107009971, 107009977, 107009975, 107009975, 107009975])
                && hunt.monsters[6].cinematic_retirement
                && matches!(goal.monsters.as_slice(), [actor] if actor.ordinal == 0 && actor.template == 107009966
                    && actor.boss && !actor.nonblocking && !actor.ai_character && actor.deferred_parent.is_none()),
                "Q6209 目标房或回访首领配置不符");
            let mut scene = maps::SceneScripts { archive, cache: &mut preparation.maps };
            for (map, opening, ending) in [(292106194, None, 3107), (292106195, Some(3108), 3109)] {
                let path = crate::towns::map_path(maps.get(&map).context("Q6209 缺少原生剧情地图")?);
                let tokens = scripts.get(path.as_str()).context("Q6209 缺少地图动作资源")?;
                actions::adjacent_hunt_movie(&mut scene, &path, tokens, opening, ending)?;
            }
            Some(super::AdjacentHunt { goal_room: 4, boss_room: 3, boss_index: 6 })
        } else { None };
        if let Some(rule) = entrance.borderline.as_ref() {
            rule.order(&mut ordered)?;
        }
        let story_rates = if entrance.seon.is_some() && entrance.maze_quest.is_some() {
            Some(seon_story::clear_rates(header)?)
        } else { None };
        let [clear_experience, higher_clear_experience @ ..] = config.clear_experience.map(|value| [value; 5]).unwrap_or_else(|| {
            if arbitrator || storm_no_exp || entrance.storm.as_ref().is_some_and(|s| s.stage.disable_clear_reward)
                || header.iter().chain(maze).any(|(tag, _)| matches!(*tag, "[disable exp]" | "[no experience monster and result]"))
                || ordered.iter().flat_map(|r| r.enemies().chain(r.layers.iter()
                    .flat_map(|l| &l.monsters).filter(|m| !m.nonblocking))).all(|actor| actor.cinematic_retirement)
            {
                return [0; 5];
            }
            preparation.experience.map_or([0; 5], |rules| rules.amounts(config.id, basis, header, story_rates))
        });
        let (material_drops, gold_drops, equipment_drops) = if tutorial.is_some() || tournament || borderline || arbitrator {
            (None, None, None)
        } else {
            let ordinary = entrance.maze_quest.is_none() && config.drops.is_empty();
            let (materials, gold, equipment) = loot::load(
                archive, sections, &ordered, &monsters, items, basis, difficulty, ordinary, &mut preparation.loot,
            )?;
            (materials, Some(gold), equipment)
        };
        let mut dungeon = Self {
            id: config.id,
            town: config.town,
            area: config.area,
            selection: config.selection,
            minimum_level: minimum.max(entrance.minimum_level),
            minimum_fame,
            minimum_before_town: minimum,
            maze: config.maze,
            rooms: ordered.into_iter().map(Arc::new).collect(),
            clear_experience,
            higher_clear_experience: Some(higher_clear_experience),
            tutorial: tutorial.map(|route| route.destination),
            story_return: entrance.maze_quest.and_then(|quest| super::entrance::story_return(header, quest)),
            adjacent_hunt,
            circulation: tutorial.is_none() && entrance.maze_quest.is_none()
                && super::entrance::ordinary_circulation(sections),
            entrance,
            fatigue: super::FatigueRule::read(sections, config.maze),
            allow_backtracking: false,
            difficulty_level_bonus: Vec::new(),
            material_drops: material_drops.map(Arc::new),
            gold_drops: gold_drops.map(Arc::new),
            equipment_drops: equipment_drops.map(Arc::new),
            configured_equipment: BTreeMap::new(),
        };
        dungeon.validate(items)?;
        check_connections(&dungeon)?;
        if let Some((from, to)) = tutorial_warp {
            ensure!(dungeon.rooms.iter().position(|room| room.cell == from)
                .and_then(|index| dungeon.destination(index, to)).is_some(),
                "教程传送与房门不符");
        }
        for template in drops.keys() {
            ensure!(
                dungeon
                    .rooms
                    .iter()
                    .any(|room| room.enemies().any(|m| m.template == *template)),
                "掉落对应的怪物 {template} 不在此迷宫"
            );
        }
        Ok(dungeon)
    }
}

fn quest_tokens(archive: &mut Archive, quest: u32) -> Result<Vec<Token>> {
    let list = archive.shared_list("list/quest.lst")?;
    let Some(path) = list.get(&(quest as i32)) else { return Ok(Vec::new()) };
    archive.read_tokens(&path.replace('\\', "/").to_ascii_lowercase())
}

// 条件通关指向副本而非单张地图。这里仅核对静态绑定，实际过门次数仍由战局结算。
fn route_clear_goal(tokens: &[Token], dungeon: u32, rooms: usize) -> bool {
    let tags = sections(tokens).collect::<Vec<_>>();
    let keys = ["[type]", "[sub type]", "[int data]", "[dungeon info]", "[monster reward item]"];
    if keys.iter().any(|key| tags.iter().filter(|(name, _)| name == key).count() > 1) {
        return false;
    }
    matches!(field(&tags, "[type]"), [kind] if word(kind) == Some("[condition under clear]"))
        && matches!(field(&tags, "[sub type]"), [kind] if positive(kind) == Some(11))
        && matches!(field(&tags, "[dungeon info]"), [id, mode]
            if positive(id) == Some(dungeon) && mode.kind == 0 && mode.value == -1)
        && matches!(field(&tags, "[int data]"), [id, mode, count]
            if positive(id) == Some(dungeon) && mode.kind == 0 && mode.value == -1
                && positive(count).is_some_and(|n| n as usize + 1 == rooms))
        && field(&tags, "[monster reward item]").is_empty()
}

fn quest_target_map(archive: &mut Archive, quest: u32) -> Result<Option<u32>> {
    let tokens = quest_tokens(archive, quest)?;
    let tags = sections(&tokens).collect::<Vec<_>>();
    Ok(match (field(&tags, "[type]"), field(&tags, "[int data]")) {
        ([kind], [target]) if word(kind) == Some("[clear map]") => positive(target),
        _ => None,
    })
}

fn north_gate_outside(tokens: &[Token]) -> bool {
    let tags: Vec<_> = sections(tokens).collect();
    let [left, _, right, _, north_x, north_y, _, _] = field(&tags, "[pathgate pos]") else {
        return false;
    };
    let actors = field(&tags, "[monster]");
    left.kind == 0 && left.value == 0 && right.kind == 0 && right.value > 0
        && north_x.kind == 0 && north_x.value > right.value && north_y.kind == 0 && north_y.value < 0
        && actors.iter().any(|token| word(token) == Some("[cinematic]"))
        && field(&tags, "[monster team]").iter().all(|token| token.kind == 0 && token.value == 0)
}

fn read_monsters(
    tokens: &[Token],
    dungeon: Option<u32>,
    basis: u8,
    catalog: &BTreeMap<i32, String>,
    experience: Option<&MonsterExperienceRoute<'_>>,
) -> Result<Vec<Monster>> {
    let sections: Vec<_> = sections(tokens).collect();
    let owner = field(&sections, "[dungeon]");
    ensure!(
        !owner.is_empty() && owner.iter().all(|id| positive(id).is_some())
            && dungeon.is_none_or(|id| owner.iter().any(|owner| positive(owner) == Some(id))),
        "地图归属与副本不符"
    );
    for (tag, values) in &sections {
        if *tag == "[npc]" && !values.is_empty()
        {
            bail!("地图需要 {tag} 的场景行为");
        }
    }
    let mut entries = field(&sections, "[monster]");
    let teams = field(&sections, "[monster team]");
    let mut monsters = Vec::new();
    let mut cinematic_rows = Vec::new();
    let mut scripted_bosses = Vec::new();
    while !entries.is_empty() {
        let (row, options) = entries.split_at_checked(8).context("怪物摆放行不完整")?;
        ensure!(
            row.iter().all(|token| token.kind == 0),
            "怪物摆放行字段无效"
        );
        let template = row[0].value;
        ensure!(
            template > 0 && catalog.contains_key(&template),
            "怪物模板无效"
        );
        // [NPC] 后的整数属于当前放置行，品质标签仍紧随其后。
        let (fixed, options) = options.split_first().context("缺少怪物摆放方式")?;
        ensure!(word(fixed) == Some("[fixed]"), "地图怪物需要固定摆放");
        let options = match options {
            [key, id, rest @ ..] if word(key) == Some("[NPC]") && positive(id).is_some() => rest,
            other => other,
        };
        let labels = options
            .iter()
            .position(|token| token.kind != 6)
            .unwrap_or(options.len());
        let (rank, cinematic, display, scripted) = placement(&options[..labels])?;
        let mut next = &options[labels..];
        if rank == MonsterRank::Champion {
            // 固定冠军怪的效果数量紧随品质，不能作为下一行的怪物模板读取。
            let (count, rest) = next.split_first().context("冠军怪缺少效果数量")?;
            ensure!(count.kind == 0 && count.value == 0, "冠军怪需要专用效果处理");
            next = rest;
        }
        let value = match row[1].value {
            0 => row[2].value,
            1 => i32::from(basis)
                .checked_add(row[2].value)
                .context("怪物等级溢出")?,
            _ => bail!("怪物等级模式无效"),
        };
        let template = u32::try_from(template)?;
        let neutral = if teams.is_empty() {
            false
        } else {
            match teams.get(monsters.len()) {
                Some(token) if token.kind == 0 && token.value == 0 => true,
                Some(token) if token.kind == 0 && token.value > 0 => false,
                _ => bail!("怪物阵营缺失或需要场景专用处理"),
            }
        };
        let nonblocking = neutral || display;
        let cinematic_retirement = scripted && !nonblocking;
        if scripted && rank == MonsterRank::Boss {
            scripted_bosses.push(monsters.len());
        }
        let level = u8::try_from(value)?;
        monsters.push(Monster {
            ordinal: u32::try_from(monsters.len())?,
            template,
            level,
            boss: rank == MonsterRank::Boss,
            champion: rank == MonsterRank::Champion,
            ai_character: false,
            nonblocking,
            cinematic_retirement,
            experience: if nonblocking { 0 }
                else { experience.map(|rules| rules.amount(level, rank)).transpose()?.unwrap_or(0) },
            deferred_parent: None,
            drops: Box::default(),
        });
        if cinematic && !nonblocking {
            cinematic_rows.push(monsters.len() - 1);
        }
        entries = next;
    }
    ensure!(teams.is_empty() || teams.len() == monsters.len(), "怪物阵营数与摆放表不一致");
    if monsters.iter().any(|actor| actor.boss && !actor.nonblocking && !actor.cinematic_retirement) {
        for ordinal in scripted_bosses {
            let actor = &mut monsters[ordinal];
            actor.nonblocking = true;
            actor.cinematic_retirement = true;
            actor.experience = 0;
        }
    }
    if monsters.iter().any(|actor| !actor.nonblocking && actor.cinematic_retirement) {
        cinematic_rows.retain(|&index| !monsters[index].nonblocking);
        for index in cinematic_rows {
            monsters[index].cinematic_retirement = true;
        }
    } else if cinematic_rows.iter().any(|&index| !monsters[index].nonblocking) {
        cinematic_rows.retain(|&index| !monsters[index].nonblocking);
        let script_only = monsters.iter().filter(|actor| !actor.nonblocking).count() == cinematic_rows.len();
        for index in cinematic_rows {
            monsters[index].cinematic_retirement = script_only;
            monsters[index].nonblocking = !script_only;
        }
    } else if monsters.iter().all(|actor| actor.nonblocking) {
        if let Some(actor) = monsters.iter_mut().find(|actor| actor.boss) {
            actor.cinematic_retirement = true;
            actor.nonblocking = false;
        }
    }
    objects::validate_creation_triggers(tokens, monsters.len())?;
    Ok(monsters)
}

fn placement(mut tail: &[Token]) -> Result<(MonsterRank, bool, bool, bool)> {
    let cinematic = tail.first().and_then(word) == Some("[cinematic]");
    if cinematic {
        tail = &tail[1..];
    }
    let display = tail.first().and_then(word) == Some("[displayhuntdummy]");
    let scripted = cinematic && tail.first().and_then(word) == Some("[dummy]");
    // 不带 cinematic 的 dummy 仍是客户端正常上报死亡的目标。
    let dummy_boss = matches!(tail, [dummy, rank]
        if word(dummy) == Some("[dummy]") && word(rank) == Some("[boss]"));
    if display || scripted || dummy_boss {
        tail = &tail[1..];
    }
    let rank = match tail {
        [] if !display && !scripted => MonsterRank::Normal,
        [rank] => match word(rank) {
            Some("[normal]") if !display && !scripted => MonsterRank::Normal,
            Some("[named]") if !display && !scripted => MonsterRank::Named,
            Some("[champion]") if !cinematic && !display => MonsterRank::Champion,
            Some("[boss]") => MonsterRank::Boss,
            _ => bail!("怪物品质需要专用处理"),
        },
        _ => bail!("地图怪物摆放修饰需要专用处理"),
    };
    Ok((rank, cinematic, display, scripted))
}

fn door_grid(tokens: &[Token], width: u8, height: u8) -> Result<Vec<u8>> {
    let [token] = tokens else {
        bail!("迷宫缺少门网格")
    };
    let raw = word(token).context("门网格需要字符串")?;
    decode_door_grid(raw, width, height)
}

pub(crate) fn decode_door_grid(raw: &str, width: u8, height: u8) -> Result<Vec<u8>> {
    let grid: Vec<_> = raw
        .bytes()
        .filter(|byte| !byte.is_ascii_whitespace())
        .collect();
    ensure!(
        width > 0 && height > 0 && grid.len() == 2 * usize::from(width) * usize::from(height),
        "迷宫门网格尺寸不匹配"
    );
    grid.chunks_exact(2)
        .map(|pair| {
            ensure!(
                pair[0] == pair[1] && (b'A'..=b'P').contains(&pair[0]),
                "迷宫门位编码无效"
            );
            Ok(pair[0] - b'A')
        })
        .collect()
}

fn check_door_cells(grid: &[u8], width: u8, cells: &BTreeSet<[u8; 2]>) -> Result<()> {
    let width = usize::from(width);
    for (i, &mask) in grid.iter().enumerate() {
        if mask != 0 {
            let cell = [(i % width) as u8, (i / width) as u8];
            ensure!(cells.contains(&cell), "迷宫门格 {cell:?} 没有对应地图");
        }
    }
    Ok(())
}

fn check_connections(dungeon: &SoloDungeon) -> Result<()> {
    let mut visited = BTreeSet::from([0]);
    let mut pending = VecDeque::from([0]);
    while let Some(index) = pending.pop_front() {
        let room = &dungeon.rooms[index];
        for &cell in &room.warps {
            let next = dungeon.destination(index, cell).context("传送目标不存在")?;
            if visited.insert(next) {
                pending.push_back(next);
            }
        }
        let [x, y] = room.cell;
        for (bit, to) in [
            (1, x.checked_add(1).map(|x| [x, y])),
            (2, y.checked_sub(1).map(|y| [x, y])),
            (4, x.checked_sub(1).map(|x| [x, y])),
            (8, y.checked_add(1).map(|y| [x, y])),
        ] {
            if room.exits.unwrap_or_default() & bit != 0 {
                let next = to
                    .and_then(|cell| dungeon.destination(index, cell))
                    .with_context(|| format!("地图 {} 的出口没有对应房间或对向门", room.map))?;
                if visited.insert(next) {
                    pending.push_back(next);
                }
            }
        }
    }
    // 剧情可带有仅供演出的孤立图，清场目标必须从入口可达。
    ensure!(visited.len() == dungeon.rooms.len() || dungeon.story_quest().is_some()
        && visited.contains(&(dungeon.rooms.len() - 1)), "迷宫存在不可达地图");
    Ok(())
}

fn text_fields(text: &str) -> Result<Vec<(String, String)>> {
    // 原始 COS 的整数可紧跟标签。归档脚本转出的文本会把整数单独放在下一行。
    let mut clean = String::new();
    // 原始 UTF-16 文本末字段后保留字符串结束符。数字中间出现的空字符仍须拒绝。
    let mut rest = text.trim_end_matches('\0');
    while let Some((before, comment)) = rest.split_once("/*") {
        clean.push_str(before);
        clean.push(' ');
        rest = comment.split_once("*/").context("副本配置注释未闭合")?.1;
    }
    clean.push_str(rest);
    let lines = clean
        .lines()
        .map(|line| line.split("//").next().unwrap())
        .collect::<Vec<_>>();
    Ok(crate::pvf::script::sections(&lines.join("\n").replace(']', "]\n")))
}

type Fields<'a> = &'a [(&'a str, &'a [Token])];

fn values<'a>(fields: Fields<'a>, key: &str) -> Result<&'a [Token]> {
    let mut found = fields.iter().filter(|(tag, _)| *tag == key);
    let row = found.next().with_context(|| format!("缺少 {key}"))?.1;
    ensure!(found.next().is_none(), "重复声明 {key}");
    Ok(row)
}

fn number(fields: Fields<'_>, key: &str) -> Result<u32> {
    let [value] = values(fields, key)? else {
        bail!("{key} 需要单个整数")
    };
    ensure!(value.kind == 0, "{key} 需要整数");
    u32::try_from(value.value).with_context(|| format!("{key} 不能为负"))
}

// 只供明确使用统一档位的专用玩法。普通难度表仍由 grid 解释。
fn all_difficulty_fame(tokens: &[Token], dungeon: u32) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut threshold = None;
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let closed = end.is_some_and(|index| block[index].1.is_empty());
        let block = &block[..end.unwrap_or(block.len())];
        if block.iter().any(|(tag, _)| matches!(*tag, "[channel kind]" | "[channel enter min fame]" | "[mode]" | "[wolrdmap index]" | "[worldmap index]"))
            || !block.iter().any(|(tag, row)| *tag == "[dungeon index]" && row.iter().any(|id| positive(id) == Some(dungeon)))
        {
            continue;
        }
        let ids = values(block, "[dungeon index]")?;
        ensure!(closed && ids.iter().all(|id| positive(id).is_some())
            && ids.iter().filter(|id| positive(id) == Some(dungeon)).count() == 1
            && values(block, "[/difficult]")?.is_empty(), "统一档位名望范围不完整");
        let [kind, amount] = values(block, "[difficult]")? else {
            bail!("副本需要单个统一档位名望");
        };
        ensure!(word(kind) == Some("all") && threshold.is_none(), "统一档位名望声明重复或不符");
        threshold = Some(positive(amount).context("统一档位名望无效")?);
    }
    threshold.context("缺少普通统一档位名望")
}

fn field<'a>(sections: &[(&str, &'a [Token])], key: &str) -> &'a [Token] {
    sections
        .iter()
        .find(|(tag, _)| *tag == key)
        .map(|(_, tokens)| *tokens)
        .unwrap_or_default()
}

fn word(token: &Token) -> Option<&str> {
    token.text.as_deref().filter(|_| token.kind == 6)
}

fn positive(token: &Token) -> Option<u32> {
    (token.kind == 0 && token.value > 0).then_some(token.value as u32)
}

fn pair(tokens: &[Token]) -> Option<[u8; 2]> {
    let [a, b] = tokens else { return None };
    coordinates(a, b)
}

fn coordinates(a: &Token, b: &Token) -> Option<[u8; 2]> {
    (a.kind == 0 && b.kind == 0)
        .then_some([u8::try_from(a.value).ok()?, u8::try_from(b.value).ok()?])
}

fn level(tokens: &[Token], fallback: u8) -> Result<u8> {
    match tokens {
        [] => Ok(fallback),
        [token] => Ok(u8::try_from(positive(token).context("副本等级无效")?)?),
        _ => bail!("副本等级字段长度无效"),
    }
}

use super::entrance::Rules;
use super::experience::{MonsterExperienceRoute, MonsterRank};
use super::{ClearExperience, Layer, MAX_ROOMS, Monster, MonsterExperience, PvfDungeon, Room, SoloDungeon, loot};
mod cinematic;
mod actions;
mod objects;
mod maps;
#[cfg(test)]
mod skycastle;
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
        let skipped_entries = super::entrance::discover(self.archive, &mut self.worlds, trace, |archive, source, rules, sections| {
            let key = (source.id, source.maze, rules.maze_quest);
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
                return;
            }
            match SoloDungeon::read_pvf(
                archive, &source, items, &mut self.preparation, None, rules, Some(sections),
            ) {
                Ok(mut dungeon) => {
                    // The same map can have different exits, levels, actors or rewards per maze.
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
                            "跳过 PVF 副本 {} ({}) 迷宫 {} 入口 {}:{}: {error:#}",
                            source.id, paths.get(&(source.id as i32)).map_or("", String::as_str), source.maze, source.town, source.area,
                        ));
                    }
                }
            }
        })?;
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
        let mut mazes = sections.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        let minimum = level(field(header, "[minimum required level]"), 1)?;
        let basis = level(field(header, "[basis level]"), minimum)?;
        let maze = mazes
            .nth(usize::from(config.maze))
            .context("PVF 迷宫不存在")?;
        let story_quests = field(header, "[quest list]");
        if tutorial.is_some() {
            ensure!(header.iter().chain(maze).any(|(tag, values)| *tag == "[tutorial dungeon]"
                && matches!(values, [token] if positive(token) == Some(1))), "资源未声明为职业教程副本");
        } else if entrance.maze_quest.is_none() {
            entrance.restrict_maze(field(maze, "[quest connection]"), story_quests)?;
        }
        let pools = objects::Pools::new(maze, sections);
        let monster_experience = preparation.monster_experience
            .filter(|_| tutorial.is_none())
            .map(|rules| rules.route(header, maze, entrance.maze_quest.is_some()))
            .transpose()?.flatten();
        let start = pair(field(maze, "[start map]")).context("迷宫需要一个固定入口")?;
        let boss = pair(field(maze, "[boss map]")).context("迷宫需要一个固定首领格")?;
        let [width, height] = pair(field(maze, "[size]")).context("迷宫尺寸字段无效")?;
        let inactive_warp = entrance.maze_quest.is_some()
            && maze.iter().filter(|(tag, _)| *tag == "[warp map condition]").count() == 1
            && maze.windows(4).any(|block| matches!(block, [
                ("[warp map condition]", []), ("[source grid pos]", source),
                ("[dest grid pos]", destination), ("[/warp map condition]", [])
            ] if pair(source) == Some(boss)
                && pair(destination).is_some_and(|[x, y]| x >= width || y >= height)
                && sections.split(|(tag, _)| *tag == "[maze info]").skip(1).any(|sibling| {
                    field(sibling, "[map specification]").as_chunks::<4>().0.iter()
                        .any(|[_, x, y, _]| coordinates(x, y) == pair(destination))
                })));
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
                Some([("[clear condition]", []), (kind @ ("[hunt boss]" | "[clear map]"), [id, count]),
                      ("[/clear condition]", [])]) if positive(count) == Some(1)
                          && entrance.maze_quest.is_some() => Ok((*kind, positive(id).context("清场目标无效")?)),
                _ => bail!("未支持的剧情清场条件"),
            }).transpose()?;
        ensure!(
            maze.iter().filter(|(tag, _)| *tag == "[clear condition]").count() <= 1
            && !maze.iter().any(|(tag, values)| match *tag {
                "[move map even enemy]" => !values.is_empty(),
                "[warp map condition]" => !inactive_warp && tutorial_warp.is_none(),
                "[hell entrance]" => true,
                _ => false,
            }),
            "PVF 迷宫需要传送、特殊清图或带怪移动"
        );
        let grid = door_grid(field(maze, "[greed]"), width, height)?;
        let specification = field(maze, "[map specification]");
        let split = specification.iter().position(|value| word(value) == Some("layered")).unwrap_or(specification.len());
        let (base_maps, layer_row) = specification.split_at(split);
        let (rows, rest) = base_maps.as_chunks::<4>();
        ensure!(
            rest.is_empty() && (1..=MAX_ROOMS).contains(&rows.len()),
            "迷宫地图表长度无效"
        );
        let mut placements = Vec::with_capacity(rows.len());
        // layered 行的前三列是类型和格坐标，其后每个地图编号都是同格的下一层。
        let mut stages = Vec::new();
        if let [_, x, y, ids @ ..] = layer_row {
            ensure!(coordinates(x, y) == Some(boss) && entrance.maze_quest.is_some()
                && (1..=MAX_ROOMS).contains(&ids.len()) && (ids.len() == 1 || clear.is_some()),
                "剧情分层声明缺少末房或清场条件");
            for token in ids {
                let id = positive(token).context("剧情分层编号无效")?;
                let path = maps.get(&i32::try_from(id)?).context("剧情分层未登记")?;
                stages.push((crate::towns::map_path(path).to_lowercase(), id));
            }
        } else {
            ensure!(layer_row.is_empty() && clear.is_none(), "缺少剧情清场分层");
        }
        for [kind, x, y, map] in rows {
            let cell = coordinates(x, y).context("地图坐标无效")?;
            let [x, y] = cell;
            ensure!(x < width && y < height, "地图坐标超出迷宫");
            let map = positive(map).context("地图编号无效")?;
            let path = maps
                .get(&i32::try_from(map)?)
                .context("PVF 地图编号不存在")?;
            let path = crate::towns::map_path(path);
            let path = if path.is_ascii() { path } else { path.to_lowercase() };
            ensure!(word(kind) == Some(if cell == boss { "boss" } else { "map" })
                || tutorial.is_some() && word(kind) == Some("map"), "迷宫存在未支持的地图声明");
            placements.push((path, cell, map));
        }
        if let Some(map) = tutorial.and_then(|route| route.start_map)
            && start == [0, 0] && !placements.iter().any(|(_, cell, _)| *cell == start)
        {
            let path = maps.get(&i32::try_from(map)?).context("时空之门缺少首图")?;
            placements.push((crate::towns::map_path(path), start, map));
        }
        let paths = placements.iter().map(|(path, _, _)| path)
            .chain(stages.iter().map(|(path, _)| path));
        let scripts = preparation.maps.load(archive, paths)?;
        let mut rooms = BTreeMap::new();
        let mut off_map_door = false;
        for (path, cell, map) in placements {
            let [x, y] = cell;
            let tokens = &scripts[path.as_str()];
            // A registered story maze can explicitly borrow an intermediate map from another dungeon.
            let owner = (cell == boss || entrance.maze_quest.is_none()).then_some(config.id);
            if tutorial.is_none() && entrance.maze_quest.is_none() {
                actions::validate_allies(archive, tokens, &mut preparation.allies)
                    .with_context(|| format!("PVF 地图 {map} 的协助角色"))?;
            }
            let mut actors = read_monsters(tokens, owner, basis, &monsters, monster_experience.as_ref(), tutorial.is_some())
                .with_context(|| format!("PVF 地图 {map}"))?;
            let room_object_rewards = objects::read(archive, tokens, &pools, items, &monsters,
                monster_experience.as_ref(), &mut actors, &mut preparation.objects, tutorial.is_some())
                .with_context(|| format!("PVF 地图 {map} 的场景对象"))?;
            let mut scene = maps::SceneScripts { archive, cache: &mut preparation.maps };
            let mut layers = Vec::new();
            if cell == boss && !stages.is_empty() {
                if clear.is_some() {
                    cinematic::story_stage(&mut scene, &path, map, tokens, &mut actors, false)?;
                } else {
                    cinematic::validate_layer_entry(&mut scene, &path, map, tokens, &mut actors)?;
                }
                // 从末尾向前分配，旧版单对象分层的键保持不变。
                let mut offset = super::MAX_ROOM_MONSTERS;
                for (i, (layer_path, layer_map)) in stages.iter().enumerate() {
                    let layer_tokens = &scripts[layer_path.as_str()];
                    ensure!(!crate::pvf::tokens::sections(layer_tokens).any(|(tag, rows)| tag == "[special passive object]" && !rows.is_empty()),
                        "分层地图的场景对象尚未支持");
                    let mut group = read_monsters(layer_tokens, Some(config.id), basis, &monsters, monster_experience.as_ref(), false)?;
                    let last = i + 1 == stages.len();
                    if let Some((kind, target)) = clear {
                        cinematic::story_stage(&mut scene, layer_path, *layer_map, layer_tokens, &mut group, last)
                            .with_context(|| format!("剧情分层 {layer_map}"))?;
                        if last {
                            ensure!(if kind == "[hunt boss]" {
                                group.iter().any(|m| m.template == target && m.boss && !m.nonblocking)
                            } else { *layer_map == target }, "剧情清场条件与末层不符");
                        }
                    } else {
                        cinematic::validate(&mut scene, layer_path, *layer_map, layer_tokens, &group)?;
                    }
                    actions::characters(&mut scene, layer_tokens, &mut group, false)?;
                    offset = offset.checked_sub(group.len()).context("剧情分层对象过多")?;
                    layers.push(Layer {map:*layer_map, monsters:group, key_offset:offset});
                }
            }
            let (boss_retirements, boss_retirement_threshold) = if tutorial.is_some() {
                cinematic::classify_tutorial_objects(&mut scene, &path, tokens, &monsters, &mut actors)
                    .with_context(|| format!("PVF 地图 {map} 的教程对象"))?;
                cinematic::validate_tutorial_retirements(&mut scene, &path, map, tokens, &mut actors, false)?;
                actions::characters(&mut scene, tokens, &mut actors, true)
                    .with_context(|| format!("PVF 地图 {map} 的教程角色"))?;
                (Vec::new(), 0)
            } else if layers.is_empty() {
                actions::interpret(&mut scene, &path, map, tokens, &mut actors, cell == boss)
                    .with_context(|| format!("PVF 地图 {map} 的动作"))?
            } else {
                (Vec::new(), 0)
            };
            if tutorial.is_none() && entrance.maze_quest.is_some() {
                actions::characters(&mut scene, tokens, &mut actors, false)
                    .with_context(|| format!("剧情地图 {map} 的协助角色"))?;
            }
            let offset = usize::from(y) * usize::from(width) + usize::from(x);
            let mut exits = grid[offset];
            if !off_map_door && y > 0 && exits & 2 != 0 && grid[offset - usize::from(width)] == 8
                && entrance.maze_quest.is_some()
                && !rows.iter().any(|[_, x, above, _]| coordinates(x, above) == Some([cell[0], cell[1] - 1]))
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
            let room = Room {
                cell,
                map,
                exits: Some(exits),
                monsters: actors,
                layers,
                boss_retirements,
                boss_retirement_threshold,
                object_rewards: room_object_rewards,
            };
            ensure!(rooms.insert(cell, room).is_none(), "同一迷宫格重复声明地图");
        }
        ensure!(
            rooms.contains_key(&start) && rooms.contains_key(&boss),
            "迷宫没有入口或首领房"
        );
        let mut ordered = Vec::with_capacity(rooms.len());
        if start != boss {
            ordered.push(rooms.remove(&start).unwrap());
        }
        let last = rooms.remove(&boss).unwrap();
        ordered.extend(rooms.into_values());
        ordered.push(last);
        let [clear_experience, higher_clear_experience @ ..] = config.clear_experience.map(|value| [value; 5]).unwrap_or_else(|| {
            if header.iter().chain(maze).any(|(tag, _)| matches!(*tag, "[disable exp]" | "[no experience monster and result]"))
                || ordered.iter().flat_map(Room::enemies).all(|actor| actor.cinematic_retirement)
            {
                return [0; 5];
            }
            preparation.experience.map_or([0; 5], |rules| rules.amounts(config.id, basis, header))
        });
        let (material_drops, gold_drops, equipment_drops) = if tutorial.is_some() {
            (None, None, None)
        } else {
            let (materials, gold, equipment) =
                loot::load(archive, sections, &ordered, &monsters, items, basis, &mut preparation.loot)?;
            (materials, Some(gold), equipment)
        };
        let dungeon = Self {
            id: config.id,
            town: config.town,
            area: config.area,
            selection: config.selection,
            minimum_level: minimum.max(entrance.minimum_level),
            minimum_before_town: minimum,
            maze: config.maze,
            rooms: ordered.into_iter().map(Arc::new).collect(),
            clear_experience,
            higher_clear_experience: Some(higher_clear_experience),
            tutorial: tutorial.map(|route| route.destination),
            entrance,
            allow_backtracking: false,
            difficulty_level_bonus: Vec::new(),
            material_drops: material_drops.map(Arc::new),
            gold_drops: gold_drops.map(Arc::new),
            equipment_drops: equipment_drops.map(Arc::new),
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
    tutorial: bool,
) -> Result<Vec<Monster>> {
    let sections: Vec<_> = sections(tokens).collect();
    let owner = field(&sections, "[dungeon]");
    ensure!(
        !owner.is_empty() && owner.iter().all(|id| positive(id).is_some())
            && dungeon.is_none_or(|id| owner.iter().any(|owner| positive(owner) == Some(id))),
        "地图归属与副本不符"
    );
    for (tag, values) in &sections {
        if matches!(
            *tag,
            "[npc]" | "[monster create trigger]"
        ) && !values.is_empty()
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
        let labels = options
            .iter()
            .position(|token| token.kind != 6)
            .unwrap_or(options.len());
        let (rank, cinematic, display, scripted) = placement(&options[..labels], tutorial)?;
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
                Some(token) if token.kind == 0 && token.value == 100 => false,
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
        entries = &options[labels..];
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
        ensure!(
            monsters.iter().filter(|actor| !actor.nonblocking).count() == cinematic_rows.len(),
            "带剧本占位的混合战斗房需要专用处理"
        );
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
    Ok(monsters)
}

fn placement(labels: &[Token], tutorial: bool) -> Result<(MonsterRank, bool, bool, bool)> {
    let (fixed, mut tail) = labels.split_first().context("缺少怪物摆放方式")?;
    ensure!(word(fixed) == Some("[fixed]"), "地图怪物需要固定摆放");
    let cinematic = tail.first().and_then(word) == Some("[cinematic]");
    if cinematic {
        tail = &tail[1..];
    }
    let display = tail.first().and_then(word) == Some("[displayhuntdummy]");
    let scripted = cinematic && tail.first().and_then(word) == Some("[dummy]");
    // 不带 cinematic 的教程 dummy 仍是客户端正常上报死亡的目标。
    let dummy_boss = tutorial && matches!(tail, [dummy, rank]
        if word(dummy) == Some("[dummy]") && word(rank) == Some("[boss]"));
    if display || scripted || dummy_boss {
        tail = &tail[1..];
    }
    let rank = match tail {
        [] if !display && !scripted => MonsterRank::Normal,
        [rank] => match word(rank) {
            Some("[normal]") if !display && !scripted => MonsterRank::Normal,
            Some("[named]") if !display && !scripted => MonsterRank::Named,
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

fn check_connections(dungeon: &SoloDungeon) -> Result<()> {
    let mut visited = BTreeSet::from([0]);
    let mut pending = VecDeque::from([0]);
    while let Some(index) = pending.pop_front() {
        let room = &dungeon.rooms[index];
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
    ensure!(visited.len() == dungeon.rooms.len(), "迷宫存在不可达地图");
    Ok(())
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

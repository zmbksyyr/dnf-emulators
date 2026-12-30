//! 缥渺殿记录室的专用入口及原生静态波次。动态触发和结果由专用战局消费者确认。
use super::*;
use crate::dungeons::FatigueRule;

#[cfg(test)]
mod tests;

const CONFIG: &str = "contents/2024/asrahanscriptorium/etc/asrahanscriptorium.cos";

pub type Wave = BTreeMap<u32, u32>;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Floor {
    pub map: u32,
    pub waves: Vec<Wave>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Ticket {
    pub template: u32,
    pub quantity: u32,
    /// 保留 DGN 第三个操作数，暂不解释扣除条件。
    pub condition: u32,
}

pub struct Scriptorium {
    pub dungeon: u32,
    pub town: u32,
    pub area: u32,
    pub quest: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
    pub fatigue: FatigueRule,
    pub ticket: Ticket,
    pub start_map: u32,
    pub clear_map: u32,
    pub floors: Vec<Floor>,
    pub auxiliary_maps: Vec<u32>,
    pub ssr: Wave,
    pub sssr: Wave,
    pub dreamy: u32,
    pub dreamy_no_reward: u32,
    pub key_object: u32,
    rules: Rules,
}

impl Scriptorium {
    pub fn gate(&self) -> u32 {
        self.rules.gate
    }

    pub fn allows(
        &self,
        town: u32,
        area: u32,
        selection: u32,
        level: u8,
        fame: u32,
        completed: &[u32],
        active: &[u32],
    ) -> bool {
        (town, area) == (self.town, self.area)
            && (selection == 0 || selection == self.gate())
            && level >= self.minimum_level
            && fame >= self.minimum_fame
            && self.rules.allows(completed, active)
    }

    pub fn wave(&self, map: u32, ordinal: usize) -> Option<&Wave> {
        self.floors
            .iter()
            .find(|floor| floor.map == map)?
            .waves
            .get(ordinal)
    }
}

fn numbers(row: &str) -> Result<Vec<u32>> {
    row.split_whitespace()
        .map(|value| {
            let n: u32 = value.parse().context("记录室配置整数无效")?;
            ensure!(n > 0, "记录室配置要求正整数");
            Ok(n)
        })
        .collect()
}

fn scalar(fields: &[(String, String)], key: &str) -> Result<u32> {
    let mut rows = fields.iter().filter(|(tag, _)| tag == key);
    let (_, row) = rows.next().with_context(|| format!("记录室缺少 {key}"))?;
    let [value] = *numbers(row)?.as_slice() else {
        bail!("记录室 {key} 仅允许一个整数")
    };
    ensure!(rows.next().is_none(), "记录室 {key} 重复");
    Ok(value)
}

fn wave(row: &str) -> Result<Wave> {
    let numbers = numbers(row)?;
    let (pairs, rest) = numbers.as_chunks::<2>();
    ensure!(
        !pairs.is_empty() && rest.is_empty(),
        "记录室波次模板和数量不完整"
    );
    let mut out = BTreeMap::new();
    for &[template, quantity] in pairs {
        ensure!(
            out.insert(template, quantity).is_none(),
            "记录室波次模板重复"
        );
    }
    Ok(out)
}

fn special_wave(fields: &[(String, String)], tag: &str, end: &str) -> Result<Wave> {
    let mut starts = fields.iter().enumerate().filter(|(_, (key, _))| key == tag);
    let (index, (_, row)) = starts.next().context("记录室特殊波次缺失")?;
    ensure!(
        starts.next().is_none()
            && fields
                .get(index + 1)
                .is_some_and(|(key, row)| key == end && row.trim().is_empty()),
        "记录室特殊波次格式不符"
    );
    wave(row)
}

fn floors(fields: &[(String, String)]) -> Result<Vec<Floor>> {
    let mut output = Vec::new();
    for block in fields.split(|(tag, _)| tag == "[scriptorium info]").skip(1) {
        let end = block
            .iter()
            .position(|(tag, _)| tag == "[/scriptorium info]")
            .context("记录室主地图配置未闭合")?;
        let block = &block[..end];
        let map = scalar(block, "[map index]")?;
        let mut waves = Vec::new();
        for (index, (tag, row)) in block.iter().enumerate() {
            if tag == "[wave]" {
                ensure!(
                    block
                        .get(index + 1)
                        .is_some_and(|(key, row)| key == "[/wave]" && row.trim().is_empty()),
                    "记录室普通波次格式不符"
                );
                waves.push(wave(row)?);
            }
        }
        ensure!(
            !waves.is_empty() && !output.iter().any(|floor: &Floor| floor.map == map),
            "记录室主地图重复或缺少普通波次"
        );
        output.push(Floor { map, waves });
    }
    ensure!(!output.is_empty(), "记录室缺少主地图");
    Ok(output)
}

/// 按单行迷宫坐标校对主地图前缀与特殊地图，不生成普通房间的物理连接。
fn layout(maze: Fields<'_>) -> Result<(Vec<u32>, usize)> {
    let [width, height] = pair(values(maze, "[size]")?).context("记录室迷宫尺寸无效")?;
    ensure!(
        width > 0
            && height == 1
            && pair(values(maze, "[start map]")?) == Some([0, 0])
            && matches!(values(maze, "[dungeon type]")?, [kind] if word(kind) == Some("asrahan scriptorium"))
            && !maze.iter().any(|(tag, _)| matches!(
                *tag,
                "[quest connection]" | "[difficulty maze]" | "[difficulty random maze]"
            )),
        "非记录室单行专用迷宫"
    );
    let [boss, y] = pair(values(maze, "[boss map]")?).context("记录室最终格无效")?;
    ensure!(y == 0 && boss < width, "记录室最终格越界");
    let (rows, rest) = values(maze, "[map specification]")?.as_chunks::<4>();
    ensure!(
        rest.is_empty() && rows.len() == usize::from(width),
        "记录室地图配置数量不符"
    );
    let mut maps = vec![0; usize::from(width)];
    for [kind, x, y, id] in rows {
        let [x, y] = coordinates(x, y).context("记录室地图坐标无效")?;
        let expected = if x == boss { "boss" } else { "map" };
        let id = positive(id).context("记录室地图编号无效")?;
        ensure!(
            x < width
                && y == 0
                && word(kind) == Some(expected)
                && maps[usize::from(x)] == 0
                && !maps.contains(&id),
            "记录室地图坐标、类型或编号冲突"
        );
        maps[usize::from(x)] = id;
    }
    ensure!(
        maze.windows(3)
            .filter(|rows| matches!(rows,
        [("[clear condition]", []), ("[clear map]", [id, count]), ("[/clear condition]", [])]
            if positive(id) == Some(maps[usize::from(boss)]) && positive(count) == Some(1)))
            .count()
            == 1,
        "记录室最终清图声明不符"
    );
    for key in ["[clear condition]", "[clear map]", "[/clear condition]"] {
        values(maze, key)?;
    }
    Ok((maps, usize::from(boss)))
}

fn ordinary_material(archive: &mut Archive, id: u32) -> Result<()> {
    let paths = archive.shared_list("list/stackable.lst")?;
    let path = paths
        .get(&i32::try_from(id)?)
        .context("记录室入场材料未登记")?;
    let tokens = archive.read_tokens(&resource_path("stackable", path))?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    ensure!(
        matches!(values(&fields, "[stackable type]")?, [kind, sub]
        if word(kind) == Some("[material]") && sub.kind == 0 && sub.value == 0)
            && !fields.iter().any(|(tag, row)| match *tag {
                "[expiration date]"
                | "[daily delete item]"
                | "[weekly delete item]"
                | "[monthly delete]"
                | "[fatiguetime monthly delete]" => true,
                "[usable period]" => !matches!(*row, [v] if v.kind == 0 && v.value == 0),
                _ => false,
            }),
        "记录室入场项不是可直接预检的普通材料"
    );
    Ok(())
}

impl DungeonLoader<'_> {
    /// 原生记录室入口，只读装配，不登记为普通副本。
    pub fn scriptorium_entrance(&mut self) -> Result<Scriptorium> {
        self.scriptorium(&PvfDungeon {
            id: 100003899,
            town: 184,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })
    }

    pub fn scriptorium(&mut self, source: &PvfDungeon) -> Result<Scriptorium> {
        ensure!(
            source.maze == 0
                && source.selection == 0
                && source.drops.is_empty()
                && source.clear_experience.is_none(),
            "记录室不接受自定义入口、迷宫和奖励"
        );
        let rules = Rules::load(self.archive, source, &mut self.worlds)?;
        let [quest] = rules.town_quests.completed.as_slice() else {
            bail!("记录室需要唯一城镇完成任务");
        };
        let quest = *quest;
        ensure!(
            rules.gate == 374
                && (rules.dungeon_quests.is_empty() || rules.dungeon_quests == [quest])
                && rules.active_quests.is_empty()
                && rules.maze_quest.is_none()
                && rules.allows(&[quest], &[])
                && !rules.allows(&[], &[quest]),
            "记录室原城镇和选图条件不符"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let path = dungeons
            .get(&i32::try_from(source.id)?)
            .context("记录室未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        let maze = mazes.next().context("记录室缺少迷宫")?;
        ensure!(mazes.next().is_none(), "记录室需要唯一迷宫");
        let (maps, end) = layout(maze)?;
        for (key, expected) in [
            ("[limit party count]", 1),
            ("[designate dungeon difficulty]", 0),
            ("[difficulty]", 0),
            ("[prohibit practice]", 1),
            ("[gold card use]", 0),
            ("[reward card]", 0),
            ("[result board]", 0),
        ] {
            ensure!(
                maze.iter().any(|(tag, _)| *tag == key)
                    && maze
                        .iter()
                        .filter(|(tag, _)| *tag == key)
                        .all(|(_, row)| matches!(*row, [v] if v.kind == 0 && v.value == expected)),
                "记录室 {key} 声明不符"
            );
        }
        for key in [
            "[disable clear reward]",
            "[ignore default dungeon clear]",
            "[enter limit anti evil]",
        ] {
            ensure!(values(maze, key)?.is_empty(), "记录室 {key} 声明不符");
        }
        let [id, quantity, condition] = values(maze, "[required item]")? else {
            bail!("记录室入场材料声明不完整");
        };
        let ticket = Ticket {
            template: positive(id).context("记录室入场材料编号无效")?,
            quantity: positive(quantity).context("记录室入场材料数量无效")?,
            condition: positive(condition).context("记录室入场材料第三操作数无效")?,
        };
        ensure!(
            values(maze, "[/required item]")?.is_empty(),
            "记录室入场材料声明未闭合"
        );
        ordinary_material(self.archive, ticket.template)?;
        let fatigue = FatigueRule::read(&fields, source.maze);
        ensure!(
            matches!(fatigue, FatigueRule::Start { minimum: None, cost } if cost > 0),
            "记录室入场疲劳声明不符"
        );
        let minimum_level = u8::try_from(number(header, "[minimum required level]")?)?;
        ensure!(minimum_level > 0, "记录室最低等级无效");
        let fame = self
            .archive
            .read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let minimum_fame = all_difficulty_fame(&fame, source.id)?;
        let config = text_fields(&self.archive.read_text(CONFIG)?)?;
        ensure!(
            scalar(&config, "[dungeon index]")? == source.id,
            "记录室 COS 与 DGN 不符"
        );
        let floors = floors(&config)?;
        ensure!(
            floors
                .iter()
                .map(|floor| floor.map)
                .eq(maps[..=end].iter().copied()),
            "记录室普通波次与迷宫主地图不符"
        );
        let ssr = special_wave(&config, "[ssr wave]", "[/ssr wave]")?;
        let sssr = special_wave(&config, "[sssr wave]", "[/sssr wave]")?;
        let dreamy = scalar(&config, "[dreamy phenomenon boss index]")?;
        let dreamy_no_reward = scalar(&config, "[dreamy phenomenon boss index no reward]")?;
        let key_object = scalar(&config, "[key object index]")?;
        let monsters = self.archive.shared_list("list/monster.lst")?;
        for template in floors
            .iter()
            .flat_map(|floor| floor.waves.iter().flat_map(|wave| wave.keys()))
            .chain(ssr.keys())
            .chain(sssr.keys())
            .chain([&dreamy, &dreamy_no_reward])
        {
            ensure!(
                monsters.contains_key(&i32::try_from(*template)?),
                "记录室波次怪物未登记"
            );
        }
        let paths = self.archive.shared_list("list/map.lst")?;
        for &map in &maps {
            let path = paths
                .get(&i32::try_from(map)?)
                .context("记录室地图未登记")?;
            let tokens = self.archive.read_tokens(&crate::towns::map_path(path))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            ensure!(
                matches!(values(&fields, "[dungeon]")?, [owner] if positive(owner) == Some(source.id)),
                "记录室 MAP 副本归属不符"
            );
            let references = fields
                .iter()
                .filter(|(tag, _)| *tag == "[map index]")
                .map(|(_, row)| match *row {
                    [v] => positive(v),
                    _ => None,
                })
                .collect::<Option<Vec<_>>>()
                .context("记录室 MAP 阶段引用无效")?;
            ensure!(
                references.contains(&map) && references.iter().all(|id| maps.contains(id)),
                "记录室 MAP 阶段引用不在原迷宫"
            );
        }
        Ok(Scriptorium {
            dungeon: source.id,
            town: source.town,
            area: source.area,
            quest,
            minimum_level: minimum_level.max(rules.minimum_level),
            minimum_fame,
            fatigue,
            ticket,
            start_map: maps[0],
            clear_map: maps[end],
            auxiliary_maps: maps[end + 1..].to_vec(),
            floors,
            ssr,
            sssr,
            dreamy,
            dreamy_no_reward,
            key_object,
            rules,
        })
    }
}

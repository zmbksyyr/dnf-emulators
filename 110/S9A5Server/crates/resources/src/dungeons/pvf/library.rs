//! 缥渺殿书库的专用资源和资格，用于单人离线回放。
use super::*;
use crate::dungeons::{FatigueRule, MAX_ROOM_MONSTERS};

#[cfg(test)]
mod tests;

/// 书库只在该专用入口装配。普通清场与结果页规则不适用。
pub struct Library {
    route: SoloDungeon,
    quest: u32,
    target_index: usize,
    areas: Vec<[i32; 4]>,
    creation_triggers: Vec<u8>,
}

impl Library {
    pub fn route(&self) -> &SoloDungeon {
        &self.route
    }

    pub fn gate(&self) -> u32 {
        self.route.entrance.gate
    }

    pub fn quest(&self) -> u32 {
        self.quest
    }

    pub fn target_index(&self) -> usize {
        self.target_index
    }

    pub fn areas(&self) -> &[[i32; 4]] {
        &self.areas
    }

    /// 按原主怪摆放顺序对应的分区创建序号，实际创建时机由专用场景确认。
    pub fn creation_triggers(&self) -> &[u8] {
        &self.creation_triggers
    }
}

fn layout(maze: Fields<'_>) -> Result<(u32, u32)> {
    for key in ["[dungeon type]", "[size]", "[start map]", "[boss map]", "[greed]",
        "[map specification]", "[clear condition]", "[hunt boss]", "[/clear condition]"] {
        values(maze, key)?;
    }
    ensure!(
        matches!(field(maze, "[dungeon type]"), [kind] if word(kind) == Some("asrahan library"))
            && pair(field(maze, "[size]")) == Some([1, 1])
            && pair(field(maze, "[start map]")) == Some([0, 0])
            && pair(field(maze, "[boss map]")) == Some([0, 0])
            && !maze.iter().any(|(tag, _)| matches!(*tag, "[quest connection]" | "[warp map condition]"
                | "[hell entrance]" | "[move map even enemy]" | "[tournament dungeon]")),
        "书库需要独立单格迷宫"
    );
    // EE 只证明存在朝左门位，不能为它添加目标房间。
    ensure!(door_grid(field(maze, "[greed]"), 1, 1)? == [4], "书库门位不符");
    let [kind, x, y, map] = field(maze, "[map specification]") else {
        bail!("书库需要唯一地图");
    };
    ensure!(word(kind) == Some("boss") && coordinates(x, y) == Some([0, 0]), "书库首领格无效");
    let target = maze.windows(3).find_map(|rows| match rows {
        [("[clear condition]", []), ("[hunt boss]", [id, count]), ("[/clear condition]", [])]
            if positive(count) == Some(1) => positive(id),
        _ => None,
    }).context("书库需要击杀唯一指定首领一次")?;
    Ok((positive(map).context("书库地图编号无效")?, target))
}

fn check_target(actors: &[Monster], target: u32) -> Result<usize> {
    let mut bosses = actors.iter().enumerate().filter(|(_, actor)| actor.boss);
    let (index, boss) = bosses.next().context("书库缺少首领")?;
    ensure!(boss.template == target && !boss.nonblocking && !boss.cinematic_retirement
        && !boss.ai_character && boss.deferred_parent.is_none() && bosses.next().is_none(),
        "单格指定首领与地图中的唯一战斗首领不符");
    Ok(index)
}

fn contains([x, y, w, h]: [i32; 4], px: i32, py: i32) -> bool {
    let dx = i64::from(px) - i64::from(x);
    let dy = i64::from(py) - i64::from(y);
    (0..i64::from(w)).contains(&dx) && (0..i64::from(h)).contains(&dy)
}

fn highest_trigger(config: &str) -> Result<u8> {
    let fields = text_fields(config)?;
    let mut rows = fields.iter().filter(|(tag, _)| tag == "[boss map highest monster trigger index]");
    let (_, value) = rows.next().context("书库缺少首领创建序号")?;
    let highest = value.trim().parse::<u8>()?;
    ensure!(highest > 0 && rows.next().is_none(), "书库首领创建序号无效或重复");
    Ok(highest)
}

fn creation_areas(fields: Fields<'_>, actors: &[Monster], target: usize, highest: u8)
    -> Result<(Vec<[i32; 4]>, Vec<u8>)> {
    ensure!(values(fields, "[arcade scroll area]")?.is_empty()
        && values(fields, "[/arcade scroll area]")?.is_empty()
        && matches!(values(fields, "[arcade scroll check type]")?, [kind]
            if word(kind) == Some("not exist enemy")), "书库分区移动条件不符");
    let start = fields.iter().position(|(tag, _)| *tag == "[arcade scroll area]").unwrap();
    let end = fields.iter().position(|(tag, _)| *tag == "[/arcade scroll area]").unwrap();
    let rows = fields.get(start + 1..end).context("书库分区声明未闭合")?;
    ensure!(rows.len() == usize::from(highest) + 1, "书库分区数量与最高创建序号不符");
    let mut areas = Vec::new();
    for (tag, row) in rows {
        let [x, y, w, h] = *row else { bail!("书库分区坐标不完整") };
        ensure!(*tag == "[area]" && [x, y, w, h].iter().all(|v| v.kind == 0)
            && w.value > 0 && h.value > 0, "书库分区坐标无效");
        areas.push([x.value, y.value, w.value, h.value]);
    }
    let [x, y, _, _] = values(fields, "[dungeon start area]")? else { bail!("书库入口坐标不完整") };
    let area_at = |x, y| {
        let mut matches = areas.iter().enumerate().filter(|(_, area)| contains(**area, x, y));
        let (index, _) = matches.next()?;
        matches.next().is_none().then_some(index)
    };
    ensure!(x.kind == 0 && y.kind == 0 && area_at(x.value, y.value) == Some(0), "书库起点不在独立首区");
    let triggers = values(fields, "[monster create trigger]")?;
    ensure!(values(fields, "[/monster create trigger]")?.is_empty()
        && triggers.len() == actors.len(), "书库主怪创建条件不完整");
    let (placements, tail) = values(fields, "[monster]")?.as_chunks::<10>();
    ensure!(tail.is_empty() && placements.len() == actors.len(), "书库需要原主怪固定摆放");
    let mut creation = Vec::new();
    for ((row, trigger), actor) in placements.iter().zip(triggers).zip(actors) {
        ensure!(row[..8].iter().all(|v| v.kind == 0) && positive(&row[0]) == Some(actor.template)
            && word(&row[8]) == Some("[fixed]") && word(&row[9]) == Some(if actor.boss { "[boss]" } else { "[normal]" })
            && trigger.kind == 0 && (1..=i32::from(highest)).contains(&trigger.value)
            && area_at(row[3].value, row[4].value) == Some(trigger.value as usize),
            "书库怪物创建序号或原分区位置不符");
        creation.push(trigger.value as u8);
    }
    ensure!((1..=highest).all(|index| creation.contains(&index))
        && creation.get(target) == Some(&highest) && creation.iter().filter(|&&index| index == highest).count() == 1,
        "书库分区未连续登记或末区首领不符");
    Ok((areas, creation))
}

fn flags(fields: Fields<'_>, key: &str, expected: i32) -> Result<()> {
    let mut declarations = fields.iter().filter(|(tag, _)| *tag == key).map(|(_, row)| *row);
    let first = declarations.next().with_context(|| format!("书库缺少 {key}"))?;
    ensure!(std::iter::once(first).chain(declarations).all(|row|
        matches!(row, [flag] if flag.kind == 0 && flag.value == expected)),
        "书库 {key} 声明冲突或不受支持");
    Ok(())
}

impl DungeonLoader<'_> {
    /// 原生书库入口，只读装配，不登记为普通副本。
    pub fn library_entrance(&mut self) -> Result<Library> {
        let entry = self.library(&PvfDungeon {
            id: 100004006,
            town: 184,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })?;
        ensure!(entry.gate() == 374, "书库专用门不符");
        Ok(entry)
    }

    /// 动态核对原门、任务、统一名望、疲劳、单格与指定首领。只提供离线资格与战局定义。
    pub fn library(&mut self, source: &PvfDungeon) -> Result<Library> {
        ensure!(source.maze == 0 && source.selection == 0 && source.drops.is_empty()
            && source.clear_experience.is_none(), "书库不接受自定义入口、迷宫和奖励");
        let entrance = Rules::load(self.archive, source, &mut self.worlds)?;
        let [quest] = entrance.town_quests.completed.as_slice() else {
            bail!("书库城镇需要唯一已完成任务");
        };
        let quest = *quest;
        ensure!(entrance.dungeon_quests == [quest] && entrance.active_quests.is_empty()
            && entrance.maze_quest.is_none()
            && entrance.allows(&[quest], &[]) && !entrance.allows(&[], &[quest]),
            "书库城镇与选图前置条件不符");
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let path = dungeons.get(&i32::try_from(source.id)?).context("书库未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        let maze = mazes.next().context("书库缺少迷宫")?;
        ensure!(mazes.next().is_none(), "书库需要独立单格迷宫");
        let (map, target) = layout(maze)?;
        let minimum = u8::try_from(number(header, "[minimum required level]")?)?;
        let basis = u8::try_from(number(header, "[basis level]")?)?;
        ensure!(minimum > 0 && basis > 0, "书库等级声明无效");
        let max_party = number(maze, "[limit party count]")?;
        let (party, tail) = values(header, "[recommend party]")?.as_chunks::<3>();
        ensure!((1..=4).contains(&max_party) && !party.is_empty() && tail.is_empty()
            && party.iter().all(|[kind, min, max]| word(kind) == Some("between")
                && positive(min) == Some(1) && positive(max).is_some_and(|max| max <= max_party)),
            "书库未声明包含单人资格的队伍范围");
        for (key, expected) in [("[difficulty]", 0), ("[designate dungeon difficulty]", 0),
            ("[prohibit practice]", 1), ("[gold card use]", 0), ("[reward card]", 0), ("[result board]", 0)] {
            flags(maze, key, expected)?;
        }
        for key in ["[disable exp]", "[no experience monster and result]", "[disable clear reward]", "[enter limit anti evil]"] {
            ensure!(values(maze, key)?.is_empty(), "书库 {key} 声明不符");
        }
        ensure!(maze.windows(4).filter(|rows| matches!(rows,
            [("[dungeon clear result]", []), ("[reward card]", [card]), ("[result board]", [board]), ("[/dungeon clear result]", [])]
                if card.kind == 0 && card.value == 0 && board.kind == 0 && board.value == 0)).count() == 1,
            "书库普通结算声明不完整");
        ensure!(number(maze, "[seal door map index]")? == map
            && pair(values(maze, "[seal door pos]")?) == Some([0, 0]), "书库封印门不在原始格");
        let fatigue = FatigueRule::read(&fields, source.maze);
        ensure!(matches!(fatigue, FatigueRule::Start { minimum: Some(minimum), cost } if minimum > 0 && minimum <= cost),
            "书库疲劳声明无效");
        let fame = self.archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let minimum_fame = all_difficulty_fame(&fame, source.id)?;
        let maps = self.archive.shared_list("list/map.lst")?;
        let monsters = self.archive.shared_list("list/monster.lst")?;
        let path = maps.get(&i32::try_from(map)?).context("书库地图未登记")?;
        let script = self.archive.read_tokens(&crate::towns::map_path(path))?;
        ensure!(!sections(&script).any(|(tag, row)| matches!(tag, "[basic action]" | "[ai character]" | "[special passive object]") && !row.is_empty()),
            "书库地图含未支持的独立场景对象");
        let actors = read_monsters(&script, Some(source.id), basis, &monsters, None)?;
        let target_index = check_target(&actors, target)?;
        ensure!(actors.len() <= MAX_ROOM_MONSTERS && actors.iter().all(|actor|
            !actor.nonblocking && !actor.cinematic_retirement && !actor.ai_character && actor.deferred_parent.is_none()),
            "书库存在未支持的战斗对象");
        let config = self.archive.read_text("contents/2024/asrahanlibrary/etc/asrahanlibrary.cos")?;
        let map_fields = sections(&script).collect::<Vec<_>>();
        let (areas, creation_triggers) = creation_areas(&map_fields, &actors, target_index, highest_trigger(&config)?)?;
        let mut route = SoloDungeon {
            id: source.id,
            town: source.town,
            area: source.area,
            selection: source.selection,
            minimum_level: minimum.max(entrance.minimum_level),
            minimum_fame,
            minimum_before_town: minimum,
            maze: source.maze,
            rooms: vec![Arc::new(Room {
                cell: [0, 0], map, exits: Some(0), warps: Vec::new(), monsters: actors,
                tournament: None, layers: Vec::new(), return_to_original: false, post_clear_scenes: false,
                epilogue_retirement: None, post_boss_retirement: None, return_gate: None, return_movie: None, boss_retirements: Vec::new(),
                boss_collection_retirements: Vec::new(),
                boss_retirement_threshold: 0, boss_display_retirement: None, object_rewards: Vec::new(),
                scripted_clear_delay_ms: None, immediate_origin: false,
                scripted_retirements: Box::new([]), quest_scene_dummy: None, scripted_warp: None,
            })],
            clear_experience: 0,
            higher_clear_experience: None,
            tutorial: None,
            story_return: None,
            adjacent_hunt: None,
            entrance,
            fatigue,
            circulation: false,
            allow_backtracking: false,
            difficulty_level_bonus: Vec::new(),
            material_drops: None,
            gold_drops: None,
            equipment_drops: None,
            configured_equipment: BTreeMap::new(),
        };
        route.validate(&ItemCatalog::default())?;
        check_connections(&route)?;
        Ok(Library { route, quest, target_index, areas, creation_triggers })
    }
}

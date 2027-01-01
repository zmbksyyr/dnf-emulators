//! 雾之幕的独立入口资料、原生候选布局及神兽天气映射。
use super::*;

const GUIDE: &str = "contents/2024/asrahanpre/etc/asrahanpre.cos";
const RECOMMENDATIONS: &str =
    "contents/2022/110levelextensionsystem/contentsguide/cos/dungeonlistguideinfo.cos";
const CHANNEL: u32 = 92;
const WORLD: u32 = 361;
const TYPE: &str = "pre asrahan";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

/// 原生名望表的两个难度名，暂不解释客户端数字档位。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Difficulty {
    Normal,
    Expert,
}

/// 原生次数上限，与当前角色本周已用或剩余次数独立。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct WeeklyLimits {
    pub maximum_entries: u32,
    pub maximum_rewards: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RoleQualification {
    pub area: Area,
    pub normal: bool,
    pub expert: bool,
    /// 原生人数上限，不代表实际队伍已成立或满足完整条件。
    pub maximum_party_members: Option<u8>,
    pub weekly_limits: Option<WeeklyLimits>,
    /// 频道声明的开放事件编号，不包含当前活动开放状态。
    pub open_event: Option<u32>,
}

impl RoleQualification {
    pub fn meets_difficulty(self, difficulty: Difficulty) -> bool {
        match difficulty {
            Difficulty::Normal => self.normal,
            Difficulty::Expert => self.expert,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum Weather {
    Sunny,
    Snow,
    Lightning,
    Rain,
    Wind,
}

fn weather(raw: &str) -> Result<Weather> {
    Ok(match raw.trim().trim_matches('`') {
        "Sunny" => Weather::Sunny,
        "Snow" => Weather::Snow,
        "Lightning" => Weather::Lightning,
        "Rain" => Weather::Rain,
        "Wind" => Weather::Wind,
        _ => bail!("雾之幕天气类型无效"),
    })
}

pub struct Beast {
    pub id: u32,
    pub passive: u32,
    pub npcs: [u32; 3],
    pub bullet: u32,
}

pub struct Target {
    pub id: u32,
    pub opposition: Weather,
    pub map: u32,
    pub linked_map: u32,
    pub pathgates: [u32; 2],
    pub monsters: [u32; 2],
}

pub struct Layout {
    pub width: u8,
    pub height: u8,
    pub start: [u8; 2],
    /// DGN 原生标记，仅用于布局引用。
    pub boss: [u8; 2],
    pub doors: Vec<u8>,
    pub cells: BTreeMap<[u8; 2], Vec<u32>>,
}

pub struct Entrance {
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub dungeon: u32,
    pub channel: u32,
    pub minimum_level: u8,
    pub channel_minimum_level: u8,
    pub channel_quest: u32,
    pub guide_quest: u32,
    pub channel_fame: u32,
    pub normal_fame: u32,
    pub expert_fame: u32,
    pub maximum_party_members: Option<u8>,
    pub weekly_limits: Option<WeeklyLimits>,
    pub open_event: Option<u32>,
    pub layout: Layout,
    pub weekly_order: Vec<Weather>,
    pub monster_positions: Vec<[u8; 2]>,
    pub linked_positions: Vec<[u8; 2]>,
    pub beasts: BTreeMap<Weather, Beast>,
    pub targets: BTreeMap<Weather, Target>,
    rules: Rules,
}

impl Entrance {
    pub fn gate(&self) -> u32 {
        self.rules.gate
    }

    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.channel {
            return None;
        }
        if (town, area) == (self.recruiting.town, self.recruiting.area) {
            Some(Area::Recruiting)
        } else if (town, area) == (self.waiting.town, self.waiting.area) {
            Some(Area::Waiting)
        } else {
            None
        }
    }

    pub fn matches_selection(&self, channel: u32, town: u32, area: u32, selection: u32, dungeon: u32) -> bool {
        channel == self.channel
            && (town, area) == (self.waiting.town, self.waiting.area)
            && (selection == 0 || selection == self.gate())
            && dungeon == self.dungeon
    }

    /// 原有静态资料核对，最低等级同时包含指南条件。
    pub fn meets_channel_conditions(&self, level: u8, completed: &[u32], active: &[u32], fame: u32) -> bool {
        level >= self.minimum_level
            && fame >= self.channel_fame
            && self.rules.allows(completed, active)
    }

    /// 当前角色的已证专用频道条件，尚不包含实际组队、活动或难度选择资格。
    pub fn meets_known_requirements(
        &self, level: u8, completed: &[u32], active: &[u32], fame: u32,
    ) -> bool {
        level >= self.channel_minimum_level
            && fame >= self.channel_fame
            && completed.contains(&self.channel_quest)
            && self.rules.allows(completed, active)
    }

    /// 已知角色条件及两个原生难度的名望资格，不验证编队、活动或开始战斗。
    pub fn role_qualification(
        &self, area: Area, level: u8, completed: &[u32], active: &[u32], fame: u32,
    ) -> Option<RoleQualification> {
        self.meets_known_requirements(level, completed, active, fame).then_some(RoleQualification {
            area,
            normal: fame >= self.normal_fame,
            expert: fame >= self.expert_fame,
            maximum_party_members: self.maximum_party_members,
            weekly_limits: self.weekly_limits,
            open_event: self.open_event,
        })
    }

    pub fn meets_guide_conditions(&self, level: u8, completed: &[u32], active: &[u32], fame: u32) -> bool {
        completed.contains(&self.guide_quest)
            && self.meets_channel_conditions(level, completed, active, fame)
    }
}

fn fame(tokens: &[Token], dungeon: u32) -> Result<(u32, u32, u32)> {
    let tags = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for block in tags.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let fields = &block[..end.unwrap_or(block.len())];
        if !fields.iter().any(|(tag, row)| {
            *tag == "[dungeon index]" && row.iter().any(|v| positive(v) == Some(dungeon))
        }) {
            continue;
        }
        ensure!(
            end.is_some() && found.is_none()
                && number(fields, "[dungeon index]")? == dungeon
                && number(fields, "[channel kind]")? == CHANNEL
                && !fields.iter().any(|(tag, _)| *tag == "[mode]")
                && values(fields, "[/difficult]")?.is_empty(),
            "雾之幕频道名望范围无效"
        );
        let minimum = number(fields, "[channel enter min fame]")?;
        let (pairs, tail) = values(fields, "[difficult]")?.as_chunks::<2>();
        let mut by_tier = BTreeMap::new();
        for [kind, value] in pairs {
            let tier = word(kind).context("雾之幕名望档位无效")?;
            let n = positive(value).filter(|&v| v >= minimum).context("雾之幕档位名望无效")?;
            ensure!(by_tier.insert(tier, n).is_none(), "雾之幕名望档位重复");
        }
        ensure!(minimum > 0 && tail.is_empty() && by_tier.len() == 2, "雾之幕名望表不完整");
        found = Some((
            minimum,
            *by_tier.get("normal").context("雾之幕缺少普通名望")?,
            *by_tier.get("expert").context("雾之幕缺少冒险名望")?,
        ));
    }
    found.context("缺少雾之幕频道名望")
}

fn layout(fields: Fields<'_>) -> Result<Layout> {
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
    mazes.next();
    let maze = mazes.next().context("缺少雾之幕迷宫")?;
    ensure!(mazes.next().is_none(), "雾之幕迷宫声明重复");
    let [width, height] = pair(values(maze, "[size]")?).context("雾之幕网格尺寸无效")?;
    let start = pair(values(maze, "[start map]")?).context("雾之幕入口坐标无效")?;
    let boss = pair(values(maze, "[boss map]")?).context("雾之幕首领坐标无效")?;
    let doors = door_grid(values(maze, "[greed]")?, width, height)?;
    let mut rows = values(maze, "[map specification]")?;
    let mut cells = BTreeMap::new();
    while let [kind, x, y, tail @ ..] = rows {
        let cell = coordinates(x, y).context("雾之幕地图坐标无效")?;
        let count = tail.iter().take_while(|v| v.kind == 0).count();
        let (maps, next) = tail.split_at(count);
        rows = next;
        let candidates = maps.iter().map(positive).collect::<Option<Vec<_>>>()
            .context("雾之幕候选地图编号无效")?;
        ensure!(
            cell[0] < width && cell[1] < height
                && word(kind) == Some(if cell == boss { "boss" } else { "map" })
                && !candidates.is_empty()
                && candidates.iter().collect::<BTreeSet<_>>().len() == candidates.len()
                && cells.insert(cell, candidates).is_none(),
            "雾之幕地图格或候选声明无效"
        );
    }
    ensure!(
        rows.is_empty() && start != boss && cells.get(&start).is_some_and(|v| v.len() == 1)
            && cells.contains_key(&boss),
        "雾之幕地图表或入口无效"
    );
    check_door_cells(&doors, width, &cells.keys().copied().collect())?;
    Ok(Layout { width, height, start, boss, doors, cells })
}

type TextFields<'a> = &'a [(String, String)];

fn text<'a>(fields: TextFields<'a>, tag: &str) -> Result<&'a str> {
    let mut rows = fields.iter().filter(|(key, _)| key == tag);
    let value = rows.next().with_context(|| format!("雾之幕缺少 {tag}"))?;
    ensure!(rows.next().is_none(), "雾之幕 {tag} 重复");
    Ok(value.1.trim())
}

fn party_limit(guide: TextFields<'_>, dungeon: Fields<'_>) -> Result<u8> {
    let client_limit = u8::try_from(scalar(guide, "[member limit for client]")?)?;
    let dungeon_limit = u8::try_from(number(dungeon, "[limit party count]")?)?;
    ensure!(client_limit > 0 && client_limit == dungeon_limit, "雾之幕队伍人数上限不一致");
    Ok(client_limit)
}

fn weekly_limits(guide: TextFields<'_>, dungeon: u32) -> Result<WeeklyLimits> {
    ensure!(scalar(guide, "[incount dungeon index]")? == dungeon, "雾之幕周次数原生图号不符");
    Ok(WeeklyLimits {
        maximum_entries: scalar(guide, "[weekly max dungeon incount]")?,
        maximum_rewards: scalar(guide, "[weekly max reward count]")?,
    })
}

fn recommendation(fields: TextFields<'_>, dungeon: u32, recruiting: TownSpawn, fame: u32) -> Result<(u8, u32)> {
    let mut found = None;
    for block in fields.split(|(tag, _)| tag == "[contents guide info]").skip(1) {
        let end = block.iter().position(|(tag, _)| tag == "[/contents guide info]");
        let block = &block[..end.unwrap_or(block.len())];
        if !block.iter().any(|(tag, value)| tag == "[dungeon index]" && value.trim().parse() == Ok(dungeon)) {
            continue;
        }
        let movement = integers(block, "[move channel with town on click]")?;
        ensure!(end.is_some() && scalar(block, "[dungeon index]")? == dungeon
            && scalar(block, "[focus channel type]")? == CHANNEL
            && matches!(movement.as_slice(), [channel, town, area, _, _]
                if (*channel, *town, *area) == (CHANNEL, recruiting.town, recruiting.area))
            && scalar(block, "[recommend fame value]")? == fame,
            "雾之幕推荐指南与入口不符");
        let level = u8::try_from(scalar(block, "[open condition level]")?)?;
        let quest = scalar(block, "[open condition quest]")?;
        ensure!(found.replace((level, quest)).is_none(), "雾之幕推荐指南重复");
    }
    found.context("缺少雾之幕推荐指南")
}

fn rows_block<'a>(fields: TextFields<'a>, open: &str, close: &str) -> Result<TextFields<'a>> {
    ensure!(text(fields, open)?.is_empty() && text(fields, close)?.is_empty(),
        "雾之幕 {open} 标记无效");
    let start = fields.iter().position(|(tag, _)| tag == open).unwrap();
    let end = fields.iter().position(|(tag, _)| tag == close).unwrap();
    ensure!(end > start, "雾之幕 {open} 边界无效");
    Ok(&fields[start + 1..end])
}

fn records<'a>(fields: TextFields<'a>, open: &str, close: &str) -> Result<Vec<TextFields<'a>>> {
    rows_block(fields, open, close)?
        .split_inclusive(|(tag, _)| tag == "[/info]")
        .map(|record| {
            // 文本分段会将原生标签后的换行累计为空白，标记仍不应有实际数据。
            ensure!(record.len() > 2
                && record.first().is_some_and(|(tag, row)| tag == "[info]" && row.trim().is_empty())
                && record.last().is_some_and(|(tag, row)| tag == "[/info]" && row.trim().is_empty())
                && !record[1..record.len() - 1].iter()
                    .any(|(tag, _)| matches!(tag.as_str(), "[info]" | "[/info]")),
                "雾之幕 {open} 记录边界无效");
            Ok(&record[1..record.len() - 1])
        })
        .collect()
}

fn positions(data: TextFields<'_>, tag: &str, end: &str) -> Result<Vec<[u8; 2]>> {
    ensure!(text(data, end)?.is_empty(), "雾之幕 {tag} 未闭合");
    let values = integers(data, tag)?;
    let (rows, rest) = values.as_chunks::<2>();
    ensure!(rest.is_empty() && !rows.is_empty(), "雾之幕位置表不完整");
    let result = rows.iter().map(|&[x, y]| Ok([u8::try_from(x)?, u8::try_from(y)?]))
        .collect::<Result<Vec<_>>>()?;
    ensure!(result.iter().collect::<BTreeSet<_>>().len() == result.len(),
        "雾之幕位置重复");
    Ok(result)
}

fn weather_rules(data: TextFields<'_>) -> Result<(Vec<Weather>, BTreeMap<Weather, Beast>, BTreeMap<Weather, Target>)> {
    let weekly = text(data, "[weekly beast list]")?.split_whitespace()
        .map(weather).collect::<Result<Vec<_>>>()?;
    ensure!(text(data, "[/weekly beast list]")?.is_empty()
        && weekly.iter().copied().collect::<BTreeSet<_>>().len() == 5 && weekly.len() == 5,
        "雾之幕每周神兽种类不完整");
    let mut bullet = BTreeMap::new();
    let row = text(data, "[weather bullet]")?.split_whitespace().collect::<Vec<_>>();
    let (pairs, rest) = row.as_chunks::<2>();
    ensure!(rest.is_empty() && text(data, "[/weather bullet]")?.is_empty(),
        "雾之幕天气子弹声明无效");
    for [kind, id] in pairs {
        let id: u32 = id.parse()?;
        ensure!(id > 0 && bullet.insert(weather(kind)?, id).is_none(), "天气子弹无效或重复");
    }
    let mut beasts = BTreeMap::new();
    for row in records(data, "[natural beast info]", "[/natural beast info]")? {
        let kind = weather(text(row, "[type]")?)?;
        let beast = Beast {
            id: scalar(row, "[id]")?,
            passive: scalar(row, "[passive index]")?,
            npcs: integers(row, "[npc index]")?.try_into().ok().context("神兽 NPC 数量无效")?,
            bullet: bullet.remove(&kind).context("神兽天气子弹未登记")?,
        };
        ensure!(!beast.npcs.contains(&0) && beasts.insert(kind, beast).is_none(),
            "神兽资料缺失或重复");
    }
    let mut targets = BTreeMap::new();
    for row in records(data, "[monster info]", "[/monster info]")? {
        let kind = weather(text(row, "[type]")?)?;
        let target = Target {
            id: scalar(row, "[id]")?,
            opposition: weather(text(row, "[opposition type]")?)?,
            map: scalar(row, "[map index]")?,
            linked_map: scalar(row, "[linked map index]")?,
            pathgates: integers(row, "[pathgate index]")?.try_into().ok().context("天气门对象数量无效")?,
            monsters: integers(row, "[monster index]")?.try_into().ok().context("天气目标数量无效")?,
        };
        ensure!(kind != target.opposition && !target.pathgates.contains(&0)
            && !target.monsters.contains(&0) && targets.insert(kind, target).is_none(),
            "天气目标资料无效或重复");
    }
    ensure!(bullet.is_empty() && beasts.len() == weekly.len() && targets.len() == weekly.len()
        && weekly.iter().all(|kind| beasts.contains_key(kind) && targets.contains_key(kind)),
        "雾之幕天气目录与神兽不一致");
    ensure!(beasts.values().map(|v| v.id).collect::<BTreeSet<_>>().len() == beasts.len()
        && targets.values().map(|v| v.id).collect::<BTreeSet<_>>().len() == targets.len(),
        "雾之幕神兽或目标编号重复");
    Ok((weekly, beasts, targets))
}

fn verify_positions(layout: &Layout, positions: &[[u8; 2]], candidates: &BTreeSet<u32>) -> bool {
    positions.len() == candidates.len()
        && positions.iter().all(|cell| layout.cells.get(cell).is_some_and(|maps| {
            maps.iter().copied().collect::<BTreeSet<_>>() == *candidates
        }))
}

fn verify_map_owner(tokens: &[Token], dungeon: u32) -> Result<()> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let owners = values(&fields, "[dungeon]")?;
    ensure!(
        owners.iter().all(|owner| positive(owner).is_some())
            && owners.iter().any(|owner| positive(owner) == Some(dungeon)),
        "雾之幕候选 MAP 副本归属不符"
    );
    Ok(())
}

impl DungeonLoader<'_> {
    pub fn mist_curtain(&mut self) -> Result<Entrance> {
        let data = text_fields(&self.archive.read_text(GUIDE)?)?;
        let recruiting = location(&data, "[recruiting area]")?;
        let waiting = location(&data, "[party waiting area]")?;
        let recommended = u8::try_from(scalar(&data, "[recommand level for client]")?)?;
        let dungeon = scalar(&data, "[incount dungeon index]")?;
        ensure!(recruiting.town == waiting.town && recruiting.area != waiting.area,
            "雾之幕招募与等待区不符");
        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns.get(&i32::try_from(recruiting.town)?).context("雾之幕城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let area = crate::towns::area(&town, recruiting.area)?;
        let recruiting_level = u8::try_from(number(&sections(area).collect::<Vec<_>>(), "[need level]")?)?;
        ensure!(area.windows(2).any(|row| word(&row[0]) == Some("[normal]")
            && positive(&row[1]) == Some(WORLD)), "雾之幕招募地区世界地图不符");
        let source = PvfDungeon {
            id: dungeon, town: waiting.town, area: waiting.area, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        };
        let rules = Rules::load(self.archive, &source, &mut self.worlds)?;
        ensure!(rules.gate == WORLD, "雾之幕等待区副本门不符");
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let path = worlds.get(&(WORLD as i32)).context("雾之幕世界地图未登记")?;
        let world = self.archive.read_tokens(&resource_path("worldmap", path))?;
        ensure!(matches!(values(&sections(&world).collect::<Vec<_>>(), "[dungeon]")?,
            [id, flag] if positive(id) == Some(dungeon) && flag.kind == 0 && flag.value == -1),
            "雾之幕世界地图专用图引用不符");
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list.get(&i32::try_from(dungeon)?).context("雾之幕副本未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some(TYPE))
            && !fields.iter().any(|(tag, _)| *tag == "[quest connection]")
            && values(&fields, "[enter limit anti evil]")?.is_empty(),
            "雾之幕专用类型或准入条件不符");
        let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
        ensure!(level > 0 && recruiting_level > 0, "雾之幕最低等级无效");
        let maximum_party_members = party_limit(&data, &fields).ok();
        let weekly_limits = weekly_limits(&data, dungeon).ok();
        let layout = layout(&fields)?;
        let (weekly_order, beasts, targets) = weather_rules(&data)?;
        let monster_positions = positions(&data, "[monster positions]", "[/monster positions]")?;
        let linked_positions = positions(&data, "[linked positions]", "[/linked positions]")?;
        let bosses = targets.values().map(|target| target.map).collect::<BTreeSet<_>>();
        let linked = targets.values().map(|target| target.linked_map).collect::<BTreeSet<_>>();
        ensure!(bosses.len() == targets.len() && linked.len() == targets.len() && bosses.is_disjoint(&linked)
            && verify_positions(&layout, &monster_positions, &bosses)
            && verify_positions(&layout, &linked_positions, &linked)
            && monster_positions.contains(&layout.boss),
            "雾之幕目标地图组与原生布局不符");
        let maps = self.archive.shared_list("list/map.lst")?;
        for id in layout.cells.values().flatten().copied().collect::<BTreeSet<_>>() {
            let path = maps.get(&i32::try_from(id)?).context("雾之幕候选地图未登记")?;
            let tokens = self.archive.read_tokens(&crate::towns::map_path(path))?;
            verify_map_owner(&tokens, dungeon).with_context(|| format!("雾之幕候选地图 {id}"))?;
        }
        let (channel_fame, normal_fame, expert_fame) = fame(
            &self.archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?, dungeon)?;
        let (channel_level, channel_quest, open_event) =
            channel_requirements(&text_fields(&self.archive.read_text(CHANNELS)?)?, CHANNEL)?;
        let guide = text_fields(&self.archive.read_text(RECOMMENDATIONS)?)?;
        let (guide_level, guide_quest) = recommendation(&guide, dungeon, recruiting, channel_fame)?;
        let quests = self.archive.shared_list("list/quest.lst")?;
        ensure!(guide_level > 0 && quests.contains_key(&i32::try_from(guide_quest)?)
            && quests.contains_key(&i32::try_from(channel_quest)?), "雾之幕指南或频道任务未登记");
        Ok(Entrance {
            recruiting, waiting, dungeon, channel: CHANNEL,
            minimum_level: level.max(recommended).max(recruiting_level).max(rules.minimum_level).max(guide_level),
            channel_minimum_level: level.max(recruiting_level).max(rules.minimum_level).max(channel_level),
            channel_quest, guide_quest,
            channel_fame, normal_fame, expert_fame, maximum_party_members, weekly_limits, open_event,
            layout, weekly_order,
            monster_positions, linked_positions, beasts, targets, rules,
        })
    }
}

#[cfg(test)]
mod tests;

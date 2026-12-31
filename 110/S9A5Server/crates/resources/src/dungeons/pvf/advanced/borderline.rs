//! 异面边界。组队区与实际选图门分开核验，战局只使用本次选定的传送路线。
use super::*;
use crate::dungeons::exit_bits;

#[cfg(test)]
mod tests;

const CHANNEL: u32 = 95;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Requirements {
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub channel: u32,
    pub channel_fame: u32,
    pub difficulty: u8,
    pub minimum_fame: u32,
    pub guide_level: u8,
    pub guide_quest: u32,
    pub join_quest: u32,
    pub fatigue: u32,
    pub weekly_entries: u32,
    pub weekly_rewards: u32,
    pub limit_seconds: u32,
    pub route: u32,
    stops: Vec<Stop>,
}

/// 手册与组队资格的原生声明，可独立于地图及战局读取。
pub struct Admission {
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    pub dungeon: u32,
    pub channel: u32,
    pub channel_level: u8,
    pub channel_quest: u32,
    pub guide_level: u8,
    pub guide_quest: u32,
    pub join_quest: u32,
    pub channel_fame: u32,
    minimum_fames: [u32; 3],
    rules: Rules,
}

impl Admission {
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

    pub fn minimum_fame(&self, difficulty: u8) -> Option<u32> {
        self.minimum_fames.get(usize::from(difficulty)).copied()
    }

    /// 频道静态门槛与入队任务、档位分开核对。
    pub fn meets_channel_conditions(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        level >= self.channel_level
            && completed.contains(&self.channel_quest)
            && fame >= self.channel_fame
    }

    /// 本版已证频道及入队条件；不授予实际队伍、入场或活动资格。
    pub fn meets_known_requirements(
        &self, difficulty: u8, level: u8, completed: &[u32], active: &[u32], fame: u32,
    ) -> bool {
        self.meets_channel_conditions(level, completed, fame)
            && level >= self.rules.minimum_level
            && self.minimum_fame(difficulty).is_some_and(|required| fame >= required)
            && self.rules.allows(completed, active)
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
struct Stop {
    first: [u8; 2],
    target: u32,
    maps: Vec<u32>,
}

impl SoloDungeon {
    pub fn borderline(&self) -> Option<&Requirements> {
        self.entrance.borderline.as_deref()
    }
}

fn fame(tokens: &[Token], dungeon: u32) -> Result<(u32, u32, [u32; 3])> {
    let tags = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for block in tags.split(|(key, _)| *key == "[specific info]").skip(1) {
        let end = block.iter().position(|(key, _)| *key == "[/specific info]");
        let fields = &block[..end.unwrap_or(block.len())];
        if !fields.iter().any(|(tag, row)| {
            *tag == "[dungeon index]" && row.iter().any(|v| positive(v) == Some(dungeon))
        }) {
            continue;
        }
        ensure!(
            end.is_some()
                && found.is_none()
                && number(fields, "[dungeon index]")? == dungeon
                && !fields.iter().any(|(key, _)| *key == "[mode]")
                && values(fields, "[/difficult]")?.is_empty(),
            "异面边界名望表不完整或冲突"
        );
        let channel = number(fields, "[channel kind]")?;
        let minimum = number(fields, "[channel enter min fame]")?;
        let (rows, tail) = values(fields, "[difficult]")?.as_chunks::<2>();
        let mut by_tier = BTreeMap::new();
        for [kind, value] in rows {
            let tier = word(kind).context("异面边界名望档位无效")?;
            let n = positive(value)
                .filter(|&v| v >= minimum)
                .context("异面边界档位名望无效")?;
            ensure!(by_tier.insert(tier, n).is_none(), "异面边界名望档位重复");
        }
        let tiers = ["normal", "expert", "master"];
        ensure!(
            channel > 0
                && minimum > 0
                && tail.is_empty()
                && by_tier.len() == tiers.len()
                && tiers.iter().all(|k| by_tier.contains_key(k)),
            "异面边界名望档位不完整"
        );
        found = Some((channel, minimum, tiers.map(|tier| by_tier[tier])));
    }
    found.context("缺少异面边界名望")
}

fn channel_qualification(data: &[(String, String)], join_quest: u32) -> Result<(u8, u32)> {
    let mut found = None;
    for block in data.split(|(tag, _)| tag == "[channel]").skip(1) {
        let end = block.iter().position(|(tag, _)| tag == "[/channel]");
        let fields = &block[..end.unwrap_or(block.len())];
        if !fields.iter().any(|(tag, row)| tag == "[type]"
            && row.split_whitespace().any(|v| v.parse().ok() == Some(CHANNEL))) {
            continue;
        }
        ensure!(end.is_some_and(|i| block[i].1.trim().is_empty()) && found.is_none()
            && fields.len() == 5 && scalar(fields, "[type]")? == CHANNEL
            && integers(fields, "[enter quest bit position]")? == [0]
            && scalar(fields, "[party join invite quest]")? == join_quest,
            "异面边界频道或入队邀请条件不符");
        let level = u8::try_from(scalar(fields, "[limit level]")?)?;
        let quest = scalar(fields, "[quest index]")?;
        found = Some((level, quest));
    }
    found.context("缺少异面边界频道资格")
}

fn stops(data: &[(String, String)], route: u32) -> Result<Vec<Stop>> {
    let mut ids = BTreeSet::new();
    let mut selected = None;
    for block in data.split(|(k, _)| k == "[warp object route]").skip(1) {
        let end = block
            .iter()
            .position(|(k, _)| k == "[/warp object route]")
            .context("异面边界传送路线未闭合")?;
        let rows = &block[..end];
        let id = scalar(rows, "[id]")?;
        ensure!(ids.insert(id), "异面边界路线编号重复");
        if id == route {
            ensure!(
                matches!(rows, [(_, _), (tag, _), (close, _) ]
                if tag == "[next grid]" && close == "[/next grid]"),
                "异面边界路线字段不完整"
            );
            selected = Some(integers(rows, "[next grid]")?);
        }
    }
    let sequence = selected.context("异面边界路线未登记")?;
    let (rows, tail) = sequence.as_chunks::<3>();
    ensure!(!rows.is_empty() && tail.is_empty(), "异面边界路线格式无效");
    let mut groups = BTreeMap::new();
    let preset = integers(data, "[minimap preset]")?;
    let targets = rows.iter().map(|v| v[2]).collect::<BTreeSet<_>>();
    ensure!(
        targets.len() == rows.len() && !targets.contains(&0),
        "异面边界目标缺失或重复"
    );
    let mut rest = preset.as_slice();
    while let [key, _, next @ ..] = rest {
        // 预设表每段是目标模板、图标序号以及到下个目标为止的地图序列。
        let count = next.iter().take_while(|v| !targets.contains(v)).count();
        let (maps, remaining) = next.split_at(count);
        ensure!(
            targets.contains(key) && !maps.is_empty() && groups.insert(*key, maps).is_none(),
            "异面边界小地图目标不匹配"
        );
        rest = remaining;
    }
    ensure!(
        rest.is_empty() && groups.len() == rows.len(),
        "异面边界小地图分组不完整"
    );
    rows.iter()
        .map(|&[x, y, target]| {
            Ok(Stop {
                first: [x.try_into()?, y.try_into()?],
                target,
                maps: groups[&target].to_vec(),
            })
        })
        .collect()
}

fn guide(
    data: &[(String, String)],
    dungeon: u32,
    channel: u32,
    spawn: TownSpawn,
) -> Result<(u8, u32)> {
    let mut result = None;
    for block in data.split(|(k, _)| k == "[contents guide info]").skip(1) {
        let end = block
            .iter()
            .position(|(k, _)| k == "[/contents guide info]");
        let fields = &block[..end.unwrap_or(block.len())];
        if !fields
            .iter()
            .any(|(k, v)| k == "[guide dungeon index]" && v.trim().parse() == Ok(dungeon))
        {
            continue;
        }
        ensure!(
            end.is_some()
                && result.is_none()
                && scalar(fields, "[guide dungeon index]")? == dungeon
                && scalar(fields, "[dungeon index]")? == dungeon
                && matches!(integers(fields,"[move channel with town on click]")?.as_slice(),
                [c,t,a,_,_] if (*c,*t,*a) == (channel,spawn.town,spawn.area)),
            "异面边界手册与招募入口不符"
        );
        result = Some((
            u8::try_from(scalar(fields, "[open condition level]")?)?,
            scalar(fields, "[open condition quest]")?,
        ));
    }
    result.context("手册缺少异面边界")
}

impl Requirements {
    /// 手册导航只指向招募区，实际组队资格由入场规则另行检查。
    pub fn meets_guide_conditions(&self, level: u8, completed: &[u32]) -> bool {
        level >= self.guide_level && completed.contains(&self.guide_quest)
    }

    pub(in crate::dungeons::pvf) fn order(&self, rooms: &mut [Room]) -> Result<()> {
        let start = rooms.first().context("异面边界缺少起点")?;
        let boss = rooms.last().context("异面边界缺少终点")?.map;
        let mut order = vec![start.map];
        for stop in &self.stops {
            for (offset, &id) in stop.maps.iter().enumerate() {
                let room = rooms
                    .iter()
                    .find(|r| r.map == id)
                    .context("异面边界路线地图未登记")?;
                let previous = rooms
                    .iter()
                    .find(|r| Some(&r.map) == order.last())
                    .context("异面边界前序地图无效")?;
                if offset == 0 {
                    ensure!(
                        room.cell == stop.first && previous.warps.contains(&room.cell),
                        "异面边界传送与地图声明不符"
                    );
                } else {
                    let (out, inc) =
                        exit_bits(previous.cell, room.cell).context("异面边界分区房间不相邻")?;
                    ensure!(
                        previous.exits.unwrap_or_default() & out != 0
                            && room.exits.unwrap_or_default() & inc != 0,
                        "异面边界分区通道不连通"
                    );
                }
                let last = offset + 1 == stop.maps.len();
                let count = room
                    .enemies()
                    .filter(|m| m.template == stop.target && m.boss == (id == boss))
                    .count();
                ensure!(
                    count == usize::from(last) && !order.contains(&id),
                    "异面边界路线目标或房间重复"
                );
                order.push(id);
            }
        }
        ensure!(
            order.len() == rooms.len() && order.last() == Some(&boss),
            "异面边界路线未覆盖完整关卡或终点错误"
        );
        // 先按原图校验所有相邻边，再关闭本局未选的岔路和任意直达首领的传送。
        rooms.sort_by_key(|room| order.iter().position(|&id| id == room.map));
        let mut next = None;
        for room in rooms.iter_mut().rev() {
            room.exits = Some(0);
            room.warps.clear();
            room.warps.extend(next);
            next = Some(room.cell);
        }
        Ok(())
    }
}

impl DungeonLoader<'_> {
    fn borderline_data(&mut self) -> Result<Vec<(String, String)>> {
        text_fields(
            &self
                .archive
                .read_text("contents/2024/theborderline/etc/theborderline.cos")?,
        )
    }

    fn read_borderline_admission(&mut self, data: &[(String, String)]) -> Result<Admission> {
        let dungeon = scalar(data, "[dungeon index]")?;
        let waiting = location(data, "[party waiting area]")?;
        let recruiting = location(data, "[recruiting area]")?;
        let join_quest = scalar(data, "[need quest party join]")?;
        ensure!(
            dungeon == scalar(data, "[incount dungeon index]")?
                && dungeon == scalar(data, "[reward dungeon index]")?
                && recruiting.town == waiting.town
                && recruiting.area != waiting.area
                && self
                    .archive
                    .shared_list("list/quest.lst")?
                    .contains_key(&i32::try_from(join_quest)?),
            "异面边界入口或任务不一致"
        );
        let (channel, channel_fame, minimum_fames) = fame(
            &self
                .archive
                .read_tokens("etc/dungeonetc/antievilinfo.etc")?,
            dungeon,
        )?;
        ensure!(channel == CHANNEL, "异面边界频道不符");
        let (channel_level, channel_quest) = channel_qualification(
            &text_fields(&self.archive.read_text("etc/enterablespecialchannel.cos")?)?,
            join_quest,
        )?;
        let recommendations = self.archive.read_text(
            "contents/2022/110levelextensionsystem/contentsguide/cos/dungeonlistguideinfo.cos",
        )?;
        let (guide_level, guide_quest) = guide(
            &text_fields(&recommendations)?,
            dungeon,
            channel,
            recruiting,
        )?;
        let quests = self.archive.shared_list("list/quest.lst")?;
        ensure!(quests.contains_key(&i32::try_from(guide_quest)?)
            && quests.contains_key(&i32::try_from(channel_quest)?), "异面边界任务未登记");

        let channels = self.archive.read_tokens("etc/clientchannelinfo.etc")?;
        let fields = sections(&channels).collect::<Vec<_>>();
        let mut found = false;
        for block in fields.split(|(tag, _)| *tag == "[client channel info]").skip(1) {
            let end = block.iter().position(|(tag, _)| *tag == "[/client channel info]");
            let rows = &block[..end.unwrap_or(block.len())];
            if rows.iter().any(|(tag, values)| *tag == "[channel type]"
                && values.iter().any(|v| positive(v) == Some(channel))) {
                ensure!(!found && end.is_some_and(|i| block[i].1.is_empty())
                    && number(rows, "[channel type]")? == channel
                    && number(rows, "[seriaRoomTown]")? == recruiting.town
                    && number(rows, "[seriaRoomArea]")? == 0
                    && number(rows, "[isSemiRaid]")? == 1
                    && number(rows, "[isRaid]")? == 0
                    && number(rows, "[isLegion]")? == 0,
                    "异面边界频道类型或初始区域不符");
                found = true;
            }
        }
        ensure!(found, "异面边界频道未登记");
        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns.get(&i32::try_from(recruiting.town)?).context("异面边界城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let recruit = crate::towns::area(&town, recruiting.area)?;
        let recruit_level = u8::try_from(number(&sections(recruit).collect::<Vec<_>>(), "[need level]")?)?;
        let source = PvfDungeon {
            id: dungeon, town: waiting.town, area: waiting.area, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        };
        let mut rules = Rules::load(self.archive, &source, &mut self.worlds)?;
        ensure!(rules.gate == 371 && recruit_level > 0, "异面边界候战门或招募区域无效");
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let path = dungeons.get(&i32::try_from(dungeon)?).context("异面边界副本未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let levels = values(&fields, "[difficulty level]")?;
        ensure!(matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some("the borderline"))
            && levels.len() == 5 && levels.iter().zip([1, 1, 1, 0, 0])
                .all(|(v, flag)| v.kind == 0 && v.value == flag), "异面边界开放档位不符");
        let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
        ensure!(level > 0, "异面边界最低等级无效");
        rules.minimum_level = rules.minimum_level.max(level).max(recruit_level).max(channel_level);
        for quest in [channel_quest, join_quest] {
            if !rules.town_quests.completed.contains(&quest) {
                rules.town_quests.completed.push(quest);
            }
        }
        Ok(Admission {
            recruiting, waiting, dungeon, channel, guide_level, guide_quest, join_quest,
            channel_level, channel_quest, channel_fame, minimum_fames, rules,
        })
    }

    pub fn borderline_admission(&mut self) -> Result<Admission> {
        let data = self.borderline_data()?;
        self.read_borderline_admission(&data)
    }

    /// 由调用者选定本局的原生路线编号。重建时沿用原编号，不自行重抽。
    pub fn borderline(
        &mut self,
        difficulty: u8,
        route: u32,
        items: &mut ItemCatalog,
    ) -> Result<SoloDungeon> {
        let data = self.borderline_data()?;
        let admission = self.read_borderline_admission(&data)?;
        let minimum_fame = admission.minimum_fame(difficulty).context("异面边界难度未开放")?;
        let Admission {
            recruiting, waiting, dungeon, channel, guide_level, guide_quest, join_quest,
            channel_fame, rules: mut entrance, ..
        } = admission;
        let source = PvfDungeon {
            id: dungeon,
            town: waiting.town,
            area: waiting.area,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list
            .get(&i32::try_from(dungeon)?)
            .context("缺少异面边界副本")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let levels = values(&fields, "[difficulty level]")?;
        ensure!(
            matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some("the borderline"))
                && levels.len() == 5
                && levels
                    .iter()
                    .all(|v| v.kind == 0 && matches!(v.value, 0 | 1))
                && levels.get(usize::from(difficulty)).and_then(positive) == Some(1)
                && values(&fields, "[maze info]")?.is_empty()
                && values(&fields, "[warp map condition]")?.is_empty()
                && values(&fields, "[/warp map condition]")?.is_empty()
                && values(&fields, "[enter limit anti evil]")?.is_empty()
                && values(&fields, "[disable exp]")?.is_empty()
                && values(&fields, "[disable clear reward]")?.is_empty()
                && !fields.iter().any(|(k, _)| *k == "[quest connection]"),
            "异面边界难度或专用规则不符"
        );
        entrance.borderline = Some(Box::new(Requirements {
            recruiting,
            waiting,
            channel,
            channel_fame,
            difficulty,
            minimum_fame,
            guide_level,
            guide_quest,
            join_quest,
            fatigue: scalar(&data, "[need fatigue]")?,
            weekly_entries: scalar(&data, "[weekly max dungeon incount]")?,
            weekly_rewards: scalar(&data, "[weekly max reward count]")?,
            limit_seconds: scalar(&data, "[dungeon clear limit time]")?,
            route,
            stops: stops(&data, route)?,
        }));
        SoloDungeon::read_pvf(
            self.archive,
            &source,
            items,
            &mut self.preparation,
            None,
            entrance,
            Some(&fields),
        )
    }
}

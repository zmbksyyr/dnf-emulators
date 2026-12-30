//! 机械崛起·开战的独立入口身份与资格预检。
use super::{
    guide_entries::{GuideEntry, GuideKind},
    *,
};

const CHANNEL: u32 = 83;
const TOWN: u32 = 161;
const WORLD: u32 = 339;
const DUNGEON: u32 = 100003219;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

pub struct Entrance {
    pub guide: GuideEntry,
    pub recruiting: (u32, u32),
    pub waiting: (u32, u32),
    pub worldmap: u32,
    pub dungeon: u32,
    pub quest: u32,
    pub minimum_level: u8,
    pub channel_fame: u32,
    pub dungeon_fame: u32,
    rules: Rules,
}

impl Entrance {
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.guide.channel {
            return None;
        }
        if (town, area) == self.recruiting {
            Some(Area::Recruiting)
        } else if (town, area) == self.waiting {
            Some(Area::Waiting)
        } else {
            None
        }
    }

    pub fn matches_dungeon(&self, channel: u32, worldmap: u32, dungeon: u32) -> bool {
        channel == self.guide.channel && worldmap == self.worldmap && dungeon == self.dungeon
    }

    /// 核对已确认的原生资格字段，不授权建队、选择战图或开始战斗。
    pub fn meets_known_requirements(
        &self,
        level: u8,
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> bool {
        level >= self.minimum_level
            && completed.contains(&self.quest)
            && self.rules.allows(completed, active)
            && fame >= self.channel_fame
            && fame >= self.dungeon_fame
    }
}

fn read_fame(tokens: &[Token]) -> Result<(u32, u32)> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let body = &block[..end.unwrap_or(block.len())];
        let contains = |key: &str, id: u32| {
            body.iter().any(|(tag, row)| {
                *tag == key && row.iter().any(|token| positive(token) == Some(id))
            })
        };
        if !contains("[channel kind]", CHANNEL) || !contains("[dungeon index]", DUNGEON) {
            continue;
        }
        ensure!(
            end.is_some_and(|i| block[i].1.is_empty())
                && block
                    .iter()
                    .filter(|(tag, _)| *tag == "[/specific info]")
                    .count()
                    == 1
                && number(body, "[channel kind]")? == CHANNEL
                && number(body, "[dungeon index]")? == DUNGEON
                && !body
                    .iter()
                    .any(|(tag, _)| matches!(*tag, "[mode]" | "[wolrdmap index]"))
                && values(body, "[/difficult]")?.is_empty()
                && body
                    .windows(2)
                    .any(|pair| pair[0].0 == "[difficult]" && pair[1].0 == "[/difficult]"),
            "开战名望声明的频道、图号或边界无效"
        );
        let channel = number(body, "[channel enter min fame]")?;
        let [all, fame] = values(body, "[difficult]")? else {
            bail!("开战名望档位无效");
        };
        let fame = positive(fame).context("开战图名望无效")?;
        ensure!(
            word(all) == Some("all")
                && channel > 0
                && fame >= channel
                && found.replace((channel, fame)).is_none(),
            "开战名望门槛冲突、重复或未支持"
        );
    }
    found.context("缺少开战频道与图号联合名望声明")
}

fn marker(tokens: &[Token], tag: &str) -> Result<u32> {
    let mut rows = tokens
        .windows(2)
        .filter(|row| matches!(row[0].kind, 3 | 6) && row[0].text.as_deref() == Some(tag));
    let row = rows.next().context("开战城镇缺少世界地图标记")?;
    ensure!(rows.next().is_none(), "开战城镇世界地图标记重复");
    positive(&row[1]).context("开战城镇世界地图标记无效")
}

fn area_level(archive: &mut Archive, area: &[Token], expected_map: &str) -> Result<u8> {
    let map = area.get(1).and_then(word).context("开战入口地区地图缺失")?;
    let map = crate::towns::map_path(map);
    ensure!(
        map == expected_map && archive.contains(&map)?,
        "开战入口地区地图不符"
    );
    let fields = sections(area).collect::<Vec<_>>();
    let (start, _) = fields
        .iter()
        .enumerate()
        .find(|(_, (tag, _))| *tag == "[permission]")
        .context("开战入口地区缺少许可")?;
    let end = fields[start + 1..]
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("开战入口地区许可未闭合")?
        + start
        + 1;
    ensure!(
        end == start + 2
            && fields
                .iter()
                .filter(|(tag, _)| *tag == "[permission]")
                .count()
                == 1,
        "开战入口地区含未支持的许可条件"
    );
    let level = u8::try_from(number(&fields[start + 1..end], "[need level]")?)?;
    ensure!(level > 0, "开战城镇入口等级无效");
    Ok(level)
}

impl DungeonLoader<'_> {
    /// 独立核对城镇标记、专用图目录及当前资源声明的角色资格。
    pub fn warpath_entrance(&mut self) -> Result<Entrance> {
        let guide = self.guide_entry(GuideKind::PreBakal)?;
        ensure!(
            guide.channel == CHANNEL
                && guide.guide_dungeon == DUNGEON
                && (guide.navigation.town, guide.navigation.area) == (TOWN, 1),
            "开战手册身份与实际入口不符"
        );

        let channels = self
            .archive
            .read_tokens("etc/enterablespecialchannel.etc")?;
        let fields = sections(&channels).collect::<Vec<_>>();
        let quest = number(&fields, "[pre bakal]")?;
        ensure!(
            quest == guide.quest && u16::try_from(quest).is_ok(),
            "开战频道任务与手册不符"
        );
        let quests = self.archive.shared_list("list/quest.lst")?;
        let path = quests
            .get(&i32::try_from(quest)?)
            .context("开战入口任务未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("quest", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let [quest_level, other] = values(&fields, "[level]")? else {
            bail!("开战任务等级格式无效");
        };
        let quest_level = u8::try_from(positive(quest_level).context("开战任务等级无效")?)?;
        ensure!(
            positive(other).is_some()
                && matches!(values(&fields, "[grade]")?, [token] if word(token) == Some("[epic]"))
                && matches!(values(&fields, "[type]")?, [token] if word(token) == Some("[meet npc]")),
            "开战入口任务资料不符"
        );

        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns.get(&(TOWN as i32)).context("开战城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let recruiting = crate::towns::area(&town, 1)?;
        let waiting = crate::towns::area(&town, 2)?;
        let recruiting_level = area_level(
            self.archive,
            recruiting,
            "contents/2022/machinerevolution/town/machinerevolution_wait1.map",
        )?;
        let waiting_level = area_level(
            self.archive,
            waiting,
            "contents/2022/machinerevolution/town/machinerevolution_wait2.map",
        )?;
        ensure!(
            marker(recruiting, "[normal]")? == WORLD
                && !recruiting.iter().any(|token| matches!(token.kind, 3 | 6)
                    && token.text.as_deref() == Some("[dungeon gate]")),
            "开战招募区与副本门混淆"
        );

        let config = PvfDungeon {
            id: DUNGEON,
            town: TOWN,
            area: 2,
            maze: 0,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let rules = Rules::load(self.archive, &config, &mut self.worlds)?;
        ensure!(rules.gate == WORLD, "开战候战区副本门不符");
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let path = worlds
            .get(&(WORLD as i32))
            .context("开战专用世界地图未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("worldmap", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields, "[dungeon]")?, [id, end]
            if positive(id) == Some(DUNGEON) && end.kind == 0 && end.value == -1)
                && values(&fields, "[/dungeon]")?.is_empty(),
            "开战世界地图图目录不独立"
        );

        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let path = dungeons.get(&(DUNGEON as i32)).context("开战战图未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields, "[dungeon type]")?, [token] if word(token) == Some("pre bakal"))
                && number(&fields, "[difficulty]")? == 0
                && values(&fields, "[enter limit anti evil]")?.is_empty(),
            "开战专用战图类型或名望标记不符"
        );
        let dungeon_level = u8::try_from(number(&fields, "[minimum required level]")?)?;
        ensure!(dungeon_level > 0, "开战图最低等级无效");
        let minimum_level = dungeon_level
            .max(recruiting_level)
            .max(waiting_level)
            .max(quest_level);
        let tokens = self
            .archive
            .read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let (channel_fame, dungeon_fame) = read_fame(&tokens)?;
        let (channel_level, channel_quest) = entry_requirements(self.archive, guide.channel)?;
        ensure!(guide.quest == channel_quest, "手册任务与专用频道不符");
        let minimum_level = minimum_level.max(channel_level);
        Ok(Entrance {
            guide,
            recruiting: (TOWN, 1),
            waiting: (TOWN, 2),
            worldmap: WORLD,
            dungeon: DUNGEON,
            quest,
            minimum_level,
            channel_fame,
            dungeon_fame,
            rules,
        })
    }
}

#[cfg(test)]
mod tests;

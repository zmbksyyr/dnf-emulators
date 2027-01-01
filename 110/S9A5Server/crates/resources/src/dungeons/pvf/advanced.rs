//! 高级副本的专用选图入口与角色资格。
use super::*;
use crate::TownSpawn;

pub mod asrahan;
pub mod bakal;
pub mod borderline;
pub mod cloister;
pub mod forest;
pub mod gaebolg;
pub mod guide_entries;
pub mod ispins;
pub mod mist;
pub mod noblesse;
pub mod solidaris;
#[cfg(test)]
mod tests;
pub mod warpath;
pub mod white_cloud;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Dusk,
    Castle,
    Meister,
    WhiteCloudValley,
    Solidaris,
}

impl Kind {
    fn source(self) -> (&'static str, &'static str) {
        match self {
            Self::Dusk => (
                "noblesse code semiraid",
                "contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid.cos",
            ),
            Self::Castle => (
                "destroyed castle of dead",
                "contents/2022/destroyedcastleofdead/etc/castleofdead.cos",
            ),
            Self::Meister => (
                "meister laboratory",
                "contents/2022/meisterlaboratory/etc/meisterlaboratory.etc",
            ),
            Self::WhiteCloudValley => (
                "white cloud valley",
                "contents/2023/seon/whitecloudvalley/etc/main.cos",
            ),
            Self::Solidaris => (
                "solidaris",
                "contents/2023/seon/solidaris/etc/solidaris.cos",
            ),
        }
    }
}

pub(super) fn dedicated(fields: Fields<'_>) -> bool {
    fields.iter().any(|(tag, row)| {
        *tag == "[dungeon type]"
            && row.iter().filter_map(word).any(|name| {
                [Kind::Dusk, Kind::Castle, Kind::Meister, Kind::WhiteCloudValley, Kind::Solidaris]
                    .iter()
                    .any(|kind| name.eq_ignore_ascii_case(kind.source().0))
                    || [
                        "noblesse code",
                        "noblesse code boss",
                        "myres dimension cloister",
                        "asrahan",
                        "pre asrahan",
                        "stolen land ispins",
                        "code name gaebolg",
                        "forest of awakening normal",
                        "forest of awakening hard",
                        "pre bakal",
                        "bakal",
                    ]
                    .iter()
                    .any(|kind| name.eq_ignore_ascii_case(kind))
            })
    })
}

/// 单个开放档位的入口资料。城镇与世界地图的条件由原生入口规则共同判定。
pub struct Entrance {
    pub kind: Kind,
    pub waiting: TownSpawn,
    pub dungeon: u32,
    pub difficulty: u8,
    pub quest: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
    rules: Rules,
}

impl Entrance {
    pub fn gate(&self) -> u32 {
        self.rules.gate
    }

    /// 入口引用的已完成任务编号，用于读取存量角色历史。
    pub fn completion_quest_ids(&self) -> impl Iterator<Item = u32> + '_ {
        std::iter::once(self.quest)
            .chain(self.rules.town_quests.completed.iter().copied())
            .chain(self.rules.town_quests.completed_any.iter().copied())
            .chain(self.rules.dungeon_quests.iter().copied())
    }

    /// 选号 0 仅表示当前待机区的默认门。
    pub fn matches_selection(&self, town: u32, area: u32, selection: u32, dungeon: u32) -> bool {
        (town, area) == (self.waiting.town, self.waiting.area)
            && (selection == 0 || selection == self.gate())
            && dungeon == self.dungeon
    }

    pub fn allows(&self, level: u8, completed: &[u32], active: &[u32], fame: u32) -> bool {
        level >= self.minimum_level
            && fame >= self.minimum_fame
            && completed.contains(&self.quest)
            && self.rules.allows(completed, active)
    }
}

fn integers(fields: &[(String, String)], tag: &str) -> Result<Vec<u32>> {
    let mut rows = fields.iter().filter(|(k, _)| k == tag).map(|(_, row)| row);
    let row = rows.next().with_context(|| format!("高级图缺少 {tag}"))?;
    // 暮色原表重复声明相同待机点，冲突时拒绝选取。
    ensure!(
        rows.all(|other| tag == "[party waiting area]"
            && row.split_whitespace().eq(other.split_whitespace())),
        "高级图 {tag} 重复或冲突"
    );
    row.split_whitespace()
        .map(|n| n.parse().with_context(|| format!("高级图 {tag} 需要整数")))
        .collect()
}

fn scalar(data: &[(String, String)], tag: &str) -> Result<u32> {
    let [n] = *integers(data, tag)?.as_slice() else {
        bail!("高级图 {tag} 需要单个整数")
    };
    ensure!(n > 0, "高级图 {tag} 必须为正");
    Ok(n)
}

const CHANNELS: &str = "etc/enterablespecialchannel.cos";

/// 专用入口的等级与任务条件。活动和跟随标记不构成开服、换线或建队授权。
fn channel_requirements(fields: &[(String, String)], channel: u32) -> Result<(u8, u32, Option<u32>)> {
    let mut found = None;
    let mut blocks = fields
        .iter()
        .enumerate()
        .filter(|(_, (tag, _))| tag == "[channel]")
        .peekable();
    while let Some((index, (_, opening))) = blocks.next() {
        let next = blocks.peek().map_or(fields.len(), |(i, _)| *i);
        let section = &fields[index + 1..next];
        let end = section.iter().position(|(tag, _)| tag == "[/channel]");
        let body = &section[..end.unwrap_or(section.len())];
        if !body.iter().any(|(tag, row)| {
            tag == "[type]" && row.split_whitespace().any(|v| v.parse().ok() == Some(channel))
        }) {
            continue;
        }
        ensure!(
            opening.trim().is_empty()
                && end.is_some_and(|i| section[i].1.trim().is_empty())
                && scalar(body, "[type]")? == channel,
            "专用频道资格范围无效"
        );
        let mut seen = BTreeSet::new();
        let mut open_event = None;
        for (tag, row) in body {
            ensure!(seen.insert(tag), "专用频道资格字段重复");
            match tag.as_str() {
                "[type]" | "[limit level]" | "[quest index]" => {}
                "[open event]" => open_event = Some(scalar(body, tag)?),
                "[enter quest bit position]" => {
                    scalar(body, tag)?;
                }
                "[is follow channel enable]" if row.trim().is_empty() => {}
                _ => bail!("未识别的专用频道资格条件 {tag}"),
            }
        }
        let level = u8::try_from(scalar(body, "[limit level]")?)?;
        let quest = scalar(body, "[quest index]")?;
        ensure!(found.replace((level, quest, open_event)).is_none(), "专用频道资格重复");
    }
    found.context("缺少专用频道资格")
}

pub(crate) fn entry_requirements(archive: &mut Archive, channel: u32) -> Result<(u8, u32)> {
    let (level, quest, _) = channel_requirements(&text_fields(&archive.read_text(CHANNELS)?)?, channel)?;
    Ok((level, quest))
}

fn location(data: &[(String, String)], tag: &str) -> Result<TownSpawn> {
    let [town, area, x, y] = *integers(data, tag)?.as_slice() else {
        bail!("高级图 {tag} 定位不完整")
    };
    Ok(TownSpawn {
        town,
        area,
        x: x.try_into()?,
        y: y.try_into()?,
    })
}

fn check_difficulty(kind: Kind, fields: Fields<'_>, difficulty: u8) -> Result<()> {
    let mut rows = fields.iter().filter(|(tag, _)| *tag == "[difficulty level]");
    let levels = rows.next().context("高级图缺少难度声明")?.1;
    // 白云溪谷在首个迷宫前有两处相同声明。不能让冲突行覆盖先前的限制。
    ensure!(
        rows.all(|(_, other)| kind == Kind::WhiteCloudValley && *other == levels),
        "高级图难度重复或冲突"
    );
    ensure!(
        levels.len() == 5
            && levels.iter().all(|v| v.kind == 0 && matches!(v.value, 0 | 1))
            && levels.get(usize::from(difficulty)).and_then(positive) == Some(1),
        "高级图该难度未开放"
    );
    Ok(())
}

impl DungeonLoader<'_> {
    /// 白云溪谷及索利达里斯只读取三个已证档位的独立入口。
    pub fn white_sea_entrances(&mut self, kind: Kind) -> Result<[Entrance; 3]> {
        let (dungeon, area, gate) = match kind {
            Kind::WhiteCloudValley => (100003312, 5, 352),
            Kind::Solidaris => (100003318, 7, 354),
            _ => bail!("该玩法不属于白海两处高级入口"),
        };
        let data = text_fields(&self.archive.read_text(kind.source().1)?)?;
        let recruiting = location(&data, "[recruiting area]")?;
        let entries = [
            self.advanced_entrance(kind, 0)?,
            self.advanced_entrance(kind, 1)?,
            self.advanced_entrance(kind, 2)?,
        ];
        ensure!(
            entries.iter().all(|entry| entry.dungeon == dungeon
                && (entry.waiting.town, entry.waiting.area, entry.gate()) == (168, area, gate)
                && entry.waiting == recruiting),
            "白海专用图、招募区或候战门不符"
        );
        Ok(entries)
    }

    /// 只读取本档入口。实验室核对两张图的准入条件，首入只能选阻截图。
    pub fn advanced_entrance(&mut self, kind: Kind, difficulty: u8) -> Result<Entrance> {
        let (_, path) = kind.source();
        let fields = text_fields(&self.archive.read_text(path)?)?;
        let waiting = location(&fields, "[party waiting area]")?;
        let quest = scalar(&fields, "[cleared quest index]")?;
        ensure!(
            self.archive
                .shared_list("list/quest.lst")?
                .contains_key(&i32::try_from(quest)?),
            "高级图前置任务未登记"
        );
        let ids = integers(&fields, "[dungeon index]")?;
        let (dungeon, paired) = match (kind, ids.as_slice()) {
            (Kind::Meister, &[first, second])
                if first != 0
                    && first != second
                    && second == scalar(&fields, "[title dungeon index for dungeon incount]")? =>
            {
                (first, Some(second))
            }
            (Kind::Dusk | Kind::Castle | Kind::WhiteCloudValley | Kind::Solidaris, &[id])
                if id > 0 => (id, None),
            _ => bail!("高级图入口图号不符"),
        };
        let tokens = self
            .archive
            .read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let required = grid::read_fame(&tokens, Some);
        let fame = required
            .get(&dungeon)
            .copied()
            .flatten()
            .context("高级图名望缺失或冲突")?;
        let minimum_fame = fame
            .get(usize::from(difficulty))
            .copied()
            .flatten()
            .filter(|&value| value > 0)
            .context("高级图缺少该档名望")?;
        let (rules, mut level) = self.advanced_rules(kind, waiting, dungeon, difficulty)?;
        if let Some(second) = paired {
            let (other, other_level) = self.advanced_rules(kind, waiting, second, difficulty)?;
            ensure!(
                required.get(&second) == Some(&Some(fame))
                    && rules == other
                    && level == other_level,
                "实验室两图准入条件不符"
            );
        }
        if kind == Kind::Castle {
            let recommended = u8::try_from(scalar(&fields, "[recommand level]")?)?;
            ensure!(recommended >= level, "寂静城推荐等级低于地图最低等级");
            level = recommended;
        }
        Ok(Entrance {
            kind,
            waiting,
            dungeon,
            difficulty,
            quest,
            minimum_level: rules.minimum_level.max(level),
            minimum_fame,
            rules,
        })
    }

    fn advanced_rules(
        &mut self,
        kind: Kind,
        waiting: TownSpawn,
        id: u32,
        difficulty: u8,
    ) -> Result<(Rules, u8)> {
        let source = PvfDungeon {
            id,
            town: waiting.town,
            area: waiting.area,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let rules = Rules::load(self.archive, &source, &mut self.worlds)?;
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list.get(&i32::try_from(id)?).context("高级图未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields, "[dungeon type]")?, [v] if word(v) == Some(kind.source().0))
                && values(&fields, "[enter limit anti evil]")?.is_empty(),
            "高级图类型或名望声明不符"
        );
        check_difficulty(kind, &fields, difficulty)?;
        let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
        ensure!(level > 0, "高级图最低等级无效");
        Ok((rules, level))
    }
}

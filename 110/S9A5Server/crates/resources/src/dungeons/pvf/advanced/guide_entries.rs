//! 手册卡片的原生导航和展示资格。
use super::*;

const GUIDE: &str =
    "contents/2022/110levelextensionsystem/contentsguide/cos/dungeonlistguideinfo.cos";

#[cfg(test)]
mod tests;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum GuideKind {
    GaeBolg,
    Ispins,
    PreBakal,
    DimensionCloister,
    BakalRaid,
    ForestOfAwakening,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum GuideWindow {
    Channel,
    Legion,
    Raid,
}

impl GuideKind {
    fn identity(self) -> (u32, GuideWindow) {
        match self {
            Self::GaeBolg => (100003322, GuideWindow::Channel),
            Self::Ispins => (100003223, GuideWindow::Legion),
            Self::PreBakal => (100003219, GuideWindow::Raid),
            Self::DimensionCloister => (100003213, GuideWindow::Legion),
            Self::BakalRaid => (100003165, GuideWindow::Raid),
            Self::ForestOfAwakening => (100003876, GuideWindow::Legion),
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct GuideEntry {
    pub kind: GuideKind,
    /// 卡片关联的图号，可能是预览或终局图。
    pub guide_dungeon: u32,
    pub window: GuideWindow,
    pub channel: u32,
    pub navigation: TownSpawn,
    pub quest: u32,
    pub minimum_level: u8,
    pub displayed_minimum_fame: u32,
}

impl GuideEntry {
    /// 核对卡片导航目标。专用招募和战斗的入口条件由相应业务另行判断。
    pub fn matches_navigation(&self, channel: u32, town: u32, area: u32) -> bool {
        self.channel == channel && (self.navigation.town, self.navigation.area) == (town, area)
    }

    /// 卡片的等级和已完成任务条件。
    pub fn guide_unlocked(&self, level: u8, completed: &[u32]) -> bool {
        level >= self.minimum_level && completed.contains(&self.quest)
    }

    /// 手册展示的最低名望预检，独立于实际组队和选图权限。
    pub fn meets_displayed_requirements(&self, level: u8, completed: &[u32], fame: u32) -> bool {
        self.guide_unlocked(level, completed) && fame >= self.displayed_minimum_fame
    }
}

fn guide_block(fields: &[(String, String)], dungeon: u32) -> Result<&[(String, String)]> {
    let mut found = None;
    let mut starts = fields
        .iter()
        .enumerate()
        .filter(|(_, (tag, _))| tag == "[contents guide info]")
        .peekable();
    while let Some((start, (_, opening))) = starts.next() {
        let next = starts.peek().map_or(fields.len(), |(index, _)| *index);
        let block = &fields[start + 1..next];
        let end = block
            .iter()
            .position(|(tag, _)| tag == "[/contents guide info]");
        let card = &block[..end.unwrap_or(block.len())];
        let target = card.iter().any(|(tag, row)| {
            tag == "[dungeon index]"
                && row
                    .split_whitespace()
                    .any(|value| value.parse::<u32>().ok() == Some(dungeon))
        });
        if target {
            ensure!(
                opening.trim().is_empty()
                    && end.is_some_and(|i| block[i].1.trim().is_empty())
                    && block
                        .iter()
                        .filter(|(tag, _)| tag == "[/contents guide info]")
                        .count()
                        == 1
                    && found.replace(card).is_none(),
                "手册卡片边界无效或重复"
            );
        }
    }
    found.context("缺少指定手册卡片")
}

fn field_text<'a>(fields: &'a [(String, String)], key: &str) -> Result<&'a str> {
    let mut rows = fields.iter().filter(|(tag, _)| tag == key);
    let value = rows
        .next()
        .with_context(|| format!("手册缺少 {key}"))?
        .1
        .trim();
    ensure!(rows.next().is_none(), "手册 {key} 重复");
    Ok(value)
}

fn displayed_fame(fields: &[(String, String)]) -> Result<u32> {
    let text = field_text(fields, "[text info]")?;
    let start = fields
        .iter()
        .position(|(tag, _)| tag == "[text info]")
        .context("手册缺少展示字段")?;
    ensure!(
        field_text(fields, "[/text info]")?.is_empty()
            && fields
                .get(start + 1)
                .is_some_and(|(tag, _)| tag == "[/text info]"),
        "手册展示字段未正确结束"
    );
    // 原生文本将相邻的展示行合并为标号、反引号名称和字段。仅解释 limit fame。
    let parts: Vec<_> = text.split('`').collect();
    ensure!(parts.len() % 2 == 1, "手册展示字段引号未结束");
    let mut fame = None;
    for index in (1..parts.len()).step_by(2) {
        if parts[index] != "limit fame" {
            continue;
        }
        let slot = parts[index - 1]
            .split_whitespace()
            .last()
            .context("手册名望缺少展示标号")?;
        slot.parse::<u32>().context("手册名望展示标号无效")?;
        let mut values = parts[index + 1].split_whitespace();
        let value = values.next().context("手册缺少展示名望")?.parse::<u32>()?;
        if index + 2 < parts.len() {
            values
                .next()
                .context("手册缺少下一展示标号")?
                .parse::<u32>()?;
        }
        ensure!(values.next().is_none() && value > 0, "手册展示名望字段无效");
        ensure!(fame.replace(value).is_none(), "手册展示名望重复");
    }
    fame.context("手册缺少最低展示名望")
}

fn read_entry(fields: &[(String, String)], kind: GuideKind) -> Result<GuideEntry> {
    let (dungeon, expected_window) = kind.identity();
    let card = guide_block(fields, dungeon)?;
    ensure!(
        scalar(card, "[dungeon index]")? == dungeon,
        "手册关联图号不符"
    );
    let window = match field_text(card, "[open window on click]")? {
        "`channel`" => GuideWindow::Channel,
        "`legion channel`" => GuideWindow::Legion,
        "`raid channel`" => GuideWindow::Raid,
        _ => bail!("手册导航窗口不受支持"),
    };
    ensure!(window == expected_window, "手册导航窗口与内容不符");
    let [channel, town, area, x, y] =
        *integers(card, "[move channel with town on click]")?.as_slice()
    else {
        bail!("手册导航位置不完整")
    };
    ensure!(
        channel != 0 && town != 0 && scalar(card, "[focus channel type]")? == channel,
        "手册目标频道或城镇不符"
    );
    Ok(GuideEntry {
        kind,
        guide_dungeon: dungeon,
        window,
        channel,
        navigation: TownSpawn {
            town,
            area,
            x: x.try_into()?,
            y: y.try_into()?,
        },
        quest: scalar(card, "[open condition quest]")?,
        minimum_level: scalar(card, "[open condition level]")?.try_into()?,
        displayed_minimum_fame: displayed_fame(card)?,
    })
}

impl DungeonLoader<'_> {
    /// 读取六个受支持的手册卡片，校验本版原生图、任务和导航城镇地区的引用。
    pub fn guide_entry(&mut self, kind: GuideKind) -> Result<GuideEntry> {
        let fields = text_fields(&self.archive.read_text(GUIDE)?)?;
        let entry = read_entry(&fields, kind)?;
        for (directory, id) in [("dungeon", entry.guide_dungeon), ("quest", entry.quest)] {
            let list = self.archive.shared_list(&format!("list/{directory}.lst"))?;
            let path = list.get(&i32::try_from(id)?).context("手册引用未登记")?;
            ensure!(
                self.archive.contains(&resource_path(directory, path))?,
                "手册引用资源缺少成员"
            );
        }
        let towns = self.archive.shared_list("list/town.lst")?;
        let town = towns
            .get(&i32::try_from(entry.navigation.town)?)
            .context("手册导航城镇未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("town", town))?;
        let area = crate::towns::area(&tokens, entry.navigation.area)?;
        let map = area.get(1).and_then(word).context("手册导航地区缺少地图")?;
        ensure!(
            self.archive.contains(&crate::towns::map_path(map))?,
            "手册导航地区地图未登记"
        );
        Ok(entry)
    }
}

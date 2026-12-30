//! 次元回廊的真实招募与候战区预检，仅解释已确认的入口字段。
use super::{
    guide_entries::{GuideEntry, GuideKind},
    *,
};
use crate::towns::QuestAdmission;

const SYSTEM: &str = "contents/2022/stolenlandispins/etc/legionsystem.etc";
const CONTENT: &str = "contents/2022/dimensioncloister/etc/myresdimensioncloister.etc";
const WORLDMAP: u32 = 347;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

pub struct Entrance {
    pub guide: GuideEntry,
    pub recruiting: TownSpawn,
    pub waiting: TownSpawn,
    /// 城镇自身的门标记，独立于军团的专用世界地图。
    pub town_gate: u32,
    pub worldmap: u32,
    pub minimum_level: u8,
    pub channel_fame: u32,
    pub candidates: BTreeSet<u32>,
    recruiting_quests: QuestAdmission,
    waiting_quests: QuestAdmission,
}

impl Entrance {
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != self.guide.channel {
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

    /// 已确认静态资格，不授权建队、周场次或进入战斗。
    pub fn meets_requirements(
        &self,
        level: u8,
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> bool {
        level >= self.minimum_level
            && fame >= self.channel_fame
            && completed.contains(&self.guide.quest)
            && self.recruiting_quests.allows(completed, active)
            && self.waiting_quests.allows(completed, active)
    }
}

fn system_block<'a>(fields: Fields<'a>) -> Result<Fields<'a>> {
    let mut found = None;
    for block in fields.split(|(tag, _)| *tag == "[legion data set]").skip(1) {
        let end = block
            .iter()
            .position(|(tag, _)| *tag == "[/legion data set]");
        let block = &block[..end.unwrap_or(block.len())];
        if block.iter().any(|(tag, row)| {
            *tag == "[contents]" && row.iter().any(|v| word(v) == Some("Dimension Cloister"))
        }) {
            ensure!(
                end.is_some()
                    && matches!(values(block, "[contents]")?, [kind] if word(kind) == Some("Dimension Cloister"))
                    && found.replace(block).is_none(),
                "次元回廊军团目录重复或不完整"
            );
        }
    }
    found.context("缺少次元回廊军团目录")
}

fn point(row: &[Token]) -> Result<TownSpawn> {
    let [town, area, x, y] = row else {
        bail!("军团区域定位无效")
    };
    Ok(TownSpawn {
        town: positive(town).context("军团城镇编号无效")?,
        area: positive(area).context("军团地区编号无效")?,
        x: u16::try_from(positive(x).context("军团横坐标无效")?)?,
        y: u16::try_from(positive(y).context("军团纵坐标无效")?)?,
    })
}

fn area_rules(archive: &mut Archive, town: &[Token], area: u32) -> Result<(u8, QuestAdmission)> {
    let tokens = crate::towns::area(town, area)?;
    let map = tokens
        .get(1)
        .and_then(word)
        .context("次元回廊地区缺少地图")?;
    ensure!(
        archive.contains(&crate::towns::map_path(map))?,
        "次元回廊地区地图不存在"
    );
    let fields = sections(tokens).collect::<Vec<_>>();
    let start = fields
        .iter()
        .position(|(tag, _)| *tag == "[permission]")
        .context("次元回廊地区缺少许可")?;
    let end = fields
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("次元回廊地区许可未闭合")?;
    ensure!(
        end > start && values(&fields, "[permission]")?.is_empty(),
        "次元回廊地区许可无效"
    );
    values(&fields, "[/permission]")?;
    let mut quests = QuestAdmission::default();
    let mut level = None;
    for (tag, row) in &fields[start + 1..end] {
        if *tag == "[need level]" {
            ensure!(
                level
                    .replace(number(&fields[start + 1..end], tag)?)
                    .is_none(),
                "次元回廊地区等级重复"
            );
        } else {
            ensure!(
                quests.read(tag, row) == Some(true),
                "次元回廊地区许可未支持 {tag}"
            );
        }
    }
    Ok((
        u8::try_from(level.context("次元回廊地区等级缺失")?)?,
        quests,
    ))
}

fn candidate_ids(tokens: &[Token]) -> Result<BTreeSet<u32>> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let (rows, tail) = values(&fields, "[dungeon info data]")?.as_chunks::<6>();
    ensure!(
        tail.is_empty() && !rows.is_empty() && values(&fields, "[/dungeon info data]")?.is_empty(),
        "次元回廊副本目录不完整"
    );
    let mut ids = BTreeSet::new();
    for row in rows {
        ensure!(
            ids.insert(positive(&row[1]).context("次元回廊候选图号无效")?),
            "次元回廊候选图重复"
        );
    }
    Ok(ids)
}

fn channel_fame(tokens: &[Token], channel: u32, candidates: &BTreeSet<u32>) -> Result<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut found = None;
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let fields = &block[..end.unwrap_or(block.len())];
        if !fields.iter().any(|(tag, row)| {
            *tag == "[channel kind]" && row.iter().any(|v| positive(v) == Some(channel))
        }) {
            continue;
        }
        ensure!(
            end.is_some()
                && number(fields, "[channel kind]")? == channel
                && candidates.contains(&number(fields, "[dungeon index]")?)
                && !fields.iter().any(|(tag, _)| matches!(
                    *tag,
                    "[mode]" | "[worldmap index]" | "[wolrdmap index]"
                ))
                && values(fields, "[/difficult]")?.is_empty(),
            "次元回廊频道名望范围无效"
        );
        let minimum = number(fields, "[channel enter min fame]")?;
        ensure!(
            minimum > 0
                && matches!(values(fields, "[difficult]")?, [kind, fame]
            if word(kind) == Some("all") && positive(fame) == Some(minimum))
                && found.replace(minimum).is_none(),
            "次元回廊频道名望无效或重复"
        );
    }
    found.context("缺少次元回廊频道最低名望")
}

impl DungeonLoader<'_> {
    pub fn cloister_entrance(&mut self) -> Result<Option<Entrance>> {
        if !self.archive.contains(CONTENT)? || !self.archive.contains(SYSTEM)? {
            return Ok(None);
        }
        let guide = self.guide_entry(GuideKind::DimensionCloister)?;
        let system = self.archive.read_tokens(SYSTEM)?;
        let fields = sections(&system).collect::<Vec<_>>();
        let block = system_block(&fields)?;
        let recruiting = point(values(block, "[recruiting area info]")?)?;
        let waiting = point(values(block, "[waiting area info]")?)?;
        ensure!(
            guide.matches_navigation(guide.channel, recruiting.town, recruiting.area)
                && recruiting.town == waiting.town
                && recruiting.area != waiting.area,
            "次元回廊招募和候战地区不符"
        );
        let quest_ids = values(block, "[quest index]")?;
        ensure!(
            quest_ids.first().and_then(positive) == Some(guide.quest)
                && values(block, "[/quest index]")?.is_empty(),
            "次元回廊入口任务不符"
        );
        let quests = self.archive.shared_list("list/quest.lst")?;
        ensure!(
            quest_ids.iter().all(|id| positive(id)
                .and_then(|id| i32::try_from(id).ok())
                .is_some_and(|id| quests.contains_key(&id))),
            "次元回廊军团任务未登记"
        );

        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns
            .get(&i32::try_from(recruiting.town)?)
            .context("次元回廊城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let (recruit_level, recruiting_quests) = area_rules(self.archive, &town, recruiting.area)?;
        let (waiting_level, waiting_quests) = area_rules(self.archive, &town, waiting.area)?;
        let candidate_gate = |tokens: &[Token]| -> Result<Option<u32>> {
            let mut gates = tokens.windows(2).filter(|row| {
                matches!(row[0].kind, 3 | 6) && row[0].text.as_deref() == Some("[dungeon gate]")
            });
            let gate = gates
                .next()
                .map(|row| positive(&row[1]).context("次元回廊城镇门编号无效"))
                .transpose()?;
            ensure!(gates.next().is_none(), "次元回廊城镇门重复");
            Ok(gate)
        };
        ensure!(
            candidate_gate(crate::towns::area(&town, recruiting.area)?)?.is_none(),
            "次元回廊招募地区含副本门"
        );
        let town_gate = candidate_gate(crate::towns::area(&town, waiting.area)?)?
            .context("次元回廊候战地区缺少副本门标记")?;

        let candidates = candidate_ids(&self.archive.read_tokens(CONTENT)?)?;
        ensure!(
            !candidates.contains(&guide.guide_dungeon),
            "次元回廊预览图混入战斗目录"
        );
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let path = worlds
            .get(&(WORLDMAP as i32))
            .context("次元回廊世界地图未登记")?;
        let world = self.archive.read_tokens(&resource_path("worldmap", path))?;
        let fields = sections(&world).collect::<Vec<_>>();
        let (pairs, tail) = values(&fields, "[dungeon]")?.as_chunks::<2>();
        let mut world_ids = BTreeSet::new();
        ensure!(
            tail.is_empty()
                && pairs.iter().all(|[id, flag]| flag.kind == 0
                    && flag.value == -1
                    && positive(id).is_some_and(|id| world_ids.insert(id)))
                && world_ids == candidates,
            "次元回廊世界地图与候选图不符"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let level = u8::try_from(number(block, "[limit level]")?)?;
        ensure!(level > 0, "次元回廊军团最低等级无效");
        let mut minimum_level = level.max(recruit_level).max(waiting_level);
        for id in &candidates {
            let path = dungeons
                .get(&i32::try_from(*id)?)
                .context("次元回廊候选图未登记")?;
            let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            ensure!(
                matches!(values(&fields, "[dungeon type]")?, [kind] if word(kind) == Some("myres dimension cloister")),
                "次元回廊候选图类型不符"
            );
            minimum_level =
                minimum_level.max(u8::try_from(number(&fields, "[minimum required level]")?)?);
        }
        let channel_fame = channel_fame(
            &self
                .archive
                .read_tokens("etc/dungeonetc/antievilinfo.etc")?,
            guide.channel,
            &candidates,
        )?;
        let (rows, tail) = values(block, "[enter data]")?.as_chunks::<6>();
        let mut modes = BTreeSet::new();
        ensure!(
            tail.is_empty()
                && rows.len() == 6
                && values(block, "[/enter data]")?.is_empty()
                && rows.iter().all(|[tier, group, _, _, fame, _]| {
                    matches!(word(tier), Some("normal" | "expert" | "master"))
                        && matches!(word(group), Some("solo" | "party"))
                        && positive(fame) == Some(channel_fame)
                        && modes.insert((word(tier), word(group)))
                }),
            "次元回廊军团名望与频道最低名望不符"
        );
        let (channel_level, channel_quest) = entry_requirements(self.archive, guide.channel)?;
        ensure!(guide.quest == channel_quest, "手册任务与专用频道不符");
        let minimum_level = minimum_level.max(channel_level);
        Ok(Some(Entrance {
            guide,
            recruiting,
            waiting,
            town_gate,
            worldmap: WORLDMAP,
            minimum_level,
            channel_fame,
            candidates,
            recruiting_quests,
            waiting_quests,
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cloister_channel_fame_requires_the_matching_native_scope() -> Result<()> {
        let tag = |key: &str| Token {
            kind: 3,
            value: 0,
            text: Some(key.into()),
        };
        let number = |value| Token {
            kind: 0,
            value,
            text: None,
        };
        let named = |key: &str| Token {
            kind: 6,
            value: 0,
            text: Some(key.into()),
        };
        let valid = vec![
            tag("[specific info]"),
            tag("[dungeon index]"),
            number(9),
            tag("[channel kind]"),
            number(84),
            tag("[channel enter min fame]"),
            number(20),
            tag("[difficult]"),
            named("all"),
            number(20),
            tag("[/difficult]"),
            tag("[/specific info]"),
        ];
        assert_eq!(channel_fame(&valid, 84, &BTreeSet::from([9]))?, 20);
        assert!(channel_fame(&valid, 85, &BTreeSet::from([9])).is_err());
        assert!(channel_fame(&valid, 84, &BTreeSet::from([10])).is_err());
        let mut wrong = valid.clone();
        wrong[9] = number(21);
        assert!(channel_fame(&wrong, 84, &BTreeSet::from([9])).is_err());
        let mut duplicate = valid.clone();
        duplicate.extend(valid);
        assert!(channel_fame(&duplicate, 84, &BTreeSet::from([9])).is_err());
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
    fn v50_cloister_entry_matches_actual_areas_and_channel_minimum() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let entry = loader.cloister_entrance()?.unwrap();
        assert_eq!(
            (
                entry.recruiting.town,
                entry.recruiting.area,
                entry.recruiting.x,
                entry.recruiting.y
            ),
            (160, 1, 568, 311)
        );
        assert_eq!(
            (
                entry.waiting.town,
                entry.waiting.area,
                entry.waiting.x,
                entry.waiting.y
            ),
            (160, 2, 644, 163)
        );
        assert_eq!(
            (
                entry.town_gate,
                entry.worldmap,
                entry.minimum_level,
                entry.channel_fame
            ),
            (330, 347, 110, 38095)
        );
        assert_eq!(
            (
                entry.guide.guide_dungeon,
                entry.guide.quest,
                entry.guide.navigation.x,
                entry.guide.navigation.y
            ),
            (100003213, 21092, 715, 250)
        );
        assert_eq!(
            entry.candidates,
            BTreeSet::from([100003180, 100003185, 100003190, 100003195, 100003200])
        );
        assert_eq!(entry.area(84, 160, 1), Some(Area::Recruiting));
        assert_eq!(entry.area(84, 160, 2), Some(Area::Waiting));
        for (channel, town, area) in [(91, 160, 1), (96, 160, 2), (84, 160, 0), (84, 198, 2)] {
            assert_eq!(entry.area(channel, town, area), None);
        }
        assert!(entry.meets_requirements(110, &[21092], &[], 38095));
        assert!(!entry.meets_requirements(109, &[21092], &[], 38095));
        assert!(!entry.meets_requirements(110, &[21093], &[21092], 38095));
        assert!(!entry.meets_requirements(110, &[21092], &[], 38094));
        assert!(entry.guide.matches_navigation(84, 160, 1));
        assert!(!entry.guide.matches_navigation(84, 160, 2));
        let ordinary = PvfDungeon {
            id: 100003180,
            town: 160,
            area: 2,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        assert!(
            loader
                .configured(&ordinary, &mut ItemCatalog::default())
                .is_err()
        );
        let path = loader.archive.shared_list("list/dungeon.lst")?;
        let tokens = loader
            .archive
            .read_tokens(&resource_path("dungeon", &path[&100003180]))?;
        assert!(super::super::dedicated(
            &sections(&tokens).collect::<Vec<_>>()
        ));
        Ok(())
    }
}

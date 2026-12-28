use super::*;
use crate::{dungeons::FatigueRule, items::BagPage, quests::milestones::RewardItem};

const ASSAULT: &str = "etc/dungeonetc/assaultmodedungeoninfo.etc";
const DAYBREAK: &str = "etc/crackofdaybreak.etc";
const ASSAULT_TYPE: &str = "assaultmode dungeon";
const DAYBREAK_TYPE: &str = "crackofdaybreak dungeon";

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Requirements {
    pub difficulty: u8,
    pub minimum_fame: u32,
    pub ticket: RewardItem,
    pub mode: Mode,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Mode {
    Daybreak {
        daily_limit: u32,
    },
    Assault {
        parent: u32,
        weekday: u8,
        hidden: bool,
        card: FreeCard,
    },
}

impl SoloDungeon {
    pub fn harlem(&self) -> Option<&Requirements> {
        self.entrance.harlem.as_deref()
    }
}

pub(super) fn dedicated(fields: Fields<'_>) -> bool {
    fields.iter().any(|(key, row)| match *key {
        "[dungeon type]" => row
            .iter()
            .any(|v| matches!(word(v), Some(DAYBREAK_TYPE | ASSAULT_TYPE))),
        "[storm lane dungeon]" => true,
        _ => false,
    })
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

#[derive(Debug)]
pub struct AssaultSchedule {
    normal: BTreeMap<u32, Vec<u32>>,
    hidden: u32,
    days: BTreeMap<u8, (BTreeSet<u32>, u32)>,
}

impl AssaultSchedule {
    pub fn load(archive: &mut Archive) -> Result<Self> {
        let tokens = archive.read_tokens(ASSAULT)?;
        Self::parse(&sections(&tokens).collect::<Vec<_>>())
    }

    fn parse(fields: Fields<'_>) -> Result<Self> {
        let hidden = number(fields, "[hidden base dungeon]")?;
        let mut normal = BTreeMap::<u32, Vec<u32>>::new();
        let mut missions = BTreeSet::new();
        let (rows, tail) = values(fields, "[mission info list]")?.as_chunks::<3>();
        ensure!(tail.is_empty() && !rows.is_empty(), "突击任务列表不完整");
        for [parent, mission, flag] in rows {
            let parent = positive(parent).context("突击父图无效")?;
            let mission = positive(mission).context("突击任务无效")?;
            ensure!(
                flag.kind == 0 && flag.value == 0 && missions.insert(mission),
                "突击任务重复或选择标记不受支持"
            );
            normal.entry(parent).or_default().push(mission);
        }
        ensure!(
            normal.keys().all(|id| !missions.contains(id)),
            "突击父图不能同时为子图"
        );
        let special = normal.remove(&hidden).context("缺少突击隐藏任务")?;
        let mut days = BTreeMap::new();
        for block in fields
            .split(|(tag, _)| *tag == "[daily open dungeon]")
            .skip(1)
        {
            let end = block
                .iter()
                .position(|(tag, _)| *tag == "[/daily open dungeon]")
                .context("突击日程未闭合")?;
            let block = &block[..end];
            let weekday = u8::try_from(number(block, "[day]")?)?;
            let mission = number(block, "[hidden dungeon]")?;
            let mut parents = BTreeSet::new();
            for id in values(block, "[dungeon]")? {
                let parent = positive(id).context("日程父图无效")?;
                ensure!(
                    normal.contains_key(&parent) && parents.insert(parent),
                    "日程父图未登记或重复"
                );
            }
            ensure!(
                weekday < 7
                    && !parents.is_empty()
                    && special.contains(&mission)
                    && days.insert(weekday, (parents, mission)).is_none(),
                "突击日程日期或隐藏任务无效"
            );
        }
        ensure!(days.len() == 7, "突击日程不完整");
        Ok(Self {
            normal,
            hidden,
            days,
        })
    }

    /// 按原表的星期编号列出当日候选，不代表角色已获准进入。
    pub fn missions(&self, parent: u32, weekday: u8) -> &[u32] {
        let Some((parents, special)) = self.days.get(&weekday) else {
            return &[];
        };
        if parent == self.hidden {
            std::slice::from_ref(special)
        } else if parents.contains(&parent) {
            &self.normal[&parent]
        } else {
            &[]
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct FreeCard {
    template: u32,
    rows: Vec<(u32, u32)>,
}

impl FreeCard {
    pub const TOTAL: u32 = 1_000_000;

    pub fn reward(&self, mut roll: u32) -> Result<RewardItem> {
        for &(weight, quantity) in &self.rows {
            if roll < weight {
                return Ok(RewardItem {
                    template: self.template,
                    quantity,
                });
            }
            roll -= weight;
        }
        bail!("突击翻牌随机值越界")
    }

    fn read(archive: &mut Archive, fields: Fields<'_>, items: &mut ItemCatalog) -> Result<Self> {
        let template = number(fields, "[clear reward display special item index]")?;
        let limit = material(archive, items, template)?;
        let tokens = archive.read_tokens("etc/itemdropinfo_clearreward.etc")?;
        Self::parse(
            template,
            limit,
            values(fields, "[clear reward]")?,
            &sections(&tokens).collect::<Vec<_>>(),
        )
    }

    // 未区分选择字段的业务语义。所有组合必须指向内容一致的静态表，不能混用另一个池。
    fn parse(template: u32, limit: u32, selectors: &[Token], tables: Fields<'_>) -> Result<Self> {
        let (keys, tail) = selectors.as_chunks::<3>();
        ensure!(tail.is_empty() && !keys.is_empty(), "突击翻牌选择表不完整");
        let mut pairs = BTreeSet::new();
        let mut pending = BTreeSet::new();
        for [a, b, table] in keys {
            ensure!(
                a.kind == 0 && b.kind == 0 && pairs.insert((a.value, b.value)),
                "突击翻牌选择冲突"
            );
            pending.insert(positive(table).context("突击翻牌表号无效")?);
        }
        let mut blocks = tables.split(|(k, _)| *k == "[static table]").skip(1);
        let block = blocks.next().context("缺少突击翻牌静态表")?;
        ensure!(blocks.next().is_none(), "重复翻牌静态表");
        let end = block
            .iter()
            .position(|(k, _)| *k == "[/static table]")
            .context("静态表未闭合")?;
        let mut common: Option<Vec<(u32, u32)>> = None;
        let mut found = BTreeSet::new();
        for &(_, row) in block[..end].iter().filter(|(k, _)| *k == "[table]") {
            let Some((id, raw)) = row.split_first() else {
                continue;
            };
            let Some(id) = positive(id).filter(|id| pending.contains(id)) else {
                continue;
            };
            ensure!(found.insert(id), "突击翻牌表号重复");
            let (triples, rest) = raw.as_chunks::<3>();
            ensure!(rest.is_empty() && !triples.is_empty(), "突击翻牌明细缺列");
            let mut rows = Vec::new();
            let mut total = 0u32;
            for [item, weight, quantity] in triples {
                let weight = positive(weight).context("突击翻牌权重无效")?;
                let count = positive(quantity).context("突击翻牌数量无效")?;
                ensure!(
                    positive(item) == Some(template) && count <= limit,
                    "翻牌材料或数量与模板不符"
                );
                total = total.checked_add(weight).context("翻牌权重溢出")?;
                rows.push((weight, count));
            }
            ensure!(
                total == Self::TOTAL && common.as_ref().is_none_or(|previous| *previous == rows),
                "突击翻牌权重不完整或不同选择结果不一致"
            );
            common = Some(rows);
        }
        ensure!(found == pending, "突击翻牌静态表缺失");
        Ok(Self {
            template,
            rows: common.context("突击翻牌静态表为空")?,
        })
    }
}

fn material(archive: &mut Archive, items: &mut ItemCatalog, template: u32) -> Result<u32> {
    items.prepare_reward_items(archive, BTreeSet::from([template]), &mut None, false)?;
    let item = items.get(template)?;
    ensure!(
        matches!(item.bag_page, Some(BagPage::Materials))
            && item.client_material == Some(template)
            && item.max_stack > 0,
        "哈林材料未登记或不能放入背包"
    );
    Ok(item.max_stack)
}

fn fame(archive: &mut Archive, id: u32) -> Result<u32> {
    let tokens = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
    let sections = sections(&tokens).collect::<Vec<_>>();
    let mut threshold = None;
    for group in sections.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = group.iter().position(|(tag, _)| *tag == "[/specific info]");
        let group = &group[..end.unwrap_or(group.len())];
        if group
            .iter()
            .any(|(k, _)| matches!(*k, "[channel kind]" | "[mode]"))
            || !group.iter().any(|(k, ids)| {
                *k == "[dungeon index]" && ids.iter().any(|v| positive(v) == Some(id))
            })
        {
            continue;
        }
        ensure!(
            end.is_some()
                && values(group, "[dungeon index]")?
                    .iter()
                    .all(|v| positive(v).is_some()),
            "哈林名望范围不完整"
        );
        let [kind, amount] = values(group, "[difficult]")? else {
            bail!("哈林名望没有统一档位")
        };
        ensure!(
            word(kind) == Some("all") && amount.kind == 0,
            "哈林名望档位无效"
        );
        let n = u32::try_from(amount.value)?;
        ensure!(
            threshold.replace(n).is_none_or(|old| old == n),
            "哈林名望声明冲突"
        );
    }
    threshold.context("缺少哈林名望声明")
}

impl DungeonLoader<'_> {
    /// 专用离线装配。未接通次数、材料与疲劳扣款，不进入普通选图列表。
    pub fn daybreak(
        &mut self,
        source: &PvfDungeon,
        items: &mut ItemCatalog,
    ) -> Result<SoloDungeon> {
        let tokens = self.archive.read_tokens(DAYBREAK)?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let list = values(&fields, "[dungeon list]")?;
        ensure!(
            list.iter().all(|id| positive(id).is_some())
                && list
                    .iter()
                    .filter(|id| positive(id) == Some(source.id))
                    .count()
                    == 1,
            "黎明裂缝未登记或重复登记"
        );
        let daily_limit = number(&fields, "[daily enter count]")?;
        self.harlem(source, items, Mode::Daybreak { daily_limit })
    }

    /// 仅按本服表中当日父图绑定子图。入场权限来自父图，地图、对象和费用按实际任务核对。
    pub fn assault(
        &mut self,
        source: &PvfDungeon,
        parent: u32,
        weekday: u8,
        items: &mut ItemCatalog,
    ) -> Result<SoloDungeon> {
        let tokens = self.archive.read_tokens(ASSAULT)?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let schedule = AssaultSchedule::parse(&fields)?;
        ensure!(
            schedule.missions(parent, weekday).contains(&source.id),
            "当日父图未开放该突击任务"
        );
        let card = FreeCard::read(self.archive, &fields, items)?;
        self.harlem(
            source,
            items,
            Mode::Assault {
                parent,
                weekday,
                hidden: parent == schedule.hidden,
                card,
            },
        )
    }

    fn harlem(
        &mut self,
        source: &PvfDungeon,
        items: &mut ItemCatalog,
        mode: Mode,
    ) -> Result<SoloDungeon> {
        ensure!(
            source.selection == 0 && source.drops.is_empty() && source.clear_experience.is_none(),
            "专用副本不能改写入口或奖励"
        );
        let (root, kind) = match &mode {
            Mode::Daybreak { .. } => (source.id, DAYBREAK_TYPE),
            Mode::Assault { parent, .. } => (*parent, ASSAULT_TYPE),
        };
        let gate = PvfDungeon {
            id: root,
            town: source.town,
            area: source.area,
            maze: 0,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let mut entrance = Rules::load(self.archive, &gate, &mut self.worlds)?;
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        ensure!(
            worlds
                .get(&i32::try_from(entrance.gate)?)
                .is_some_and(|path| resource_path("worldmap", path) == "worldmap/harlem.wdm"),
            "需要哈林城镇入口"
        );
        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let dungeon_path = |id: u32| -> Result<String> {
            let path = dungeons
                .get(&i32::try_from(id)?)
                .context("哈林任务未登记")?;
            Ok(resource_path("dungeon", path))
        };
        let tokens = self.archive.read_tokens(&dungeon_path(source.id)?)?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields,"[dungeon type]")?,[v] if word(v)==Some(kind))
                && !fields.iter().any(|(k, v)| matches!(
                    *k,
                    "[limit party count]" | "[linked dungeon]" | "[prev]" | "[quest connection]"
                ) && !v.is_empty()),
            "哈林任务类型或专属条件不匹配"
        );
        let difficulty = u8::try_from(number(&fields, "[designate dungeon difficulty]")?)?;
        ensure!(
            difficulty <= 4 && number(&fields, "[difficulty]")? == u32::from(difficulty),
            "哈林任务难度不符"
        );
        let [item, count, flag] = values(&fields, "[required item]")? else {
            bail!("哈林材料声明不完整")
        };
        let ticket = RewardItem {
            template: positive(item).context("哈林材料编号无效")?,
            quantity: positive(count).context("哈林材料数量无效")?,
        };
        ensure!(positive(flag) == Some(1), "哈林材料来源标记不受支持");
        material(self.archive, items, ticket.template)?;
        let level = u8::try_from(number(&fields, "[minimum required level]")?)?;
        ensure!(
            level > 0
                && matches!(
                    FatigueRule::read(&fields, source.maze),
                    FatigueRule::Start { .. }
                ),
            "哈林任务缺少等级或入场疲劳"
        );
        if root != source.id {
            let parent = self.archive.read_tokens(&dungeon_path(root)?)?;
            let parent = sections(&parent).collect::<Vec<_>>();
            for key in [
                "[minimum required level]",
                "[difficulty]",
                "[designate dungeon difficulty]",
                "[required item]",
                "[use fatigue only start dungeon]",
            ] {
                ensure!(
                    values(&parent, key)? == values(&fields, key)?,
                    "突击父图和任务的 {key} 不一致"
                );
            }
        }
        let minimum_fame = fame(self.archive, source.id)?;
        entrance.harlem = Some(Box::new(Requirements {
            difficulty,
            minimum_fame,
            ticket,
            mode,
        }));
        SoloDungeon::read_pvf(
            self.archive,
            source,
            items,
            &mut self.preparation,
            None,
            entrance,
            Some(&fields),
        )
    }
}

#[cfg(test)]
mod tests;

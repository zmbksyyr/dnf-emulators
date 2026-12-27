use crate::{
    pvf::tokens::resource_path,
    pvf::{Archive, Token},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct TownSpawn {
    pub town: u32,
    pub area: u32,
    pub x: u16,
    pub y: u16,
}

pub const STARTING_ROOM: (u32, u32) = (38, 1);

pub(crate) fn map_path(path: &str) -> String {
    let path = path
        .replace('\\', "/")
        .trim_matches('/')
        .to_ascii_lowercase();
    if path.starts_with("commonmap/") || path.starts_with("live/") {
        return path;
    }
    resource_path("map", &path)
}

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(crate) struct QuestAdmission {
    pub completed: Vec<u32>,
    pub active: Vec<u32>,
    pub closed: Vec<u32>,
    #[serde(default)]
    pub completed_any: Vec<u32>,
}

impl QuestAdmission {
    pub fn has_quests(&self) -> bool {
        !self.completed.is_empty()
            || !self.completed_any.is_empty()
            || !self.active.is_empty()
            || !self.closed.is_empty()
    }

    pub fn allows(&self, completed: &[u32], active: &[u32]) -> bool {
        self.completed.iter().all(|id| completed.contains(id))
            && (self.completed_any.is_empty()
                || self.completed_any.iter().any(|id| completed.contains(id)))
            && (self.active.is_empty() || self.active.iter().any(|id| active.contains(id)))
            && self.closed.iter().all(|id| !completed.contains(id))
    }

    pub fn read(&mut self, tag: &str, values: &[Token]) -> Option<bool> {
        let target = match tag {
            "[need quest]" => &mut self.completed,
            "[need quest or]" if !values.is_empty() => &mut self.completed_any,
            "[in progress quest]" => &mut self.active,
            "[off quest]" | "[except quest]" => &mut self.closed,
            "[/need quest]"
            | "[/need quest or]"
            | "[/in progress quest]"
            | "[/off quest]"
            | "[/except quest]" => {
                return values.is_empty().then_some(true);
            }
            // 单人仍检查原始任务条件。组队豁免和入口显示概率都不提供单人通行资格。
            "[enterable on party except quest]" => {
                return Some(matches!(values, [quest] if matches!(number(quest), Some(1..=39999))));
            }
            "[legend area show gate rate]" => {
                return Some(matches!(values, [rate] if matches!(number(rate), Some(0..))));
            }
            // 城镇和选图共用这组字段。普通频道按原等级和任务判定，不套用加速区间。
            "[level acc enter force level]" => {
                let [min, max] = values else { return None };
                return (u8::try_from(number(min)?).ok()? <= u8::try_from(number(max)?).ok()?)
                    .then_some(true);
            }
            _ => return Some(false),
        };
        for value in values {
            let id = u32::try_from(number(value)?).ok()?;
            if !(1..40000).contains(&id) {
                return None;
            }
            target.push(id);
        }
        Some(true)
    }
}

#[test]
fn quest_admission_requires_one_active_quest_and_rejects_closed_area() {
    let rule = QuestAdmission {
        completed: vec![20],
        active: vec![21, 22],
        closed: vec![23],
        ..QuestAdmission::default()
    };
    assert!(!rule.allows(&[], &[21]));
    assert!(!rule.allows(&[20], &[]));
    assert!(!rule.allows(&[20, 21], &[]));
    assert!(rule.allows(&[20], &[22]));
    assert!(!rule.allows(&[20, 23], &[22]));
}

#[test]
fn alternative_quest_branches_still_require_normal_solo_admission() {
    let mut rule = QuestAdmission::default();
    let int = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    assert_eq!(
        rule.read("[need quest or]", &[int(30), int(31)]),
        Some(true)
    );
    assert!(rule.has_quests());
    assert_eq!(
        rule.read("[enterable on party except quest]", &[int(29)]),
        Some(true)
    );
    assert_eq!(rule.read("[need quest]", &[int(28)]), Some(true));
    assert!(!rule.allows(&[28, 29], &[30]));
    assert!(!rule.allows(&[30], &[]));
    assert!(rule.allows(&[28, 30], &[]));
    assert!(rule.allows(&[28, 31], &[]));
}

pub(crate) fn starting_town(archive: &mut Archive) -> Result<Option<TownSpawn>> {
    // Use the starting region's gate from the active archive.
    let (town, region) = STARTING_ROOM;
    if !archive.contains("list/town.lst")? {
        return Ok(None);
    }
    let towns = archive.read_list("list/town.lst")?;
    let Some(path) = towns.get(&(town as i32)) else {
        return Ok(None);
    };
    let tokens = archive.read_tokens(&resource_path("town", path))?;
    let mut gate = None;
    for row in area(&tokens, region)?.windows(3) {
        if matches!(row[0].kind, 3 | 6) && row[0].text.as_deref() == Some("[gate]") {
            let x = u16::try_from(number(&row[1]).context("出生点横坐标无效")?)?;
            let y = u16::try_from(number(&row[2]).context("出生点纵坐标无效")?)?;
            ensure!(
                gate.replace(TownSpawn {
                    town,
                    area: region,
                    x,
                    y
                })
                .is_none(),
                "出生点重复"
            );
        }
    }
    Ok(Some(gate.context("新手地区缺少出生点")?))
}

pub(crate) fn area(tokens: &[Token], id: u32) -> Result<&[Token]> {
    let id = i32::try_from(id)?;
    let mut found = None;
    for (start, _) in tokens
        .iter()
        .enumerate()
        .filter(|(_, token)| tag(token, "[area]"))
    {
        let rest = &tokens[start + 1..];
        if rest.first().and_then(number) != Some(id) {
            continue;
        }
        let end = rest
            .iter()
            .position(|token| tag(token, "[/area]"))
            .context("城镇地区缺少结束标签")?;
        ensure!(found.replace(&rest[..end]).is_none(), "城镇地区重复");
    }
    found.context("城镇地区不存在")
}

fn tag(token: &Token, name: &str) -> bool {
    token.kind == 3 && token.text.as_deref() == Some(name)
}

fn number(token: &Token) -> Option<i32> {
    (token.kind == 0).then_some(token.value)
}

use super::{Token, number, sections};

/// 从同一次 QST 读取中提取索引。未实现的目标仍可查询，不代表可以接取。
#[derive(Debug, Default, PartialEq)]
pub struct QuestScript {
    pub path: String,
    pub name: String,
    pub grade: String,
    pub condition: String,
    pub subtype: Option<i32>,
    pub level: Option<(i32, i32)>,
    pub npc: Option<i32>,
    pub complete_npc: Option<i32>,
    pub job: String,
    pub grow: Option<i32>,
    pub stage: Option<i32>,
    pub objective: Vec<i32>,
    pub dungeons: Vec<i32>,
    pub prerequisites: Vec<Vec<i32>>,
    pub required_answers: Vec<(u16, u8)>,
    pub question_choices: u8,
    pub related: Vec<i32>,
    pub collisions: Vec<i32>,
    pub accept_collisions: Vec<i32>,
    pub fame: Option<i32>,
    pub reward_type: String,
    // 保留职业标记、选项与特殊奖励的原始顺序，不能都按物品数量对解释。
    pub rewards: Vec<Token>,
    pub selection: Vec<Token>,
    pub characters: Vec<Token>,
    pub excluded_characters: Vec<Token>,
}

impl QuestScript {
    pub(super) fn read(path: &str, tokens: &[Token]) -> Self {
        let mut script = Self {
            path: path.to_owned(),
            ..Self::default()
        };
        for (tag, values) in sections(tokens) {
            let label = || {
                values
                    .first()
                    .and_then(|value| value.text.as_deref())
                    .unwrap_or_default()
                    .to_owned()
            };
            let integers = || values.iter().map(number).collect::<Option<Vec<_>>>();
            let first = || values.first().and_then(number);
            match tag {
                "[name]" if script.name.is_empty() => script.name = label(),
                "[grade]" => script.grade = label(),
                "[type]" => script.condition = label(),
                "[sub type]" => script.subtype = first(),
                "[level]" => {
                    if let [min, max] = values {
                        script.level = number(min).zip(number(max));
                    }
                }
                "[npc index]" => script.npc = first(),
                "[complete npc index]" => script.complete_npc = first(),
                "[job]" => script.job = label(),
                "[grow type]" => script.grow = first(),
                "[grow number]" => script.stage = first(),
                "[int data]" => script.objective.extend(integers().unwrap_or_default()),
                "[dungeon info]" => script.dungeons.extend(integers().unwrap_or_default()),
                "[pre required quest]" => {
                    if let Some(group) = integers() {
                        script.prerequisites.push(group);
                    }
                }
                "[pre required quest answer]" => {
                    if let Some(pair) = required_answer(values) {
                        script.required_answers.push(pair);
                    }
                }
                "[question info]" => script.question_choices = question_choices(values).unwrap_or_default(),
                "[relation quest]" => script.related.extend(integers().unwrap_or_default()),
                "[collision quest]" => script.collisions.extend(integers().unwrap_or_default()),
                "[collision accept quest]" => script
                    .accept_collisions
                    .extend(integers().unwrap_or_default()),
                "[fame value]" => script.fame = first(),
                "[target character]" => script.characters.extend_from_slice(values),
                "[non target character]" => script.excluded_characters.extend_from_slice(values),
                "[reward type]" => script.reward_type = label(),
                "[reward int data]" => script.rewards.extend_from_slice(values),
                "[reward select int data]" | "[reward selection int data]" => {
                    script.selection.extend_from_slice(values)
                }
                _ => (),
            }
        }
        script
    }
}

pub(super) fn required_answer(values: &[Token]) -> Option<(u16, u8)> {
    let [parent, choice] = values else { return None };
    let id = u16::try_from(number(parent)?).ok().filter(|n| (1..40000).contains(n))?;
    Some((id, u8::try_from(number(choice)?).ok()?))
}

// 问题和自动完成文案排在选项之前，分支从零开始编号。
pub(super) fn question_choices(values: &[Token]) -> Option<u8> {
    if !values.iter().all(super::display_text) {
        return None;
    }
    u8::try_from(values.len().checked_sub(2)?).ok().filter(|&n| n > 0)
}

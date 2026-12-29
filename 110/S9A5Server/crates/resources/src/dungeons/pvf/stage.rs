//! 风暴副本各阶段的 DGN 声明。直移保留项与普通走门、撤退重入分开。
use super::*;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct KeepState {
    pub character_death: bool,
    pub buff_and_summons: bool,
    pub hp_mp: bool,
    pub skill_cooltime: bool,
    pub skill_use_count: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ClearResult {
    pub reward_card: bool,
    pub result_board: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct StageRules {
    /// 按 DGN 原始顺序保留门对象，不按编号推导门的方向。
    pub pathgate_objects: Vec<u32>,
    pub keep_on_move: Option<KeepState>,
    pub clear_result: Option<ClearResult>,
    pub disable_exp: bool,
    pub no_experience_monster_and_result: bool,
    pub disable_drop: bool,
    pub disable_clear_reward: bool,
    pub no_giveup_penalty: bool,
}

fn flag(fields: Fields<'_>, tag: &str) -> Result<bool> {
    match number(fields, tag)? {
        0 => Ok(false),
        1 => Ok(true),
        _ => bail!("副本 {tag} 只能是 0 或 1"),
    }
}

fn marker(fields: Fields<'_>, tag: &str) -> Result<bool> {
    let present = fields.iter().any(|(k, _)| *k == tag);
    if present {
        ensure!(values(fields, tag)?.is_empty(), "副本 {tag} 不应带参数");
    }
    Ok(present)
}

// 区分未声明和显式关闭。不能从别的块里捡取同名字段。
fn block<'a>(
    fields: Fields<'a>,
    start: &str,
    end: &str,
    tags: &[&str],
) -> Result<Option<Fields<'a>>> {
    let at = fields.iter().position(|(k, _)| *k == start);
    let count = fields.iter().filter(|(k, _)| tags.contains(k)).count();
    let Some(at) = at else {
        ensure!(
            count == 0 && !marker(fields, end)?,
            "副本 {start} 缺少开始标签"
        );
        return Ok(None);
    };
    ensure!(
        marker(fields, start)? && marker(fields, end)? && count == tags.len(),
        "副本 {start} 字段不完整"
    );
    let last = fields
        .iter()
        .position(|(k, _)| *k == end)
        .context("副本块缺少结束标签")?;
    let rows = fields.get(at + 1..last).context("副本块顺序错误")?;
    ensure!(
        rows.len() == tags.len() && rows.iter().all(|(k, _)| tags.contains(k)),
        "副本 {start} 含未识别或错位字段"
    );
    Ok(Some(rows))
}

impl StageRules {
    pub(super) fn read(fields: Fields<'_>) -> Result<Self> {
        let pathgate_objects = values(fields, "[pathgate object]")?
            .iter()
            .map(positive)
            .collect::<Option<Vec<_>>>()
            .context("副本门对象编号无效")?;
        ensure!(!pathgate_objects.is_empty(), "副本门对象表为空");
        let keep_on_move = match block(
            fields,
            "[direct move keep state]",
            "[/direct move keep state]",
            &[
                "[keep character death]",
                "[keep buff and summons]",
                "[keep hp mp]",
                "[keep skill cooltime]",
                "[keep skill use count]",
            ],
        )? {
            Some(row) => Some(KeepState {
                character_death: flag(row, "[keep character death]")?,
                buff_and_summons: flag(row, "[keep buff and summons]")?,
                hp_mp: flag(row, "[keep hp mp]")?,
                skill_cooltime: flag(row, "[keep skill cooltime]")?,
                skill_use_count: flag(row, "[keep skill use count]")?,
            }),
            None => None,
        };
        let clear_result = match block(
            fields,
            "[dungeon clear result]",
            "[/dungeon clear result]",
            &["[reward card]", "[result board]"],
        )? {
            Some(row) => Some(ClearResult {
                reward_card: flag(row, "[reward card]")?,
                result_board: flag(row, "[result board]")?,
            }),
            None => None,
        };
        Ok(Self {
            pathgate_objects,
            keep_on_move,
            clear_result,
            disable_exp: marker(fields, "[disable exp]")?,
            no_experience_monster_and_result: marker(fields, "[no experience monster and result]")?,
            disable_drop: marker(fields, "[disable drop item]")?,
            disable_clear_reward: marker(fields, "[disable clear reward]")?,
            no_giveup_penalty: marker(fields, "[no giveup panalty]")?,
        })
    }
}

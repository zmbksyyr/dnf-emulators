//! 索利达里斯只读候选回执，供可信服务端流程使用。
use crate::{App, ClientSession};
use anyhow::{Context, Result};
use game::dungeons::solidaris::{Entry, PlannedShip, Visit};
use resources::dungeons::advanced::solidaris::Cell;

impl ClientSession {
    /// 以当前存档角色和调用方已经确定的候选生成离线回执。
    /// 调用方提供独立战局号及实际候选，此函数不创建正式战局。
    pub fn solidaris_prepare_visit(
        &self,
        app: &App,
        dungeon: u32,
        selection: u32,
        difficulty: u8,
        run_id: u64,
        candidates: &[Vec<Cell>],
    ) -> Result<Visit> {
        let s = &self.session;
        app.check_account(s)?;
        let account = s.account.context("缺少索利达里斯候选所属账号")?;
        let (town, area) = s.town_region().context("缺少索利达里斯入口位置")?;
        let route = app.resources.solidaris_routes.get(usize::from(difficulty))
            .and_then(Option::as_ref)
            .filter(|route| route.entrance.difficulty == difficulty)
            .context("缺少索利达里斯候选航路")?;
        let current = app.entrance_snapshot(s)?.context("缺少索利达里斯入口角色")?;
        Visit::prepare(route, Entry {
            account,
            character: current.role.id,
            town,
            area,
            selection,
            dungeon,
            level: current.role.level,
            fame: current.fame,
            completed: &current.quests.completed,
            active: &current.quests.active,
        }, run_id, candidates)
    }

    /// 只读取可信调用方保留的原局回执，角色换装或离开入口不重抽原局候选。
    pub fn solidaris_resume_visit<'a>(
        &self,
        app: &App,
        visit: &'a Visit,
        difficulty: u8,
        run_id: u64,
    ) -> Result<&'a [Vec<PlannedShip>]> {
        let s = &self.session;
        app.check_account(s)?;
        let account = s.account.context("缺少索利达里斯原局账号")?;
        let character = s.selected.filter(|id| s.role.as_ref().is_some_and(|role| role.id == *id))
            .context("缺少索利达里斯原局角色")?;
        let route = app.resources.solidaris_routes.get(usize::from(difficulty))
            .and_then(Option::as_ref)
            .filter(|route| route.entrance.difficulty == difficulty)
            .context("缺少索利达里斯原局航路")?;
        visit.resume(route, account, character, run_id)
    }
}

#[cfg(test)]
mod tests;

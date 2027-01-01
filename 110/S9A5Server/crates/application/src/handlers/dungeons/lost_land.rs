//! 遗忘之地的当前角色静态入口资格查询。
use crate::{App, ClientSession};
use anyhow::Result;
use resources::dungeons::lost_land::Entrance;

impl ClientSession {
    /// 返回已证入口和角色条件匹配的原生资料。日上限是配置值，剩余次数尚无实际账本。
    pub fn lost_land_preflight<'a>(
        &self,
        app: &'a App,
        npc: u32,
        gate: u32,
        dungeon: u32,
        difficulty: u8,
        members: u8,
    ) -> Result<Option<&'a Entrance>> {
        let s = &self.session;
        app.check_account(s)?;
        let Some(region) = s.town_region() else {
            return Ok(None);
        };
        let Some(entry) =
            app.resources.lost_land.as_ref().filter(|entry| {
                entry.matches_request(region, npc, gate, dungeon, difficulty, members)
            })
        else {
            return Ok(None);
        };
        let Some(snapshot) = app.entrance_snapshot(s)? else {
            return Ok(None);
        };
        Ok(entry
            .meets_role_requirements(
                &app.resources.town_shops,
                snapshot.role.level,
                &snapshot.quests.completed,
                &snapshot.quests.active,
            )
            .then_some(entry))
    }
}

#[cfg(test)]
mod tests;

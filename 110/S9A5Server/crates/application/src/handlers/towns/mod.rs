mod airship;

use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result};
use game::Repository;
use resources::{Catalog, shops::STARTING_ROOM};
use wire::{Packet, Templates, a, town::Location, u16at, u32at};
impl App {
    pub(crate) fn restore_town_position(
        &self,
        next: &mut Session,
        entry: &super::characters::TownEntry,
    ) -> Result<()> {
        if let Some(spawn) = entry.role.town_spawn(
            &self.resources.catalog,
            &self.resources.town_shops,
            &entry.quests.completed,
            &entry.quests.active,
        )? {
            next.loc = Location::new(spawn.town, spawn.area, spawn.x, spawn.y);
        }
        Ok(())
    }

    /// 剧情迷宫入场要求该任务进行中。只在结算并交付后使用 DGN 的 [move town]。
    pub(crate) fn story_return(&self, s: &Session) -> Result<Option<resources::TownSpawn>> {
        let Some(run) = s.solo.as_ref().filter(|run| run.can_confirm_result()) else {
            return Ok(None);
        };
        let Some(route) = self.frozen_solo_route(run) else {
            return Ok(None);
        };
        let (Some(quest), Some(destination)) = (route.story_quest(), route.story_return()) else {
            return Ok(None);
        };
        let role = s.role.as_ref().context("缺少剧情返城角色")?;
        let state = self.character_quests(role)?;
        let allowed = state.completed.contains(&quest)
            && self.resources.town_shops.allows_region(
                (destination.town, destination.area),
                role.level,
                &state.completed,
                &state.active,
            );
        Ok(allowed.then_some(destination))
    }

    pub(crate) fn save_town_location(
        &self,
        s: &Session,
        next: &mut Session,
        op: u16,
    ) -> Result<()> {
        if s.saves_town_position()
            && s.scene == Scene::Town
            && matches!(op, 36 | 237 | 1418 | 1633)
            && let Some(character) = next.selected
            && let Some(position) = next.town_position()
            && s.town_position() != Some(position)
        {
            let role = self.db.change(character, |role| {
                role.remember_town(position);
                Ok(role.clone())
            })?;
            next.refresh_role(role);
        }
        Ok(())
    }
}

impl Session {
    pub(crate) fn enter_town(&mut self, c: &Catalog, t: &Templates) -> Result<Vec<Packet>> {
        let role = self.role.clone().context("尚未绑定角色")?;
        let mut v = vec![a(666, [1, 0, 0, 0, 0])];
        if self.scene == Scene::Selection {
            self.seria_return_town = None;
            if self.channel == 91 && self.island.stage == game::legions::Stage::Recruiting {
                self.loc = super::legions::island_location(c.island_entrance.recruit);
            }
            self.scene = Scene::Town;
            v.extend(crate::projection::towns::enter(
                t.role_template(&role)?,
                &role,
                c,
                self.channel,
                self.loc,
                self.island_admitted && self.island_fame >= c.island_required_fame(0),
            )?);
        }
        Ok(v)
    }

    pub(crate) fn town_request(
        &mut self,
        id: u16,
        op: u16,
        b: &[u8],
        app: &App,
    ) -> Result<Vec<Packet>> {
        let towns = &app.resources.town_shops;
        let out = match op {
            35 | 623 if self.scene == Scene::Town => {
                if b.len() >= 5 {
                    self.loc.x = u16at(b, 0)?;
                    self.loc.y = u16at(b, 2)?;
                    self.loc.movement = b[4]
                }
                vec![]
            }
            36 | 237 | 1633 if self.scene == Scene::Town => {
                let (destination, ack) = wire::town::travel(op, b)?;
                self.seria_return_town = if self.channel != 11
                    || op != 36
                    || (destination.town, destination.area) != STARTING_ROOM
                {
                    None
                } else if self.town_region() == Some(STARTING_ROOM) {
                    self.seria_return_town
                } else if b.len() == 25 && self.in_town_region(u32at(b, 13)?, u16at(b, 17)?.into())
                {
                    let source = self.loc.town;
                    let area = towns.seria_warps.get(&source).map(|warp| warp.area);
                    (area == Some(self.loc.area)).then_some(source)
                } else {
                    None
                };
                self.loc = destination;
                let mut v = vec![ack];
                v.extend(crate::projection::towns::location(self.loc, id));
                v
            }
            1418 if self.scene == Scene::Town => {
                let leaving_seria_room =
                    self.channel == 11 && self.town_region() == Some(STARTING_ROOM) && b.is_empty();
                // 原生表里的城镇由客户端收到 ACK 后继续发 C36，期间仍留在房间内。
                let mut native = self.seria_return_town.filter(|_| leaving_seria_room);
                if let Some(warp) = native.and_then(|town| towns.seria_warps.get(&town))
                    && towns.has_region((warp.town, warp.area))
                {
                    let (completed, active) = app.entry_quest_states(id)?;
                    let level = self.role.as_ref().context("尚未绑定角色")?.level;
                    if !towns.allows_region((warp.town, warp.area), level, &completed, &active) {
                        native = None;
                    }
                }
                let mut ack = vec![1];
                ack.extend(native.unwrap_or(self.loc.town).to_le_bytes());
                let mut packets = vec![a(op, ack)];
                if leaving_seria_room && native.is_none() {
                    let exit = towns.seria_outdoor.context("缺少赛丽亚房间的室外落点")?;
                    self.loc = Location::new(exit.town, exit.area, exit.x, exit.y);
                    self.seria_return_town = None;
                    packets.extend(crate::projection::towns::location(self.loc, id));
                }
                packets
            }
            _ => {
                crate::diagnostics::reject("validate", "wrong_scene");
                vec![]
            }
        };
        Ok(out)
    }
}

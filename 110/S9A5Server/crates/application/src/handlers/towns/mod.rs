mod airship;

use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::Repository;
use resources::{Catalog, shops::STARTING_ROOM};
use wire::{Packet, Templates, a, town::Location, u16at, u32at};
impl App {
    fn admitted_town_position(
        &self,
        role: &game::Role,
        completed: &[u32],
        active: &[u32],
        spawn: resources::TownSpawn,
    ) -> bool {
        let towns = &self.resources.town_shops;
        let region = (spawn.town, spawn.area);
        if towns.has_region(region) {
            return towns.allows_region(region, role.level, completed, active);
        }
        region == STARTING_ROOM && self.resources.catalog.starting_town.is_some_and(|point| {
            (point.town, point.area) == region
        })
    }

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
            // 11 的精简旧档兼容保持原状；新覆盖的普通世界频道只恢复真实可用区域。
            let admitted = |point| self.admitted_town_position(&entry.role, &entry.quests.completed,
                &entry.quests.active, point);
            let spawn = if next.channel == 11 || admitted(spawn) {
                Some(spawn)
            } else {
                [self.resources.catalog.starting_town, self.resources.town_shops.seria_outdoor]
                    .into_iter().flatten().find(|&point| admitted(point))
            };
            if let Some(spawn) = spawn {
                next.loc = Location::new(spawn.town, spawn.area, spawn.x, spawn.y);
            }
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
            if s.channel != 11 {
                ensure!(next.role.as_ref().is_some_and(|role| role.id == character),
                    "缺少城镇位置所属角色");
                let role = self.db.get(character)?;
                let quests = self.character_quests(&role)?;
                if !self.admitted_town_position(&role, &quests.completed, &quests.active, position) {
                    return Ok(());
                }
            }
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
            self.seria_return_origin = None;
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
        ensure!(self.account.is_some() && self.selected == Some(id)
            && self.role.as_ref().is_some_and(|role| role.id == id), "城镇角色绑定不符");
        let native_seria = self.integrated_world_town_channel()
            && (self.channel == 11 || towns.seria_outdoor.is_some()
                && (towns.has_region(STARTING_ROOM) || app.resources.catalog.starting_town.is_some_and(|point| {
                    (point.town, point.area) == STARTING_ROOM
                })));
        let out = match op {
            35 | 623 if self.scene == Scene::Town => {
                if b.len() >= 5 {
                    let (x, y) = (u16at(b, 0)?, u16at(b, 2)?);
                    // 同坐标的移动状态同步仍属于刚提交的返程落点。
                    if self.town_region() != Some(STARTING_ROOM)
                        && (x, y) != (self.loc.x, self.loc.y)
                    {
                        self.seria_return_origin = None;
                    }
                    self.loc.x = x;
                    self.loc.y = y;
                    self.loc.movement = b[4]
                }
                vec![]
            }
            36 | 237 | 1633 if self.scene == Scene::Town => {
                let (destination, ack) = wire::town::travel(op, b)?;
                let request_source = if op == 36 && b.len() == 25 {
                    Some((u32at(b, 13)?, u32::from(u16at(b, 17)?)))
                } else {
                    None
                };
                // C1418 已恢复来源时，旧房间发来的原生静态落点只确认实际已提交的位置。
                if native_seria
                    && request_source == Some(STARTING_ROOM)
                    && let Some(origin) = self.seria_return_origin
                    && self.town_position() == Some(origin)
                    && towns.seria_warps.get(&origin.town).is_some_and(|warp| {
                        (destination.town, destination.area, destination.x, destination.y)
                            == (warp.town, warp.area, warp.x, warp.y)
                    })
                {
                    let mut packets = vec![ack];
                    packets.extend(crate::projection::towns::location(self.loc, id));
                    return Ok(packets);
                }
                self.seria_return_origin = if !native_seria
                    || op != 36
                    || (destination.town, destination.area) != STARTING_ROOM
                {
                    None
                } else if self.town_region() == Some(STARTING_ROOM) {
                    self.seria_return_origin
                } else if request_source == self.town_region()
                    && towns.seria_warps.get(&self.loc.town).is_some_and(|warp| warp.area == self.loc.area)
                {
                    self.town_position()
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
                    native_seria && self.town_region() == Some(STARTING_ROOM) && b.is_empty();
                let mut native = self.seria_return_origin.filter(|origin| {
                    leaving_seria_room && towns.seria_warps.get(&origin.town)
                        .is_some_and(|warp| warp.area == origin.area)
                });
                let mut restore = None;
                if let Some(origin) = native
                    && towns.has_region((origin.town, origin.area))
                {
                    let role = app.db.get(id)?;
                    let quests = app.character_quests(&role)?;
                    if towns.allows_region((origin.town, origin.area), role.level, &quests.completed, &quests.active) {
                        restore = Some(origin);
                    } else {
                        native = None;
                    }
                }
                let mut ack = vec![1];
                ack.extend(native.map_or(self.loc.town, |origin| origin.town).to_le_bytes());
                let mut packets = vec![a(op, ack)];
                if let Some(origin) = restore {
                    self.loc = Location::new(origin.town, origin.area, origin.x, origin.y);
                    packets.extend(crate::projection::towns::location(self.loc, id));
                } else if leaving_seria_room && native.is_none() {
                    let exit = towns.seria_outdoor.context("缺少赛丽亚房间的室外落点")?;
                    self.loc = Location::new(exit.town, exit.area, exit.x, exit.y);
                    self.seria_return_origin = None;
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

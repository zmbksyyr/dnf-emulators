use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result};
use game::Repository;
use resources::Catalog;
use wire::{Packet, Templates, a, town::Location, u16at};
impl App {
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
            self.seria_exit_to_west_coast = false;
            if self.saves_town_position()
                && let Some(spawn) = role.town_spawn(c)
            {
                self.loc = Location::new(spawn.town, spawn.area, spawn.x, spawn.y);
            }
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

    pub(crate) fn town_request(&mut self, id: u16, op: u16, b: &[u8]) -> Result<Vec<Packet>> {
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
                let already_in_seria_room = self.in_town_region(38, 1);
                let from_west_coast = self.channel == 11 && op == 36
                    && self.in_town_region(40, 0) && b.len() == 25
                    // The movement request includes its source town and area in the tail.
                    && b[13..19] == [40, 0, 0, 0, 0, 0];
                let (destination, ack) = wire::town::travel(op, b)?;
                self.loc = destination;
                self.seria_exit_to_west_coast = op == 36
                    && self.in_town_region(38, 1)
                    && (from_west_coast || already_in_seria_room && self.seria_exit_to_west_coast);
                let mut v = vec![ack];
                v.extend(crate::projection::towns::location(self.loc, id));
                v
            }
            1418 if self.scene == Scene::Town => {
                let leaving_seria_room =
                    self.channel == 11 && self.in_town_region(38, 1) && b.is_empty();
                // The native warp table resolves town 40 and the client follows with C36.
                let native_west_coast_return = leaving_seria_room && self.seria_exit_to_west_coast;
                let destination = if native_west_coast_return {
                    40
                } else {
                    self.loc.town
                };
                let mut ack = vec![1];
                ack.extend(destination.to_le_bytes());
                let mut packets = vec![a(op, ack)];
                if leaving_seria_room && !native_west_coast_return {
                    // The Seria warp list omits Elvengard, so its ACK cannot trigger C36.
                    // New_Elvengard.map marks (622, 196) as the outdoor arrival from this room.
                    self.loc = Location::new(38, 0, 622, 196);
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

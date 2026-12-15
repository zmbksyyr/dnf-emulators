use crate::{App, session::Session};
use anyhow::{Result, ensure};
use game::Repository;
use wire::{Packet, character};
impl App {
    pub(crate) fn character_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == 8 && s.account.is_some() {
            return Ok(Some(vec![self.roster_packet(&self.db.roster_assets()?)?]));
        }
        if matches!(
            op,
            character::CREATE | character::DELETE | character::CHECK_NAME | character::CONFIRM_NAME
        ) {
            ensure!(s.can_manage_characters(), "角色管理需要位于选角界面");
            let packets = match op {
                character::CREATE => {
                    #[cfg(debug_assertions)]
                    ensure!(
                        !self.resources.light,
                        "此隔离配置未加载职业教程，请在 full 实例创建角色"
                    );
                    let (name, job, grow) = character::create_request(b)?;
                    let mut role =
                        game::Role::new_character(&self.resources.catalog, name, job, grow)?;
                    role.pending_tutorial = self
                        .resources
                        .tutorials
                        .get(role.job, role.grow)
                        .filter(|route| self.solo_tutorial(route.dungeon).is_some())
                        .map(|route| route.dungeon);
                    let weapon = self
                        .resources
                        .starter_weapons
                        .get(&(role.job, role.grow))
                        .copied();
                    self.db.create_role(
                        role,
                        character::capacity(&self.wire)?,
                        weapon,
                        |slot, role, roster| {
                            crate::projection::experience::selected(&self.wire, role)?;
                            Ok(vec![
                                character::created(slot, role)?,
                                self.roster_packet(roster)?,
                            ])
                        },
                    )
                }
                character::DELETE => {
                    let (slot, name) = character::delete_request(b)?;
                    self.db.delete_role(slot, &name, |roster| {
                        Ok(vec![character::deleted(slot), self.roster_packet(roster)?])
                    })
                }
                character::CHECK_NAME | character::CONFIRM_NAME => {
                    let (name, tail) = character::request_name(b)?;
                    ensure!(tail.is_empty(), "角色查名字段无效");
                    let taken = self
                        .db
                        .roster()?
                        .iter()
                        .any(|(_, role)| role.name.eq_ignore_ascii_case(&name));
                    let confirmation = op == character::CONFIRM_NAME;
                    let reply = if taken {
                        wire::a(op, [0, if confirmation { 0x96 } else { 20 }, 0])
                    } else if confirmation {
                        // Only the final check reads a notice flag before opening the branch selector.
                        wire::a(op, [1, 0])
                    } else {
                        wire::a(op, [1])
                    };
                    Ok(vec![reply])
                }
                _ => unreachable!(),
            }?;
            return Ok(Some(packets));
        }
        Ok(None)
    }
}

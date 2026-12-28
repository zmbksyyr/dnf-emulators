use crate::handlers::quests::QuestState;
use crate::{App, session::{Scene, Session}};
use anyhow::{Context, Result, ensure};
use game::{Repository, Role, inventory::Assets};
use wire::{Packet, character};

pub(crate) struct TownEntry {
    pub role: std::sync::Arc<Role>,
    pub assets: Assets,
    pub quests: QuestState,
    pub fame: u32,
}

impl App {
    pub(crate) fn town_entry(&self, character: u16) -> Result<TownEntry> {
        let (role, assets, states) = self
            .db
            .town_snapshot(character, self.quest_progress_ids())?;
        let quests = self.quest_state(&role, states)?;
        let fame = role.fame(
            &self.resources.catalog,
            &self.resources.items,
            assets.fame_equipment(),
        );
        Ok(TownEntry {
            role: role.into(),
            assets,
            quests,
            fame,
        })
    }

    fn choose_first_job(&self, s: &mut Session, body: &[u8]) -> Result<Vec<Packet>> {
        ensure!(s.scene == Scene::Town, "请在城镇选择转职");
        let id = s.selected.context("缺少转职角色")?;
        let grow = crate::diagnostics::parsed(character::first_job_request(body))?;
        crate::diagnostics::record(|f| f.grow = Some(grow));
        let mut next = s.clone();
        let packets = self.db.choose_first_job(id, self.quest_progress_ids(), |role, assets, states| {
            role.choose_first_job(&self.resources.catalog, grow)?;
            let quests = self.quest_state(role, states)?;
            next.refresh_role(role.clone());
            next.epic_fame_floor = self.epic_fame_floor(role, &quests);
            let fame = role.fame(&self.resources.catalog, &self.resources.items, assets.fame_equipment());
            let mut packets = self.equipment_actors(&next, assets, fame)?;
            packets.retain(|p| p.id != 2 || p.body.first() == Some(&0));
            packets.push(character::skill_book(role, &self.resources.catalog)?);
            packets.extend(self.project_quest_snapshots(role, &quests, Some(assets))?);
            packets.push(wire::a(character::CHANGE_GROW_TYPE, [1]));
            Ok(packets)
        })?;
        *s = next;
        Ok(packets)
    }

    pub(crate) fn character_request(
        &self,
        s: &mut Session,
        op: u16,
        b: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        if op == character::CHANGE_GROW_TYPE {
            return self.choose_first_job(s, b).map(Some);
        }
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
                    crate::diagnostics::route("character_create");
                    let (name, job, grow) =
                        crate::diagnostics::parsed(character::create_request(b))?;
                    crate::diagnostics::record(|f| {
                        f.job = Some(job);
                        f.grow = Some(grow)
                    });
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
                            crate::diagnostics::record(|f| f.target = Some(role.id));
                            crate::projection::experience::selected(&self.wire, role)?;
                            Ok(vec![
                                character::created(slot, role)?,
                                self.roster_packet(roster)?,
                            ])
                        },
                    )
                }
                character::DELETE => {
                    crate::diagnostics::route("character_delete");
                    let (slot, name) = crate::diagnostics::parsed(character::delete_request(b))?;
                    self.db.delete_role(slot, &name, |roster| {
                        Ok(vec![character::deleted(slot), self.roster_packet(roster)?])
                    })
                }
                character::CHECK_NAME | character::CONFIRM_NAME => {
                    let (name, tail) = crate::diagnostics::parsed(character::request_name(b))?;
                    ensure!(tail.is_empty(), "角色查名字段无效");
                    let taken = self
                        .db
                        .roster()?
                        .iter()
                        .any(|(_, role)| role.name.eq_ignore_ascii_case(&name));
                    let confirmation = op == character::CONFIRM_NAME;
                    let reply = if taken {
                        crate::diagnostics::reject("validate", "name_taken");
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

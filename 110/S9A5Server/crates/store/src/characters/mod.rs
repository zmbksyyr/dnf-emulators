mod read;
mod write;

use crate::{Store, StoreError, database};
use anyhow::{Context, Result, ensure};
use game::{Repository, Role, equipment::EquippedEnhancement};
use rusqlite::Connection;
pub(crate) use read::load_role;
use read::{roster, roster_assets};
use std::collections::BTreeMap;
pub(crate) use write::save_role;

pub type RosterEntry = (u16, Role, Vec<EquippedEnhancement>, u8);

impl Store {
    /// 只更新角色的收集箱选择。回包预检与实际角色、资产的读取使用同一事务。
    pub fn select_collection_box<T>(
        &self,
        character: u16,
        selection: u8,
        now: u64,
        project: impl FnOnce(&Role, &game::inventory::Assets) -> Result<T>,
    ) -> Result<(Role, T)> {
        self.select_collection_box_view(character, selection, now, |role, assets, _| {
            project(role, assets)
        })
    }

    pub fn select_collection_box_view<T>(
        &self,
        character: u16,
        selection: u8,
        now: u64,
        project: impl FnOnce(&Role, &game::inventory::Assets, bool) -> Result<T>,
    ) -> Result<(Role, T)> {
        ensure!(selection != 0, "收集箱编号无效");
        self.write(|tx| {
            let mut role = self.skill_role(tx, character)?;
            let scope = crate::inventory::AssetScope { now_secs: now, ..self.asset_scope() };
            let assets = crate::inventory::load(tx, scope, character)?;
            let changed = role.selected_collection_box != Some(selection);
            role.selected_collection_box = Some(selection);
            let empty = crate::collection_box::is_empty(tx, self.account_id())?;
            let output = project(&role, &assets, empty)?;
            if changed {
                save_role(tx, self.account_id(), &role)?;
            }
            Ok((role, output))
        })
    }

    /// 只取本职业分支的折扣进度。入城优先复用任务快照，其余按角色与进度联合主键读取。
    fn skill_claims(
        &self,
        db: &Connection,
        role: &mut Role,
        states: Option<&BTreeMap<u32, game::quests::Progress>>,
        may_change_stage: bool,
    ) -> Result<()> {
        if role.stage != 3 && !may_change_stage {
            return Ok(());
        }
        if let Some(ids) = self.skill_milestones.get(&(role.job, role.grow)) {
            for &id in ids {
                let claimed = match states.and_then(|states| states.get(&id)) {
                    Some(progress) => progress.claimed,
                    None => crate::quests::load(db, self.account_id(), role.id, id)?.claimed,
                };
                if claimed {
                    role.claimed_milestones.push(id);
                }
            }
        }
        Ok(())
    }

    pub(crate) fn skill_role(&self, db: &Connection, id: u16) -> Result<Role> {
        let mut role = load_role(db, self.account_id(), id)?;
        self.skill_claims(db, &mut role, None, false)?;
        Ok(role)
    }

    /// 在同一个只读事务中获取入城及入口资格所用的角色、资产和任务。
    pub fn town_snapshot(
        &self,
        character: u16,
        ids: impl IntoIterator<Item = u32>,
    ) -> Result<(
        Role,
        game::inventory::Assets,
        BTreeMap<u32, game::quests::Progress>,
    )> {
        self.snapshot(|tx| {
            let account = self.account_id();
            let mut role = load_role(tx, account, character)?;
            let assets = crate::inventory::load(tx, self.asset_scope(), character)?;
            let states = crate::quests::load_all(tx, account, character, ids)?;
            self.skill_claims(tx, &mut role, Some(&states), false)?;
            Ok((role, assets, states))
        })
    }

    /// 首次转职只写角色。技能、装备外观和任务书使用同一笔事务内的快照预检。
    pub fn choose_first_job<T>(
        &self,
        character: u16,
        ids: impl IntoIterator<Item = u32>,
        choose: impl FnOnce(
            &mut Role,
            &game::inventory::Assets,
            BTreeMap<u32, game::quests::Progress>,
        ) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let account = self.account_id();
            let mut role = load_role(tx, account, character)?;
            let before = role.grow;
            let assets = crate::inventory::load(tx, self.asset_scope(), character)?;
            let states = crate::quests::load_all(tx, account, character, ids)?;
            self.skill_claims(tx, &mut role, Some(&states), false)?;
            let reply = choose(&mut role, &assets, states)?;
            ensure!(role.id == character, "角色编号不可变更");
            if role.grow != before {
                save_role(tx, account, &role)?;
            }
            Ok(reply)
        })
    }

    pub fn roster_assets(&self) -> Result<Vec<RosterEntry>> {
        self.snapshot(|tx| roster_assets(tx, self.account_id()))
    }

    pub fn change_roster_layout<T>(
        &self,
        expected: Option<&[(u16, u8)]>,
        drag: game::characters::roster::Drag,
        project: impl FnOnce(bool, &[RosterEntry]) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let account = self.account_id();
            let current: Vec<_> = read::roster_layout(tx, account)?.into_iter()
                .map(|(id, _, showcase)| (id, showcase)).collect();
            // C295 按显示行定位，旧名册请求不能移动后来占用同一行的角色。
            let current_view = expected == Some(current.as_slice());
            if current_view {
                let next = drag.apply(&current)?;
                if next != current {
                    write::save_layout(tx, account, &next)?;
                }
            }
            project(current_view, &roster_assets(tx, account)?)
        })
    }

    pub fn create_role<T>(
        &self,
        mut role: Role,
        capacity: u16,
        starter_weapon: Option<u32>,
        project: impl FnOnce(u16, &Role, &[RosterEntry]) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let current = roster(tx, self.account_id())?;
            let slot = (0..capacity)
                .find(|slot| current.binary_search_by_key(slot, |row| row.0).is_err())
                .ok_or(StoreError::RosterFull)?;
            ensure!(
                !current
                    .iter()
                    .any(|(_, entry)| entry.name.eq_ignore_ascii_case(&role.name)),
                StoreError::CharacterNameTaken
            );
            role.id = database::next_character_id(tx)?;
            write::insert_role(tx, self.account_id(), slot, &role)?;
            if let Some(template) = starter_weapon {
                let scope = self.asset_scope();
                let original = crate::inventory::load(tx, scope, role.id)?;
                let mut assets = original.clone();
                assets.add_starter_weapon(template)?;
                crate::inventory::save(tx, scope, role.id, original, assets)?;
            }
            let layout = read::roster_layout(tx, self.account_id())?;
            if layout.iter().any(|&(_, order, _)| order.is_some()) {
                let positions: Vec<_> = layout.into_iter().map(|(id, _, show)| (id, show)).collect();
                write::save_layout(tx, self.account_id(), &positions)?;
            }
            project(slot, &role, &roster_assets(tx, self.account_id())?)
        })
    }

    pub fn delete_role<T>(
        &self,
        slot: u16,
        name: &str,
        project: impl FnOnce(&[RosterEntry]) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let id = roster(tx, self.account_id())?
                .into_iter()
                .find(|(index, role)| *index == slot && role.name == name)
                .map(|(_, role)| role.id)
                .context("角色槽位或名字不符")?;
            crate::auctions::require_settled(tx, id)?;
            crate::guilds::remove_for_deletion(tx, id)?;
            crate::mail::remove_for_deletion(tx, id, self.asset_scope().now_secs)?;
            write::delete_role(tx, self.account_id(), id)?;
            project(&roster_assets(tx, self.account_id())?)
        })
    }

    pub fn import(&self, rows: &[Role], refresh: impl Fn(&mut Role) -> Result<()>) -> Result<usize> {
        self.write(|tx| {
            crate::migrations::require_current(tx)?;
            crate::accounts::require_account(tx, self.account_id())?;
            let mut count = 0;
            for r in rows {
                let mut current = load_role(tx, self.account_id(), r.id)?;
                ensure!(
                    !current.created
                        && !r.created
                        && current.id == r.id
                        && current.name == r.name
                        && current.job == r.job
                        && current.grow == r.grow,
                    "旧技能档与目标角色不符"
                );
                // 只替换旧页提供的字段。按导入后的觉醒阶段读取同一事务中的交付记录。
                current.stage = r.stage;
                current.bonus_sp = r.bonus_sp;
                current.bonus_tp = r.bonus_tp;
                current.skills.clone_from(&r.skills);
                self.skill_claims(tx, &mut current, None, false)?;
                refresh(&mut current)?;
                ensure!(current.id == r.id, "角色编号不可变更");
                count += write::import_skills(tx, self.account_id(), &current)?;
            }
            Ok(count)
        })
    }
}

impl Repository for Store {
    fn roles(&self) -> Result<Vec<Role>> {
        self.snapshot(|db| {
            roster(db, self.account_id())?
                .into_iter()
                .map(|(_, mut role)| {
                    self.skill_claims(db, &mut role, None, false)?;
                    Ok(role)
                })
                .collect()
        })
    }
    fn roster(&self) -> Result<Vec<(u16, Role)>> {
        let db = self.conn()?;
        roster(&db, self.account_id())
    }
    fn role_at_slot(&self, slot: u16) -> Result<Role> {
        let db = self.conn()?;
        read::role_at_slot(&db, self.account_id(), slot)
    }
    fn get(&self, id: u16) -> Result<Role> {
        self.snapshot(|db| self.skill_role(db, id))
    }
    fn change<T>(&self, id: u16, edit: impl FnOnce(&mut Role) -> Result<T>) -> Result<T> {
        self.write(|tx| {
            // 修改可以同时改变觉醒阶段，不能只按修改前的阶段判断是否读取。
            let mut role = load_role(tx, self.account_id(), id)?;
            self.skill_claims(tx, &mut role, None, true)?;
            let output = edit(&mut role)?;
            ensure!(role.id == id, "角色编号不可变更");
            save_role(tx, self.account_id(), &role)?;
            Ok(output)
        })
    }
}

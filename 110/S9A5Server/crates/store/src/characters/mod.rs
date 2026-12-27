mod read;
mod write;

use crate::{Store, StoreError, database};
use anyhow::{Context, Result, ensure};
use game::{Repository, Role, equipment::EquippedEnhancement};
pub(crate) use read::load_role;
use read::{roster, roster_assets};
use std::collections::BTreeMap;
pub(crate) use write::save_role;

pub type RosterEntry = (u16, Role, Vec<EquippedEnhancement>);

impl Store {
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
            let role = load_role(tx, account, character)?;
            let assets = crate::inventory::load(tx, self.asset_scope(), character)?;
            let states = crate::quests::load_all(tx, account, character, ids)?;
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
            write::delete_role(tx, self.account_id(), id)?;
            project(&roster_assets(tx, self.account_id())?)
        })
    }

    pub fn import(&self, rows: &[Role]) -> Result<usize> {
        self.write(|tx| {
            let mut count = 0;
            for r in rows {
                let current = load_role(tx, self.account_id(), r.id)?;
                ensure!(
                    !current.created
                        && !r.created
                        && current.id == r.id
                        && current.name == r.name
                        && current.job == r.job
                        && current.grow == r.grow,
                    "旧技能档与目标角色不符"
                );
                count += write::import_skills(tx, self.account_id(), r)?;
            }
            Ok(count)
        })
    }
}

impl Repository for Store {
    fn roles(&self) -> Result<Vec<Role>> {
        Ok(self.roster()?.into_iter().map(|(_, role)| role).collect())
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
        let db = self.conn()?;
        load_role(&db, self.account_id(), id)
    }
    fn change<T>(&self, id: u16, edit: impl FnOnce(&mut Role) -> Result<T>) -> Result<T> {
        self.write(|tx| {
            let mut role = load_role(tx, self.account_id(), id)?;
            let output = edit(&mut role)?;
            ensure!(role.id == id, "角色编号不可变更");
            save_role(tx, self.account_id(), &role)?;
            Ok(output)
        })
    }
}

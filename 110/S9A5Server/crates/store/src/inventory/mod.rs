mod containers;
mod read;
mod write;

use crate::Store;
use anyhow::Result;
use game::{
    accounts::AccountId,
    inventory::{AssetRepository, Assets},
};
pub(crate) use read::load;
use rusqlite::{Transaction, params};
pub(crate) use write::save;

/// 由已绑定的仓储提供，资产加载和写后复核共用同一账号及实例配置。
#[derive(Clone, Copy)]
pub(crate) struct AssetScope {
    pub(crate) account: AccountId,
    pub(crate) shared_materials: bool,
}

/// 复用调用方的写事务，先核对角色归属及版本，再读取物品和执行变更。
pub(crate) fn edit_at_revision(
    tx: &Transaction<'_>,
    scope: AssetScope,
    character: u16,
    revision: i64,
    edit: impl FnOnce(&mut Assets) -> Result<()>,
) -> Result<Assets> {
    let before = read::load_at_revision(tx, scope, character, Some(revision))?;
    let mut after = before.clone();
    edit(&mut after)?;
    save(tx, scope, character, before, after)
}

impl Store {
    pub fn use_consumable<T>(
        &self,
        character: u16,
        revision: i64,
        consume: impl FnOnce(&mut Assets, &mut game::Role) -> Result<T>,
    ) -> Result<(game::Role, T)> {
        self.write(|tx| {
            let account = self.account_id();
            let mut role = crate::characters::load_role(tx, account, character)?;
            let previous = role.clear_potion;
            let before = read::load_at_revision(tx, self.asset_scope(), character, Some(revision))?;
            let mut after = before.clone();
            let output = consume(&mut after, &mut role)?;
            anyhow::ensure!(role.id == character, "角色编号不可变更");
            save(tx, self.asset_scope(), character, before, after)?;
            if previous != role.clear_potion {
                crate::characters::save_role(tx, account, &role)?;
            }
            Ok((role, output))
        })
    }

    pub fn update_legacy_bags(&self, update: impl Fn(&mut Assets)) -> Result<()> {
        self.write(|tx| {
            let characters = tx
                .prepare(
                    "SELECT DISTINCT i.character_id FROM character_items i
                      JOIN characters c ON c.id=i.character_id
                      WHERE c.account=? AND i.container=0 AND i.slot < ?",
                )?
                .query_map(
                    params![self.account_id().0, game::inventory::BAG_LEGACY_CAPACITY],
                    |row| row.get(0),
                )?
                .collect::<rusqlite::Result<Vec<u16>>>()?;
            for character in characters {
                let before = load(tx, self.asset_scope(), character)?;
                let mut after = before.clone();
                update(&mut after);
                save(tx, self.asset_scope(), character, before, after)?;
            }
            Ok(())
        })
    }
}

impl AssetRepository for Store {
    fn asset_revision(&self, character: u16) -> Result<i64> {
        let db = self.conn()?;
        Ok(db.query_row(
            "SELECT a.revision FROM character_assets a JOIN characters c ON c.id=a.character_id
             WHERE c.id=? AND c.account=?",
            [character, self.account_id().0],
            |row| row.get(0),
        )?)
    }

    fn assets(&self, character: u16) -> Result<Assets> {
        self.snapshot(|tx| load(tx, self.asset_scope(), character))
    }

    fn edit_assets(
        &self,
        character: u16,
        revision: i64,
        edit: impl FnOnce(&mut Assets, &game::Role) -> Result<()>,
    ) -> Result<Assets> {
        self.write(|tx| {
            let account = self.account_id();
            edit_at_revision(tx, self.asset_scope(), character, revision, |assets| {
                let role = crate::characters::load_role(tx, account, character)?;
                edit(assets, &role)
            })
        })
    }
}

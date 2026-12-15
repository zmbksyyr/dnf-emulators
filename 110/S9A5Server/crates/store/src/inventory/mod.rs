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
use rusqlite::{Transaction, TransactionBehavior, params};
pub(crate) use write::save;

/// 复用调用方的写事务，先核对角色归属及版本，再读取物品和执行变更。
pub(crate) fn edit_at_revision(
    tx: &Transaction<'_>,
    account: AccountId,
    character: u16,
    revision: i64,
    edit: impl FnOnce(&mut Assets) -> Result<()>,
) -> Result<Assets> {
    let before = read::load_at_revision(tx, account, character, Some(revision))?;
    let mut after = before.clone();
    edit(&mut after)?;
    save(tx, account, character, before, after)
}

impl Store {
    pub fn update_legacy_bags(&self, update: impl Fn(&mut Assets)) -> Result<()> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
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
            let before = load(&tx, self.account_id(), character)?;
            let mut after = before.clone();
            update(&mut after);
            save(&tx, self.account_id(), character, before, after)?;
        }
        tx.commit()?;
        Ok(())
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
        let mut db = self.conn()?;
        let tx = db.transaction()?;
        let assets = load(&tx, self.account_id(), character)?;
        tx.commit()?;
        Ok(assets)
    }

    fn edit_assets(
        &self,
        character: u16,
        revision: i64,
        edit: impl FnOnce(&mut Assets, &game::Role) -> Result<()>,
    ) -> Result<Assets> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let account = self.account_id();
        let saved = edit_at_revision(&tx, account, character, revision, |assets| {
            let role = crate::characters::load_role(&tx, account, character)?;
            edit(assets, &role)
        })?;
        tx.commit()?;
        Ok(saved)
    }
}

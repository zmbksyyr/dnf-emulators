mod containers;
mod read;
mod write;

use crate::Store;
use anyhow::{Result, ensure};
use game::inventory::{AssetRepository, Assets};
pub(crate) use read::load;
use rusqlite::{TransactionBehavior, params};
pub(crate) use write::save;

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
        let before = load(&tx, self.account_id(), character)?;
        ensure!(before.revision == revision, "资产已更新，请重新读取");
        let role = crate::characters::load_role(&tx, self.account_id(), character)?;
        let mut after = before.clone();
        edit(&mut after, &role)?;
        let saved = save(&tx, self.account_id(), character, before, after)?;
        tx.commit()?;
        Ok(saved)
    }
}

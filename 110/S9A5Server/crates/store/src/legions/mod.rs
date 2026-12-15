use crate::{Store, accounts::require_role};
use anyhow::Result;
use game::legions::{Island, Stage};
use rusqlite::{TransactionBehavior, params};

impl Store {
    pub fn checkpoint(&self, id: u16, run: &Island) -> Result<()> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        require_role(&tx, self.account_id(), id)?;
        if run.stage == Stage::Recruiting {
            tx.execute("DELETE FROM island_runs WHERE character_id=?", [id])?;
        } else {
            tx.execute(
                "INSERT INTO island_runs VALUES(?,?)
                 ON CONFLICT(character_id) DO UPDATE SET state=excluded.state",
                params![id, serde_json::to_string(run)?],
            )?;
        }
        tx.commit()?;
        Ok(())
    }

    pub fn resume(&self, id: u16) -> Result<Option<Island>> {
        let db = self.conn()?;
        let value: Option<String> = db.query_row(
            "SELECT r.state FROM characters c LEFT JOIN island_runs r ON c.id=r.character_id
             WHERE c.id=? AND c.account=?",
            [id, self.account_id().0],
            |row| row.get(0),
        )?;
        value.map(|s| Ok(serde_json::from_str(&s)?)).transpose()
    }
}

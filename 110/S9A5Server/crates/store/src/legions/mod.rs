use crate::{Store, accounts::require_role};
use anyhow::{Result, ensure};
use game::legions::{Island, Stage};
use rusqlite::params;

impl Store {
    pub fn checkpoint(&self, id: u16, run: &Island) -> Result<()> {
        self.write(|tx| {
            require_role(tx, self.account_id(), id)?;
            if run.stage == Stage::Recruiting {
                let removed = tx.execute("DELETE FROM island_runs WHERE character_id=?", [id])?;
                ensure!(
                    removed == 1
                        || !tx.query_row(
                            "SELECT EXISTS(SELECT 1 FROM island_runs WHERE character_id=?)",
                            [id],
                            |row| row.get::<_, bool>(0),
                        )?,
                    "幽暗岛检查点未清除"
                );
            } else {
                let saved = tx.execute(
                    "INSERT INTO island_runs VALUES(?,?)
                 ON CONFLICT(character_id) DO UPDATE SET state=excluded.state",
                    params![id, serde_json::to_string(run)?],
                )?;
                ensure!(saved == 1, "幽暗岛检查点未保存");
            }
            Ok(())
        })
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

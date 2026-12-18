use anyhow::{Result, ensure};
use game::accounts::AccountId;
use rusqlite::Connection;

pub(crate) fn require_account(db: &Connection, account: AccountId) -> Result<()> {
    let exists: bool = db.query_row(
        "SELECT EXISTS(SELECT 1 FROM accounts WHERE id=?)",
        [account.0],
        |row| row.get(0),
    )?;
    ensure!(exists, "账号不存在");
    Ok(())
}

pub(crate) fn require_role(db: &Connection, account: AccountId, character: u16) -> Result<()> {
    let belongs: bool = db.query_row(
        "SELECT EXISTS(SELECT 1 FROM characters WHERE account=? AND id=?)",
        [account.0, character],
        |row| row.get(0),
    )?;
    ensure!(belongs, "角色不存在");
    Ok(())
}

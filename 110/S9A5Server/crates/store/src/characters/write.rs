use anyhow::{Result, ensure};
use game::{Role, accounts::AccountId};
use rusqlite::{Connection, Transaction, params};

pub(super) fn insert_role(
    tx: &Transaction<'_>,
    account: AccountId,
    slot: u16,
    role: &Role,
) -> Result<()> {
    tx.execute(
        "INSERT INTO characters(id,account,slot,state) VALUES(?,?,?,?)",
        params![role.id, account.0, slot, serde_json::to_string(role)?],
    )?;
    tx.execute(
        "INSERT INTO character_assets(character_id) VALUES(?)",
        [role.id],
    )?;
    Ok(())
}

pub(crate) fn save_role(db: &Connection, account: AccountId, role: &Role) -> Result<()> {
    ensure!(
        db.execute(
            "UPDATE characters SET state=?,revision=revision+1 WHERE id=? AND account=?",
            params![serde_json::to_string(role)?, role.id, account.0],
        )? == 1,
        "角色不存在"
    );
    Ok(())
}

pub(super) fn delete_role(tx: &Transaction<'_>, account: AccountId, id: u16) -> Result<()> {
    tx.execute("DELETE FROM character_items WHERE character_id=?", [id])?;
    tx.execute("DELETE FROM character_progress WHERE character_id=?", [id])?;
    tx.execute("DELETE FROM character_options WHERE character_id=?", [id])?;
    tx.execute(
        "DELETE FROM character_quick_chat WHERE character_id=?",
        [id],
    )?;
    tx.execute("DELETE FROM island_runs WHERE character_id=?", [id])?;
    tx.execute("DELETE FROM solo_runs WHERE character_id=?", [id])?;
    tx.execute("DELETE FROM solo_drop_receipts WHERE character_id=?", [id])?;
    tx.execute("DELETE FROM vendor_purchases WHERE character_id=?", [id])?;
    tx.execute(
        "DELETE FROM scoped_vendor_purchases WHERE scope=0 AND owner=?",
        [id],
    )?;
    tx.execute("DELETE FROM character_assets WHERE character_id=?", [id])?;
    ensure!(
        tx.execute(
            "DELETE FROM characters WHERE account=? AND id=?",
            [account.0, id],
        )? == 1,
        "角色删除未生效"
    );
    Ok(())
}

pub(super) fn import_skills(
    tx: &Transaction<'_>,
    account: AccountId,
    role: &Role,
) -> Result<usize> {
    Ok(tx.execute(
        "UPDATE characters SET state=?,imported=1,revision=1
                 WHERE id=? AND account=? AND imported=0 AND revision=0",
        params![serde_json::to_string(role)?, role.id, account.0],
    )?)
}

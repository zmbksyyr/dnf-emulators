use anyhow::{Result, ensure};
use game::{Role, accounts::AccountId};
use rusqlite::{Connection, Transaction, params};

pub(super) fn save_layout(tx: &Transaction<'_>, account: AccountId, positions: &[(u16, u8)]) -> Result<()> {
    ensure!(positions.len() <= 100 && positions.iter().map(|&(id, _)| id)
        .collect::<std::collections::BTreeSet<_>>().len() == positions.len(), "名册排列无效");
    // 在同一事务中释放旧显示位置，避免交换时撞上唯一约束。角色槽位和状态独立。
    ensure!(tx.execute("UPDATE characters SET roster_order=NULL,roster_showcase=0 WHERE account=?", [account.0])?
        == positions.len(), "名册角色数量改变");
    for (order, &(id, showcase)) in positions.iter().enumerate() {
        ensure!(tx.execute("UPDATE characters SET roster_order=?,roster_showcase=? WHERE account=? AND id=?",
            params![u8::try_from(order)?, showcase, account.0, id])? == 1, "名册角色不存在");
    }
    Ok(())
}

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

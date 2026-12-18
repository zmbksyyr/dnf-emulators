use anyhow::{Context, Result, ensure};
use game::{accounts::AccountId, inventory::Assets};
use rusqlite::{Transaction, params};

/// Persist balances and version counters in the transaction that moved the items.
pub(crate) fn save_balances(
    tx: &Transaction<'_>,
    account: AccountId,
    character: u16,
    before: &Assets,
    after: &mut Assets,
    role_changed: bool,
    account_changed: bool,
) -> Result<()> {
    ensure!(after.revision == before.revision, "角色资产版本由仓储管理");
    if role_changed {
        after.revision = before.revision.checked_add(1).context("资产版本超出范围")?;
        let updated = tx.execute(
            "UPDATE character_assets SET revision=?,gold=?,next_item_id=?,warehouse_capacity=?,item_cooldowns=?,revival_coins=?
             WHERE character_id=? AND revision=?
             AND EXISTS (SELECT 1 FROM characters c WHERE c.id=character_assets.character_id AND c.account=?)",
            params![after.revision, after.gold, after.next_item_id, after.warehouse_capacity,
                serde_json::to_string(&after.cooldowns)?, after.revival_coins, character, before.revision, account.0],
        )?;
        ensure!(updated == 1, crate::StoreError::CharacterAssetsChanged);
    }
    let warehouse = &mut after.account_warehouse;
    ensure!(
        warehouse.revision == before.account_warehouse.revision,
        "账号金库版本由仓储管理"
    );
    if account_changed {
        let previous = warehouse.revision;
        warehouse.revision = previous.checked_add(1).context("账号金库版本超出范围")?;
        let updated = tx.execute(
            "UPDATE account_warehouse SET revision=?,capacity=?,gold=?
             WHERE account_id=?
             AND revision=?",
            params![
                warehouse.revision,
                warehouse.capacity,
                warehouse.gold,
                account.0,
                previous
            ],
        )?;
        ensure!(updated == 1, crate::StoreError::AccountWarehouseChanged);
    }
    Ok(())
}

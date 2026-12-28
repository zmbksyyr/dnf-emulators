use super::{AssetScope, load};
use crate::{economy, shops};
use anyhow::{Result, ensure};
use game::inventory::{Assets, Container};
use rusqlite::{Transaction, params};
use std::collections::BTreeMap;

pub(crate) fn save(
    tx: &Transaction<'_>,
    scope: AssetScope,
    character: u16,
    before: Assets,
    mut after: Assets,
) -> Result<Assets> {
    let account = scope.account;
    ensure!(
        before.character == character && after.character == character,
        "资产归属不可变更"
    );
    after.items.sort_by_key(|item| item.position);
    if after == before {
        return Ok(before);
    }
    let previous: BTreeMap<_, _> = before
        .items
        .iter()
        .map(|item| (item.identity(), item))
        .collect();
    let updated: BTreeMap<_, _> = after
        .items
        .iter()
        .map(|item| (item.identity(), item))
        .collect();
    ensure!(updated.len() == after.items.len(), "物品编号重复");
    ensure!(
        after
            .items
            .iter()
            .all(|item| match item.position.container {
                Container::Warehouse => item.position.slot < after.warehouse_capacity,
                Container::AccountWarehouse =>
                    item.position.slot < after.account_warehouse.capacity,
                _ => true,
            }),
        "金库物品超出已开放容量"
    );
    let mut account_changed = after.account_warehouse != before.account_warehouse;
    let mut role_changed = after.gold != before.gold
        || after.revival_coins != before.revival_coins
        || after.next_item_id != before.next_item_id
        || after.warehouse_capacity != before.warehouse_capacity
        || after.cooldowns != before.cooldowns
        || after.vendor_purchases != before.vendor_purchases
        || after.character_purchase_counts != before.character_purchase_counts;
    account_changed |= after.account_purchase_counts != before.account_purchase_counts;
    // 读取过滤与释放槽位使用同一事务时刻，避免跨秒时清掉本次仍可见的道具。
    // 主线限时物品均为单件，元数据只有交付事务写入的 UTC 截止秒数。
    role_changed |= tx.execute(
        "DELETE FROM character_items WHERE character_id=?1
         AND metadata LIKE '{\"quest_expires_at\":%'
         AND metadata=json_object('quest_expires_at',json_extract(metadata,'$.quest_expires_at'))
         AND json_extract(metadata,'$.quest_expires_at') BETWEEN 0 AND ?2",
        params![character, scope.now_secs],
    )? != 0;
    account_changed |= tx.execute(
        "DELETE FROM account_warehouse_items WHERE account_id=?1
         AND metadata LIKE '{\"quest_expires_at\":%'
         AND metadata=json_object('quest_expires_at',json_extract(metadata,'$.quest_expires_at'))
         AND json_extract(metadata,'$.quest_expires_at') BETWEEN 0 AND ?2",
        params![account.0, scope.now_secs],
    )? != 0;
    shops::save_purchases(tx, account, character, &before, &after)?;
    // Release both slots before inserting any replacements so a swap is atomic.
    for (&(origin, id), item) in &previous {
        if updated.get(&(origin, id)) != Some(item) {
            if item.position.container == Container::SharedMaterial {
                account_changed = true;
                tx.execute(
                    "DELETE FROM account_material_items WHERE account_id=?
                     AND origin_character=? AND id=?",
                    params![account.0, origin, id],
                )?;
            } else if item.position.container == Container::AccountWarehouse {
                account_changed = true;
                tx.execute(
                    "DELETE FROM account_warehouse_items
                     WHERE account_id=?
                     AND origin_character=? AND id=?",
                    params![account.0, origin, id],
                )?;
            } else {
                role_changed = true;
                tx.execute(
                    "DELETE FROM character_items WHERE character_id=? AND origin_character=? AND id=?",
                    params![character, origin, id],
                )?;
            }
        }
    }
    for (&(origin, id), item) in &updated {
        if previous.get(&(origin, id)) != Some(item) {
            if item.position.container == Container::SharedMaterial {
                account_changed = true;
                ensure!(
                    item.durability.is_none()
                        && !item.sort_locked
                        && item.trade_lock_until.is_none(),
                    "共享材料包含不支持的实例属性"
                );
                tx.execute(
                    "INSERT INTO account_material_items(account_id,slot,origin_character,id,template,quantity,metadata)
                     VALUES(?,?,?,?,?,?,?)",
                    params![account.0, item.position.slot, origin, id, item.template, item.quantity,
                        serde_json::to_string(&item.metadata)?],
                )?;
                continue;
            }
            if item.position.container == Container::AccountWarehouse {
                account_changed = true;
                tx.execute(
                    "INSERT INTO account_warehouse_items(account_id,origin_character,id,template,quantity,slot,metadata,durability,sort_locked,trade_lock_until)
                     VALUES(?,?,?,?,?,?,?,?,?,?)",
                    params![account.0, origin, id, item.template, item.quantity,
                        item.position.slot, serde_json::to_string(&item.metadata)?, item.durability, item.sort_locked, item.trade_lock_until],
                )?;
                continue;
            }
            role_changed = true;
            let container = super::containers::character_code(item.position.container);
            tx.execute(
                "INSERT INTO character_items(character_id,origin_character,id,template,quantity,container,slot,metadata,durability,sort_locked,trade_lock_until)
                 VALUES(?,?,?,?,?,?,?,?,?,?,?)",
                params![
                    character,
                    origin,
                    id,
                    item.template,
                    item.quantity,
                    container,
                    item.position.slot,
                    serde_json::to_string(&item.metadata)?,
                    item.durability,
                    item.sort_locked,
                    item.trade_lock_until
                ],
            )?;
        }
    }
    economy::save_balances(
        tx,
        account,
        character,
        &before,
        &mut after,
        role_changed,
        account_changed,
    )?;
    let saved = load(tx, scope, character)?;
    ensure!(saved == after, crate::StoreError::AssetWriteMismatch);
    Ok(saved)
}

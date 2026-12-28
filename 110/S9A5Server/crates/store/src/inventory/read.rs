use super::AssetScope;
use crate::shops;
use anyhow::{Context, Result, ensure};
use game::{
    economy::AccountWarehouse,
    inventory::{Assets, Item, Position},
    shops::PurchaseOwner,
};
use rusqlite::Connection;

pub(crate) fn load(db: &Connection, scope: AssetScope, character: u16) -> Result<Assets> {
    load_at_revision(db, scope, character, None)
}

pub(super) fn load_at_revision(
    db: &Connection,
    scope: AssetScope,
    character: u16,
    expected: Option<i64>,
) -> Result<Assets> {
    let account = scope.account;
    let (revision, gold, next_item_id, warehouse_capacity, account_warehouse, cooldowns, revival_coins) = db
        .query_row(
            "SELECT a.revision, a.gold, a.next_item_id, a.warehouse_capacity, w.revision, w.capacity, w.gold, a.item_cooldowns, a.revival_coins
         FROM character_assets a JOIN characters c ON c.id=a.character_id
         JOIN account_warehouse w ON w.account_id=c.account WHERE c.id=? AND c.account=?",
            [character, account.0],
            |row| Ok((
                row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?,
                AccountWarehouse { revision: row.get(4)?, capacity: row.get(5)?, gold: row.get(6)? },
                row.get::<_, String>(7)?,
                row.get(8)?,
            )),
        )
        .context("读取角色资产失败")?;
    ensure!(
        expected.is_none_or(|v| v == revision),
        crate::StoreError::AssetRevisionConflict
    );
    let mut query = db.prepare(
        "SELECT id,template,quantity,container,slot,metadata,durability,origin_character,sort_locked,trade_lock_until
         FROM character_items WHERE character_id=?1
         UNION ALL
         SELECT id,template,quantity,11,slot,metadata,durability,origin_character,sort_locked,trade_lock_until
         FROM account_warehouse_items WHERE account_id=?2
         UNION ALL
         SELECT id,template,quantity,12,slot,metadata,NULL,origin_character,0,NULL
         FROM account_material_items WHERE account_id=?2
         ORDER BY 4,5",
    )?;
    let mut records = query.query([character, account.0])?;
    let mut items = Vec::new();
    while let Some(row) = records.next()? {
        let container = super::containers::restore(row.get(3)?)?;
        let metadata: serde_json::Value = serde_json::from_str(&row.get::<_, String>(5)?)?;
        if metadata.as_object().is_some_and(|fields| {
            fields.len() == 1 && fields.get("quest_expires_at").and_then(|v| v.as_u64())
                .is_some_and(|end| end <= scope.now_secs)
        }) {
            continue;
        }
        items.push(Item {
            id: row.get(0)?,
            origin_character: row.get(7)?,
            template: row.get(1)?,
            quantity: row.get(2)?,
            position: Position {
                container,
                slot: row.get(4)?,
            },
            metadata,
            durability: row.get(6)?,
            sort_locked: row.get(8)?,
            trade_lock_until: row.get(9)?,
        });
    }
    Ok(Assets {
        revision,
        gold,
        revival_coins,
        warehouse_capacity,
        account_warehouse,
        items,
        cooldowns: serde_json::from_str(&cooldowns)?,
        vendor_purchases: shops::lifetime(db, character)?,
        character_purchase_counts: shops::load(db, account, character, PurchaseOwner::Character)?,
        account_purchase_counts: shops::load(db, account, character, PurchaseOwner::Account)?,
        shared_materials: scope.shared_materials,
        character,
        next_item_id,
    })
}

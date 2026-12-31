//! 角色资产与账号收集箱实物在同一持久事务内迁移。
use crate::{Store, StoreError, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    accounts::AccountId,
    collection_box::{HeldItem, Slot, Snapshot, verify_deposit, verify_withdrawal},
    inventory::{Assets, Container, Item, Position, StackOffer},
};
use rusqlite::{Connection, OptionalExtension, Transaction, params};

fn read(db: &Connection, account: AccountId) -> Result<Snapshot> {
    let revision = db
        .query_row(
            "SELECT revision FROM collection_box_accounts WHERE account_id=?",
            [account.0],
            |row| row.get::<_, i64>(0),
        )
        .optional()?
        .unwrap_or(0);
    ensure!(revision >= 0, "收集箱版本无效");
    let mut statement = db.prepare(
        "SELECT box_id,position,template,deposited_by,origin_character,item_id,item
           FROM collection_box_items WHERE account_id=? ORDER BY box_id,position",
    )?;
    let mut rows = statement.query([account.0])?;
    let mut items = Vec::new();
    while let Some(row) = rows.next()? {
        let slot = Slot {
            box_id: row.get(0)?,
            position: row.get(1)?,
            template: row.get(2)?,
        };
        let deposited_by = row.get(3)?;
        let identity = (row.get(4)?, row.get(5)?);
        let item: Item = serde_json::from_str(&row.get::<_, String>(6)?)?;
        slot.validate()?;
        ensure!(
            revision > 0
                && deposited_by > 0
                && item.identity() == identity
                && item.origin_character > 0
                && item.id > 0
                && item.template == slot.template
                && item.quantity == 1
                && item.position.container == Container::Bag
                && Position::bag(item.position.slot)? == item.position,
            "收集箱已保存原物与账号格记录不符"
        );
        items.push(HeldItem {
            slot,
            deposited_by,
            item,
        });
    }
    Ok(Snapshot { revision, items })
}

fn bump(tx: &Transaction<'_>, account: AccountId, revision: i64) -> Result<i64> {
    let next = revision.checked_add(1).context("收集箱版本耗尽")?;
    ensure!(tx.execute(
        "INSERT INTO collection_box_accounts(account_id,revision) VALUES(?,?)
         ON CONFLICT(account_id) DO UPDATE SET revision=excluded.revision WHERE collection_box_accounts.revision=?",
        params![account.0, next, revision],
    )? == 1, "收集箱版本已变化");
    Ok(next)
}

/// 当前托管物不能同时出现在任何正常资产容器。普通仓储仍使用自身容器事实。
fn ensure_absent_from_inventory(tx: &Transaction<'_>, item: &Item) -> Result<()> {
    let occupied: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM character_items WHERE origin_character=?1 AND id=?2
          UNION ALL SELECT 1 FROM account_warehouse_items WHERE origin_character=?1 AND id=?2
          UNION ALL SELECT 1 FROM account_material_items WHERE origin_character=?1 AND id=?2)",
        params![item.origin_character, item.id],
        |row| row.get(0),
    )?;
    ensure!(!occupied, "收集箱原物身份仍存在于其他资产容器");
    Ok(())
}

pub(crate) fn is_empty(db: &Connection, account: AccountId) -> Result<bool> {
    Ok(db.query_row(
        "SELECT NOT EXISTS(SELECT 1 FROM collection_box_items WHERE account_id=?)",
        [account.0],
        |row| row.get(0),
    )?)
}

impl Store {
    pub fn collection_box_is_empty(&self) -> Result<bool> {
        self.snapshot(|db| is_empty(db, self.account_id()))
    }

    /// 本账号唯一实物视图；没有存取记录时为空且版本为0。
    pub fn collection_box(&self) -> Result<Snapshot> {
        self.snapshot(|db| read(db, self.account_id()))
    }

    /// 调用方必须先按本版目录校验 Slot；仓储再次复核版本、真实扣取及原物身份。
    pub fn deposit_collection_item<T>(
        &self,
        slot: Slot,
        expected_collection_revision: i64,
        offer: StackOffer,
        now: u64,
        debit: impl FnOnce(&mut Assets, &Role, Slot, StackOffer) -> Result<Item>,
        project: impl FnOnce(&Role, &Assets, &Snapshot) -> Result<T>,
    ) -> Result<T> {
        slot.validate()?;
        self.write(|tx| {
            let account = self.account_id();
            let mut snapshot = read(tx, account)?;
            ensure!(snapshot.revision == expected_collection_revision, "收集箱版本已变化");
            ensure!(!snapshot.items.iter().any(|held| (held.slot.box_id, held.slot.position)
                == (slot.box_id, slot.position)), "收集箱格已占用");
            let role = self.skill_role(tx, offer.character)?;
            let scope = inventory::AssetScope { now_secs: now, ..self.asset_scope() };
            let before = inventory::load(tx, scope, role.id)?;
            ensure!(before.revision == offer.revision, StoreError::AssetRevisionConflict);
            let mut after = before.clone();
            let item = debit(&mut after, &role, slot, offer)?;
            verify_deposit(&before, &after, slot, offer, &item, now)?;
            let saved = inventory::save(tx, scope, role.id, before, after)?;
            ensure_absent_from_inventory(tx, &item)?;
            snapshot.revision = bump(tx, account, snapshot.revision)?;
            ensure!(tx.execute(
                "INSERT INTO collection_box_items(account_id,box_id,position,template,deposited_by,origin_character,item_id,item)
                 VALUES(?,?,?,?,?,?,?,?)",
                params![account.0, slot.box_id, slot.position, slot.template, role.id,
                    item.origin_character, item.id, serde_json::to_string(&item)?],
            )? == 1, "收集箱原物未写入");
            snapshot.items.push(HeldItem { slot, deposited_by: role.id, item });
            snapshot.items.sort_by_key(|held| (held.slot.box_id, held.slot.position));
            ensure!(read(tx, account)? == snapshot, "收集箱写后读回不符");
            ensure!(inventory::load(tx, scope, role.id)? == saved, StoreError::AssetWriteMismatch);
            project(&role, &saved, &snapshot)
        })
    }

    /// 账号内任何合法角色均可取回，账号快照版本和角色资产版本在同一事务复核。
    pub fn withdraw_collection_item<T>(
        &self,
        character: u16,
        expected_asset_revision: i64,
        expected_collection_revision: i64,
        slot: Slot,
        now: u64,
        receive: impl FnOnce(&mut Assets, &Role, Slot, Item) -> Result<()>,
        project: impl FnOnce(&Role, &Assets, &Snapshot) -> Result<T>,
    ) -> Result<T> {
        slot.validate()?;
        self.write(|tx| {
            let account = self.account_id();
            let mut snapshot = read(tx, account)?;
            ensure!(snapshot.revision == expected_collection_revision, "收集箱版本已变化");
            let index = snapshot.items.iter().position(|held| held.slot == slot).context("收集箱原物不存在")?;
            let held = snapshot.items.remove(index);
            let role = self.skill_role(tx, character)?;
            let scope = inventory::AssetScope { now_secs: now, ..self.asset_scope() };
            let before = inventory::load(tx, scope, character)?;
            ensure!(before.revision == expected_asset_revision, StoreError::AssetRevisionConflict);
            ensure_absent_from_inventory(tx, &held.item)?;
            let mut after = before.clone();
            receive(&mut after, &role, slot, held.item.clone())?;
            verify_withdrawal(&before, &after, slot, &held.item, now)?;
            ensure!(tx.execute(
                "DELETE FROM collection_box_items WHERE account_id=? AND box_id=? AND position=?
                 AND template=? AND origin_character=? AND item_id=?",
                params![account.0, slot.box_id, slot.position, slot.template, held.item.origin_character, held.item.id],
            )? == 1, "收集箱原物已变化");
            let saved = inventory::save(tx, scope, character, before, after)?;
            snapshot.revision = bump(tx, account, snapshot.revision)?;
            ensure!(read(tx, account)? == snapshot, "收集箱写后读回不符");
            ensure!(inventory::load(tx, scope, character)? == saved, StoreError::AssetWriteMismatch);
            project(&role, &saved, &snapshot)
        })
    }
}

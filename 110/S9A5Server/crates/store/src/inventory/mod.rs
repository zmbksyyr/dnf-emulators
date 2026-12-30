mod containers;
mod escrow;
mod read;
mod write;

use crate::Store;
use anyhow::Result;
use game::{
    accounts::AccountId,
    inventory::{AssetRepository, Assets},
};
pub(crate) use escrow::{checked_escrow, escrow_stack, receive_escrow, verify_escrow};
pub(crate) use read::load;
use rusqlite::{Transaction, params};
pub(crate) use write::save;

/// 由已绑定的仓储提供，资产加载和写后复核共用同一账号及实例配置。
#[derive(Clone, Copy)]
pub(crate) struct AssetScope {
    pub(crate) account: AccountId,
    pub(crate) shared_materials: bool,
    pub(crate) now_secs: u64,
}

#[cfg(test)]
#[test]
fn quest_reward_expiry_hides_then_releases_only_the_timed_slot() -> Result<()> {
    let role = serde_json::from_value(serde_json::json!({
        "id": 1, "name": "Test", "job": 1, "grow": 1, "level": 1,
        "stage": 0, "bonus_sp": 0, "bonus_tp": 0, "skills": []
    }))?;
    let db = Store::open(std::path::Path::new(":memory:"), AccountId(1), &[(role, None)], false)?;
    db.write(|tx| {
        let mut scope = db.asset_scope();
        scope.now_secs = 99;
        tx.execute_batch(r#"
            INSERT INTO character_items(character_id,origin_character,id,template,quantity,container,slot,metadata)
            VALUES (1,1,1,10160467,1,0,64,'{"quest_expires_at":100}'),(1,1,2,10160467,1,0,65,'null');
            UPDATE character_assets SET next_item_id=3 WHERE character_id=1;
        "#)?;
        assert_eq!(load(tx, scope, 1)?.items.len(), 2);
        scope.now_secs = 100;
        let before = load(tx, scope, 1)?;
        assert_eq!(before.items.len(), 1);
        assert_eq!(before.items[0].id, 2);
        let mut after = before.clone();
        after.items[0].position.slot = 64;
        let saved = save(tx, scope, 1, before, after)?;
        assert_eq!(saved.items[0].position.slot, 64);
        scope.now_secs = 99;
        assert_eq!(load(tx, scope, 1)?.items, saved.items);
        Ok(())
    })
}

/// 复用调用方的写事务，先核对角色归属及版本，再读取物品和执行变更。
pub(crate) fn edit_at_revision(
    tx: &Transaction<'_>,
    scope: AssetScope,
    character: u16,
    revision: i64,
    edit: impl FnOnce(&mut Assets) -> Result<()>,
) -> Result<Assets> {
    let before = read::load_at_revision(tx, scope, character, Some(revision))?;
    let mut after = before.clone();
    edit(&mut after)?;
    save(tx, scope, character, before, after)
}

impl Store {
    pub fn use_consumable<T>(
        &self,
        character: u16,
        revision: i64,
        consume: impl FnOnce(&mut Assets, &mut game::Role) -> Result<T>,
    ) -> Result<(game::Role, T)> {
        self.write(|tx| {
            let account = self.account_id();
            let mut role = self.skill_role(tx, character)?;
            let effects = |role: &game::Role| {
                (role.clear_potion, role.last_town, role.level, role.experience)
            };
            let previous = effects(&role);
            let scope = self.asset_scope();
            let before = read::load_at_revision(tx, scope, character, Some(revision))?;
            let mut after = before.clone();
            let output = consume(&mut after, &mut role)?;
            anyhow::ensure!(role.id == character, "角色编号不可变更");
            save(tx, scope, character, before, after)?;
            if previous != effects(&role) {
                crate::characters::save_role(tx, account, &role)?;
            }
            Ok((role, output))
        })
    }

    pub fn update_legacy_bags(&self, update: impl Fn(&mut Assets)) -> Result<()> {
        self.write(|tx| update_legacy_bags(tx, self.asset_scope(), &update))
    }
}

pub(crate) fn update_legacy_bags(
    tx: &Transaction<'_>,
    scope: AssetScope,
    update: &dyn Fn(&mut Assets),
) -> Result<()> {
    let characters = tx
        .prepare(
            "SELECT DISTINCT i.character_id FROM character_items i
              JOIN characters c ON c.id=i.character_id
              WHERE c.account=? AND i.container=0 AND i.slot < ?",
        )?
        .query_map(
            params![scope.account.0, game::inventory::BAG_LEGACY_CAPACITY],
            |row| row.get(0),
        )?
        .collect::<rusqlite::Result<Vec<u16>>>()?;
    for character in characters {
        let before = load(tx, scope, character)?;
        let mut after = before.clone();
        update(&mut after);
        save(tx, scope, character, before, after)?;
    }
    Ok(())
}

impl AssetRepository for Store {
    fn asset_revision(&self, character: u16) -> Result<i64> {
        let db = self.conn()?;
        Ok(db.query_row(
            "SELECT a.revision FROM character_assets a JOIN characters c ON c.id=a.character_id
             WHERE c.id=? AND c.account=?",
            [character, self.account_id().0],
            |row| row.get(0),
        )?)
    }

    fn assets(&self, character: u16) -> Result<Assets> {
        self.snapshot(|tx| load(tx, self.asset_scope(), character))
    }

    fn edit_assets(
        &self,
        character: u16,
        revision: i64,
        edit: impl FnOnce(&mut Assets, &game::Role) -> Result<()>,
    ) -> Result<Assets> {
        self.write(|tx| {
            let account = self.account_id();
            edit_at_revision(tx, self.asset_scope(), character, revision, |assets| {
                let role = crate::characters::load_role(tx, account, character)?;
                edit(assets, &role)
            })
        })
    }
}

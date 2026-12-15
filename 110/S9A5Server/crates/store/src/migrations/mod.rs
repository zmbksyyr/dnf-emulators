mod accounts;
mod characters;
mod dungeons;
mod economy;
mod inventory;
mod legions;
mod quests;
mod settings;
mod shops;

use anyhow::{Context, Result, ensure};
use game::{Role, accounts::AccountId};
use rusqlite::{Transaction, params};
use std::collections::BTreeMap;

pub(crate) fn apply(
    tx: &Transaction<'_>,
    account: AccountId,
    initial_roles: &[Role],
    starter_weapons: &BTreeMap<(u8, u8), u32>,
) -> Result<()> {
    let version: i32 = tx.query_row("PRAGMA user_version", [], |r| r.get(0))?;
    ensure!(version <= 35, "unsupported database version {version}");
    if version == 0 {
        tx.execute_batch(accounts::MIGRATION)?;
    }
    crate::accounts::require_account(tx, account)?;
    if version < 2 {
        tx.execute_batch(legions::MIGRATION)?;
    }
    if version < 3 {
        tx.execute_batch(inventory::MIGRATION)?;
    }
    if version < 4 {
        tx.execute_batch(quests::MIGRATION)?;
    }
    if version < 5 {
        tx.execute_batch(inventory::WAREHOUSE_MIGRATION)?;
    }
    if version < 6 {
        tx.execute_batch(quests::ACCEPTANCE_MIGRATION)?;
    }
    if version < 7 {
        tx.execute_batch(dungeons::MIGRATION)?;
    }
    if version < 8 {
        tx.execute_batch(settings::MIGRATION)?;
    }
    if version < 9 {
        tx.execute_batch(settings::ACCOUNT_MIGRATION)?;
    }
    if version < 10 {
        tx.execute_batch(settings::QUICK_CHAT_MIGRATION)?;
    }
    if version == 0 {
        for (slot, r) in initial_roles.iter().enumerate() {
            tx.execute(
                "INSERT INTO characters(id,account,slot,state) VALUES(?,?,?,?)",
                params![r.id, account.0, slot, serde_json::to_string(r)?],
            )?;
        }
    }
    tx.execute(
        "INSERT INTO character_assets(character_id) SELECT id FROM characters WHERE account=?
         ON CONFLICT(character_id) DO NOTHING",
        [account.0],
    )?;
    if version < 11 {
        // Older databases may contain only a subset of the original characters.
        for (_, role) in crate::characters::roster(tx, account)? {
            if !role.created && role.job == 16 && role.grow != 0 {
                let weapon = starter_weapons
                    .get(&(role.job, role.grow))
                    .context("缺少旧角色初始武器")?;
                migrate_starter_weapon(tx, role.id, *weapon)?;
            }
        }
    }
    if version < 12 {
        tx.execute_batch(inventory::AVATAR_MIGRATION)?;
    }
    if version < 13 {
        tx.execute_batch(inventory::PET_MIGRATION)?;
    }
    if version < 14 {
        tx.execute_batch(inventory::TALISMAN_MIGRATION)?;
    }
    if version < 15 {
        tx.execute_batch(inventory::RUNE_MIGRATION)?;
    }
    if version < 16 {
        tx.execute_batch(inventory::JADE_MIGRATION)?;
    }
    if version < 17 {
        tx.execute_batch(inventory::MEDAL_MIGRATION)?;
    }
    if version < 18 {
        tx.execute_batch(inventory::SHORTCUT_MIGRATION)?;
    }
    if version < 19 {
        tx.execute_batch(inventory::DURABILITY_MIGRATION)?;
    }
    if version < 20 {
        tx.execute_batch(inventory::BAG_PAGES_MIGRATION)?;
    }
    if version < 21 {
        tx.execute_batch(inventory::WAREHOUSE_CAPACITY_MIGRATION)?;
    }
    if version < 22 {
        tx.execute_batch(economy::ACCOUNT_WAREHOUSE_MIGRATION)?;
    }
    if version < 23 {
        tx.execute_batch(inventory::ACCOUNT_ITEMS_MIGRATION)?;
    }
    if version < 24 {
        tx.execute_batch(dungeons::CHECKPOINT_MIGRATION)?;
    }
    if version < 25 {
        tx.execute_batch(dungeons::ROUTE_MIGRATION)?;
    }
    if version < 26 {
        tx.execute_batch(inventory::QUEST_BAG_MIGRATION)?;
    }
    if version < 27 {
        tx.execute_batch(inventory::COOLDOWN_MIGRATION)?;
    }
    if version < 28 {
        tx.execute_batch(shops::VENDOR_PURCHASE_MIGRATION)?;
    }
    if version < 29 {
        tx.execute_batch(inventory::SORT_LOCK_MIGRATION)?;
    }
    if version < 30 {
        tx.execute_batch(shops::MIGRATION)?;
    }
    if version < 31 {
        tx.execute_batch(inventory::TRADE_LOCK_MIGRATION)?;
    }
    if version < 32 {
        tx.execute_batch(inventory::SHARED_MATERIAL_MIGRATION)?;
    }
    if version < 33 {
        tx.execute_batch(characters::MIGRATION)?;
    }
    if version < 34 {
        tx.execute_batch(inventory::EMBLEM_BAG_MIGRATION)?;
    }
    if version < 35 {
        tx.execute_batch(economy::REVIVAL_COIN_MIGRATION)?;
    }
    Ok(())
}

fn migrate_starter_weapon(tx: &Transaction<'_>, character: u16, template: u32) -> Result<()> {
    let inserted = tx.execute(
        "INSERT INTO character_items(character_id,id,template,quantity,container,slot,metadata)
         SELECT a.character_id,a.next_item_id,?,1,1,0,'null'
         FROM character_assets a WHERE a.character_id=?
         AND NOT EXISTS (SELECT 1 FROM character_items i
                         WHERE i.character_id=a.character_id AND i.container=1 AND i.slot=0)",
        params![template, character],
    )?;
    if inserted == 1 {
        tx.execute(
            "UPDATE character_assets SET next_item_id=next_item_id+1 WHERE character_id=?",
            [character],
        )?;
    }
    Ok(())
}

#[cfg(test)]
mod tests;

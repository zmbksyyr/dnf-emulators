//! 正式存档共用一条连续迁移链。每步 SQL 与版本号在同一事务内提交。
use anyhow::{Context, Result, ensure};
use rusqlite::{Connection, Transaction};

const APPLICATION_ID: i32 = i32::from_be_bytes(*b"S9A5");
const MIGRATIONS: &[&str] = &[
    include_str!("../../migrations/001_initial.sql"),
    include_str!("../../migrations/002_shortcut_stacks.sql"),
    include_str!("../../migrations/003_system_mail.sql"),
    include_str!("../../migrations/004_character_contacts.sql"),
    include_str!("../../migrations/005_player_trade_receipts.sql"),
    include_str!("../../migrations/006_guilds.sql"),
    include_str!("../../migrations/007_auction_orders.sql"),
    include_str!("../../migrations/008_player_mail.sql"),
    include_str!("../../migrations/009_guild_funds.sql"),
    include_str!("../../migrations/010_mailbox.sql"),
    include_str!("../../migrations/011_collection_box.sql"),
    include_str!("../../migrations/012_account_hotkeys.sql"),
    include_str!("../../migrations/013_roster_layout.sql"),
];
pub(crate) const VERSION: i32 = MIGRATIONS.len() as i32;

fn version(db: &Connection) -> Result<i32> {
    Ok(db.query_row("PRAGMA user_version", [], |row| row.get(0))?)
}

fn application_id(db: &Connection) -> Result<i32> {
    Ok(db.query_row("PRAGMA application_id", [], |row| row.get(0))?)
}

/// 仅在全新空库返回 true，调用方据此决定是否创建初始账号。
pub(crate) fn apply(tx: &Transaction<'_>) -> Result<bool> {
    let current = version(tx)?;
    ensure!(
        (0..=VERSION).contains(&current),
        "不支持的数据库版本 {current}，当前服务端支持到 {VERSION}"
    );
    if current == 0 {
        let occupied: bool =
            tx.query_row("SELECT EXISTS(SELECT 1 FROM sqlite_schema)", [], |r| {
                r.get(0)
            })?;
        ensure!(
            !occupied && application_id(tx)? == 0,
            "拒绝初始化非空库或其他应用的数据库"
        );
    } else {
        ensure!(
            application_id(tx)? == APPLICATION_ID,
            "数据库基线不匹配，请保留原库并另建实例"
        );
    }
    for (index, script) in MIGRATIONS.iter().enumerate().skip(current as usize) {
        let target = index as i32 + 1;
        tx.execute_batch(script)
            .with_context(|| format!("数据库迁移到版本 {target} 失败"))?;
        ensure!(
            version(tx)? == target && application_id(tx)? == APPLICATION_ID,
            "迁移到版本 {target} 后数据库标识或版本不符"
        );
    }
    validate(tx)?;
    Ok(current == 0)
}

/// 技能导入只接受正式启动已升级完毕的存档，不能隐式创建或升级数据库。
pub(crate) fn require_current(db: &Connection) -> Result<()> {
    ensure!(
        application_id(db)? == APPLICATION_ID,
        "导入目标不是已初始化的正式存档"
    );
    let current = version(db)?;
    ensure!(
        current == VERSION,
        "导入需要第 {VERSION} 版存档，当前为第 {current} 版，请先按正常流程核对或升级存档"
    );
    validate(db)
}

// 重新打开同版本存档时也检查必需列，不修改残缺结构。
fn validate(db: &Connection) -> Result<()> {
    for sql in [
        "SELECT id FROM accounts",
        "SELECT id,account,slot,state,revision,imported,roster_order,roster_showcase FROM characters",
        "SELECT account_id,options FROM account_options",
        "SELECT account_id,hotkeys FROM account_hotkeys",
        "SELECT character_id,options FROM character_options",
        "SELECT account_id,slot,content FROM account_quick_chat",
        "SELECT character_id,slot,content FROM character_quick_chat",
        "SELECT character_id,milestone_id,completed,claimed,accepted FROM character_progress",
        "SELECT character_id,revision,gold,next_item_id,warehouse_capacity,item_cooldowns,revival_coins FROM character_assets",
        "SELECT character_id,origin_character,id,template,quantity,container,slot,metadata,durability,sort_locked,trade_lock_until FROM character_items",
        "SELECT account_id,revision,capacity,gold FROM account_warehouse",
        "SELECT account_id,origin_character,id,template,quantity,slot,metadata,durability,sort_locked,trade_lock_until FROM account_warehouse_items",
        "SELECT account_id,slot,origin_character,id,template,quantity,metadata FROM account_material_items",
        "SELECT character_id,template,used FROM vendor_purchases",
        "SELECT scope,owner,template,period_type,period,used FROM scoped_vendor_purchases",
        "SELECT character_id,dungeon_id,state FROM solo_runs",
        "SELECT character_id,run_id,ground_key FROM solo_drop_receipts",
        "SELECT character_id,state FROM island_runs",
        "SELECT character_id,source,template,quantity,expires_at,state FROM system_mail",
        "SELECT id,owner,target FROM character_friends",
        "SELECT owner,target FROM character_blocks",
        "SELECT event,offers FROM player_trade_receipts",
        "SELECT id,name,master,revision FROM guilds",
        "SELECT character_id,guild_id FROM guild_members",
        "SELECT guild_id,inviter,target,revision,issued_at,expires_at FROM guild_invitations",
        "SELECT source,seller,offer,item,total,expires_at,state,buyer,sold_at,item_claimed,gold_claimed FROM auction_orders",
        "SELECT id,character_id,template FROM auction_favorites",
        "SELECT source,sender,recipient,offer,item,expires_at,state FROM player_mail",
        "SELECT id,sender,recipient,source,sender_code,sender_name,recipient_name,message,display_time,expires_at,business_day,postage,opened,saved,return_opened,return_saved,hidden,return_hidden FROM mailbox_letters",
        "SELECT id,letter,system_owner,system_source,player_source,gold,gold_state FROM mailbox_parts",
        "SELECT account_id,revision FROM collection_box_accounts",
        "SELECT account_id,box_id,position,template,deposited_by,origin_character,item_id,item FROM collection_box_items",
        "SELECT id,source,guild_id,character_id,roster_revision,asset_revision,amount,original,remaining,detached FROM guild_gold_escrow",
    ] {
        // SQLite 在执行语句时才会核对另一连接提交的结构变更。只校验表和列，不读业务行。
        db.prepare(&format!("{sql} LIMIT 0"))
            .and_then(|mut statement| statement.exists([]))
            .context("存档缺少必要的表或列")?;
    }
    let valid: bool = db.query_row(
        "SELECT coalesce((SELECT seq FROM sqlite_sequence WHERE name='characters'),0)
                BETWEEN coalesce((SELECT max(id) FROM characters),0) AND 65535",
        [],
        |row| row.get(0),
    )?;
    ensure!(valid, "角色编号序列无效");
    Ok(())
}

#[cfg(test)]
mod tests;

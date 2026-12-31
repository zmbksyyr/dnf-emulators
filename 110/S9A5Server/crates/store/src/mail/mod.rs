pub mod mailbox;
mod player;

pub use player::{PlayerMail, PlayerMailState};
use crate::{Store, accounts::require_role, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    accounts::AccountId,
    inventory::{Assets, Container},
};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct MailAttachment {
    pub template: u32,
    pub quantity: u32,
    pub expires_at: u64,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum MailState {
    Pending,
    Claimed,
    Expired,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct SystemMail {
    pub attachment: MailAttachment,
    pub state: MailState,
}

fn attachment(row: &Row<'_>) -> rusqlite::Result<MailAttachment> {
    Ok(MailAttachment {
        template: row.get(0)?,
        quantity: row.get(1)?,
        expires_at: row.get(2)?,
    })
}

fn find(
    db: &Connection,
    account: AccountId,
    character: u16,
    source: &str,
) -> Result<Option<SystemMail>> {
    require_role(db, account, character)?;
    let row = db
        .query_row(
            "SELECT template,quantity,expires_at,state FROM system_mail
             WHERE character_id=? AND source=?",
            params![character, source],
            |row| Ok((attachment(row)?, row.get::<_, String>(3)?)),
        )
        .optional()?;
    let Some((attachment, state)) = row else {
        return Ok(None);
    };
    let state = match state.as_str() {
        "pending" => MailState::Pending,
        "claimed" => MailState::Claimed,
        "expired" => MailState::Expired,
        _ => anyhow::bail!("系统信件状态无效"),
    };
    Ok(Some(SystemMail { attachment, state }))
}

// 关联原单只由邮箱整封操作。原始查询保留给新信件的旧来源碰撞检查。
fn find_legacy(
    db: &Connection, account: AccountId, character: u16, source: &str,
) -> Result<Option<SystemMail>> {
    let mail = find(db, account, character, source)?;
    ensure!(!db.query_row(
        "SELECT EXISTS(SELECT 1 FROM mailbox_parts WHERE system_owner=? AND system_source=?)",
        params![character, source], |row| row.get::<_, bool>(0),
    )?, "系统原单已关联信箱");
    Ok(mail)
}

// 调用方已经在当前写事务中通过 find 核实了角色和来源。
fn expire_if_due(
    tx: &Transaction<'_>,
    character: u16,
    source: &str,
    mail: SystemMail,
    now: u64,
) -> Result<bool> {
    if mail.state != MailState::Pending || now < mail.attachment.expires_at {
        return Ok(false);
    }
    ensure!(
        tx.execute(
            "UPDATE system_mail SET state='expired'
             WHERE character_id=? AND source=? AND state='pending' AND expires_at<=?",
            params![character, source, now],
        )? == 1,
        "系统信件到期状态已变化"
    );
    Ok(true)
}

impl Store {
    /// 来源与收件角色共同标识一次投递。重试不能覆盖原附件或使终态重新可领。
    pub fn deliver_mail(
        &self,
        character: u16,
        source: &str,
        attachment: MailAttachment,
        now: u64,
    ) -> Result<bool> {
        ensure!(
            (1..=128).contains(&source.len())
                && !source.chars().any(|c| c.is_whitespace() || c.is_control()),
            "系统信件来源无效"
        );
        ensure!(
            attachment.template > 0
                && attachment.quantity > 0
                && attachment.expires_at <= i64::MAX as u64,
            "系统信件附件无效"
        );
        self.write(|tx| {
            if let Some(old) = find_legacy(tx, self.account_id(), character, source)? {
                ensure!(old.attachment == attachment, "同一来源的系统信件内容不符");
                expire_if_due(tx, character, source, old, now)?;
                return Ok(false);
            }
            ensure!(!tx.query_row(
                "SELECT EXISTS(SELECT 1 FROM mailbox_letters WHERE sender=0 AND recipient=? AND source=?)",
                params![character,source], |r| r.get::<_,bool>(0))?, "来源已关联信箱");
            ensure!(now < attachment.expires_at, "系统信件已过期");
            let MailAttachment {
                template,
                quantity,
                expires_at,
            } = attachment;
            ensure!(
                tx.execute(
                    "INSERT INTO system_mail(character_id,source,template,quantity,expires_at,state)
                     VALUES(?,?,?,?,?,'pending')",
                    params![character, source, template, quantity, expires_at],
                )? == 1,
                "系统信件投递失败"
            );
            Ok(true)
        })
    }

    /// 返回持久状态。过期但尚未处理的信件仍为 Pending，以领取时的截止检查为准。
    pub fn mail(&self, character: u16, source: &str) -> Result<SystemMail> {
        self.snapshot(|db| {
            find_legacy(db, self.account_id(), character, source)?.context("系统信件不存在")
        })
    }

    pub fn pending_mail(&self, character: u16, now: u64) -> Result<Vec<(String, MailAttachment)>> {
        // 索引按截止秒排序。正常读不取写锁，遇到过期项时转写事务复核并重新读取。
        let list = |db: &Connection| -> Result<Option<Vec<(String, MailAttachment)>>> {
            let mut query = db.prepare(
                "SELECT template,quantity,expires_at,source FROM system_mail
                 WHERE character_id=? AND state='pending'
                 AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.system_owner=system_mail.character_id AND p.system_source=system_mail.source)
                 ORDER BY expires_at,source",
            )?;
            let mut rows = query.query([character])?;
            let mut pending = Vec::new();
            while let Some(row) = rows.next()? {
                let item = attachment(row)?;
                if item.expires_at <= now {
                    return Ok(None);
                }
                pending.push((row.get(3)?, item));
            }
            Ok(Some(pending))
        };
        if let Some(rows) = self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            list(db)
        })? {
            return Ok(rows);
        }
        self.write(|tx| {
            require_role(tx, self.account_id(), character)?;
            tx.execute(
                "UPDATE system_mail SET state='expired'
                 WHERE character_id=? AND state='pending' AND expires_at<=?
                 AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.system_owner=system_mail.character_id AND p.system_source=system_mail.source)",
                params![character, now],
            )?;
            list(tx)?.context("系统信件到期状态未保存")
        })
    }

    /// 回调只按持久附件和当前物品定义入包并预检，不得再进入仓储。
    pub fn claim_mail(
        &self,
        character: u16,
        source: &str,
        now: u64,
        grant: impl FnOnce(&mut Assets, &game::Role, MailAttachment) -> Result<()>,
    ) -> Result<Assets> {
        self.write(|tx| {
            let mail = find_legacy(tx, self.account_id(), character, source)?.context("系统信件不存在")?;
            ensure!(mail.state == MailState::Pending, "系统信件已处理");
            if expire_if_due(tx, character, source, mail, now)? {
                // 到期本身需要持久化。提交后再向调用者返回领取失败。
                return Ok(None);
            }
            let scope = self.asset_scope();
            let role = crate::characters::load_role(tx, scope.account, character)?;
            let before = inventory::load(tx, scope, character)?;
            let mut after = before.clone();
            grant(&mut after, &role, mail.attachment)?;
            let count = |assets: &Assets| {
                assets
                    .items
                    .iter()
                    .filter(|item| {
                        matches!(item.position.container, Container::Bag | Container::SharedMaterial)
                            && item.template == mail.attachment.template
                            && item.metadata.is_null()
                    })
                    .map(|item| u64::from(item.quantity))
                    .sum::<u64>()
            };
            ensure!(
                count(&after) == count(&before) + u64::from(mail.attachment.quantity),
                "系统信件附件入包数量不符"
            );
            let saved = inventory::save(tx, scope, character, before, after)?;
            ensure!(
                tx.execute(
                    "UPDATE system_mail SET state='claimed'
                     WHERE character_id=? AND source=? AND state='pending' AND expires_at>?",
                    params![character, source, now],
                )? == 1,
                "系统信件领取状态已变化"
            );
            Ok(Some(saved))
        })?
        .context("系统信件已过期")
    }

    pub fn expire_mail(&self, character: u16, source: &str, now: u64) -> Result<bool> {
        self.write(|tx| {
            let mail = find_legacy(tx, self.account_id(), character, source)?.context("系统信件不存在")?;
            expire_if_due(tx, character, source, mail, now)
        })
    }

    /// 只终结当前账号下已截止的旧无展示待领信件。邮箱关联记录按整封维护。
    pub fn expire_due_mail(&self, now: u64) -> Result<usize> {
        const BATCH: usize = 128;
        let mut total = 0;
        loop {
            let changed = self.write(|tx| {
                Ok(tx.execute(
                    "UPDATE system_mail SET state='expired'
                     WHERE (character_id,source) IN (
                         SELECT character_id,source FROM system_mail
                         WHERE character_id IN (SELECT id FROM characters WHERE account=?1)
                           AND state='pending' AND expires_at<=?2
                           AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.system_owner=system_mail.character_id AND p.system_source=system_mail.source)
                         ORDER BY character_id,expires_at,source LIMIT ?3
                     )",
                    params![self.account_id().0, now, BATCH],
                )?)
            })?;
            total += changed;
            if changed < BATCH {
                return Ok(total);
            }
        }
    }
}

pub(crate) fn remove_for_deletion(tx: &Transaction<'_>, character: u16, now: u64) -> Result<()> {
    mailbox::guard_deletion(tx, character, now)?;
    player::require_settled(tx, character)?;
    let pending: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM system_mail
         WHERE character_id=? AND state='pending' AND expires_at>?)",
        params![character, now],
        |row| row.get(0),
    )?;
    ensure!(!pending, "角色仍有待处理的系统信件");
    tx.execute("DELETE FROM mailbox_letters WHERE sender=0 AND recipient=?", [character])?;
    tx.execute("DELETE FROM system_mail WHERE character_id=?", [character])?;
    Ok(())
}

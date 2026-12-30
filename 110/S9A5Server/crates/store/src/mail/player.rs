//! 玩家寄件和系统投递分开记账。待收和待退共用同一件托管实物。
use crate::{Store, accounts::require_role, characters, inventory, social};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{Assets, Item, StackOffer},
};
use rusqlite::{Connection, Row, Transaction, params};

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum PlayerMailState {
    Pending,
    Claimed,
    Returning,
    Returned,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct PlayerMail {
    pub source: String,
    pub sender: u16,
    pub recipient: u16,
    pub offer: StackOffer,
    pub expires_at: u64,
    pub state: PlayerMailState,
}

const SELECT: &str = "SELECT source,sender,recipient,offer,expires_at,state FROM player_mail";

fn decode(row: &Row<'_>) -> Result<PlayerMail> {
    let mail = PlayerMail {
        source: row.get(0)?,
        sender: row.get(1)?,
        recipient: row.get(2)?,
        offer: serde_json::from_str(&row.get::<_, String>(3)?)?,
        expires_at: row.get(4)?,
        state: match row.get::<_, String>(5)?.as_str() {
            "pending" => PlayerMailState::Pending,
            "claimed" => PlayerMailState::Claimed,
            "returning" => PlayerMailState::Returning,
            "returned" => PlayerMailState::Returned,
            _ => anyhow::bail!("玩家信件状态无效"),
        },
    };
    ensure!(mail.sender == mail.offer.character, "寄件人与托管实物不符");
    Ok(mail)
}

fn find(db: &Connection, source: &str) -> Result<Option<PlayerMail>> {
    let mut query = db.prepare(&format!(
        "{SELECT} WHERE source=? AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.player_source=player_mail.source)"
    ))?;
    let mut rows = query.query([source])?;
    rows.next()?.map(decode).transpose()
}

impl Store {
    /// 目标可以离线。仅首次寄件检查收件人是否屏蔽寄件人，已托管资产不受后续屏蔽影响。
    #[allow(clippy::too_many_arguments)]
    pub fn send_player_mail(
        &self,
        sender: u16,
        recipient: u16,
        source: &str,
        offer: StackOffer,
        expires_at: u64,
        now: u64,
        debit: impl FnOnce(&mut Assets, &Role, StackOffer) -> Result<Item>,
    ) -> Result<bool> {
        ensure!(
            !source.trim().is_empty() && !source.chars().any(char::is_control),
            "寄件来源无效"
        );
        ensure!(
            sender != recipient && sender == offer.character && expires_at <= i64::MAX as u64,
            "寄件人、收件人或截止时间无效"
        );
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), sender)?;
            if let Some(mail) = find(tx, source)? {
                ensure!(mail.sender == sender && mail.recipient == recipient && mail.offer == offer
                    && mail.expires_at == expires_at, "同一来源的寄件内容不符");
                if mail.state == PlayerMailState::Pending && now >= mail.expires_at {
                    ensure!(tx.execute(
                        "UPDATE player_mail SET state='returning' WHERE source=? AND state='pending'",
                        [source],
                    )? == 1, "信件到期状态已变化");
                }
                return Ok(false);
            }
            ensure!(!tx.query_row(
                "SELECT EXISTS(SELECT 1 FROM mailbox_letters WHERE sender<>0 AND source=?)",
                [source], |r| r.get::<_,bool>(0))?, "来源已关联信箱");
            ensure!(now < expires_at, "寄件已到期");
            let exists: bool = tx.query_row(
                "SELECT EXISTS(SELECT 1 FROM characters WHERE id=?)", [recipient], |row| row.get(0),
            )?;
            ensure!(exists, "收件角色不存在");
            ensure!(social::read(tx, sender, recipient)?.can_contact, "收件人拒绝接收信件");
            let scope = inventory::AssetScope { now_secs: now, ..self.asset_scope() };
            let item = inventory::escrow_stack(tx, scope, &role, offer, debit)?;
            ensure!(tx.execute(
                "INSERT INTO player_mail(source,sender,recipient,offer,item,expires_at,state)
                 VALUES(?,?,?,?,?,?,'pending')",
                params![source, sender, recipient, serde_json::to_string(&offer)?,
                    serde_json::to_string(&item)?, expires_at],
            )? == 1, "信件托管失败");
            Ok(true)
        })
    }

    pub fn player_mail(&self, character: u16, source: &str, now: u64) -> Result<PlayerMail> {
        self.player_mail_records(character, Some(source), now)?
            .pop()
            .context("玩家信件不存在")
    }

    pub fn my_player_mail(&self, character: u16, now: u64) -> Result<Vec<PlayerMail>> {
        self.player_mail_records(character, None, now)
    }

    fn player_mail_records(
        &self,
        character: u16,
        source: Option<&str>,
        now: u64,
    ) -> Result<Vec<PlayerMail>> {
        let read = |db: &Connection| -> Result<Option<Vec<PlayerMail>>> {
            require_role(db, self.account_id(), character)?;
            let mut query = db.prepare(&format!(
                "{SELECT} WHERE (sender=?1 OR recipient=?1) AND (?2 IS NULL OR source=?2)
                 AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.player_source=player_mail.source)
                 ORDER BY expires_at,source"
            ))?;
            let mut rows = query.query(params![character, source])?;
            let mut records = Vec::new();
            while let Some(row) = rows.next()? {
                let mail = decode(row)?;
                if mail.state == PlayerMailState::Pending && now >= mail.expires_at {
                    return Ok(None);
                }
                records.push(mail);
            }
            Ok(Some(records))
        };
        if let Some(records) = self.snapshot(read)? {
            return Ok(records);
        }
        self.write(|tx| {
            tx.execute(
                "UPDATE player_mail SET state='returning' WHERE (sender=?1 OR recipient=?1)
                 AND (?2 IS NULL OR source=?2) AND state='pending' AND expires_at<=?3
                 AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.player_source=player_mail.source)",
                params![character, source, now],
            )?;
            read(tx)?.context("到期信件未转为待退")
        })
    }

    /// 到期先独立提交，随后重新核实当前受益人。入包失败不能让待退实物重新可收。
    pub fn claim_player_mail(
        &self,
        character: u16,
        source: &str,
        now: u64,
        grant: impl FnOnce(&mut Assets, &Role, Item) -> Result<()>,
    ) -> Result<bool> {
        self.player_mail(character, source, now)?;
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), character)?;
            let mail = find(tx, source)?.context("玩家信件不存在")?;
            let (from, to) = match mail.state {
                PlayerMailState::Pending
                    if character == mail.recipient && now < mail.expires_at =>
                {
                    ("pending", "claimed")
                }
                PlayerMailState::Returning if character == mail.sender => ("returning", "returned"),
                PlayerMailState::Claimed if character == mail.recipient => return Ok(false),
                PlayerMailState::Returned if character == mail.sender => return Ok(false),
                _ => anyhow::bail!("当前角色无权领取该附件"),
            };
            let raw: String = tx.query_row(
                "SELECT item FROM player_mail WHERE source=?",
                [source],
                |row| row.get(0),
            )?;
            let scope = inventory::AssetScope {
                now_secs: now,
                ..self.asset_scope()
            };
            inventory::receive_escrow(tx, scope, &role, mail.offer, &raw, grant)?;
            ensure!(
                tx.execute(
                    "UPDATE player_mail SET state=? WHERE source=? AND state=?",
                    params![to, source, from]
                )? == 1,
                "信件领取状态已变化"
            );
            Ok(true)
        })
    }

    /// 按收件账号将旧无展示信件分批转为待退，邮箱关联原单按整封维护。
    pub fn expire_player_mail(&self, now: u64) -> Result<usize> {
        const BATCH: usize = 128;
        let mut total = 0;
        loop {
            let changed = self.write(|tx| {
                Ok(tx.execute(
                    "UPDATE player_mail SET state='returning' WHERE source IN (
                        SELECT source FROM player_mail
                        WHERE recipient IN (SELECT id FROM characters WHERE account=?1)
                          AND state='pending' AND expires_at<=?2
                          AND NOT EXISTS(SELECT 1 FROM mailbox_parts p WHERE p.player_source=player_mail.source)
                        ORDER BY recipient,expires_at,source LIMIT ?3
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

pub(super) fn require_settled(tx: &Transaction<'_>, character: u16) -> Result<()> {
    let pending: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM player_mail
         WHERE (sender=?1 AND state IN ('pending','returning')) OR (recipient=?1 AND state='pending'))",
        [character],
        |row| row.get(0),
    )?;
    ensure!(!pending, "角色仍有待收或待退的玩家信件");
    Ok(())
}

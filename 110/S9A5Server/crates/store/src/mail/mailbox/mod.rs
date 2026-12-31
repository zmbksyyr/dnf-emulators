//! 信封仅描述收件人、展示和索引。物品的领取与退回状态以原有单据为准。
mod claim;
mod expiry;
mod inbox;
mod post;
pub use inbox::page;
pub use post::{DailyLimit, InsufficientGold, RecipientError};

use crate::{Store, accounts::require_role};
use anyhow::{Result, ensure};
use game::inventory::Item;
use rusqlite::{OptionalExtension, Transaction, params};

/// 明确提供给客户端的投递资料。内部来源不下发，展示时间不替代真实截止秒。
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Draft {
    pub source: String,
    pub sender: u16,
    pub recipient: u16,
    pub sender_code: u32,
    pub sender_name: Vec<u8>,
    pub recipient_name: Vec<u8>,
    pub message: Vec<u8>,
    pub display_time: u32,
    pub expires_at: u64,
    pub postage: u32,
    pub gold: u32,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Gift {
    pub template: u32,
    pub quantity: u32,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub enum Contents {
    Grant(Gift),
    Escrow(Item),
    Gold(u32),
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Attachment {
    pub key: u64,
    pub contents: Contents,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Letter {
    pub(super) id: i64,
    pub key: u64,
    pub sender_code: u32,
    pub sender_name: Vec<u8>,
    pub message: Vec<u8>,
    pub display_time: u32,
    pub attachments: Vec<Attachment>,
    pub text_only: bool,
    pub opened: bool,
    pub saved: bool,
    pub(super) expires_at: u64,
}

/// 客户端选择的是摘要编号。混寄金币跟随第一件未领物品，不能用隐藏金币编号单独领取。
impl Letter {
    pub fn claims(&self) -> impl Iterator<Item = (&Attachment, Option<&Attachment>)> {
        let gold = self
            .attachments
            .iter()
            .find(|part| matches!(&part.contents, Contents::Gold(_)));
        let mixed = gold.is_some() && self.attachments.len() > 1;
        self.attachments
            .iter()
            .filter(move |p| !mixed || !matches!(&p.contents, Contents::Gold(_)))
            .enumerate()
            .map(move |(i, part)| (part, if i == 0 && mixed { gold } else { None }))
    }

    pub(super) fn valid_at(&self, now: u64) -> bool {
        self.key & 2 != 0 || self.expires_at > now
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Change {
    Remove,
    Read,
    Save,
}

// 首件保留业务来源。后续内部行包含控制字符，正式单件投递接口不接受此类来源。
fn part_source(draft: &Draft, letter: i64, index: usize) -> String {
    if index == 0 {
        draft.source.clone()
    } else {
        format!("mail\t{letter}\t{index}")
    }
}

fn reserve(tx: &Transaction<'_>, draft: &Draft, now: u64) -> Result<(i64, bool)> {
    let d = draft;
    ensure!(
        (1..=128).contains(&d.source.len())
            && !d
                .source
                .chars()
                .any(|c| c.is_control() || c.is_whitespace())
            && d.recipient > 0
            && d.sender != d.recipient
            && (1..=255).contains(&d.sender_name.len())
            && d.recipient_name.len() <= 255
            && (d.sender == 0 || !d.recipient_name.is_empty())
            && d.message.len() <= u16::MAX as usize
            && [&d.sender_name, &d.recipient_name, &d.message]
                .iter()
                .all(|s| !s.contains(&0))
            && d.gold <= i32::MAX as u32
            && d.expires_at <= i64::MAX as u64,
        "信件来源、收发人或展示字段无效"
    );
    let old = tx
        .query_row(
            "SELECT id, sender_code=?4 AND sender_name=?5 AND recipient_name=?6 AND message=?7
             AND display_time=?8 AND expires_at=?9 AND postage=?10
             AND coalesce((SELECT gold FROM mailbox_parts WHERE letter=l.id AND gold>0),0)=?11
         FROM mailbox_letters l WHERE sender=?1 AND recipient=?2 AND source=?3",
            params![
                d.sender,
                d.recipient,
                d.source,
                d.sender_code,
                d.sender_name,
                d.recipient_name,
                d.message,
                d.display_time,
                d.expires_at,
                d.postage,
                d.gold
            ],
            |row| Ok((row.get(0)?, row.get::<_, bool>(1)?)),
        )
        .optional()?;
    if let Some((id, same)) = old {
        ensure!(same, "同一来源信件的展示资料、金额或期限变化");
        return Ok((id, false));
    }
    ensure!(now < d.expires_at, "信件已到期");
    tx.execute(
        "INSERT INTO mailbox_letters(sender,recipient,source,sender_code,sender_name,recipient_name,
         message,display_time,expires_at,postage,business_day) VALUES(?,?,?,?,?,?,?,?,?,?,?)",
        params![d.sender,d.recipient,d.source,d.sender_code,d.sender_name,d.recipient_name,
            d.message,d.display_time,d.expires_at,d.postage,game::shops::PurchasePeriod::Daily.starts_at(now)],
    )?;
    let id = tx.last_insert_rowid();
    if d.gold > 0 {
        tx.execute(
            "INSERT INTO mailbox_parts(letter,gold,gold_state) VALUES(?,?,'pending')",
            params![id, d.gold],
        )?;
    }
    Ok((id, true))
}

impl Store {
    /// 仅供服务端投递，收件角色和所有附件在同一事务中确认。
    pub fn deliver_letter(&self, draft: &Draft, gifts: &[Gift], now: u64) -> Result<bool> {
        self.deliver_letter_checked(draft, gifts, now, |_| Ok(()))
    }

    pub fn deliver_letter_checked(
        &self,
        draft: &Draft,
        gifts: &[Gift],
        now: u64,
        check: impl FnOnce(&[Letter]) -> Result<()>,
    ) -> Result<bool> {
        ensure!(
            draft.sender == 0
                && draft.postage == 0
                && draft.recipient_name.is_empty()
                && (!gifts.is_empty() || draft.gold > 0 || !draft.message.is_empty())
                && gifts.len() <= u8::MAX as usize,
            "系统信件身份或附件数无效"
        );
        self.write(|tx| {
            let to = draft.recipient;
            require_role(tx, self.account_id(), to)?;
            let (id, fresh) = reserve(tx,draft,now)?;
            if !fresh {
                let mut rows = tx.prepare(
                    "SELECT m.template,m.quantity FROM mailbox_parts p JOIN system_mail m
                     ON m.character_id=p.system_owner AND m.source=p.system_source
                     WHERE p.letter=? ORDER BY p.id")?;
                let old = rows.query_map([id], |r| Ok(Gift {template:r.get(0)?, quantity:r.get(1)?}))?
                    .collect::<rusqlite::Result<Vec<_>>>()?;
                ensure!(old == gifts, "同一来源系统附件变化");
                inbox::expire(tx, to, now)?;
                return Ok(false);
            }
            ensure!(super::find(tx,self.account_id(),to,&draft.source)?.is_none(),
                "已存在相同来源的旧信件");
            for (i,gift) in gifts.iter().enumerate() {
                let source = part_source(draft,id,i);
                tx.execute("INSERT INTO system_mail(character_id,source,template,quantity,expires_at,state)
                    VALUES(?,?,?,?,?,'pending')",
                    params![to,source,gift.template,gift.quantity,draft.expires_at])?;
                tx.execute("INSERT INTO mailbox_parts(letter,system_owner,system_source) VALUES(?,?,?)",
                    params![id,to,source])?;
            }
            inbox::capacity(tx,to,now)?;
            check(&inbox::list(tx,to)?)?;
            Ok(true)
        })
    }
}

pub(super) fn guard_deletion(tx: &Transaction<'_>, who: u16, now: u64) -> Result<()> {
    inbox::expire(tx, who, now)?;
    let pending: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM mailbox_letters l JOIN mailbox_parts p ON l.id=p.letter
         WHERE (l.recipient=?1 AND p.gold_state='pending')
         OR (l.sender=?1 AND p.gold_state IN ('pending','returning')))",
        [who],
        |r| r.get(0),
    )?;
    ensure!(!pending, "角色仍有待收或待退的信件金币");
    Ok(())
}

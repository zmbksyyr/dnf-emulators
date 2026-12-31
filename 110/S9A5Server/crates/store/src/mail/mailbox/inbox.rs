use super::{Attachment, Contents, Gift, Letter};
use crate::{Store, accounts::require_role};
use anyhow::{Context, Result, ensure};
use rusqlite::{Connection, Transaction, params};

/// 到期与拒领分开提交。时钟回拨不能恢复已经退回或失效的附件。
pub(super) fn expire(tx: &Transaction<'_>, who: u16, now: u64) -> Result<()> {
    let now = now.min(i64::MAX as u64);
    let mut due = tx.prepare(
        "SELECT id FROM mailbox_letters WHERE (recipient=?1 OR sender=?1)
         AND hidden=0 AND expires_at<=?2",
    )?;
    let ids = due
        .query_map(params![who, now], |r| r.get(0))?
        .collect::<rusqlite::Result<Vec<i64>>>()?;
    for id in ids {
        super::expiry::expire_letter(tx, id, now)?;
    }
    Ok(())
}

/// 为寄件人保留所有仍可能退回的物品和金币空间。已领完的寄件不再占预留。
/// 兼容收件箱采用 100 封、255 个摘要位置，并检查全部可见内容的编码字节预算。
pub(super) fn capacity(tx: &Transaction<'_>, who: u16, now: u64) -> Result<()> {
    expire(tx, who, now)?;
    let (count,rows,bytes):(usize,usize,usize)=tx.query_row(
        "WITH active AS (
          SELECT l.id, length(CASE WHEN l.sender=?1 THEN l.recipient_name ELSE l.sender_name END) AS name,
                 length(l.message) AS body,
                 sum(CASE WHEN p.gold=0 AND coalesce(m.state,s.state) IN ('pending','returning')
                          THEN 1 ELSE 0 END) AS items,
                 max(CASE WHEN p.gold_state IN ('pending','returning') THEN 1 ELSE 0 END) AS coins
          FROM mailbox_letters l LEFT JOIN mailbox_parts p ON l.id=p.letter
          LEFT JOIN player_mail m ON m.source=p.player_source
          LEFT JOIN system_mail s ON s.character_id=p.system_owner AND s.source=p.system_source
          WHERE (l.recipient=?1 AND l.hidden=0) OR (l.sender=?1 AND l.return_hidden=0 AND
                 (m.state IN ('pending','returning','returned') OR p.gold_state IN ('pending','returning','returned')))
          GROUP BY l.id)
         SELECT count(*),coalesce(sum(max(1,items)),0),
                6+coalesce(sum(27+name+body+max(coins,items)*(256+name)),0) FROM active",
        [who],|r|Ok((r.get(0)?,r.get(1)?,r.get(2)?)))?;
    ensure!(
        count <= 100 && rows <= 255 && bytes <= (1 << 20) - 16,
        "收件箱或退件预留容量不足"
    );
    Ok(())
}

/// 当前列按投递序倒排。普通栏先开放最早的二十封，收藏栏独立保留。
pub fn page(letters: &[Letter]) -> Vec<&Letter> {
    let mut ordinary = letters
        .iter()
        .filter(|l| !l.saved)
        .rev()
        .take(20)
        .collect::<Vec<_>>();
    ordinary.reverse();
    ordinary.extend(letters.iter().filter(|l| l.saved));
    ordinary
}

// 有附件的详情沿用首件编号，领取后仍保留首件关联。纯文本、退件使用不同的编号范围。
pub(super) fn list(db: &Connection, who: u16) -> Result<Vec<Letter>> {
    let mut query = db.prepare(
        "SELECT l.id,l.sender,l.recipient,l.sender_code,l.sender_name,l.recipient_name,l.message,
             l.display_time,CASE WHEN l.sender=?1 THEN l.return_opened ELSE l.opened END,p.id,p.gold,coalesce(s.state,m.state,p.gold_state),
             s.template,s.quantity,m.item,s.character_id,m.sender,m.recipient,m.offer,
             CASE WHEN l.sender=?1 THEN l.return_saved ELSE l.saved END, l.expires_at
         FROM mailbox_letters l
         LEFT JOIN mailbox_parts p ON p.letter=l.id
         LEFT JOIN system_mail s ON s.character_id=p.system_owner AND s.source=p.system_source
         LEFT JOIN player_mail m ON m.source=p.player_source
         WHERE (l.recipient=?1 AND l.hidden=0) OR (l.sender=?1 AND l.return_hidden=0
             AND (m.state IN ('returning','returned') OR p.gold_state IN ('returning','returned')))
         ORDER BY l.id DESC,p.id")?;
    let mut rows = query.query([who])?;
    let mut result: Vec<Letter> = Vec::new();
    while let Some(r) = rows.next()? {
        let sender: u16 = r.get(1)?;
        let recipient: u16 = r.get(2)?;
        let back = sender == who;
        let side = if back { 2 } else { 0 };
        let row_id: i64 = r.get(0)?;
        let part: Option<u64> = r.get(9)?;
        if result.last().is_none_or(|l| l.id != row_id) {
            let key = part.map_or((row_id as u64) * 4, |id| id * 4 + 1) + side;
            result.push(Letter {
                id: row_id,
                key,
                sender_code: if back {
                    u32::from(recipient)
                } else {
                    r.get(3)?
                },
                sender_name: r.get(if back { 5 } else { 4 })?,
                message: r.get(6)?,
                display_time: r.get(7)?,
                attachments: Vec::new(),
                text_only: part.is_none(),
                opened: r.get(8)?,
                saved: r.get(19)?,
                expires_at: r.get(20)?,
            });
        }
        let Some(id) = part else { continue };
        let state: String = r.get(11)?;
        match (back, state.as_str()) {
            (false, "pending") | (true, "returning") => {}
            (false, "claimed") | (true, "returned") => continue,
            _ => anyhow::bail!("信箱托管状态与当前收件人不符"),
        }
        let gold: u32 = r.get(10)?;
        let contents = if gold != 0 {
            Contents::Gold(gold)
        } else if sender == 0 {
            ensure!(r.get::<_, u16>(15)? == recipient, "系统信件收件人不符");
            Contents::Grant(Gift {
                template: r.get(12)?,
                quantity: r.get(13)?,
            })
        } else {
            ensure!(
                (r.get::<_, u16>(16)?, r.get::<_, u16>(17)?) == (sender, recipient),
                "玩家信件收发人不符"
            );
            let offer: game::inventory::StackOffer =
                serde_json::from_str(&r.get::<_, String>(18)?)?;
            ensure!(offer.character == sender, "玩家实物与寄件人不符");
            Contents::Escrow(crate::inventory::checked_escrow(
                offer,
                &r.get::<_, String>(14)?,
            )?)
        };
        result
            .last_mut()
            .context("附件缺少信件")?
            .attachments
            .push(Attachment {
                key: id * 4 + side + 1,
                contents,
            });
    }
    Ok(result)
}

impl Store {
    pub(super) fn settle_mailbox(&self, who: u16, now: u64) -> Result<()> {
        let due = self.snapshot(|db| {
            require_role(db, self.account_id(), who)?;
            Ok(db.query_row(
                "SELECT EXISTS(SELECT 1 FROM mailbox_letters WHERE (recipient=?1 OR sender=?1)
                 AND hidden=0 AND expires_at<=?2)",
                params![who, now.min(i64::MAX as u64)],
                |row| row.get::<_, bool>(0),
            )?)
        })?;
        if due {
            self.write(|tx| {
                require_role(tx, self.account_id(), who)?;
                expire(tx, who, now)
            })?;
        }
        Ok(())
    }

    pub fn mailbox(&self, who: u16, now: u64) -> Result<Vec<Letter>> {
        self.settle_mailbox(who, now)?;
        self.snapshot(|db| {
            require_role(db, self.account_id(), who)?;
            list(db, who)
        })
    }

    /// 无显式阅读命令的收件视图仅将此次成功打开的纯文字信置为已读。
    pub fn open_mailbox<T>(
        &self,
        who: u16,
        now: u64,
        mark_text: bool,
        project: impl FnOnce(&[Letter], bool) -> Result<T>,
    ) -> Result<T> {
        if !mark_text {
            return project(&self.mailbox(who, now)?, false);
        }
        self.settle_mailbox(who, now)?;
        self.write(|tx| {
            require_role(tx, self.account_id(), who)?;
            let letters = list(tx, who)?;
            let mut changed = false;
            for letter in page(&letters)
                .into_iter()
                .filter(|l| l.text_only && !l.opened)
            {
                ensure!(letter.valid_at(now), "邮件已到期");
                super::claim::update(tx, who, letter, super::Change::Read)?;
                changed = true;
            }
            if changed {
                project(&list(tx, who)?, true)
            } else {
                project(&letters, false)
            }
        })
    }
    /// 在当前角色订阅或收到新信后排定下一次到期检查。无到期项时不轮询。
    pub fn next_mailbox_expiry(&self, who: u16) -> Result<Option<u64>> {
        self.snapshot(|db| {
            require_role(db,self.account_id(),who)?;
            Ok(db.query_row(
                "SELECT min(expires_at) FROM mailbox_letters l WHERE hidden=0 AND
                   (recipient=?1 OR (sender=?1 AND EXISTS (
                        SELECT 1 FROM mailbox_parts p LEFT JOIN player_mail m ON p.player_source=m.source
                        WHERE p.letter=l.id AND coalesce(m.state,p.gold_state)='pending')))",
                [who],|r|r.get(0))?)
        })
    }

    /// 入城提醒只统计本人信件，不解析托管物品或正文。
    pub fn mailbox_count(&self, who: u16, now: u64, unread: bool) -> Result<usize> {
        self.settle_mailbox(who, now)?;
        self.snapshot(|db| {
            require_role(db,self.account_id(),who)?;
            Ok(db.query_row(
                "SELECT count(*) FROM mailbox_letters l WHERE
                  (recipient=?1 AND hidden=0 AND (
                    (opened=0 AND (?2 OR NOT EXISTS(SELECT 1 FROM mailbox_parts WHERE letter=l.id)))
                    OR (NOT ?2 AND EXISTS(SELECT 1 FROM mailbox_parts p
                       LEFT JOIN system_mail s ON s.character_id=p.system_owner AND s.source=p.system_source
                       LEFT JOIN player_mail m ON m.source=p.player_source
                       WHERE p.letter=l.id AND coalesce(s.state,m.state,p.gold_state)='pending'))))
                  OR (sender=?1 AND return_hidden=0 AND (NOT ?2 OR return_opened=0)
                       AND EXISTS(SELECT 1 FROM mailbox_parts p LEFT JOIN player_mail m ON p.player_source=m.source
                           WHERE p.letter=l.id AND coalesce(m.state,p.gold_state)='returning'))",
                params![who,unread],|r|r.get(0))?)
        })
    }
}

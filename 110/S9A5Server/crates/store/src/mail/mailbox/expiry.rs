//! 已关联信封按整封到期。旧无展示单据仍由原维护接口统计。
use crate::Store;
use anyhow::Result;
use rusqlite::{Transaction, params};

/// 同一事务内隐藏原收件详情，并终结系统附件或将玩家未领资产转为待退。
/// 每封只计一次；已领取、已退回及原隐藏详情不再改变。
pub(super) fn expire_letter(tx: &Transaction<'_>, id: i64, now: u64) -> Result<usize> {
    let now = now.min(i64::MAX as u64);
    let changed = tx.execute(
        "UPDATE mailbox_letters SET hidden=1 WHERE id=? AND hidden=0 AND expires_at<=?",
        params![id, now],
    )?;
    if changed == 0 {
        return Ok(0);
    }
    tx.execute(
        "UPDATE system_mail SET state='expired' WHERE state='pending'
         AND (character_id,source) IN (SELECT system_owner,system_source FROM mailbox_parts WHERE letter=?)",
        [id],
    )?;
    tx.execute(
        "UPDATE player_mail SET state='returning' WHERE state='pending'
         AND source IN (SELECT player_source FROM mailbox_parts WHERE letter=?)",
        [id],
    )?;
    tx.execute(
        "UPDATE mailbox_parts SET gold_state=CASE WHEN
         (SELECT sender FROM mailbox_letters WHERE id=letter)=0 THEN 'expired' ELSE 'returning' END
         WHERE letter=? AND gold_state='pending'",
        [id],
    )?;
    Ok(changed)
}

impl Store {
    /// 对绑定账号可见的到期信件按整封分批提交，发送或接收任一侧均可结清到期。
    /// 返回新隐藏的信封数，原无展示系统/玩家附件计数保持独立。
    pub fn expire_mailbox(&self, now: u64) -> Result<usize> {
        const BATCH: usize = 128;
        let mut total = 0;
        loop {
            let changed = self.write(|tx| {
                let ids = tx
                    .prepare(
                        "SELECT id FROM mailbox_letters WHERE hidden=0 AND expires_at<=?2
                     AND (sender IN (SELECT id FROM characters WHERE account=?1)
                     OR recipient IN (SELECT id FROM characters WHERE account=?1))
                     ORDER BY expires_at,id LIMIT ?3",
                    )?
                    .query_map(
                        params![self.account_id().0, now.min(i64::MAX as u64), BATCH],
                        |row| row.get::<_, i64>(0),
                    )?
                    .collect::<rusqlite::Result<Vec<_>>>()?;
                let mut changed = 0;
                for id in ids {
                    changed += expire_letter(tx, id, now)?;
                }
                Ok(changed)
            })?;
            total += changed;
            if changed < BATCH {
                return Ok(total);
            }
        }
    }
}

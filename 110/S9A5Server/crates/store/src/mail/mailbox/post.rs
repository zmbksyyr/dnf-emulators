//! 玩家整信寄件一次提交，原托管单仍独立记录每件实物。
use super::{Draft, Letter, part_source, reserve};
use crate::{Store, StoreError, accounts::require_role, characters, inventory, social};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    accounts::AccountId,
    inventory::{Assets, BAG_EQUIPMENT_PAGE, Item, Position, StackOffer, TradeLockState},
    shops::PurchasePeriod,
};
use rusqlite::{Connection, OptionalExtension, params};
use std::collections::BTreeSet;
use std::fmt;

#[derive(Debug)]
pub enum RecipientError {
    Missing,
    SelfSend,
    Ambiguous,
    Blocked,
    Invalid,
}

impl fmt::Display for RecipientError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Missing => "收件角色不存在",
            Self::SelfSend => "不能寄件给本人",
            Self::Ambiguous => "收件角色名字不唯一",
            Self::Blocked => "收件人拒绝接收信件",
            Self::Invalid => "收件角色或名字无效",
        })
    }
}

impl std::error::Error for RecipientError {}

#[derive(Debug)]
pub struct InsufficientGold;

impl fmt::Display for InsufficientGold {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("金币余额不足以支付附件金币和邮费")
    }
}

impl std::error::Error for InsufficientGold {}

#[derive(Debug)]
pub struct DailyLimit;

impl fmt::Display for DailyLimit {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("寄件金币超出当日限额或业务日早于原记录")
    }
}

impl std::error::Error for DailyLimit {}

// reserve 已写入本次信封及独立金币份额；首次投递含当次金额核对限额，
// 领取、退回及隐藏不删除原收据，所以这些状态不影响已经寄出的额度。
fn check_daily_gold(db: &Connection, role: &Role, now: u64, gold: u32) -> Result<()> {
    let day = PurchasePeriod::Daily.starts_at(now);
    let newest: i64 = db.query_row(
        "SELECT max(business_day) FROM mailbox_letters WHERE sender=?",
        [role.id],
        |row| row.get(0),
    )?;
    if day < newest {
        ensure!(gold == 0, DailyLimit);
        return Ok(());
    }
    let sent: i64 = db.query_row(
        "SELECT coalesce(sum(p.gold),0) FROM mailbox_letters l JOIN mailbox_parts p ON p.letter=l.id
         WHERE l.sender=? AND l.business_day=? AND p.gold>0",
        params![role.id, day], |row| row.get(0),
    )?;
    let level = i64::from(role.level);
    ensure!(sent <= 10_000 * level * level, DailyLimit);
    Ok(())
}

fn exact_recipient(db: &Connection, sender: u16, name: &str) -> Result<Role> {
    ensure!(
        !name.is_empty() && !name.chars().any(char::is_control),
        RecipientError::Invalid
    );
    let mut query = db.prepare(
        "SELECT id,account FROM characters WHERE json_extract(state,'$.name')=? COLLATE BINARY LIMIT 2",
    )?;
    let mut rows = query.query([name])?;
    let row = rows.next()?.ok_or(RecipientError::Missing)?;
    let id: u16 = row.get(0)?;
    let account = AccountId(row.get(1)?);
    ensure!(rows.next()?.is_none(), RecipientError::Ambiguous);
    ensure!(id != sender, RecipientError::SelfSend);
    let role = characters::load_role(db, account, id)?;
    ensure!(role.name == name, RecipientError::Invalid);
    ensure!(
        social::read(db, sender, id)?.can_contact,
        RecipientError::Blocked
    );
    Ok(role)
}

impl Store {
    /// 同库的名字必须唯一且精确匹配。查找结果不代替寄件时的角色与屏蔽复核。
    pub fn mail_recipient(&self, sender: u16, name: &str) -> Result<Role> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), sender)?;
            exact_recipient(db, sender, name)
        })
    }

    /// 物品报价、金币、明确邮费、信封及全部托管行属于同一次写事务。
    /// 资产回调与下发预检只操作候选，不重入仓储。相同来源仅首次执行。
    pub fn post_player_letter(
        &self,
        draft: &Draft,
        revision: i64,
        offers: &[StackOffer],
        now: u64,
        debit: impl FnMut(&mut Assets, StackOffer) -> Result<Item>,
        project: impl FnOnce(&Role, &Role, &Assets, &Assets) -> Result<()>,
    ) -> Result<bool> {
        self.post_player_letter_checked(draft, revision, offers, now, debit, project, |_| Ok(()))
    }

    /// 实际寄件还需预检收件方的全部信件投影，失败即撤销信封和扣款。
    #[allow(clippy::too_many_arguments)]
    pub fn post_player_letter_checked(
        &self,
        draft: &Draft,
        revision: i64,
        offers: &[StackOffer],
        now: u64,
        mut debit: impl FnMut(&mut Assets, StackOffer) -> Result<Item>,
        project: impl FnOnce(&Role, &Role, &Assets, &Assets) -> Result<()>,
        check: impl FnOnce(&[Letter]) -> Result<()>,
    ) -> Result<bool> {
        ensure!(draft.recipient > 0, RecipientError::Invalid);
        ensure!(draft.sender != draft.recipient, RecipientError::SelfSend);
        ensure!(
            draft.sender > 0
                && revision >= 0
                && offers.len() <= 10
                && (!offers.is_empty() || draft.gold > 0 || !draft.message.is_empty()),
            "玩家信件身份或附件数量无效"
        );
        let mut slots = BTreeSet::new();
        ensure!(
            offers.iter().all(|offer| offer.character == draft.sender
                && offer.revision == revision
                && offer.origin_character > 0
                && offer.id > 0
                && offer.template > 0
                && (1..=offer.stack).contains(&offer.quantity)
                && slots.insert(offer.slot)),
            "信件实物报价归属、版本、数量或槽位无效"
        );
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), draft.sender)?;
            let (letter, fresh) = reserve(tx, draft, now)?;
            if !fresh {
                let mut query = tx.prepare(
                    "SELECT m.source,m.sender,m.recipient,m.offer,m.expires_at FROM mailbox_parts p
                     LEFT JOIN player_mail m ON m.source=p.player_source WHERE p.letter=? AND p.gold=0 ORDER BY p.id",
                )?;
                let mut rows = query.query([letter])?;
                for (index, offer) in offers.iter().enumerate() {
                    let row = rows.next()?.context("同一来源玩家信件缺少原附件")?;
                    ensure!(row.get::<_, String>(0)? == part_source(draft, letter, index)
                        && row.get::<_, u16>(1)? == draft.sender && row.get::<_, u16>(2)? == draft.recipient
                        && serde_json::from_str::<StackOffer>(&row.get::<_, String>(3)?)? == *offer
                        && row.get::<_, u64>(4)? == draft.expires_at, "同一来源玩家信件的原物报价变化");
                }
                ensure!(rows.next()?.is_none(), "同一来源玩家信件的附件数量变化");
                super::inbox::expire(tx, draft.sender, now)?;
                return Ok(false);
            }
            let name: String = tx.query_row("SELECT json_extract(state,'$.name') FROM characters WHERE id=?",
                [draft.recipient], |row| row.get(0))
                .optional()?.ok_or(RecipientError::Missing)?;
            let recipient = exact_recipient(tx, draft.sender, &name)?;
            ensure!(recipient.id == draft.recipient, RecipientError::Invalid);
            let collision: bool = tx.query_row("SELECT EXISTS(SELECT 1 FROM player_mail WHERE source=?)",
                [&draft.source], |row| row.get(0))?;
            ensure!(!collision, "已存在相同来源的旧玩家信件");
            check_daily_gold(tx, &role, now, draft.gold)?;

            let scope = inventory::AssetScope { now_secs: now, ..self.asset_scope() };
            let before = inventory::load(tx, scope, draft.sender)?;
            ensure!(before.revision == revision, StoreError::AssetRevisionConflict);
            let payment = i64::from(draft.postage) + i64::from(draft.gold);
            ensure!(before.gold >= payment, InsufficientGold);
            for offer in offers {
                let position = Position::bag(offer.slot)?;
                let original = before.items.iter().find(|item| item.position == position)
                    .context("信件报价槽为空")?;
                ensure!(original.identity() == (offer.origin_character, offer.id)
                    && original.template == offer.template && original.quantity == offer.stack,
                    "信件原物报价已变化");
            }
            let mut after = before.clone();
            let mut escrow = Vec::with_capacity(offers.len());
            for (index, &offer) in offers.iter().enumerate() {
                let mut previous = after.clone();
                let item = debit(&mut after, offer)?;
                if offer.slot < BAG_EQUIPMENT_PAGE {
                    // 装备只能整件移出。除到期的保护标记外，必须逐项保留原件。
                    let position = Position::bag(offer.slot)?;
                    let index = previous.items.iter().position(|i| i.position == position)
                        .context("寄件装备原槽为空")?;
                    let mut original = previous.items.remove(index);
                    ensure!(offer.stack == 1 && original.metadata.is_null() && !original.sort_locked
                        && original.trade_lock(now) == TradeLockState::Unlocked, "寄件装备不可托管");
                    original.trade_lock_until = None;
                    ensure!(item == original && previous == after, "托管装备或剩余背包与原件不符");
                } else {
                    inventory::verify_escrow(&previous, &after, offer, &item)?;
                }
                escrow.push((part_source(draft, letter, index), offer, item));
            }
            after.gold -= payment;
            project(&role, &recipient, &before, &after)?;
            inventory::save(tx, scope, draft.sender, before, after)?;
            for (source, offer, item) in escrow {
                ensure!(tx.execute(
                    "INSERT INTO player_mail(source,sender,recipient,offer,item,expires_at,state) VALUES(?,?,?,?,?,?,'pending')",
                    params![source, draft.sender, draft.recipient, serde_json::to_string(&offer)?,
                        serde_json::to_string(&item)?, draft.expires_at],
                )? == 1, "信件托管失败");
                ensure!(tx.execute("INSERT INTO mailbox_parts(letter,player_source) VALUES(?,?)",
                    params![letter, source])? == 1, "信件附件索引失败");
            }
            super::inbox::capacity(tx,draft.recipient,now)?;
            super::inbox::capacity(tx,draft.sender,now)?;
            check(&super::inbox::list(tx, draft.recipient)?)?;
            Ok(true)
        })
    }
}

mod catalog;
mod read;

pub use catalog::AuctionSale;

use crate::{Store, accounts::require_role, characters, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{Assets, Item, StackOffer},
};
pub(crate) use read::require_settled;
use read::{expire_if_due, find};
use rusqlite::params;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum AuctionState {
    Open,
    Sold,
    Cancelled,
    Expired,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Auction {
    pub source: String,
    pub offer: StackOffer,
    pub total: u32,
    pub expires_at: u64,
    pub state: AuctionState,
    pub buyer: Option<u16>,
    pub item_claimed: bool,
    pub gold_claimed: bool,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub enum AuctionClaim {
    Item(Item),
    Gold(u32),
}

impl Store {
    /// 服务端来源唯一标识一笔整单报价。相同请求重试返回 false，绝不再次扣物。
    /// 资产回调在写事务内运行，按调用方给出的同一服务端秒数预检，不得重入仓储。
    #[allow(clippy::too_many_arguments)]
    pub fn list_auction(
        &self,
        seller: u16,
        source: &str,
        offer: StackOffer,
        total: u32,
        expires_at: u64,
        now: u64,
        debit: impl FnOnce(&mut Assets, &Role, StackOffer) -> Result<Item>,
    ) -> Result<bool> {
        ensure!(
            !source.trim().is_empty() && !source.chars().any(char::is_control),
            "拍卖单来源无效"
        );
        ensure!(
            offer.character == seller && total > 0 && expires_at <= i64::MAX as u64,
            "拍卖报价无效"
        );
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), seller)?;
            if let Some(old) = find(tx, source)? {
                expire_if_due(tx, &old, now)?;
                return Ok((old.offer == offer
                    && old.total == total
                    && old.expires_at == expires_at)
                    .then_some(false));
            }
            ensure!(now < expires_at, "拍卖截止时间无效");
            let scope = inventory::AssetScope {
                now_secs: now,
                ..self.asset_scope()
            };
            let item = inventory::escrow_stack(tx, scope, &role, offer, debit)?;
            ensure!(
                tx.execute(
                    "INSERT INTO auction_orders(source,seller,offer,item,total,expires_at,state)
                     VALUES(?,?,?,?,?,?,'open')",
                    params![
                        source,
                        seller,
                        serde_json::to_string(&offer)?,
                        serde_json::to_string(&item)?,
                        total,
                        expires_at
                    ],
                )? == 1,
                "拍卖托管失败"
            );
            Ok(Some(true))
        })?
        .context("同一拍卖单的报价不符")
    }

    /// 余额、买方实物应收和卖方金币应收同时生效，领取无需另一方在线。
    pub fn buy_auction(
        &self,
        buyer: u16,
        source: &str,
        total: u32,
        now: u64,
        pay: impl FnOnce(&mut Assets, &Role, StackOffer, u32) -> Result<()>,
    ) -> Result<bool> {
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), buyer)?;
            let order = find(tx, source)?.context("拍卖单不存在")?;
            if expire_if_due(tx, &order, now)? {
                return Ok(None);
            }
            ensure!(order.total == total, "拍卖总价已变化");
            if order.state == AuctionState::Sold && order.buyer == Some(buyer) {
                return Ok(Some(false));
            }
            ensure!(order.state == AuctionState::Open, "拍卖单已结束");
            let seller_account: u16 = tx.query_row(
                "SELECT account FROM characters WHERE id=?",
                [order.offer.character],
                |row| row.get(0),
            )?;
            ensure!(
                seller_account != self.account_id().0,
                "不可购买同账号的拍卖单"
            );
            let scope = inventory::AssetScope {
                now_secs: now,
                ..self.asset_scope()
            };
            let before = inventory::load(tx, scope, buyer)?;
            let mut after = before.clone();
            pay(&mut after, &role, order.offer, total)?;
            ensure!(
                after.gold >= 0
                    && before.gold.checked_sub(i64::from(total)) == Some(after.gold)
                    && after.items == before.items,
                "拍卖扣款不符"
            );
            inventory::save(tx, scope, buyer, before, after)?;
            ensure!(
                tx.execute(
                    "UPDATE auction_orders SET state='sold',buyer=?1,sold_at=?2
                     WHERE source=?3 AND state='open' AND expires_at>?2",
                    params![buyer, now, source],
                )? == 1,
                "拍卖单成交状态已变化"
            );
            Ok(Some(true))
        })?
        .context("拍卖单已到期")
    }

    pub fn cancel_auction(&self, seller: u16, source: &str, now: u64) -> Result<bool> {
        self.write(|tx| {
            require_role(tx, self.account_id(), seller)?;
            let order = find(tx, source)?.context("拍卖单不存在")?;
            ensure!(order.offer.character == seller, "只能撤回本人的拍卖单");
            if expire_if_due(tx, &order, now)? {
                return Ok(None);
            }
            if order.state == AuctionState::Cancelled {
                return Ok(Some(false));
            }
            ensure!(
                tx.execute(
                    "UPDATE auction_orders SET state='cancelled'
                     WHERE source=? AND seller=? AND state='open' AND expires_at>?",
                    params![source, seller, now],
                )? == 1,
                "拍卖单已结束"
            );
            Ok(Some(true))
        })?
        .context("拍卖单已到期")
    }

    /// 先独立确认到期。即使本次入包失败或时钟回拨，原单也不会重新开放。
    pub fn claim_auction(
        &self,
        character: u16,
        source: &str,
        now: u64,
        grant: impl FnOnce(&mut Assets, &Role, AuctionClaim) -> Result<()>,
    ) -> Result<bool> {
        let order = self.auction(character, source, now)?;
        ensure!(order.state != AuctionState::Open, "拍卖单尚未结束");
        self.write(|tx| {
            let role = characters::load_role(tx, self.account_id(), character)?;
            let order = find(tx, source)?.context("拍卖单不存在")?;
            let gold = order.state == AuctionState::Sold && order.offer.character == character;
            ensure!(
                gold || (order.state != AuctionState::Open
                    && order.buyer.unwrap_or(order.offer.character) == character),
                "没有可领取的拍卖资产"
            );
            let claimed = if gold {
                order.gold_claimed
            } else {
                order.item_claimed
            };
            if claimed {
                return Ok(false);
            }
            let scope = inventory::AssetScope {
                now_secs: now,
                ..self.asset_scope()
            };
            let sql = if gold {
                let before = inventory::load(tx, scope, character)?;
                let mut after = before.clone();
                grant(&mut after, &role, AuctionClaim::Gold(order.total))?;
                ensure!(
                    before.gold.checked_add(i64::from(order.total)) == Some(after.gold)
                        && after.items == before.items,
                    "拍卖金币到账不符"
                );
                inventory::save(tx, scope, character, before, after)?;
                "UPDATE auction_orders SET gold_claimed=1 WHERE source=? AND gold_claimed=0"
            } else {
                let raw: String = tx.query_row(
                    "SELECT item FROM auction_orders WHERE source=?",
                    [source],
                    |row| row.get(0),
                )?;
                inventory::receive_escrow(
                    tx,
                    scope,
                    &role,
                    order.offer,
                    &raw,
                    |assets, role, item| grant(assets, role, AuctionClaim::Item(item)),
                )?;
                "UPDATE auction_orders SET item_claimed=1 WHERE source=? AND item_claimed=0"
            };
            ensure!(tx.execute(sql, [source])? == 1, "拍卖领取状态已变化");
            Ok(true)
        })
    }
}

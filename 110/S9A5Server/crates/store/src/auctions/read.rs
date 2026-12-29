use super::{Auction, AuctionState};
use crate::{Store, accounts::require_role};
use anyhow::{Context, Result, ensure};
use rusqlite::{Connection, Row, Transaction, params};

const SELECT: &str = "SELECT source,seller,offer,total,expires_at,state,buyer,item_claimed,gold_claimed FROM auction_orders";

fn decode(row: &Row<'_>) -> Result<Auction> {
    let order = Auction {
        source: row.get(0)?,
        offer: serde_json::from_str(&row.get::<_, String>(2)?)?,
        total: row.get(3)?,
        expires_at: row.get(4)?,
        state: match row.get::<_, String>(5)?.as_str() {
            "open" => AuctionState::Open,
            "sold" => AuctionState::Sold,
            "cancelled" => AuctionState::Cancelled,
            "expired" => AuctionState::Expired,
            _ => anyhow::bail!("拍卖单状态无效"),
        },
        buyer: row.get(6)?,
        item_claimed: row.get(7)?,
        gold_claimed: row.get(8)?,
    };
    ensure!(
        order.offer.character == row.get::<_, u16>(1)?,
        "托管单与报价卖家不符"
    );
    Ok(order)
}

pub(super) fn find(db: &Connection, source: &str) -> Result<Option<Auction>> {
    let mut query = db.prepare(&format!("{SELECT} WHERE source=?"))?;
    let mut rows = query.query([source])?;
    rows.next()?.map(decode).transpose()
}

pub(super) fn expire_if_due(tx: &Transaction<'_>, order: &Auction, now: u64) -> Result<bool> {
    if order.state != AuctionState::Open || now < order.expires_at {
        return Ok(false);
    }
    ensure!(
        tx.execute(
            "UPDATE auction_orders SET state='expired' WHERE source=? AND state='open' AND expires_at<=?",
            params![order.source, now],
        )? == 1,
        "拍卖单到期状态已变化"
    );
    Ok(true)
}

impl Store {
    /// 在售订单公开展示，结单后只允许卖方和实际买方查询。
    pub fn auction(&self, character: u16, source: &str, now: u64) -> Result<Auction> {
        let fetch = |db: &Connection| {
            require_role(db, self.account_id(), character)?;
            find(db, source)?.context("拍卖单不存在")
        };
        let mut order = self.snapshot(fetch)?;
        if order.state == AuctionState::Open && now >= order.expires_at {
            order = self.write(|tx| {
                let mut current = fetch(tx)?;
                if expire_if_due(tx, &current, now)? {
                    current.state = AuctionState::Expired;
                }
                Ok(current)
            })?;
        }
        ensure!(
            order.state == AuctionState::Open
                || order.offer.character == character
                || order.buyer == Some(character),
            "无权查看该拍卖单"
        );
        Ok(order)
    }

    pub fn active_auctions(&self, now: u64) -> Result<Vec<Auction>> {
        self.orders(None, now)
    }

    pub fn my_auctions(&self, character: u16, now: u64) -> Result<Vec<Auction>> {
        self.orders(Some(character), now)
    }

    fn orders(&self, character: Option<u16>, now: u64) -> Result<Vec<Auction>> {
        let filter = if character.is_some() {
            "seller=?1 OR buyer=?1"
        } else {
            "state='open'"
        };
        let sql = format!("{SELECT} WHERE {filter} ORDER BY expires_at,source");
        let list = |db: &Connection| -> Result<Option<Vec<Auction>>> {
            if let Some(id) = character {
                require_role(db, self.account_id(), id)?;
            }
            let mut query = db.prepare(&sql)?;
            let mut rows = query.query(rusqlite::params_from_iter(character))?;
            let mut orders = Vec::new();
            while let Some(row) = rows.next()? {
                let order = decode(row)?;
                if order.state == AuctionState::Open && now >= order.expires_at {
                    return Ok(None);
                }
                orders.push(order);
            }
            Ok(Some(orders))
        };
        if let Some(orders) = self.snapshot(list)? {
            return Ok(orders);
        }
        self.write(|tx| {
            tx.execute(
                "UPDATE auction_orders SET state='expired' WHERE state='open' AND expires_at<=?1
                 AND (?2 IS NULL OR seller=?2)",
                params![now, character],
            )?;
            list(tx)?.context("到期拍卖未终结")
        })
    }

    /// 宿主在启停时按当前账号分批处理。到期后原托管物由卖家领取。
    pub fn expire_auctions(&self, now: u64) -> Result<usize> {
        const BATCH: usize = 128;
        let mut total = 0;
        loop {
            let changed = self.write(|tx| {
                Ok(tx.execute(
                    "UPDATE auction_orders SET state='expired' WHERE source IN (
                         SELECT source FROM auction_orders
                         WHERE seller IN (SELECT id FROM characters WHERE account=?1)
                           AND state='open' AND expires_at<=?2
                         ORDER BY seller,expires_at,source LIMIT ?3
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

pub(crate) fn require_settled(tx: &Transaction<'_>, character: u16) -> Result<()> {
    let pending: bool = tx.query_row(
        "SELECT EXISTS(SELECT 1 FROM auction_orders
         WHERE (seller=?1 AND (state='open' OR (state='sold' AND gold_claimed=0)
               OR (state IN ('cancelled','expired') AND item_claimed=0)))
            OR (buyer=?1 AND item_claimed=0))",
        [character],
        |row| row.get(0),
    )?;
    ensure!(!pending, "角色仍有在售或未领取的拍卖资产");
    Ok(())
}

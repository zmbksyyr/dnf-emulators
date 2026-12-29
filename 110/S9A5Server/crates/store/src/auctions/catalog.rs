use crate::{Store, accounts::require_role};
use anyhow::Result;

/// 成交后双方可独立领取，公开价格只取首次扣款的事实。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct AuctionSale {
    pub template: u32,
    pub quantity: u32,
    pub total: u32,
    pub sold_at: u64,
}

impl Store {
    pub fn auction_history(&self, template: u32) -> Result<Vec<AuctionSale>> {
        let db = self.conn()?;
        let mut query = db.prepare(
            "SELECT json_extract(offer,'$.quantity'),total,sold_at FROM auction_orders
             WHERE state='sold' AND json_extract(offer,'$.template')=?
             ORDER BY sold_at DESC,source",
        )?;
        let sales = query.query_map([template], |row| {
            Ok(AuctionSale {
                template,
                quantity: row.get(0)?,
                total: row.get(1)?,
                sold_at: row.get(2)?,
            })
        })?;
        Ok(sales.collect::<rusqlite::Result<_>>()?)
    }

    pub fn auction_favorites(&self, character: u16) -> Result<Vec<u32>> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            let mut query = db.prepare(
                "SELECT template FROM auction_favorites WHERE character_id=? ORDER BY id",
            )?;
            let rows = query.query_map([character], |r| r.get(0))?;
            Ok(rows.collect::<rusqlite::Result<_>>()?)
        })
    }

    pub fn set_auction_favorite(&self, character: u16, template: u32, add: bool) -> Result<bool> {
        self.write(|tx| {
            require_role(tx, self.account_id(), character)?;
            let sql = if add {
                "INSERT INTO auction_favorites(character_id,template) VALUES(?,?)
                 ON CONFLICT(character_id,template) DO NOTHING"
            } else {
                "DELETE FROM auction_favorites WHERE character_id=? AND template=?"
            };
            Ok(tx.execute(sql, (character, template))? == 1)
        })
    }
}

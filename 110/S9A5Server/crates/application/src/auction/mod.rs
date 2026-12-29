//! 固定总价整单拍卖。来源、截止和当前 Unix 秒由服务端提供。
//! 修改返回本次是否新提交。相同结果重放返回 false，不再扣发资产。
use crate::{App, parties::Peer};
use anyhow::{Result, ensure};
pub use game::inventory::StackOffer;
use game::{
    Role,
    inventory::{Assets, auction_stack},
};
use std::ops::RangeInclusive;
use store::AuctionClaim;
pub use store::{Auction, AuctionSale, AuctionState};

pub fn quote(actor: Peer<'_>, slot: u16, quantity: u32, now: u64) -> Result<StackOffer> {
    let character = actor.member()?.character;
    actor
        .app
        .assets(character)?
        .offer_stack(&actor.app.resources.items, slot, quantity, now)
}

fn preflight(app: &App, role: &Role, bag: &Assets) -> Result<()> {
    wire::inventory::main_inventory(app.main_bag_template_for(role)?, bag, &app.resources.items)?;
    Ok(())
}

pub fn list(
    actor: Peer<'_>,
    source: &str,
    offer: StackOffer,
    total: u32,
    expires_at: u64,
    now: u64,
) -> Result<bool> {
    let seller = actor.member()?.character;
    ensure!(seller == offer.character, "拍卖报价角色不符");
    let app = actor.app;
    app.db.list_auction(
        seller,
        source,
        offer,
        total,
        expires_at,
        now,
        |bag, role, quoted| {
            let item = bag.escrow_stack(&app.resources.items, quoted, now)?;
            preflight(app, role, bag)?;
            Ok(item)
        },
    )
}

pub fn active(actor: Peer<'_>, now: u64) -> Result<Vec<Auction>> {
    actor.member()?;
    actor.app.db.active_auctions(now)
}

#[derive(Default)]
pub struct AuctionFilter {
    pub template: Option<u32>,
    pub quantity: Option<RangeInclusive<u32>>,
    pub total: Option<RangeInclusive<u32>>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Listing {
    pub template: u32,
    pub quantity: u32,
    pub total: u32,
    pub expires_at: u64,
}

/// 公开筛选只展示托管数量和整单总价，复用原列表的到期处理。
pub fn search(actor: Peer<'_>, filter: &AuctionFilter, now: u64) -> Result<Vec<Listing>> {
    let app = actor.app;
    Ok(active(actor, now)?
        .into_iter()
        .filter(|order| {
            let offer = order.offer;
            filter.template.is_none_or(|t| t == offer.template)
                && filter
                    .quantity
                    .as_ref()
                    .is_none_or(|r| r.contains(&offer.quantity))
                && filter
                    .total
                    .as_ref()
                    .is_none_or(|r| r.contains(&order.total))
                && auction_stack(&app.resources.items, offer.template, app.shared_materials).is_ok()
        })
        .map(|order| Listing {
            template: order.offer.template,
            quantity: order.offer.quantity,
            total: order.total,
            expires_at: order.expires_at,
        })
        .collect())
}

pub fn history(actor: Peer<'_>, template: u32) -> Result<Vec<AuctionSale>> {
    actor.member()?;
    actor.app.db.auction_history(template)
}

pub fn favorites(actor: Peer<'_>) -> Result<Vec<u32>> {
    actor.app.db.auction_favorites(actor.member()?.character)
}

pub fn set_favorite(actor: Peer<'_>, template: u32, add: bool) -> Result<bool> {
    let character = actor.member()?.character;
    let app = actor.app;
    if add {
        auction_stack(&app.resources.items, template, app.shared_materials)?;
    }
    app.db.set_auction_favorite(character, template, add)
}

pub fn mine(actor: Peer<'_>, now: u64) -> Result<Vec<Auction>> {
    actor.app.db.my_auctions(actor.member()?.character, now)
}

pub fn order(actor: Peer<'_>, source: &str, now: u64) -> Result<Auction> {
    actor.app.db.auction(actor.member()?.character, source, now)
}

pub fn buy(actor: Peer<'_>, source: &str, total: u32, now: u64) -> Result<bool> {
    let buyer = actor.member()?.character;
    let app = actor.app;
    app.db
        .buy_auction(buyer, source, total, now, |bag, role, offer, amount| {
            bag.pay_auction(&app.resources.items, offer, amount)?;
            preflight(app, role, bag)
        })
}

pub fn cancel(actor: Peer<'_>, source: &str, now: u64) -> Result<bool> {
    actor
        .app
        .db
        .cancel_auction(actor.member()?.character, source, now)
}

pub fn claim(actor: Peer<'_>, source: &str, now: u64) -> Result<bool> {
    let character = actor.member()?.character;
    let app = actor.app;
    app.db
        .claim_auction(character, source, now, |bag, role, claim| {
            match claim {
                AuctionClaim::Item(item) => bag.receive_escrow(&app.resources.items, item, now)?,
                AuctionClaim::Gold(total) => {
                    let limit = app
                        .resources
                        .account_warehouse_rules
                        .as_ref()
                        .map(|rules| rules.carry_limit(role.level))
                        .transpose()?;
                    bag.credit_pickup(total, limit)?;
                }
            }
            preflight(app, role, bag)
        })
}

impl App {
    /// 只处理当前账号作为卖方的到期单。实物继续托管，等原角色主动领取。
    pub fn expire_auctions(&self, now: u64) -> Result<usize> {
        self.db.expire_auctions(now)
    }
}

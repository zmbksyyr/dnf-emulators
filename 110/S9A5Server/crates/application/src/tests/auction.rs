use crate::{
    App, ClientSession,
    auction::{self, AuctionFilter, AuctionSale, AuctionState, Listing},
    parties::Peer,
    tests::exchange::{give, traders},
};
use anyhow::Result;
use game::inventory::{AssetRepository, Assets, BAG_MATERIAL_SLOTS};

pub(super) fn peer<'a>(app: &'a App, session: &'a ClientSession) -> Peer<'a> {
    Peer {
        app,
        session,
        connection: u64::from(app.db.account_id().0),
        active: &|id, session| {
            session
                .account_id()
                .is_some_and(|account| id == u64::from(account.0))
        },
    }
}

fn pair(run: impl FnOnce(Peer<'_>, Peer<'_>) -> Result<()>) -> Result<()> {
    let (left, right, alice, bob) = traders()?;
    run(peer(&left, &alice), peer(&right, &bob))
}

fn wallet(actor: Peer<'_>, gold: i64) -> Result<Assets> {
    let character = actor.member()?.character;
    let db = &actor.app.db;
    db.edit_assets(character, db.asset_revision(character)?, |bag, _| {
        bag.gold = gold;
        Ok(())
    })
}

#[test]
fn catalog_filters_escrow_and_keeps_only_real_sales() -> Result<()> {
    pair(|a, b| {
        give(a, 901, 10)?;
        give(a, 902, 5)?;
        for (source, slot, quantity, total, expires) in [
            ("first", 120, 2, 20, 25),
            ("second", 120, 2, 20, 25),
            ("small", 120, 1, 20, 22),
            ("expiring", 120, 1, 11, 16),
            ("cancel", 120, 1, 15, 24),
            ("price", 120, 2, 21, 25),
            ("wood", 121, 2, 20, 25),
        ] {
            let offer = auction::quote(a, slot, quantity, 10)?;
            assert!(auction::list(a, source, offer, total, expires, 10)?);
        }
        let filter = AuctionFilter {
            template: Some(901),
            quantity: Some(2..=2),
            total: Some(15..=20),
        };
        let row = Listing {
            template: 901,
            quantity: 2,
            total: 20,
            expires_at: 25,
        };
        assert_eq!(auction::search(b, &filter, 11)?, [row; 2]);
        assert!(auction::history(b, 901)?.is_empty());
        wallet(b, 60)?;
        assert!(auction::buy(b, "first", 20, 12)?);
        assert!(auction::buy(b, "second", 20, 13)?);
        assert!(auction::cancel(a, "cancel", 14)?);
        assert!(!auction::buy(b, "first", 20, 15)?);
        assert!(auction::search(b, &filter, 16)?.is_empty());
        // 领取前已是交易事实。时钟回拨不能重开到期单或改写首次扣款时间。
        assert!(!auction::buy(b, "first", 20, 11)?);
        let open = auction::search(b, &AuctionFilter::default(), 11)?;
        assert_eq!(open.len(), 3);
        assert!(open.iter().all(|r| r.total >= 20));
        assert!(auction::buy(b, "small", 20, 13)?);
        let first = AuctionSale {
            template: 901,
            quantity: 2,
            total: 20,
            sold_at: 12,
        };
        let sales = [
            AuctionSale {
                sold_at: 13,
                ..first
            },
            AuctionSale {
                sold_at: 13,
                quantity: 1,
                ..first
            },
            first,
        ];
        assert_eq!(auction::history(a, 901)?, sales);
        assert!(auction::history(b, 902)?.is_empty());
        assert!(auction::claim(a, "first", 26)?);
        assert!(auction::claim(b, "first", 26)?);
        assert_eq!(auction::history(b, 901)?, sales);
        Ok(())
    })
}

#[test]
fn catalog_favorites_require_live_roles_and_allow_retired_templates_to_be_removed() -> Result<()> {
    let (mut left, right, alice, bob) = traders()?;
    let a = peer(&left, &alice);
    let b = peer(&right, &bob);
    let stale = Peer {
        connection: b.connection,
        ..a
    };
    assert!(auction::search(stale, &AuctionFilter::default(), 10).is_err());
    assert!(auction::history(stale, 901).is_err());
    assert!(auction::favorites(stale).is_err());
    assert!(auction::set_favorite(stale, 901, true).is_err());
    assert!(auction::set_favorite(a, 903, true).is_err());
    assert!(auction::set_favorite(a, 999, true).is_err());
    assert!(auction::set_favorite(a, 901, true)?);
    assert!(!auction::set_favorite(a, 901, true)?);
    assert!(auction::favorites(b)?.is_empty());
    give(a, 901, 2)?;
    let offer = auction::quote(a, 120, 2, 10)?;
    assert!(auction::list(a, "old", offer, 5, 20, 10)?);
    drop(right);
    left.resources.items = Default::default();
    let a = peer(&left, &alice);
    assert!(auction::search(a, &AuctionFilter::default(), 11)?.is_empty());
    assert_eq!(auction::mine(a, 11)?.len(), 1);
    assert_eq!(auction::favorites(a)?, [901]);
    assert!(auction::set_favorite(a, 901, false)?);
    assert!(!auction::set_favorite(a, 901, false)?);
    assert!(auction::favorites(a)?.is_empty());
    Ok(())
}

#[test]
fn level_limit_and_packet_preflight_keep_the_sellers_unpaid_receipt() -> Result<()> {
    let (mut left, right, alice, bob) = traders()?;
    let a = peer(&left, &alice);
    let b = peer(&right, &bob);
    give(a, 901, 4)?;
    let offer = auction::quote(a, 120, 4, 10)?;
    assert!(auction::list(a, "whole", offer, 10, 20, 10)?);
    wallet(b, 10)?;
    assert!(auction::buy(b, "whole", 10, 11)?);
    assert!(auction::claim(b, "whole", 11)?);
    let paid = b.app.assets(b.member()?.character)?;
    assert_eq!(paid.gold, 0);
    let moved = paid.items.iter().find(|i| i.template == 901).unwrap();
    assert_eq!(moved.identity(), (offer.origin_character, offer.id));
    drop(right);

    left.resources.account_warehouse_rules =
        Some(resources::items::account_warehouse::Catalog::parse(
            "[required level]\n1\n[upgrade info]\n8 10000 -1 0 100 -1",
            "[gold limit from level]\n1 20",
        )?);
    let a = peer(&left, &alice);
    let over = wallet(a, 11)?;
    assert!(auction::claim(a, "whole", 12).is_err());
    assert_eq!(left.assets(offer.character)?, over);
    let fits = wallet(a, 10)?;
    let template = std::mem::take(&mut left.wire.characters[0].town);
    let a = peer(&left, &alice);
    assert!(auction::claim(a, "whole", 13).is_err());
    assert_eq!(left.assets(offer.character)?, fits);
    assert!(!auction::order(a, "whole", 13)?.gold_claimed);
    left.wire.characters[0].town = template;
    let a = peer(&left, &alice);
    assert!(auction::claim(a, "whole", 14)?);
    assert_eq!(left.assets(offer.character)?.gold, 20);
    Ok(())
}

#[test]
fn sale_splits_once_and_each_role_retries_its_own_claim() -> Result<()> {
    pair(|a, b| {
        let seller = a.member()?.character;
        let buyer = b.member()?.character;
        let before = give(a, 901, 8)?;
        let offer = auction::quote(a, 120, 3, 10)?;
        assert!(auction::list(a, "sale", offer, 17, 20, 10)?);
        assert!(!auction::list(a, "sale", offer, 17, 20, 11)?);
        assert!(auction::list(a, "sale", offer, 18, 20, 11).is_err());
        let listed = a.app.assets(seller)?;
        assert_eq!(listed.next_item_id, before.next_item_id + 1);
        let rest = listed.items.iter().find(|i| i.template == 901).unwrap();
        assert_eq!(
            (rest.identity(), rest.quantity),
            ((offer.origin_character, offer.id), 5)
        );
        assert_eq!(auction::active(b, 11)?.len(), 1);
        assert!(auction::mine(b, 11)?.is_empty());
        assert!(auction::buy(a, "sale", 17, 11).is_err());
        assert!(auction::cancel(b, "sale", 11).is_err());
        assert!(auction::claim(a, "sale", 11).is_err());
        assert_eq!(a.app.assets(seller)?, listed);

        // 买方剩一个可合堆的单位，整页无空位。失败不能保留部分入包。
        give(b, 901, 9)?;
        give(b, 902, (BAG_MATERIAL_SLOTS.len() as u32 - 1) * 10)?;
        let short = wallet(b, 16)?;
        assert!(auction::buy(b, "sale", 17, 12).is_err());
        assert_eq!(b.app.assets(buyer)?, short);
        let ready = wallet(b, 20)?;
        assert!(auction::buy(b, "sale", 16, 12).is_err());
        assert_eq!(b.app.assets(buyer)?, ready);
        assert!(auction::buy(b, "sale", 17, 12)?);
        assert!(!auction::buy(b, "sale", 17, 13)?);
        assert!(auction::buy(b, "sale", 18, 13).is_err());
        assert!(auction::cancel(a, "sale", 13).is_err());
        assert!(auction::active(a, 13)?.is_empty());
        let paid = b.app.assets(buyer)?;
        assert_eq!(paid.gold, 3);
        assert_eq!(paid.items, ready.items);
        assert_eq!(a.app.assets(seller)?, listed);
        let max = wallet(a, i64::from(u32::MAX))?;
        assert!(auction::claim(a, "sale", 14).is_err());
        assert_eq!(a.app.assets(seller)?, max);
        assert!(auction::claim(b, "sale", 14).is_err());
        assert_eq!(b.app.assets(buyer)?, paid);
        let sold = auction::order(b, "sale", 14)?;
        assert_eq!((sold.state, sold.buyer), (AuctionState::Sold, Some(buyer)));
        assert!(!sold.gold_claimed && !sold.item_claimed);

        b.app.db.edit_assets(buyer, paid.revision, |bag, _| {
            let index = bag.items.iter().position(|i| i.template == 902).unwrap();
            bag.take(index, 10)
        })?;
        assert!(auction::claim(b, "sale", 20)?);
        assert!(!auction::claim(b, "sale", 21)?);
        let received = b.app.assets(buyer)?;
        let mut ore = received.items.iter().filter(|i| i.template == 901);
        assert_eq!(ore.clone().map(|i| i.quantity).sum::<u32>(), 12);
        let moved = ore
            .find(|i| i.identity() == (seller, before.next_item_id))
            .unwrap();
        assert_eq!(moved.quantity, 2);
        let pending = auction::order(a, "sale", 21)?;
        assert!(pending.item_claimed && !pending.gold_claimed);
        wallet(a, 2)?;
        assert!(auction::claim(a, "sale", 21)?);
        assert!(!auction::claim(a, "sale", 22)?);
        assert_eq!(a.app.assets(seller)?.gold, 19);
        assert_eq!(b.app.assets(buyer)?, received);
        let settled = auction::mine(a, 22)?;
        assert_eq!(settled.len(), 1);
        assert!(settled[0].gold_claimed && settled[0].item_claimed);
        Ok(())
    })
}

#[test]
fn cancel_and_expiry_return_the_original_whole_stack_once() -> Result<()> {
    pair(|a, b| {
        let seller = a.member()?.character;
        let before = give(a, 901, 4)?;
        let offer = auction::quote(a, 120, 4, 10)?;
        assert!(auction::list(a, "cancel", offer, 11, 20, 10)?);
        assert!(auction::cancel(a, "cancel", 11)?);
        assert!(!auction::cancel(a, "cancel", 12)?);
        assert_eq!(
            auction::order(a, "cancel", 12)?.state,
            AuctionState::Cancelled
        );
        assert!(auction::order(b, "cancel", 12).is_err());
        assert!(auction::buy(b, "cancel", 11, 12).is_err());
        assert!(auction::claim(b, "cancel", 12).is_err());
        assert!(auction::claim(a, "cancel", 12)?);
        assert!(!auction::claim(a, "cancel", 12)?);
        assert_eq!(a.app.assets(seller)?.items, before.items);

        let fresh = auction::quote(a, 120, 4, 13)?;
        assert!(auction::list(a, "expired", fresh, 11, 20, 13)?);
        let other_before = give(b, 902, 1)?;
        let other = auction::quote(b, 120, 1, 13)?;
        assert!(auction::list(b, "second", other, 5, 20, 13)?);
        assert_eq!(a.app.expire_auctions(19)?, 0);
        assert_eq!(b.app.expire_auctions(19)?, 0);
        assert_eq!(b.app.expire_auctions(20)?, 1);
        // 时钟回拨后，第二账号已过期的订单不再公开，尚未扫描的第一账号仍可见。
        let open = auction::active(b, 19)?;
        assert_eq!(open.len(), 1);
        assert_eq!(open[0].source, "expired");
        assert_eq!(
            auction::order(b, "second", 19)?.state,
            AuctionState::Expired
        );
        assert!(auction::buy(a, "second", 5, 19).is_err());
        assert_eq!(a.app.expire_auctions(20)?, 1);
        assert!(auction::active(a, 19)?.is_empty());
        assert_eq!(a.app.expire_auctions(21)?, 0);
        assert_eq!(b.app.expire_auctions(21)?, 0);
        assert!(auction::claim(b, "second", 21)?);
        assert_eq!(b.app.assets(other.character)?.items, other_before.items);
        assert_eq!(
            auction::order(a, "expired", 21)?.state,
            AuctionState::Expired
        );
        assert!(auction::buy(b, "expired", 11, 21).is_err());
        assert!(auction::claim(a, "expired", 21)?);
        assert!(!auction::claim(a, "expired", 21)?);
        let restored = a.app.assets(seller)?;
        assert_eq!(restored.items, before.items);
        assert_eq!(restored.next_item_id, before.next_item_id);
        Ok(())
    })
}

#[test]
fn listing_requires_a_current_role_and_an_exact_transferable_offer() -> Result<()> {
    pair(|a, b| {
        give(a, 901, 5)?;
        let old = auction::quote(a, 120, 2, 10)?;
        let before = give(a, 903, 1)?;
        assert!(auction::quote(a, 121, 1, 10).is_err());
        assert!(auction::list(a, "one", old, 7, 20, 10).is_err());
        let offer = auction::quote(a, 120, 2, 10)?;
        let stale = Peer {
            connection: b.connection,
            ..a
        };
        assert!(auction::active(stale, 10).is_err());
        assert!(auction::list(stale, "one", offer, 7, 20, 10).is_err());
        assert!(auction::list(b, "one", offer, 7, 20, 10).is_err());
        assert!(auction::list(a, "one", offer, 0, 20, 10).is_err());
        assert!(auction::list(a, "one", offer, 7, 10, 10).is_err());
        assert!(auction::mine(a, 10)?.is_empty());
        assert_eq!(a.app.assets(offer.character)?, before);
        assert!(auction::list(a, "one", offer, 7, 20, 10)?);
        let buyer = wallet(b, 7)?;
        assert!(auction::buy(b, "one", 7, 20).is_err());
        assert_eq!(b.app.assets(b.member()?.character)?, buyer);
        assert!(auction::active(a, 20)?.is_empty());
        assert_eq!(auction::order(a, "one", 20)?.state, AuctionState::Expired);
        Ok(())
    })
}

//! 拍卖与玩家信件只在原业务事务内扣出或交付实物，来源和终态由各自的单据保存。
use super::{AssetScope, load, save};
use crate::StoreError;
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    inventory::{Assets, Container, Item, Position, StackOffer},
};
use rusqlite::Transaction;

fn quantity(assets: &Assets, template: u32) -> u64 {
    assets
        .items
        .iter()
        .filter(|item| {
            item.position.container == Container::Bag
                && item.template == template
                && item.metadata.is_null()
        })
        .map(|item| u64::from(item.quantity))
        .sum()
}

pub(crate) fn verify_escrow(before: &Assets, after: &Assets, offer: StackOffer, item: &Item) -> Result<()> {
    let position = Position::bag(offer.slot)?;
    let original = before
        .items
        .iter()
        .find(|i| i.position == position)
        .context("托管槽为空")?;
    let split = offer.quantity < offer.stack;
    let identity = if split {
        (offer.character, before.next_item_id)
    } else {
        original.identity()
    };
    ensure!(
        original.identity() == (offer.origin_character, offer.id)
            && original.template == offer.template
            && original.quantity == offer.stack
            && (1..=offer.stack).contains(&offer.quantity)
            && item.identity() == identity
            && item.position == position
            && item.template == offer.template
            && item.quantity == offer.quantity
            && item.metadata.is_null()
            && item.durability.is_none()
            && !item.sort_locked
            && item.trade_lock_until.is_none()
            && !after.items.iter().any(|other| other.identity() == identity)
            && before.next_item_id.checked_add(i64::from(split)) == Some(after.next_item_id)
            && before.gold == after.gold
            && quantity(before, offer.template)
                == quantity(after, offer.template) + u64::from(item.quantity),
        "实物托管与报价不符"
    );
    Ok(())
}

pub(crate) fn escrow_stack(
    tx: &Transaction<'_>,
    scope: AssetScope,
    role: &Role,
    offer: StackOffer,
    debit: impl FnOnce(&mut Assets, &Role, StackOffer) -> Result<Item>,
) -> Result<Item> {
    ensure!(offer.character == role.id, "托管实物归属不符");
    let before = load(tx, scope, role.id)?;
    ensure!(
        before.revision == offer.revision,
        StoreError::AssetRevisionConflict
    );
    let mut after = before.clone();
    let item = debit(&mut after, role, offer)?;
    verify_escrow(&before, &after, offer, &item)?;
    save(tx, scope, role.id, before, after)?;
    Ok(item)
}

pub(crate) fn checked_escrow(offer: StackOffer, raw: &str) -> Result<Item> {
    let item: Item = serde_json::from_str(raw)?;
    ensure!(
        item.quantity == offer.quantity
            && item.template == offer.template
            && item.position == Position::bag(offer.slot)?
            && if offer.quantity == offer.stack {
                item.identity() == (offer.origin_character, offer.id)
            } else {
                item.origin_character == offer.character && item.id > 0
            },
        "托管实物与报价不符"
    );
    Ok(item)
}

pub(crate) fn receive_escrow(
    tx: &Transaction<'_>,
    scope: AssetScope,
    role: &Role,
    offer: StackOffer,
    raw: &str,
    grant: impl FnOnce(&mut Assets, &Role, Item) -> Result<()>,
) -> Result<()> {
    let item = checked_escrow(offer, raw)?;
    let before = load(tx, scope, role.id)?;
    let mut after = before.clone();
    grant(&mut after, role, item)?;
    ensure!(
        after.gold == before.gold
            && quantity(&after, offer.template)
                == quantity(&before, offer.template) + u64::from(offer.quantity),
        "托管实物入包数量不符"
    );
    save(tx, scope, role.id, before, after)?;
    Ok(())
}

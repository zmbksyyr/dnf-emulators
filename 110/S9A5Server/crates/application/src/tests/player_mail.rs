use crate::{
    ContactAction,
    player_mail::{self as mail, PlayerMailState as State},
    tests::{
        auction::peer,
        exchange::{give, traders},
        parties::travel,
    },
};
use anyhow::Result;
use game::inventory::{AssetRepository, BAG_MATERIAL_SLOTS};

#[test]
fn original_stack_goes_to_the_selected_sibling_only() -> Result<()> {
    let (left, right, mut alice, bob) = traders()?;
    let a = peer(&left, &alice);
    let before = give(a, 901, 4)?;
    let offer = mail::quote(a, 120, 4, 10)?;
    assert!(mail::send(a, offer.character, "parcel", offer, 90, 10).is_err());
    assert_eq!(left.assets(offer.character)?, before);

    // 同账号新建另一个角色，再从原角色给尚未选中的角色发信。
    alice.dispatch(&left, 7, 7, &[], 11)?;
    let mut body = vec![16];
    body.extend(4u32.to_le_bytes());
    body.extend(b"Rain");
    body.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    alice.dispatch(&left, wire::character::CREATE, 8, &body, 12)?;
    let sibling = left
        .roles()?
        .into_iter()
        .find(|r| r.id != offer.character)
        .unwrap()
        .id;
    alice.dispatch(&left, 4, 9, &[0, 0], 13)?;
    alice.dispatch(&left, 666, 10, &[], 14)?;
    travel(&left, &mut alice, 38)?;
    let a = peer(&left, &alice);
    let quote = mail::quote(a, 120, 4, 15)?;
    assert!(mail::send(a, sibling, "parcel", quote, 90, 15)?);
    assert!(!mail::send(a, sibling, "parcel", quote, 90, 16)?);
    assert!(mail::claim(a, "parcel", 16).is_err());
    assert!(mail::read(peer(&right, &bob), "parcel", 16).is_err());
    assert!(mail::mine(peer(&right, &bob), 16)?.is_empty());
    assert!(
        !left
            .assets(offer.character)?
            .items
            .iter()
            .any(|i| i.template == 901)
    );

    alice.dispatch(&left, 7, 11, &[], 17)?;
    alice.dispatch(&left, 4, 12, &[1, 0], 18)?;
    alice.dispatch(&left, 666, 13, &[], 19)?;
    travel(&left, &mut alice, 38)?;
    let other = peer(&left, &alice);
    assert_eq!(other.member()?.character, sibling);
    assert_eq!(mail::mine(other, 20)?[0].state, State::Pending);
    assert!(mail::claim(other, "parcel", 20)?);
    let received = left.assets(sibling)?;
    let item = received.items.iter().find(|i| i.template == 901).unwrap();
    assert_eq!(
        (item.identity(), item.quantity),
        ((offer.origin_character, offer.id), 4)
    );
    assert!(!mail::claim(other, "parcel", 21)?);
    assert_eq!(left.assets(sibling)?, received);
    Ok(())
}

#[test]
fn block_prevents_new_mail_but_does_not_trap_an_existing_attachment() -> Result<()> {
    let (left, right, alice, bob) = traders()?;
    let a = peer(&left, &alice);
    let b = peer(&right, &bob);
    let sender = a.member()?.character;
    let recipient = b.member()?.character;
    let before = give(a, 901, 6)?;
    let offer = mail::quote(a, 120, 3, 10)?;
    bob.change_contact(&right, &left, sender, ContactAction::Block)?;
    assert!(mail::send(a, recipient, "split", offer, 60, 10).is_err());
    assert_eq!(left.assets(sender)?, before);
    bob.change_contact(&right, &left, sender, ContactAction::Unblock)?;
    assert!(mail::send(a, recipient, "split", offer, 60, 11)?);
    assert_eq!(left.assets(sender)?.next_item_id, before.next_item_id + 1);
    bob.change_contact(&right, &left, sender, ContactAction::Block)?;
    assert!(!mail::send(a, recipient, "split", offer, 60, 12)?);
    give(b, 901, 9)?;
    let full = give(b, 902, (BAG_MATERIAL_SLOTS.len() as u32 - 1) * 10)?;
    assert!(mail::claim(b, "split", 12).is_err());
    assert_eq!(right.assets(recipient)?, full);
    assert_eq!(mail::read(a, "split", 13)?.state, State::Pending);
    right.db.edit_assets(recipient, full.revision, |bag, _| {
        let position = bag.items.iter().position(|i| i.template == 902).unwrap();
        bag.take(position, 10)
    })?;
    assert!(mail::claim(b, "split", 14)?);
    assert_eq!(mail::read(a, "split", 60)?.state, State::Claimed);
    assert_eq!(
        right
            .assets(recipient)?
            .items
            .iter()
            .filter(|i| i.template == 901)
            .map(|i| i.quantity)
            .sum::<u32>(),
        12
    );
    assert!(mail::claim(a, "split", 70).is_err());
    Ok(())
}

#[test]
fn expiry_returns_the_same_item_despite_clock_rollback_and_a_failed_projection() -> Result<()> {
    let (mut left, right, alice, bob) = traders()?;
    let a = peer(&left, &alice);
    let b = peer(&right, &bob);
    let recipient = b.member()?.character;
    give(a, 901, 4)?;
    let offer = mail::quote(a, 120, 4, 5)?;
    assert!(mail::send(a, recipient, "return", offer, 20, 5)?);
    let held = left.assets(offer.character)?;
    assert_eq!(left.expire_player_mail(20)?, 0);
    assert_eq!(right.expire_player_mail(19)?, 0);
    assert_eq!(right.expire_player_mail(20)?, 1);
    assert_eq!(mail::read(b, "return", 1)?.state, State::Returning);
    assert!(mail::claim(b, "return", 1).is_err());
    // 收件人已离线，寄件人仍须能在投影失败后读回原单并重试。
    drop((bob, right));
    let original = std::mem::take(&mut left.wire.characters[0].town);
    assert!(mail::claim(peer(&left, &alice), "return", 1).is_err());
    assert_eq!(left.assets(offer.character)?, held);
    assert_eq!(
        mail::read(peer(&left, &alice), "return", 1)?.state,
        State::Returning
    );
    left.wire.characters[0].town = original;
    let a = peer(&left, &alice);
    assert!(mail::claim(a, "return", 2)?);
    assert!(!mail::claim(a, "return", 3)?);
    assert_eq!(mail::read(a, "return", 3)?.state, State::Returned);
    let returned = left.assets(offer.character)?;
    let item = returned.items.iter().find(|i| i.template == 901).unwrap();
    assert_eq!(
        (item.identity(), item.quantity),
        ((offer.origin_character, offer.id), 4)
    );
    Ok(())
}

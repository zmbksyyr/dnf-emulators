use super::*;
use s9_store::mailbox::page;

#[test]
fn mailbox_equipment_originals_survive_atomic_post_claim_and_expiry() -> Result<()> {
    const NOW: u64 = 10;
    let (file, a, b, _) = fixture("equipment-originals", 3)?;
    // 仓储层只验证真实候选差量，装备模板资格由应用的资源目录负责。
    let before = a.edit_assets(1, a.asset_revision(1)?, |bag, _| {
        bag.gold = 20_000;
        bag.items[0].template = 31062;
        bag.items[0].origin_character = 3;
        bag.items[0].quantity = 1;
        bag.items[0].position = Position::bag(0)?;
        bag.items[0].durability = Some(18);
        bag.items[0].trade_lock_until = Some(NOW);
        bag.items[1].template = 400070176;
        bag.items[1].quantity = 1;
        bag.items[1].position = Position::bag(1)?;
        Ok(())
    })?;
    let receiver = b.edit_assets(2, b.asset_revision(2)?, |bag, _| {
        bag.items.push(Item {
            id: bag.next_item_id,
            origin_character: 2,
            template: 903,
            quantity: 1,
            position: Position::bag(0)?,
            durability: Some(7),
            metadata: serde_json::Value::Null,
            sort_locked: false,
            trade_lock_until: None,
        });
        bag.next_item_id += 1;
        Ok(())
    })?;
    let offers: Vec<_> = before.items[..2].iter().map(|item| StackOffer {
        character: 1,
        revision: before.revision,
        slot: item.position.slot,
        origin_character: item.origin_character,
        id: item.id,
        template: item.template,
        stack: item.quantity,
        quantity: 1,
    }).collect();
    let db = Connection::open(&file.0)?;
    let request = Draft { gold: 10_000, ..draft("equipment-originals") };
    let debit_gear = |bag: &mut Assets, offer| -> Result<Item> {
        let mut item = debit(bag, offer)?;
        item.trade_lock_until = None;
        Ok(item)
    };
    let unchanged = || -> Result<()> {
        assert_eq!(a.assets(1)?, before);
        assert_eq!(b.assets(2)?, receiver);
        assert!(a.mailbox(1, NOW)?.is_empty() && b.mailbox(2, NOW)?.is_empty());
        for table in ["mailbox_letters", "mailbox_parts", "player_mail"] {
            assert_eq!(count(&db, table)?, 0);
        }
        Ok(())
    };
    // 即使扣物回调主动清标，未到期的原件仍不可寄。
    assert!(a.post_player_letter(&request, before.revision, &offers, NOW - 1, debit_gear,
        |_, _, _, _| unreachable!()).is_err());
    unchanged()?;
    for edit in [
        (|_: &mut Assets, item: &mut Item| item.id += 50) as fn(&mut Assets, &mut Item),
        |_, item| item.durability = Some(60),
        |bag, _| bag.items[0].quantity += 1,
    ] {
        // 第一件已经正确扣出，第二件候选造假仍须回滚整封和当日额度。
        assert!(a.post_player_letter(&request, before.revision, &offers, NOW,
            |bag, offer| {
                let mut item = debit_gear(bag, offer)?;
                if offer.slot == 1 { edit(bag, &mut item); }
                Ok(item)
            }, |_, _, _, _| unreachable!()).is_err());
        unchanged()?;
    }
    // 达到当日精确上限的一笔寄件仍能成功，证明此前失败未占额度。
    assert!(a.post_player_letter(&request, before.revision, &offers, NOW, debit_gear,
        |_, _, _, _| Ok(()))?);
    let paid = a.assets(1)?;
    assert_eq!(paid.gold, before.gold - 10_050);
    assert_eq!(paid.items, before.items[2..]);
    assert_eq!(paid.next_item_id, before.next_item_id);
    assert_eq!(b.assets(2)?, receiver);
    let excess = Draft { gold: 1, ..draft("equipment-quota-excess") };
    assert!(a.post_player_letter(&excess, paid.revision, &[], NOW, |_, _| unreachable!(),
        |_, _, _, _| unreachable!()).unwrap_err().is::<s9_store::mailbox::DailyLimit>());
    assert_eq!(a.assets(1)?, paid);
    assert!(!a.post_player_letter(&request, before.revision, &offers, NOW,
        |_, _| unreachable!(), |_, _, _, _| unreachable!())?);
    assert_eq!(count(&db, "mailbox_letters")?, 1);
    assert_eq!(count(&db, "mailbox_parts")?, 3);
    assert_eq!(count(&db, "player_mail")?, 2);
    let pending = b.mailbox(2, NOW)?;
    let claims: Vec<_> = pending[0].claims().map(|(part, _)| part).collect();
    let keys: Vec<_> = claims.iter().map(|part| part.key).collect();
    assert_eq!(keys.len(), 2);
    let mut originals = before.items[..2].to_vec();
    originals[0].trade_lock_until = None;
    for (part, item) in claims.iter().zip(&originals) {
        assert_eq!(part.contents, Contents::Escrow(item.clone()));
    }
    let receive_gear = |role: &Role, bag: &mut Assets, contents: &Contents| -> Result<()> {
        let Contents::Escrow(mut item) = contents.clone() else {
            return receive(role, bag, contents);
        };
        item.position = (0..game::inventory::BAG_EQUIPMENT_PAGE)
            .map(|slot| Position::bag(slot).unwrap())
            .find(|pos| !bag.items.iter().any(|other| other.position == *pos))
            .unwrap();
        bag.items.push(item);
        bag.items.sort_by_key(|item| item.position);
        Ok(())
    };
    for edit in [
        (|bag: &mut Assets| bag.items[2].id += 50) as fn(&mut Assets),
        |bag| bag.items[2].durability = Some(60),
        |bag| bag.items[0].durability = Some(8),
        |bag| {
            bag.items[2].position = bag.items[0].position;
            bag.items[0].position.slot = 3;
        },
    ] {
        // 第二件入包失败须连同第一件和伴随金币及已读状态全部回滚。
        assert!(b.extract_mailbox::<()>(2, &keys, NOW, |role, bag, contents| {
            receive_gear(role, bag, contents)?;
            if matches!(contents, Contents::Escrow(item) if item.template == 400070176) { edit(bag); }
            Ok(())
        }, |_, _, _, _, _| unreachable!()).is_err());
        assert_eq!(b.assets(2)?, receiver);
        assert_eq!(a.assets(1)?, paid);
        assert_eq!(b.mailbox(2, NOW)?, pending);
    }
    b.extract_mailbox(2, &keys[..1], NOW, receive_gear, |_, _, _, _, _| Ok(()))?;
    let claimed = b.assets(2)?;
    originals[0].position = Position::bag(1)?;
    assert_eq!(claimed.items, [receiver.items[0].clone(), originals[0].clone()]);
    assert_eq!(claimed.gold, receiver.gold + 10_000);
    assert_eq!(claimed.next_item_id, receiver.next_item_id);
    assert!(b.extract_mailbox(2, &keys[..1], NOW, receive_gear, |_, _, _, _, _| Ok(())).is_err());
    assert_eq!(b.assets(2)?, claimed);

    assert!(b.mailbox(2, request.expires_at)?.is_empty());
    assert!(b.extract_mailbox(2, &keys[1..], request.expires_at, receive_gear,
        |_, _, _, _, _| Ok(())).is_err());
    let returns = a.mailbox(1, request.expires_at)?;
    let returned = &returns[0].attachments[0];
    assert_eq!(returned.contents, Contents::Escrow(originals[1].clone()));
    assert_ne!(returned.key, keys[1]);
    a.extract_mailbox(1, &[returned.key], request.expires_at, receive_gear,
        |_, _, _, _, _| Ok(()))?;
    let saved = a.assets(1)?;
    originals[1].position = Position::bag(0)?;
    assert_eq!(saved.items, [originals[1].clone(), paid.items[0].clone()]);
    assert_eq!(saved.gold, paid.gold);
    assert_eq!(saved.next_item_id, paid.next_item_id);
    drop((a, b));
    let (a, b) = open(&file)?;
    assert_eq!(a.assets(1)?, saved);
    assert_eq!(b.assets(2)?, claimed);
    assert!(a.extract_mailbox(1, &[returned.key], request.expires_at, receive_gear,
        |_, _, _, _, _| Ok(())).is_err());
    assert_eq!(a.assets(1)?, saved);
    Ok(())
}

#[test]
fn mailbox_same_account_partial_claim_replay_expiry_and_deletion() -> Result<()> {
    let (file, a, b, mut offers) = fixture("sibling-return", 2)?;
    offers[1].quantity = 2;
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_secs();
    let request = Draft {
        recipient: 3,
        recipient_name: b"C".to_vec(),
        expires_at: now + 1000,
        ..draft("sibling-return")
    };
    let before_post = a.assets(1)?;
    let revision = before_post.revision;
    assert!(
        a.post_player_letter_checked(
            &request,
            revision,
            &offers,
            now,
            debit,
            |_, _, _, _| Ok(()),
            |letters| {
                assert_eq!(letters[0].attachments.len(), 3);
                anyhow::bail!("收件列表构包失败")
            }
        )
        .is_err()
    );
    assert_eq!(a.assets(1)?, before_post);
    assert!(a.mailbox(3, now)?.is_empty());
    assert!(a.post_player_letter_checked(
        &request,
        revision,
        &offers,
        now,
        debit,
        |_, _, _, _| Ok(()),
        |letters| {
            assert_eq!(letters[0].attachments.len(), 3);
            Ok(())
        }
    )?);
    let sender_after_post = a.assets(1)?;
    assert!(a.mailbox(1, now)?.is_empty());
    assert!(b.mailbox(3, now).is_err());
    let incoming = a.mailbox(3, now)?;
    let keys: Vec<_> = incoming[0].claims().map(|(part, _)| part.key).collect();
    assert_eq!(keys.len(), 2);
    a.extract_mailbox(3, &keys[..1], now, receive, |_, _, _, _, _| Ok(()))?;
    let sibling_after_claim = a.assets(3)?;
    assert_eq!(sibling_after_claim.gold, i64::from(request.gold));
    assert_eq!(sibling_after_claim.items.len(), 1);
    assert_eq!(
        sibling_after_claim.items[0].identity(),
        (offers[0].origin_character, offers[0].id)
    );
    let partial = a.mailbox(3, now)?;
    assert_eq!(partial[0].attachments.len(), 1);
    assert_eq!(partial[0].attachments[0].key, keys[1]);
    assert!(a.delete_role(1, "C", |_| Ok(())).is_err());

    // 不同内容不能以原来源结算；原内容在截止秒重放则独立终结未收附件。
    let mut changed = request.clone();
    changed.message.push(b'!');
    assert!(
        a.post_player_letter(
            &changed,
            revision,
            &offers,
            request.expires_at,
            |_, _| unreachable!(),
            |_, _, _, _| unreachable!()
        )
        .is_err()
    );
    assert_eq!(a.mailbox(3, now)?, partial);
    assert!(!a.post_player_letter(
        &request,
        revision,
        &offers,
        request.expires_at,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    assert!(a.mailbox(3, now)?.is_empty()); // 时钟回拨后原附件仍不可领。
    assert!(
        a.extract_mailbox(3, &keys[1..], now, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert_eq!(a.assets(3)?, sibling_after_claim);
    assert_eq!(a.assets(1)?, sender_after_post);
    let returns = a.mailbox(1, now)?;
    assert_eq!(returns.len(), 1);
    let returned = &returns[0];
    assert_eq!(returned.attachments.len(), 1);
    let part = &returned.attachments[0];
    let Contents::Escrow(item) = &part.contents else {
        anyhow::bail!("退回必须是未领原物")
    };
    assert_eq!(item.quantity, 2);
    assert_ne!(part.key, keys[1]);

    // 已到期退回只保护寄件角色。删收件角色、同槽重建、重开均不移交原退件。
    assert!(a.delete_role(0, "A", |_| Ok(())).is_err());
    a.delete_role(1, "C", |_| Ok(()))?;
    let (reopened, _) = open(&file)?;
    let new_role = reopened.create_role(role("C")?, 2, None, |_, role, _| Ok(role.id))?;
    assert_ne!(new_role, 3);
    assert!(reopened.mailbox(3, now).is_err());
    assert!(reopened.mailbox(new_role, now)?.is_empty());
    assert_eq!(reopened.mailbox(1, now)?, returns);
    reopened.extract_mailbox(1, &[part.key], now, receive, |_, _, after, _, remaining| {
        assert_eq!(after.gold, sender_after_post.gold); // 原金币已由 C 领取，邮费也不退。
        assert!(remaining[0].attachments.is_empty());
        Ok(())
    })?;
    let saved = reopened.assets(1)?;
    assert_eq!(saved.items.len(), 2);
    assert!(
        saved
            .items
            .iter()
            .any(|i| i.identity() == item.identity() && i.quantity == 2)
    );
    assert!(!reopened.post_player_letter(
        &request,
        revision,
        &offers,
        request.expires_at + 1,
        |_, _| unreachable!(),
        |_, _, _, _| unreachable!()
    )?);
    assert!(
        reopened
            .extract_mailbox(1, &[part.key], now, receive, |_, _, _, _, _| Ok(()))
            .is_err()
    );
    assert_eq!(reopened.assets(1)?, saved);
    reopened.remove_mailbox(1, &[returned.key], now, |_| Ok(()))?;
    reopened.delete_role(0, "A", |_| Ok(()))?;
    Ok(())
}

#[test]
fn mailbox_open_text_marks_only_projected_page_after_success() -> Result<()> {
    let (file, a, _, _) = fixture("open-read-page", 0)?;
    let mut system = Draft {
        sender: 0,
        recipient: 3,
        sender_code: 0,
        sender_name: b"System".to_vec(),
        recipient_name: Vec::new(),
        postage: 0,
        gold: 0,
        ..draft("open-item")
    };
    assert!(a.deliver_letter(
        &system,
        &[Gift {
            template: 901,
            quantity: 1
        }],
        10
    )?);
    for n in 0..21 {
        system.source = format!("open-text-{n}");
        assert!(a.deliver_letter(&system, &[], 10)?);
    }
    let initial = a.mailbox(3, 10)?;
    assert_eq!(initial.len(), 22);
    assert!(initial.iter().all(|l| !l.opened));
    let seen = page(&initial)
        .into_iter()
        .filter(|l| l.text_only)
        .map(|l| l.key)
        .collect::<Vec<_>>();
    assert_eq!(seen.len(), 19);
    assert!(
        a.open_mailbox(3, 10, true, |letters, changed| -> Result<()> {
            assert!(changed);
            assert!(letters.iter().all(|l| l.opened == seen.contains(&l.key)));
            anyhow::bail!("列表构包失败")
        })
        .is_err()
    );
    assert_eq!(a.mailbox(3, 10)?, initial);
    a.open_mailbox(3, 10, false, |letters, changed| {
        assert!(!changed);
        assert_eq!(letters, initial.as_slice());
        Ok(())
    })?;
    assert_eq!(a.mailbox(3, 10)?, initial);

    a.open_mailbox(3, 10, true, |letters, changed| {
        assert!(changed);
        assert!(letters.iter().all(|l| l.opened == seen.contains(&l.key)));
        let visible = page(letters);
        assert_eq!(visible.len(), 20);
        Ok(())
    })?;
    let (reopened, _) = open(&file)?;
    let after = reopened.mailbox(3, 10)?;
    assert_eq!(after.len(), initial.len());
    assert!(after.iter().all(|l| l.opened == seen.contains(&l.key)));
    assert!(after.iter().all(|l| !l.opened || l.text_only));
    reopened.open_mailbox(3, 10, true, |letters, changed| {
        assert!(!changed);
        assert_eq!(letters, after.as_slice());
        Ok(())
    })?;
    assert_eq!(reopened.mailbox(3, 10)?, after);
    Ok(())
}

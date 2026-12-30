use super::*;
use s9_store::mailbox::page;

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

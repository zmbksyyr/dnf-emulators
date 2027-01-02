use super::*;
use crate::{ClientSession, MailPolicy, session::Scene};
use game::Repository;
use wire::town::Location;

#[test]
fn mailbox_observed_town_scenes_allow_receipts_and_notices() -> Result<()> {
    let app = inbox(&Config {
        database: ":memory:".into(),
        mail_policy: Some(MailPolicy {
            server: 7, group: 9, lifetime_seconds: 60, base_fee: 1,
            fee_per_item: 2, gold_percent: 0, gold_fee_cap: 0,
        }),
        ..Default::default()
    })?;
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", NOW)?;
    client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), NOW)?;
    client.dispatch(&app, 666, 3, &[], NOW)?;
    let who = client.session.selected.unwrap();
    assert_eq!(who, 2);
    let name = mailbox::encode_text(&app.db.role_at_slot(2)?.name)?;
    let mut query = (name.len() as u32).to_le_bytes().to_vec();
    query.extend(&name);
    query.push(7);
    let mut send = (name.len() as u32).to_le_bytes().to_vec();
    send.extend(name);
    send.extend([0; 4 + 11]);
    send.extend(4u32.to_le_bytes());
    send.extend(b"note");
    send.extend(0u32.to_le_bytes());
    send.push(7);

    // 使用已登录的测试角色合成原版确认过的城镇场景，不启动其他频道入口。
    for (channel, town, area) in [(16, 38, 1), (16, 140, 1), (94, 197, 0)] {
        client.session.channel = channel;
        client.session.loc = Location::new(town, area, 1, 1);
        assert_eq!(client.session.mailbox_character(), Some(who));
        assert_eq!(client.session.mailbox_notice_character(), Some(who));
        assert!(client.session.mailbox_sender_character().is_none());
        let letter = draft(&format!("receive-town-{channel}-{town}"))?;
        assert!(app.deliver_system_letter(&letter, &[INK], NOW)?);
        assert!(client.has_mailbox_notice(NOW));
        let pushed = client.expire(&app, NOW)?.unwrap();
        assert_eq!(pushed.iter().map(|packet| packet.id).collect::<Vec<_>>(), [97, 99]);
        assert_eq!(pushed[1], mailbox::alarm(1)?);
        let before = app.assets(who)?;
        let pending = app.db.mailbox(who, NOW)?;
        let key = pending[0].attachments[0].key;
        let detail = pending[0].key;
        assert_eq!(app.dispatch(&mut client.session, OPEN, &[0], NOW)?, [mailbox::open_ack(), pushed[0].clone()]);
        assert!(app.dispatch(&mut client.session, mailbox::QUERY_RECIPIENT, &query, NOW).is_err());
        assert!(client.dispatch(&app, mailbox::SEND, 4, &send, NOW).is_err());
        for state in [2, 3] {
            let mut change = request(REMOVE, &[detail]);
            let end = change.len() - 2;
            change[end..].copy_from_slice(&u16::to_le_bytes(state));
            assert!(app.dispatch(&mut client.session, REMOVE, &change, NOW).is_err());
        }
        assert!(app.dispatch(&mut client.session, REMOVE, &request(REMOVE, &[detail]), NOW).is_err());
        assert_eq!(app.assets(who)?, before);
        assert_eq!(app.db.mailbox(who, NOW)?, pending);

        let extract = request(EXTRACT, &[key]);
        let extracted = app.dispatch(&mut client.session, EXTRACT, &extract, NOW)?;
        assert_eq!(extracted[0], mailbox::extract_ack(&[(detail, key)])?);
        assert_eq!(extracted.last(), Some(&mailbox::alarm(0)?));
        let after = app.assets(who)?;
        let amount = |assets: &game::inventory::Assets| assets.items.iter()
            .filter(|item| item.template == INK.template).map(|item| item.quantity).sum::<u32>();
        assert_eq!(amount(&after), amount(&before) + INK.quantity);
        assert_eq!((after.revision, after.gold), (before.revision + 1, before.gold));
        assert!(app.dispatch(&mut client.session, EXTRACT, &extract, NOW).is_err());
        assert_eq!(app.assets(who)?, after);
        let removed = app.dispatch(&mut client.session, REMOVE, &request(REMOVE, &[detail]), NOW)?;
        assert_eq!(removed, [mailbox::remove_ack(&[detail])?, wire::n(97, [0; 6]), mailbox::alarm(0)?]);
        assert!(!app.deliver_system_letter(&letter, &[INK], NOW)?);
        assert_eq!(app.assets(who)?, after);
    }

    let d = draft("unconfirmed-scene-notice")?;
    assert!(app.deliver_system_letter(&d, &[INK], NOW)?);
    let pending = app.db.mailbox(who, NOW)?;
    let key = pending[0].attachments[0].key;
    let before = app.assets(who)?;
    for (channel, town, area, scene) in [
        (94, 197, 1, Scene::Town), (91, 197, 0, Scene::Town),
        (16, 140, 1, Scene::Solo), (11, 38, 1, Scene::Selection),
    ] {
        client.session.channel = channel;
        client.session.loc = Location::new(town, area, 1, 1);
        client.session.scene = scene;
        assert!(!client.has_mailbox_notice(NOW));
        assert!(client.expire(&app, NOW)?.is_none());
        assert!(client.session.mailbox_notice_character().is_none());
        if scene == Scene::Selection {
            assert!(app.dispatch(&mut client.session, OPEN, &[0], NOW).is_err());
            assert!(
                app.dispatch(&mut client.session, EXTRACT, &request(EXTRACT, &[key]), NOW)
                    .is_err()
            );
        }
        assert_eq!(app.db.mailbox(who, NOW)?, pending);
        assert_eq!(app.assets(who)?, before);
    }
    client.session.channel = 94;
    client.session.loc = Location::new(197, 0, 1, 1);
    client.session.scene = Scene::Town;
    assert!(client.has_mailbox_notice(NOW));
    assert_eq!(client.expire(&app, NOW)?.unwrap()[1], mailbox::alarm(1)?);
    assert!(!client.has_mailbox_notice(NOW));
    assert_eq!(app.assets(who)?, before);
    Ok(())
}

#[test]
fn mailbox_active_receipt_follows_bound_role_without_automatic_notice() -> Result<()> {
    let app = inbox(&Config {
        database: ":memory:".into(),
        ..Default::default()
    })?;
    let mut client = ClientSession::new(11, 33102);
    client.dispatch(&app, 1, 1, b"\x05\0\0\x0010001", NOW)?;
    client.dispatch(&app, 4, 2, &1u16.to_le_bytes(), NOW)?;
    client.dispatch(&app, 666, 3, &[], NOW)?;
    let who = client.session.selected.unwrap();
    let (mut other, _) = login(&app, 11, 2);
    let other_id = other.selected.unwrap();
    let other_assets = app.assets(other_id)?;
    for (index, (channel, scene)) in [
        (94, Scene::Town),
        (91, Scene::Town),
        (11, Scene::Gate),
        (11, Scene::SoloSelection),
        (11, Scene::Loading),
        (16, Scene::Solo),
        (11, Scene::Training),
        (91, Scene::Island),
    ]
    .into_iter()
    .enumerate()
    {
        client.session.channel = channel;
        client.session.scene = scene;
        client.session.loc = Location::new(197, 1, 1, 1);
        assert_eq!(client.session.mailbox_character(), Some(who));
        assert!(client.session.mailbox_notice_character().is_none());
        assert!(client.session.mailbox_sender_character().is_none());
        let letter = draft(&format!("active-receipt-{index}"))?;
        assert!(app.deliver_system_letter(&letter, &[INK], NOW)?);
        assert!(!client.has_mailbox_notice(NOW));
        assert!(client.expire(&app, NOW)?.is_none());
        let pending = app.db.mailbox(who, NOW)?;
        let detail = pending[0].key;
        let key = pending[0].attachments[0].key;
        let before = app.assets(who)?;
        let opened = app.dispatch(&mut client.session, OPEN, &[0], NOW)?;
        assert_eq!(opened[0], mailbox::open_ack());
        assert_eq!(opened[1].id, mailbox::LIST);
        let mut stale = client.session.clone();
        stale.role = None;
        assert!(
            app.dispatch(&mut stale, EXTRACT, &request(EXTRACT, &[key]), NOW)
                .is_err()
        );
        other.channel = channel;
        other.scene = scene;
        assert!(
            app.dispatch(&mut other, EXTRACT, &request(EXTRACT, &[key]), NOW)
                .is_err()
        );
        assert_eq!(app.assets(other_id)?, other_assets);
        assert_eq!(app.assets(who)?, before);
        assert_eq!(app.db.mailbox(who, NOW)?, pending);
        let extracted =
            app.dispatch(&mut client.session, EXTRACT, &request(EXTRACT, &[key]), NOW)?;
        assert_eq!(extracted[0], mailbox::extract_ack(&[(detail, key)])?);
        assert_eq!(extracted.last(), Some(&mailbox::alarm(0)?));
        let after = app.assets(who)?;
        let amount = |assets: &game::inventory::Assets| {
            assets
                .items
                .iter()
                .filter(|item| item.template == INK.template)
                .map(|item| item.quantity)
                .sum::<u32>()
        };
        assert_eq!(amount(&after), amount(&before) + INK.quantity);
        assert_eq!(
            (after.revision, after.gold),
            (before.revision + 1, before.gold)
        );
        assert!(
            app.dispatch(&mut client.session, EXTRACT, &request(EXTRACT, &[key]), NOW)
                .is_err()
        );
        let removed = app.dispatch(
            &mut client.session,
            REMOVE,
            &request(REMOVE, &[detail]),
            NOW,
        )?;
        assert_eq!(
            removed,
            [
                mailbox::remove_ack(&[detail])?,
                wire::n(97, [0; 6]),
                mailbox::alarm(0)?
            ]
        );
        assert_eq!(app.assets(who)?, after);
        assert!(!app.deliver_system_letter(&letter, &[INK], NOW)?);
        assert_eq!(client.session.scene, scene);
    }
    client.session.channel = 11;
    client.session.scene = Scene::Town;
    assert!(!client.has_mailbox_notice(NOW));
    Ok(())
}

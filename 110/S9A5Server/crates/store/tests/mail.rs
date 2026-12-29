use anyhow::Result;
use game::{
    Role,
    accounts::AccountId,
    inventory::{AssetRepository, Assets, Item, Position},
};
use rusqlite::Connection;
use s9_store::{Database, MailAttachment, MailState, Store};
use std::{path::PathBuf, sync::Barrier};

const OWNER: AccountId = AccountId(17);
const OTHER: AccountId = AccountId(23);
const PARCEL: MailAttachment = MailAttachment {
    template: 301,
    quantity: 3,
    expires_at: 100,
};

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

fn role() -> Result<Role> {
    Ok(serde_json::from_value(serde_json::json!({
        "id":1, "name":"Receiver", "job":1, "grow":1, "level":1,
        "stage":0, "bonus_sp":0, "bonus_tp":0, "skills":[]
    }))?)
}

fn fixture(name: &str) -> Result<(Scratch, Store, Store)> {
    let path =
        std::env::temp_dir().join(format!("store-mail-{name}-{}.sqlite", std::process::id()));
    let db =
        Database::open_with_secondary(&path, OWNER, &[(role()?, None)], false, Some(OTHER), None)?;
    Ok((Scratch(path), db.bind(OWNER)?, db.bind(OTHER)?))
}

// 仓储只验证事务和实物增量。物品定义与背包分配由应用层的真实入包用例覆盖。
fn put_in_bag(assets: &mut Assets, role: &Role, attachment: MailAttachment) -> Result<()> {
    assert_eq!(assets.character, role.id);
    assets.items.push(Item {
        id: assets.next_item_id,
        origin_character: assets.character,
        template: attachment.template,
        quantity: attachment.quantity,
        position: Position::bag(64)?,
        durability: None,
        metadata: serde_json::Value::Null,
        sort_locked: false,
        trade_lock_until: None,
    });
    assets.next_item_id += 1;
    Ok(())
}

#[test]
fn mail_delivery_is_bound_to_the_recipient_and_stable_source() -> Result<()> {
    let (file, a, b) = fixture("recipient")?;
    let second = b.create_role(role()?, 1, None, |_, role, _| Ok(role.id))?;
    for source in ["", " ", "a b", "a\0b", "a\nb", &"界".repeat(43)] {
        assert!(a.deliver_mail(1, source, PARCEL, 1).is_err());
    }
    assert!(a.deliver_mail(1, "late", PARCEL, 100).is_err());
    assert!(a.deliver_mail(99, "missing", PARCEL, 1).is_err());
    assert!(a.deliver_mail(1, "a", PARCEL, 1)?);
    assert!(!a.deliver_mail(1, "a", PARCEL, 2)?);
    let sibling = Role {
        name: "Sibling".into(),
        ..role()?
    };
    let sibling = a.create_role(sibling, 2, None, |_, role, _| Ok(role.id))?;
    assert!(a.pending_mail(sibling, 1)?.is_empty());
    assert!(
        a.claim_mail(sibling, "a", 1, |_, _, _| unreachable!())
            .is_err()
    );
    for different in [
        MailAttachment {
            template: 302,
            ..PARCEL
        },
        MailAttachment {
            quantity: 1,
            ..PARCEL
        },
        MailAttachment {
            expires_at: 101,
            ..PARCEL
        },
    ] {
        assert!(a.deliver_mail(1, "a", different, 2).is_err());
    }
    assert!(b.deliver_mail(1, "a", PARCEL, 1).is_err());
    assert!(b.pending_mail(1, 1).is_err());
    assert!(b.mail(1, "a").is_err());
    assert!(b.claim_mail(1, "a", 1, |_, _, _| unreachable!()).is_err());
    assert!(b.expire_mail(1, "a", 100).is_err());
    assert!(b.deliver_mail(second, "a", PARCEL, 1)?);
    assert!(a.mail(second, "a").is_err());
    let early = MailAttachment {
        expires_at: 80,
        ..PARCEL
    };
    assert!(a.deliver_mail(1, "c", early, 1)?);
    assert!(a.deliver_mail(1, "b", early, 1)?);
    drop((a, b));
    let a = Store::open(&file.0, OWNER, &[], false)?;
    assert_eq!(
        a.pending_mail(1, 79)?,
        [
            ("b".into(), early),
            ("c".into(), early),
            ("a".into(), PARCEL)
        ]
    );
    assert_eq!(a.pending_mail(1, 80)?, [("a".into(), PARCEL)]);
    assert_eq!(a.pending_mail(1, 79)?, [("a".into(), PARCEL)]);
    assert!(!a.expire_mail(1, "a", 99)?);
    assert!(a.claim_mail(1, "a", 100, |_, _, _| unreachable!()).is_err());
    assert!(a.pending_mail(1, 100)?.is_empty());
    for source in ["a", "b", "c"] {
        assert!(!a.expire_mail(1, source, 100)?);
        assert_eq!(a.mail(1, source)?.state, MailState::Expired);
    }
    assert!(!a.deliver_mail(1, "a", PARCEL, 101)?);
    a.delete_role(0, "Receiver", |_| Ok(()))?;
    let (slot, fresh) = a.create_role(role()?, 1, None, |slot, role, _| Ok((slot, role.id)))?;
    assert_eq!(slot, 0);
    assert!(fresh > sibling);
    assert!(a.pending_mail(fresh, 1)?.is_empty());
    assert!(a.deliver_mail(1, "a", PARCEL, 1).is_err());
    assert!(
        a.claim_mail(fresh, "a", 1, |_, _, _| unreachable!())
            .is_err()
    );
    let b = Store::open(&file.0, OTHER, &[], false)?;
    assert_eq!(b.mail(second, "a")?.state, MailState::Pending);
    Ok(())
}

#[test]
fn mail_expiry_observed_in_service_survives_a_clock_rollback() -> Result<()> {
    let (file, a, b) = fixture("clock")?;
    let (_other_file, unrelated, _other) = fixture("other-clock")?;
    let sibling = a.create_role(
        Role {
            name: "Sibling".into(),
            ..role()?
        },
        2,
        None,
        |_, r, _| Ok(r.id),
    )?;
    let before = a.assets(1)?;
    for source in ["claim", "list", "retry", "explicit"] {
        a.deliver_mail(1, source, PARCEL, 1)?;
    }
    a.deliver_mail(sibling, "list", PARCEL, 1)?;
    unrelated.deliver_mail(1, "list", PARCEL, 1)?;
    assert!(b.pending_mail(1, 100).is_err());
    assert!(b.claim_mail(1, "claim", 100, put_in_bag).is_err());
    let (pending, writes) = s9_store::observe_writes(|| a.pending_mail(1, 99));
    assert_eq!(pending?.len(), 4);
    assert_eq!(writes.commits, 0);
    assert!(a.expire_mail(1, "explicit", 100)?);
    assert!(!a.deliver_mail(1, "retry", PARCEL, 100)?);
    assert_eq!(a.mail(1, "retry")?.state, MailState::Expired);
    let failed = a
        .claim_mail(1, "claim", 100, |_, _, _| unreachable!())
        .unwrap_err();
    assert_eq!(failed.to_string(), "系统信件已过期");
    assert_eq!(a.mail(1, "claim")?.state, MailState::Expired);
    assert_eq!(a.mail(1, "list")?.state, MailState::Pending);

    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "CREATE TRIGGER abort_expiry AFTER UPDATE OF state ON system_mail
         BEGIN SELECT RAISE(ABORT,'expiry rollback'); END;",
    )?;
    assert!(a.pending_mail(1, 100).is_err());
    assert_eq!(a.mail(1, "list")?.state, MailState::Pending);
    db.execute_batch("DROP TRIGGER abort_expiry")?;
    assert!(a.pending_mail(1, 100)?.is_empty());
    assert_eq!(a.mail(sibling, "list")?.state, MailState::Pending);
    assert_eq!(unrelated.mail(1, "list")?.state, MailState::Pending);
    drop((a, b, db));
    let a = Store::open(&file.0, OWNER, &[], false)?;
    assert!(a.pending_mail(1, 1)?.is_empty());
    for source in ["claim", "list", "retry", "explicit"] {
        assert!(!a.deliver_mail(1, source, PARCEL, 1)?);
        assert!(a.claim_mail(1, source, 1, put_in_bag).is_err());
        assert_eq!(a.mail(1, source)?.state, MailState::Expired);
    }
    assert_eq!(a.assets(1)?, before);
    Ok(())
}

#[test]
fn mail_only_blocks_deletion_while_claimable() -> Result<()> {
    let (_file, a, _b) = fixture("deletion")?;
    let active = MailAttachment {
        expires_at: i64::MAX as u64,
        ..PARCEL
    };
    a.deliver_mail(1, "active", active, 1)?;
    a.deliver_mail(1, "stale", PARCEL, 1)?;
    assert!(a.delete_role(0, "Receiver", |_| Ok(())).is_err());
    a.claim_mail(1, "active", 2, put_in_bag)?;
    // 名册投影失败时，清理和删角一起回滚。未显式处理到期的旧件仍可读回。
    assert!(
        a.delete_role::<()>(0, "Receiver", |_| anyhow::bail!("projection failed"))
            .is_err()
    );
    assert_eq!(a.mail(1, "active")?.state, MailState::Claimed);
    assert_eq!(a.mail(1, "stale")?.state, MailState::Pending);
    a.delete_role(0, "Receiver", |_| Ok(()))?;
    assert!(a.mail(1, "stale").is_err());
    Ok(())
}

#[test]
fn mail_claim_rolls_back_the_bag_and_survives_reopen() -> Result<()> {
    let (file, a, _b) = fixture("claim")?;
    let before = a.assets(1)?;
    assert!(a.deliver_mail(1, "one", PARCEL, 1)?);
    assert!(a.claim_mail(1, "one", 2, |_, _, _| Ok(())).is_err());
    assert!(
        a.claim_mail(1, "one", 2, |assets, role, item| {
            put_in_bag(assets, role, item)?;
            anyhow::bail!("projection failed")
        })
        .is_err()
    );
    let sql = Connection::open(&file.0)?;
    sql.execute_batch(
        "CREATE TRIGGER abort_claim AFTER UPDATE OF state ON system_mail
         BEGIN SELECT RAISE(ABORT,'claim rollback'); END;",
    )?;
    assert!(a.claim_mail(1, "one", 2, put_in_bag).is_err());
    assert_eq!(a.assets(1)?, before);
    assert_eq!(a.mail(1, "one")?.state, MailState::Pending);
    sql.execute_batch("DROP TRIGGER abort_claim")?;
    let saved = a.claim_mail(1, "one", 3, put_in_bag)?;
    assert_eq!(saved.revision, before.revision + 1);
    assert_eq!(saved.items[0].quantity, PARCEL.quantity);
    drop((sql, a, _b));
    let reopened = Store::open(&file.0, OWNER, &[], false)?;
    assert_eq!(reopened.mail(1, "one")?.state, MailState::Claimed);
    assert!(!reopened.deliver_mail(1, "one", PARCEL, 4)?);
    assert!(
        reopened
            .claim_mail(1, "one", 4, |_, _, _| unreachable!())
            .is_err()
    );
    assert!(!reopened.expire_mail(1, "one", 100)?);
    assert_eq!(reopened.assets(1)?, saved);
    reopened.delete_role(0, "Receiver", |_| Ok(()))?;
    Ok(())
}

#[test]
fn mail_expiry_and_claim_have_one_winner_across_connections() -> Result<()> {
    expiry_race(false)?;
    expiry_race(true)
}

fn expiry_race(batch: bool) -> Result<()> {
    let (file, a, _b) = fixture(if batch { "race-batch" } else { "race" })?;
    a.deliver_mail(1, "race", PARCEL, 1)?;
    let other = Store::open(&file.0, OWNER, &[], false)?;
    let start = Barrier::new(2);
    let (claimed, expired) = std::thread::scope(|scope| {
        let claim = scope.spawn(|| {
            start.wait();
            a.claim_mail(1, "race", 99, put_in_bag)
        });
        start.wait();
        let expired = if batch {
            other.expire_due_mail(100).map(|n| n == 1)
        } else {
            other.expire_mail(1, "race", 100)
        };
        (claim.join().unwrap(), expired)
    });
    let expired = expired?;
    assert_ne!(claimed.is_ok(), expired);
    if let Err(error) = claimed {
        assert_eq!(error.to_string(), "系统信件已处理");
    }
    let state = a.mail(1, "race")?.state;
    assert_eq!(
        state,
        if expired {
            MailState::Expired
        } else {
            MailState::Claimed
        }
    );
    assert_eq!(other.assets(1)?.items.len(), usize::from(!expired));
    Ok(())
}

#[test]
fn mail_expiry_only_closes_due_pending_rows_for_the_bound_account() -> Result<()> {
    let (file, a, b) = fixture("deadline")?;
    let sibling = a.create_role(
        Role {
            name: "Sibling".into(),
            ..role()?
        },
        2,
        None,
        |_, r, _| Ok(r.id),
    )?;
    let other = b.create_role(role()?, 1, None, |_, r, _| Ok(r.id))?;
    for (store, role) in [(&a, 1), (&a, sibling), (&b, other)] {
        store.deliver_mail(role, "due", PARCEL, 1)?;
    }
    let later = MailAttachment {
        expires_at: 101,
        ..PARCEL
    };
    a.deliver_mail(1, "later", later, 1)?;
    a.deliver_mail(1, "taken", PARCEL, 1)?;
    let saved = a.claim_mail(1, "taken", 99, put_in_bag)?;
    assert_eq!(a.expire_due_mail(99)?, 0);
    assert_eq!(a.expire_due_mail(100)?, 2);
    assert_eq!(a.expire_due_mail(100)?, 0);
    assert_eq!(b.mail(other, "due")?.state, MailState::Pending);
    assert_eq!(a.mail(sibling, "due")?.state, MailState::Expired);
    drop((a, b));

    let a = Store::open(&file.0, OWNER, &[], false)?;
    let due = a.mail(1, "due")?;
    assert_eq!((due.state, due.attachment), (MailState::Expired, PARCEL));
    assert_eq!(a.mail(1, "taken")?.state, MailState::Claimed);
    assert_eq!(a.pending_mail(1, 1)?, [("later".to_owned(), later)]);
    assert!(!a.deliver_mail(1, "due", PARCEL, 1)?);
    assert!(a.claim_mail(1, "due", 1, put_in_bag).is_err());
    assert_eq!(a.assets(1)?, saved);
    Ok(())
}

#[test]
fn mail_expiry_retries_only_unfinished_batches_after_late_failure() -> Result<()> {
    let (file, a, _b) = fixture("batch")?;
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "WITH RECURSIVE ids(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM ids WHERE i<260)
         INSERT INTO system_mail SELECT 1,'batch-'||i,301,3,100,'pending' FROM ids;
         CREATE TRIGGER fail_second_batch AFTER UPDATE OF state ON system_mail
         WHEN (SELECT count(*) FROM system_mail WHERE state='expired')=130
         BEGIN SELECT RAISE(ABORT,'late'); END;",
    )?;
    assert!(a.expire_due_mail(100).is_err());
    // 首批独立提交，故障所在批次全部撤销。
    assert_eq!(a.pending_mail(1, 99)?.len(), 260 - 128);
    db.execute_batch("DROP TRIGGER fail_second_batch")?;
    drop((a, _b, db));
    let reopened = Store::open(&file.0, OWNER, &[], false)?;
    assert_eq!(reopened.expire_due_mail(100)?, 260 - 128);
    assert_eq!(reopened.expire_due_mail(100)?, 0);
    assert!(reopened.pending_mail(1, 1)?.is_empty());
    assert_eq!(reopened.mail(1, "batch-260")?.state, MailState::Expired);
    Ok(())
}

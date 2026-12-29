use anyhow::Result;
use game::{Role, accounts::AccountId, guilds::Invitation};
use game::{guilds::gold::{Action, Entry, Order}, inventory::AssetRepository};
use rusqlite::Connection;
use s9_store::{ContactAction, Database, GuildAction, Store};
use std::{path::PathBuf, sync::Barrier};

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

fn role(id: u16) -> Result<Role> {
    Ok(serde_json::from_value(serde_json::json!({
        "id":id, "name":format!("Role{id}"), "job":1, "grow":1, "level":1,
        "stage":0, "bonus_sp":0, "bonus_tp":0, "skills":[]
    }))?)
}

fn open(file: &Scratch) -> Result<(Store, Store)> {
    let db = Database::open_with_secondary(
        &file.0,
        AccountId(17),
        &[(role(1)?, None), (role(2)?, None)],
        false,
        Some(AccountId(23)),
        None,
    )?;
    Ok((db.bind(AccountId(17))?, db.bind(AccountId(23))?))
}

fn fixture(name: &str) -> Result<(Scratch, Store, Store)> {
    let file = Scratch(
        std::env::temp_dir().join(format!("store-guilds-{name}-{}.sqlite", std::process::id())),
    );
    let (a, b) = open(&file)?;
    let third = b.create_role(role(3)?, 1, None, |_, r, _| Ok(r.id))?;
    assert_eq!(third, 3);
    Ok((file, a, b))
}

fn create(store: &Store, actor: u16, name: &str) -> Result<u32> {
    let guild = store.create_guild(actor, name, |role, proposed| {
        assert_eq!((role.id, proposed), (actor, name));
        Ok(())
    })?;
    Ok(guild.state().id)
}

fn invite(peer: &Store, target: u16) -> GuildAction<'_> {
    GuildAction::Invite { peer, target, now: 10, lifetime: 10, capacity: 3 }
}

fn accept(invite: Invitation) -> GuildAction<'static> {
    GuildAction::Accept { invite, now: 11, capacity: 3 }
}

#[test]
fn guild_gold_rollback_removal_reopen_and_personal_refund() -> Result<()> {
    let (file, a, b) = fixture("gold-removal")?;
    let guild = create(&a, 1, "One")?;
    let invitation = a.change_guild(1, guild, 1, invite(&b, 3))?.1.unwrap();
    b.change_guild(3, guild, 2, accept(invitation))?;
    let before = b.edit_assets(3, b.asset_revision(3)?, |bag, _| {
        bag.gold = 100;
        Ok(())
    })?;
    let deposit = Order {
        source: "deposit", guild, asset_revision: before.revision, amount: 80,
        action: Action::Hold { roster_revision: 3 },
    };
    let submit = |store: &Store, order| {
        store.escrow_guild_gold(3, order, |_| Ok(Some(100)), |_, _| Ok(()))
    };
    assert!(submit(&a, deposit).is_err());
    assert!(a.personal_guild_gold(3).is_err());
    assert!(a.guild_gold_ledger(2).is_err());
    assert!(b.escrow_guild_gold(3, deposit, |_| Ok(None), |_, _| anyhow::bail!("projection")).is_err());
    let db = Connection::open(&file.0)?;
    db.execute_batch(
        "CREATE TRIGGER skip_receipt BEFORE INSERT ON guild_gold_escrow BEGIN SELECT RAISE(IGNORE); END;"
    )?;
    assert!(submit(&b, deposit).is_err());
    assert_eq!(b.assets(3)?, before);
    assert!(a.guild_gold_ledger(1)?.entries.is_empty());
    db.execute_batch("DROP TRIGGER skip_receipt")?;
    assert!(submit(&b, deposit)?);
    let refund = Order {
        source: "part", amount: 30, asset_revision: b.asset_revision(3)?,
        action: Action::Refund { original: "deposit", roster_revision: Some(3) }, ..deposit
    };
    assert!(submit(&b, refund)?);
    assert!(!submit(&b, refund)?);
    assert_eq!(b.assets(3)?.gold, 50);
    db.execute_batch(
        "CREATE TRIGGER skip_detach BEFORE UPDATE OF detached ON guild_gold_escrow
         BEGIN SELECT RAISE(IGNORE); END;"
    )?;
    assert!(a.change_guild(1, guild, 3, GuildAction::Remove(3)).is_err());
    assert_eq!(b.guild_gold_ledger(3)?.balance, 50);
    assert!(!b.personal_guild_gold(3)?[0].detached);
    db.execute_batch("DROP TRIGGER skip_detach")?;
    a.change_guild(1, guild, 3, GuildAction::Remove(3))?;
    assert!(b.delete_role(0, "Role3", |_| Ok(())).is_err());
    drop((db, a, b));

    let (a, b) = open(&file)?;
    let ledger = a.guild_gold_ledger(1)?;
    assert_eq!(ledger.balance, 0);
    assert_eq!(ledger.entries, [
        Entry::Hold { character: 3, amount: 80, detached: 50 },
        Entry::Refund { character: 3, amount: 30 },
    ]);
    assert!(b.guild_gold_ledger(3).is_err());
    assert!(!submit(&b, deposit)?);
    assert!(!submit(&b, refund)?);
    let rest = Order {
        source: "rest", amount: 50, asset_revision: b.asset_revision(3)?,
        action: Action::Refund { original: "deposit", roster_revision: None }, ..deposit
    };
    let current = b.assets(3)?;
    assert!(b.escrow_guild_gold(3, rest, |_| Ok(Some(99)), |_, _| Ok(())).is_err());
    assert!(b.escrow_guild_gold(3, rest, |_| Ok(None), |_, _| anyhow::bail!("projection")).is_err());
    assert_eq!(b.assets(3)?, current);
    assert_eq!(b.personal_guild_gold(3)?[0].remaining, 50);
    assert!(submit(&b, rest)?);
    assert!(!submit(&b, rest)?);
    assert!(b.personal_guild_gold(3)?.is_empty());
    assert_eq!(b.assets(3)?.gold, 100);
    assert_eq!(a.guild_gold_ledger(1)?, ledger);
    b.delete_role(0, "Role3", |_| Ok(()))?;
    assert_eq!(a.guild_gold_ledger(1)?, ledger);
    Ok(())
}

#[test]
fn guild_gold_competing_refunds_commit_only_one_wallet_change() -> Result<()> {
    let (file, a, _) = fixture("gold-race")?;
    let guild = create(&a, 1, "One")?;
    let before = a.edit_assets(1, a.asset_revision(1)?, |bag, _| {
        bag.gold = 90;
        Ok(())
    })?;
    let deposit = Order {
        source: "deposit", guild, amount: 90, asset_revision: before.revision,
        action: Action::Hold { roster_revision: 1 },
    };
    assert!(a.escrow_guild_gold(1, deposit, |_| Ok(None), |_, _| Ok(()))?);
    let (other, _) = open(&file)?;
    let revision = a.asset_revision(1)?;
    let start = Barrier::new(2);
    let refund = |store: &Store, source| {
        let order = Order {
            source, amount: 70, asset_revision: revision,
            action: Action::Refund { original: "deposit", roster_revision: Some(1) }, ..deposit
        };
        start.wait();
        store.escrow_guild_gold(1, order, |_| Ok(None), |_, _| Ok(()))
    };
    let (left, right) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| refund(&other, "other"));
        (refund(&a, "first"), worker.join().unwrap())
    });
    assert_ne!(left.is_ok(), right.is_ok());
    assert_eq!(a.assets(1)?.gold, 70);
    assert_eq!(a.guild_gold_ledger(1)?.balance, 20);
    assert_eq!(a.personal_guild_gold(1)?[0].remaining, 20);
    Ok(())
}

#[test]
fn guilds_check_both_bindings_and_invalidate_invitations_on_creation() -> Result<()> {
    let (file, a, b) = fixture("bindings")?;
    let (_, wrong_peer) = open(&file)?;
    assert!(a.create_guild(3, "Guild", |_, _| unreachable!()).is_err());
    assert!(a.create_guild(1, "Guild", |_, _| anyhow::bail!("ineligible")).is_err());
    assert!(create(&a, 1, "  ").is_err());
    let id = create(&a, 1, "Guild")?;
    assert!(create(&a, 1, "Other").is_err());
    assert!(create(&b, 3, "Guild").is_err());
    assert!(a.guild(3).is_err());
    assert!(b.guild_invitations(1, 10).is_err());
    assert!(a.change_guild(1, id, 1, invite(&wrong_peer, 3)).is_err());
    assert!(a.change_guild(1, id, 1, invite(&a, 3)).is_err());
    assert!(a.change_guild(2, id, 1, invite(&b, 3)).is_err());
    let issued = a.change_guild(1, id, 1, invite(&b, 3))?.1.unwrap();
    let other = create(&b, 3, "Other")?;
    assert_ne!(other, id);
    assert!(b.guild_invitations(3, 11)?.is_empty());
    assert!(b.change_guild(3, id, 3, accept(issued)).is_err());
    assert!(a.change_guild(1, id, 3, invite(&b, 3)).is_err());
    let original = a.guild(1)?.unwrap();
    assert_eq!(original.state().revision, 3);
    assert!(original.state().invitations.is_empty());
    Ok(())
}

#[test]
fn guilds_recheck_receiver_block_and_allow_revocation_or_rejection() -> Result<()> {
    let (_file, a, b) = fixture("blocked")?;
    let id = create(&a, 1, "One")?;
    b.change_contact(3, &a, 1, ContactAction::Block)?;
    assert!(a.change_guild(1, id, 1, invite(&b, 3)).is_err());
    b.change_contact(3, &a, 1, ContactAction::Unblock)?;
    let first = a.change_guild(1, id, 1, invite(&b, 3))?.1.unwrap();
    assert_eq!(a.change_guild(1, id, 2, invite(&b, 3))?, (2, Some(first)));
    assert!(b.guild_invitations(3, 9)?.is_empty());
    assert!(b.guild_invitations(3, 20)?.is_empty());
    b.change_contact(3, &a, 1, ContactAction::Block)?;
    assert!(b.guild_invitations(3, 11)?.is_empty());
    assert!(b.change_guild(3, id, 2, accept(first)).is_err());
    b.change_contact(3, &a, 1, ContactAction::Unblock)?;
    assert_eq!(b.guild_invitations(3, 11)?, [(first, 2, "One".into())]);
    let cancel = GuildAction::Cancel { invite: first, now: 11 };
    assert!(a.change_guild(2, id, 2, cancel).is_err());
    a.change_guild(1, id, 2, cancel)?;
    let second = a.change_guild(1, id, 3, invite(&b, 3))?.1.unwrap();
    assert!(b.change_guild(3, id, 4, accept(first)).is_err());
    b.change_contact(3, &a, 1, ContactAction::Block)?;
    b.change_guild(3, id, 4, GuildAction::Cancel { invite: second, now: 12 })?;
    assert!(a.guild(1)?.unwrap().state().invitations.is_empty());
    Ok(())
}

#[test]
fn guilds_transfer_reopens_and_only_last_master_can_explicitly_disband() -> Result<()> {
    let (file, a, b) = fixture("transfer")?;
    let id = create(&a, 1, "One")?;
    let joined = a.change_guild(1, id, 1, invite(&b, 3))?.1.unwrap();
    let pending = a.change_guild(1, id, 2, invite(&a, 2))?.1.unwrap();
    assert_eq!(b.guild_invitations(3, 11)?[0].1, 3);
    assert!(b.change_guild(3, id, 2, accept(joined)).is_err());
    b.change_guild(3, id, 3, accept(joined))?;
    let leader = a.guild(1)?.unwrap();
    let member = b.guild(3)?.unwrap();
    assert_eq!(leader.state().invitations.get(&2), Some(&pending));
    assert!(member.state().invitations.is_empty());
    assert_eq!(leader.state().members, member.state().members);
    assert_eq!(leader.state().revision, member.state().revision);
    assert!(a.change_guild(1, id, 4, GuildAction::Disband).is_err());
    assert!(b.change_guild(3, id, 4, GuildAction::Transfer(1)).is_err());
    assert!(b.delete_role(0, "Role3", |_| Ok(())).is_err());
    a.change_guild(1, id, 4, GuildAction::Transfer(3))?;
    drop((a, b));

    let (a, b) = open(&file)?;
    let guild = b.guild(3)?.unwrap();
    assert_eq!(a.guild(1)?.unwrap(), guild);
    assert_eq!((guild.state().master, guild.state().revision), (3, 5));
    assert!(guild.state().invitations.is_empty());
    assert!(a.change_guild(2, id, 5, accept(pending)).is_err());
    assert!(a.change_guild(1, id, 5, GuildAction::Remove(3)).is_err());
    assert!(b.change_guild(3, id, 5, GuildAction::Leave).is_err());
    b.change_guild(3, id, 5, GuildAction::Remove(1))?;
    b.change_guild(3, id, 6, invite(&a, 2))?;
    assert!(a.change_guild(1, id, 7, GuildAction::Disband).is_err());
    assert!(b.change_guild(3, id, 6, GuildAction::Disband).is_err());
    assert!(b.delete_role(0, "Role3", |_| Ok(())).is_err());
    assert_eq!(b.change_guild(3, id, 7, GuildAction::Disband)?, (8, None));
    assert!(a.guild_invitations(2, 11)?.is_empty());
    assert!(b.guild(3)?.is_none());
    b.delete_role(0, "Role3", |_| Ok(()))?;
    assert_ne!(create(&a, 1, "One")?, id);
    Ok(())
}

#[test]
fn guilds_competing_acceptances_have_one_winner_and_retire_other_offers() -> Result<()> {
    let (file, a, b) = fixture("race")?;
    let first = create(&a, 1, "One")?;
    let second = create(&a, 2, "Two")?;
    let x = a.change_guild(1, first, 1, invite(&b, 3))?.1.unwrap();
    let y = a.change_guild(2, second, 1, invite(&b, 3))?.1.unwrap();
    let (_, other) = open(&file)?;
    let start = Barrier::new(2);
    let (left, right) = std::thread::scope(|scope| {
        let worker = scope.spawn(|| {
            start.wait();
            other.change_guild(3, second, 2, accept(y))
        });
        start.wait();
        let result = b.change_guild(3, first, 2, accept(x));
        (result, worker.join().unwrap())
    });
    assert_ne!(left.is_ok(), right.is_ok());
    let winner = if left.is_ok() { first } else { second };
    assert_eq!(b.guild(3)?.unwrap().state().id, winner);
    for master in [1, 2] {
        let guild = a.guild(master)?.unwrap();
        assert_eq!(guild.state().revision, 3);
        assert!(guild.state().invitations.is_empty());
        assert_eq!(guild.state().members.contains(&3), guild.state().id == winner);
    }
    b.change_guild(3, winner, 3, GuildAction::Leave)?;
    assert!(b.guild(3)?.is_none());
    assert!(b.guild_invitations(3, 11)?.is_empty());
    Ok(())
}

#[test]
fn guilds_rollback_ignored_cleanup_or_character_deletion() -> Result<()> {
    let (file, a, b) = fixture("ignored")?;
    let first = create(&a, 1, "One")?;
    let second = create(&a, 2, "Two")?;
    let offer = a.change_guild(1, first, 1, invite(&b, 3))?.1.unwrap();
    a.change_guild(2, second, 1, invite(&b, 3))?;
    let before = b.guild_invitations(3, 11)?;
    let db = Connection::open(&file.0)?;
    for ignored in [
        format!("UPDATE ON guilds WHEN OLD.id={second}"),
        format!("DELETE ON guild_invitations WHEN OLD.guild_id={second}"),
    ] {
        db.execute_batch(&format!(
            "CREATE TRIGGER skip_cleanup BEFORE {ignored} BEGIN SELECT RAISE(IGNORE); END;"
        ))?;
        assert!(b.change_guild(3, first, 2, accept(offer)).is_err());
        assert!(b.guild(3)?.is_none());
        assert_eq!(b.guild_invitations(3, 11)?, before);
        assert!(create(&b, 3, "Three").is_err());
        assert!(b.guild(3)?.is_none());
        assert_eq!(b.guild_invitations(3, 11)?, before);
        db.execute_batch("DROP TRIGGER skip_cleanup")?;
    }
    db.execute_batch(
        "CREATE TRIGGER skip_character BEFORE DELETE ON characters
         BEGIN SELECT RAISE(IGNORE); END;",
    )?;
    assert!(b.delete_role(0, "Role3", |_| Ok(())).is_err());
    assert_eq!(b.guild_invitations(3, 11)?, before);
    db.execute_batch("DROP TRIGGER skip_character")?;
    b.change_guild(3, first, 2, accept(offer))?;
    assert!(b.guild_invitations(3, 11)?.is_empty());
    assert_eq!(a.guild(2)?.unwrap().state().revision, 3);
    Ok(())
}

#[test]
fn guilds_failed_admission_or_deletion_restores_invitations_before_slot_reuse() -> Result<()> {
    let (file, a, b) = fixture("rollback")?;
    let first = create(&a, 1, "One")?;
    let second = create(&a, 2, "Two")?;
    let offered = a.change_guild(1, first, 1, invite(&b, 3))?.1.unwrap();
    a.change_guild(2, second, 1, invite(&b, 3))?;
    let before = b.guild_invitations(3, 11)?;
    let db = Connection::open(&file.0)?;
    db.execute_batch(&format!(
        "CREATE TRIGGER fail_join AFTER UPDATE ON guilds WHEN NEW.id={first}
         BEGIN SELECT RAISE(ABORT,'late'); END;"
    ))?;
    assert!(b.change_guild(3, first, 2, accept(offered)).is_err());
    assert!(b.guild(3)?.is_none());
    assert_eq!(b.guild_invitations(3, 11)?, before);
    db.execute_batch("DROP TRIGGER fail_join")?;
    assert!(b.delete_role::<()>(0, "Role3", |_| anyhow::bail!("projection")).is_err());
    assert_eq!(b.guild_invitations(3, 11)?, before);
    b.delete_role(0, "Role3", |_| Ok(()))?;
    let new = b.create_role(role(3)?, 1, None, |_, r, _| Ok(r.id))?;
    assert_ne!(new, 3);
    assert!(b.guild_invitations(new, 11)?.is_empty());
    for master in [1, 2] {
        let guild = a.guild(master)?.unwrap();
        assert_eq!(guild.state().revision, 3);
        assert!(guild.state().invitations.is_empty());
    }
    Ok(())
}

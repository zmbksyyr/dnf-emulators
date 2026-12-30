use super::{Action, change, connect, create, invite, local_config, with_pair};
use crate::{
    App, ClientSession,
    guilds::gold::{
        Action::{Hold, Refund},
        Order, escrow, holdings, ledger,
    },
    parties::Peer,
};
use anyhow::Result;
use game::inventory::AssetRepository;

fn wallet(actor: Peer<'_>, gold: i64) -> Result<i64> {
    let character = actor.member()?.character;
    let db = &actor.app.db;
    Ok(db
        .edit_assets(character, db.asset_revision(character)?, |bag, _| {
            bag.gold = gold;
            Ok(())
        })?
        .revision)
}

#[test]
fn only_owners_recover_principal_after_transfer_leave_or_disband() -> Result<()> {
    with_pair(&local_config(), true, |a, b| {
        let guild = create(a, "Harbor", |_, _| Ok(()))?.state().id;
        let (v, invitation) = change(a, guild, 1, invite(b))?;
        let (v, _) = change(
            b,
            guild,
            v,
            Action::Accept {
                invite: invitation.unwrap(),
                now: 101,
                capacity: 2,
            },
        )?;
        let x = a.member()?.character;
        let y = b.member()?.character;
        let first = Order {
            source: "alice",
            guild,
            amount: 11,
            asset_revision: wallet(a, 41)?,
            action: Hold { roster_revision: v },
        };
        let second = Order {
            source: "bob",
            amount: 37,
            asset_revision: wallet(b, 70)?,
            ..first
        };
        let stale = Peer {
            connection: b.connection,
            ..a
        };
        assert!(ledger(stale).is_err());
        assert!(escrow(stale, first).is_err());
        assert!(
            escrow(
                a,
                Order {
                    amount: 42,
                    ..first
                }
            )
            .is_err()
        );
        assert!(escrow(a, Order { amount: 0, ..first }).is_err());
        assert!(escrow(a, first)?);
        assert!(escrow(b, second)?);
        assert!(!escrow(b, second)?);
        assert!(
            escrow(
                b,
                Order {
                    amount: 36,
                    ..second
                }
            )
            .is_err()
        );
        assert!(escrow(a, second).is_err());
        assert_eq!(ledger(a)?, ledger(b)?);
        assert_eq!(ledger(a)?.balance, 48);
        assert_eq!(holdings(a)?.len(), 1);
        let refund = Order {
            source: "part",
            asset_revision: b.app.assets(y)?.revision,
            amount: 5,
            action: Refund {
                original: "bob",
                roster_revision: Some(v),
            },
            ..second
        };
        assert!(
            escrow(
                a,
                Order {
                    asset_revision: a.app.assets(x)?.revision,
                    ..refund
                }
            )
            .is_err()
        );
        assert!(
            escrow(
                b,
                Order {
                    source: "bob",
                    ..refund
                }
            )
            .is_err()
        );
        assert!(
            escrow(
                b,
                Order {
                    amount: 38,
                    ..refund
                }
            )
            .is_err()
        );
        assert!(
            escrow(
                b,
                Order {
                    action: Refund {
                        original: "bob",
                        roster_revision: None
                    },
                    ..refund
                }
            )
            .is_err()
        );

        let (v, _) = change(a, guild, v, Action::Transfer(y))?;
        assert!(escrow(b, refund).is_err());
        let part = Order {
            action: Refund {
                original: "bob",
                roster_revision: Some(v),
            },
            ..refund
        };
        assert!(escrow(b, part)?);
        assert!(!escrow(b, part)?);
        assert_eq!(b.app.assets(y)?.gold, 38);
        assert_eq!(ledger(a)?.balance, 43);
        let (v, _) = change(a, guild, v, Action::Leave)?;
        assert!(ledger(a).is_err());
        assert_eq!(ledger(b)?.balance, 32);
        assert!(holdings(a)?[0].detached);
        change(b, guild, v, Action::Disband)?;
        assert!(ledger(b).is_err());
        assert_eq!(holdings(b)?[0].remaining, 32);
        assert!(holdings(b)?[0].detached);

        let new = create(b, "Harbor", |_, _| Ok(()))?;
        assert_ne!(new.state().id, guild);
        let empty = ledger(b)?;
        assert!(empty.entries.is_empty());
        let rest = Order {
            source: "rest",
            amount: 32,
            asset_revision: b.app.assets(y)?.revision,
            action: Refund {
                original: "bob",
                roster_revision: None,
            },
            ..second
        };
        assert!(
            escrow(
                b,
                Order {
                    guild: new.state().id,
                    ..rest
                }
            )
            .is_err()
        );
        assert!(escrow(b, rest)?);
        assert!(!escrow(b, rest)?);
        assert_eq!(ledger(b)?, empty);
        assert_eq!(b.app.assets(y)?.gold, 70);
        let old = Order {
            source: "return",
            asset_revision: a.app.assets(x)?.revision,
            action: Refund {
                original: "alice",
                roster_revision: None,
            },
            ..first
        };
        assert!(escrow(a, old)?);
        assert_eq!(a.app.assets(x)?.gold, 41);
        assert!(holdings(a)?.is_empty() && holdings(b)?.is_empty());
        Ok(())
    })
}

#[test]
fn wallet_projection_failure_keeps_the_original_amount_refundable() -> Result<()> {
    let config = local_config();
    let (mut app, _) = App::local_accounts(&config, &mut |_| {})?;
    let alice = connect(&app, config.ordinary, Some("Cloud"))?;
    fn current<'a>(app: &'a App, session: &'a ClientSession) -> Peer<'a> {
        Peer {
            app,
            session,
            connection: 11,
            active: &|id, _| id == 11,
        }
    }
    let a = current(&app, &alice);
    let guild = create(a, "Harbor", |_, _| Ok(()))?.state().id;
    let character = a.member()?.character;
    let hold = Order {
        guild,
        amount: 7,
        source: "hold",
        asset_revision: wallet(a, 8)?,
        action: Hold { roster_revision: 1 },
    };
    assert!(escrow(a, hold)?);
    let before = app.assets(character)?;
    let refund = Order {
        source: "refund",
        asset_revision: before.revision,
        action: Refund {
            original: "hold",
            roster_revision: Some(1),
        },
        ..hold
    };
    let template = std::mem::take(&mut app.wire.characters[0].town);
    let a = current(&app, &alice);
    assert!(escrow(a, refund).is_err());
    assert_eq!(app.assets(character)?, before);
    assert_eq!(ledger(a)?.balance, 7);
    assert_eq!(holdings(a)?[0].remaining, 7);
    app.wire.characters[0].town = template;
    let a = current(&app, &alice);
    assert!(escrow(a, refund)?);
    assert_eq!(ledger(a)?.balance, 0);
    assert_eq!(app.assets(character)?.gold, 8);
    Ok(())
}

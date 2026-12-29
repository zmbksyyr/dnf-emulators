use anyhow::Result;
use game::{Role, accounts::AccountId};
use s9_store::{
    Contact,
    ContactAction::{Add, Block, Remove, Unblock},
    Database, Store,
};
use std::path::{Path, PathBuf};

const A: AccountId = AccountId(17);
const B: AccountId = AccountId(23);
const EMPTY: Contact = Contact {
    friendship: None,
    blocked: false,
    can_contact: true,
};

fn role(name: &str) -> Result<Role> {
    Ok(serde_json::from_value(serde_json::json!({
        "id":1, "name":name, "job":1, "grow":1, "level":1,
        "stage":0, "bonus_sp":0, "bonus_tp":0, "skills":[]
    }))?)
}

fn open(path: &Path) -> Result<(Store, Store)> {
    let db =
        Database::open_with_secondary(path, A, &[(role("First")?, None)], false, Some(B), None)?;
    Ok((db.bind(A)?, db.bind(B)?))
}

fn pair() -> Result<(Store, Store)> {
    let (a, b) = open(Path::new(":memory:"))?;
    let id = b.create_role(role("Second")?, 1, None, |_, role, _| Ok(role.id))?;
    assert_eq!(id, 2);
    Ok((a, b))
}

#[test]
fn social_friendship_and_receiving_blocks_are_independent_and_directional() -> Result<()> {
    let (a, b) = pair()?;
    assert_eq!(a.contact(1, &b, 2)?, EMPTY);
    let friend = a.change_contact(1, &b, 2, Add)?;
    let id = friend.friendship.unwrap();
    assert_eq!(a.change_contact(1, &b, 2, Add)?, friend);
    assert_eq!(b.contact(2, &a, 1)?, EMPTY);
    let blocked = a.change_contact(1, &b, 2, Block)?;
    assert_eq!(
        blocked,
        Contact {
            blocked: true,
            ..friend
        }
    );
    assert_eq!(a.change_contact(1, &b, 2, Block)?, blocked);
    let reverse = b.change_contact(2, &a, 1, Add)?;
    assert!(reverse.friendship.is_some() && !reverse.can_contact && !reverse.blocked);
    assert!(b.change_contact(2, &a, 1, Remove(id)).is_err());
    assert_eq!(b.contact(2, &a, 1)?, reverse);
    b.change_contact(2, &a, 1, Block)?;
    assert!(!a.contact(1, &b, 2)?.can_contact);
    a.change_contact(1, &b, 2, Unblock)?;
    assert!(b.contact(2, &a, 1)?.can_contact);
    assert!(!a.change_contact(1, &b, 2, Unblock)?.can_contact);
    b.change_contact(2, &a, 1, Unblock)?;
    assert_eq!(a.contact(1, &b, 2)?, friend);
    Ok(())
}

#[test]
fn social_requires_the_bound_database_and_both_role_owners() -> Result<()> {
    let (a, b) = pair()?;
    let (_, other) = pair()?;
    for (id, peer, target) in [
        (1, &a, 1),
        (1, &a, 2),
        (2, &a, 1),
        (1, &b, 9),
        (1, &other, 2),
    ] {
        assert!(a.contact(id, peer, target).is_err());
        assert!(a.change_contact(id, peer, target, Add).is_err());
    }
    let sibling = a.create_role(role("Sibling")?, 2, None, |_, role, _| Ok(role.id))?;
    assert!(a.change_contact(1, &a, sibling, Add)?.friendship.is_some());
    a.change_contact(1, &b, 2, Block)?;
    assert_eq!(b.contact(2, &a, sibling)?, EMPTY);
    assert_eq!(a.contact(sibling, &b, 2)?, EMPTY);
    Ok(())
}

#[test]
fn social_role_deletion_rolls_back_or_clears_both_directions_before_slot_reuse() -> Result<()> {
    let (a, b) = pair()?;
    a.change_contact(1, &b, 2, Add)?;
    b.change_contact(2, &a, 1, Add)?;
    let first = a.change_contact(1, &b, 2, Block)?;
    let second = b.change_contact(2, &a, 1, Block)?;
    let expected = a.contact(1, &b, 2)?;
    assert!(first.blocked && !expected.can_contact);
    assert!(
        b.delete_role::<()>(0, "Second", |_| anyhow::bail!("projection failed"))
            .is_err()
    );
    assert_eq!(a.contact(1, &b, 2)?, expected);
    assert_eq!(b.contact(2, &a, 1)?, second);
    b.delete_role(0, "Second", |_| Ok(()))?;
    assert!(a.contact(1, &b, 2).is_err());
    let new = b.create_role(role("Second")?, 1, None, |_, role, _| Ok(role.id))?;
    assert_ne!(new, 2);
    assert_eq!(a.contact(1, &b, new)?, EMPTY);
    assert_eq!(b.contact(new, &a, 1)?, EMPTY);
    Ok(())
}

struct Scratch(PathBuf);

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

#[test]
fn social_reopen_and_late_removal_preserve_readded_friendship() -> Result<()> {
    let file = Scratch(
        std::env::temp_dir().join(format!("store-social-{}.sqlite", std::process::id())),
    );
    let (a, b) = open(&file.0)?;
    b.create_role(role("Second")?, 1, None, |_, _, _| Ok(()))?;
    let (other_a, other_b) = open(&file.0)?;
    // 两个连接各自持有同库的一对绑定视图，竞争添加只能得到同一条记录。
    let barrier = std::sync::Barrier::new(2);
    let old = std::thread::scope(|scope| -> Result<i64> {
        let concurrent = scope.spawn(|| {
            barrier.wait();
            other_a.change_contact(1, &other_b, 2, Add)
        });
        barrier.wait();
        let first = a.change_contact(1, &b, 2, Add)?;
        assert_eq!(first, concurrent.join().unwrap()?);
        Ok(first.friendship.unwrap())
    })?;
    drop((other_a, other_b));
    b.change_contact(2, &a, 1, Block)?;
    assert_eq!(a.change_contact(1, &b, 2, Remove(old))?.friendship, None);
    assert!(a.change_contact(1, &b, 2, Remove(old)).is_err());
    drop((a, b));
    let (a, b) = open(&file.0)?;
    let new = a.change_contact(1, &b, 2, Add)?;
    assert!(!new.can_contact && new.friendship.unwrap() > old);
    assert!(a.change_contact(1, &b, 2, Remove(old)).is_err());
    drop((a, b));
    let (a, b) = open(&file.0)?;
    assert_eq!(a.contact(1, &b, 2)?, new);
    assert!(b.contact(2, &a, 1)?.blocked);
    Ok(())
}

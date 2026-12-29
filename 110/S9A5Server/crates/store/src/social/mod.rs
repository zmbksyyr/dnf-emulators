use crate::{Store, accounts::require_role};
use anyhow::{Result, ensure};
use rusqlite::Connection;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Contact {
    /// 本人的单向好友记录号，删除后重新添加会得到新编号。
    pub friendship: Option<i64>,
    /// 本人是否屏蔽对方。
    pub blocked: bool,
    /// 仅表示对方未屏蔽本人，不替代具体消息的资格校验。
    pub can_contact: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ContactAction {
    Add,
    Remove(i64),
    Block,
    Unblock,
}

pub(crate) fn read(db: &Connection, character: u16, target: u16) -> Result<Contact> {
    Ok(db.query_row(
        "SELECT (SELECT id FROM character_friends WHERE owner=?1 AND target=?2),
                EXISTS(SELECT 1 FROM character_blocks WHERE owner=?1 AND target=?2),
                NOT EXISTS(SELECT 1 FROM character_blocks WHERE owner=?2 AND target=?1)",
        [character, target],
        |row| {
            Ok(Contact {
                friendship: row.get(0)?,
                blocked: row.get(1)?,
                can_contact: row.get(2)?,
            })
        },
    )?)
}

impl Store {
    fn require_contact_pair(
        &self,
        db: &Connection,
        character: u16,
        peer: &Store,
        target: u16,
    ) -> Result<()> {
        ensure!(
            self.same_database(peer) && character != target,
            "联系对象无效"
        );
        require_role(db, self.account_id(), character)?;
        require_role(db, peer.account_id(), target)
    }

    pub fn contact(&self, character: u16, peer: &Store, target: u16) -> Result<Contact> {
        self.snapshot(|db| {
            self.require_contact_pair(db, character, peer, target)?;
            read(db, character, target)
        })
    }

    pub fn change_contact(
        &self,
        character: u16,
        peer: &Store,
        target: u16,
        action: ContactAction,
    ) -> Result<Contact> {
        self.write(|tx| {
            self.require_contact_pair(tx, character, peer, target)?;
            let current = read(tx, character, target)?;
            let changed = match action {
                ContactAction::Add if current.friendship.is_none() => tx.execute(
                    "INSERT INTO character_friends(owner,target) VALUES(?,?)",
                    [character, target],
                )?,
                ContactAction::Remove(id) => tx.execute(
                    "DELETE FROM character_friends WHERE owner=? AND target=? AND id=?",
                    (character, target, id),
                )?,
                ContactAction::Block if !current.blocked => tx.execute(
                    "INSERT INTO character_blocks(owner,target) VALUES(?,?)",
                    [character, target],
                )?,
                ContactAction::Unblock if current.blocked => tx.execute(
                    "DELETE FROM character_blocks WHERE owner=? AND target=?",
                    [character, target],
                )?,
                ContactAction::Add | ContactAction::Block | ContactAction::Unblock => {
                    return Ok(current);
                }
            };
            ensure!(changed == 1, "联系记录已变化");
            read(tx, character, target)
        })
    }
}

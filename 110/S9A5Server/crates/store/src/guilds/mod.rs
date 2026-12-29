mod gold;

use crate::{Store, accounts::require_role, social};
use anyhow::{Context, Result, ensure};
use game::guilds::{Guild, GuildState, Invitation};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};

#[derive(Clone, Copy)]
pub enum GuildAction<'a> {
    Invite {
        peer: &'a Store,
        target: u16,
        now: u64,
        lifetime: u64,
        capacity: usize,
    },
    Accept {
        invite: Invitation,
        now: u64,
        capacity: usize,
    },
    Cancel { invite: Invitation, now: u64 },
    Leave,
    Remove(u16),
    Transfer(u16),
    Disband,
}

fn membership(db: &Connection, character: u16) -> Result<Option<u32>> {
    Ok(db
        .query_row(
            "SELECT guild_id FROM guild_members WHERE character_id=?",
            [character],
            |row| row.get(0),
        )
        .optional()?)
}

fn invitation(row: &Row<'_>) -> rusqlite::Result<Invitation> {
    Ok(Invitation {
        guild: row.get(0)?,
        inviter: row.get(1)?,
        target: row.get(2)?,
        revision: row.get(3)?,
        issued_at: row.get(4)?,
        expires_at: row.get(5)?,
    })
}

fn load(db: &Connection, id: u32, viewer: Option<u16>) -> Result<Guild> {
    let (name, master, revision) = db
        .query_row(
            "SELECT name,master,revision FROM guilds WHERE id=?",
            [id],
            |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)),
        )
        .optional()?
        .context("公会不存在")?;
    let members = db
        .prepare("SELECT character_id FROM guild_members WHERE guild_id=?")?
        .query_map([id], |row| row.get(0))?
        .collect::<rusqlite::Result<_>>()?;
    let invitations = db
        .prepare(
            "SELECT guild_id,inviter,target,revision,issued_at,expires_at
             FROM guild_invitations WHERE guild_id=?1 AND (?2 IS NULL OR inviter=?2)",
        )?
        .query_map((id, viewer), |row| {
            let invite = invitation(row)?;
            Ok((invite.target, invite))
        })?
        .collect::<rusqlite::Result<_>>()?;
    Guild::try_from(GuildState {
        id, name, revision, master, members, invitations,
    })
}

// 建会、入会和删角都要让其他会的旧邀请失效。已接受的公会由本次领域变更推进版本。
fn clear_invitations(tx: &Transaction<'_>, target: u16, joined: Option<u32>) -> Result<()> {
    let (total, others): (usize, usize) = tx.query_row(
        "SELECT count(*), count(*) FILTER (WHERE guild_id IS NOT ?1)
         FROM guild_invitations WHERE target=?2",
        (joined, target),
        |row| Ok((row.get(0)?, row.get(1)?)),
    )?;
    if total == 0 {
        return Ok(());
    }
    let revised = tx.execute(
        "UPDATE guilds SET revision=revision+1
         WHERE id IS NOT ?1 AND id IN (SELECT guild_id FROM guild_invitations WHERE target=?2)",
        (joined, target),
    )?;
    let removed = tx.execute("DELETE FROM guild_invitations WHERE target=?", [target])?;
    ensure!(revised == others && removed == total, "公会邀请清理未完成");
    Ok(())
}

fn admit(tx: &Transaction<'_>, id: u32, character: u16) -> Result<()> {
    ensure!(membership(tx, character)?.is_none(), "角色已有公会");
    tx.execute(
        "INSERT INTO guild_members(character_id,guild_id) VALUES(?,?)",
        (character, id),
    )?;
    clear_invitations(tx, character, Some(id))
}

pub(crate) fn remove_for_deletion(tx: &Transaction<'_>, character: u16) -> Result<()> {
    ensure!(membership(tx, character)?.is_none(), "请先退出公会");
    gold::require_settled(tx, character)?;
    clear_invitations(tx, character, None)
}

impl Store {
    pub fn guild(&self, character: u16) -> Result<Option<Guild>> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            membership(db, character)?.map(|id| load(db, id, Some(character))).transpose()
        })
    }

    /// 原始签发记录与公会当前版本一起返回，便于按原件答复。
    pub fn guild_invitations(
        &self,
        character: u16,
        now: u64,
    ) -> Result<Vec<(Invitation, u64, String)>> {
        self.snapshot(|db| {
            require_role(db, self.account_id(), character)?;
            let mut query = db.prepare(
                "SELECT i.guild_id,i.inviter,i.target,i.revision,i.issued_at,i.expires_at,g.revision,g.name
                 FROM guild_invitations i JOIN guilds g ON g.id=i.guild_id AND g.master=i.inviter
                 WHERE i.target=?1 AND i.issued_at<=?2 AND i.expires_at>?2
                 AND NOT EXISTS(SELECT 1 FROM character_blocks WHERE owner=?1 AND target=i.inviter)
                 ORDER BY i.expires_at,i.guild_id",
            )?;
            Ok(query
                .query_map((character, now), |r| Ok((invitation(r)?, r.get(6)?, r.get(7)?)))?
                .collect::<rusqlite::Result<_>>()?)
        })
    }

    /// 资格回调只检查当前角色和名称，不得重入仓储。
    pub fn create_guild(
        &self,
        character: u16,
        name: &str,
        eligible: impl FnOnce(&game::Role, &str) -> Result<()>,
    ) -> Result<Guild> {
        self.write(|tx| {
            let role = self.skill_role(tx, character)?;
            ensure!(!name.trim().is_empty(), "公会名称为空");
            eligible(&role, name)?;
            tx.execute(
                "INSERT INTO guilds(name,master,revision) VALUES(?,?,1)",
                (name, character),
            )?;
            let id = u32::try_from(tx.last_insert_rowid())?;
            let guild = Guild::create(id, name.to_owned(), character)?;
            admit(tx, id, character)?;
            ensure!(load(tx, id, None)? == guild, "公会建档结果不符");
            Ok(guild)
        })
    }

    /// 按当前版本更新。只有邀请操作返回签发原件，其他操作只返回新版本。
    pub fn change_guild(
        &self,
        character: u16,
        id: u32,
        expected: u64,
        action: GuildAction<'_>,
    ) -> Result<(u64, Option<Invitation>)> {
        self.write(|tx| {
            require_role(tx, self.account_id(), character)?;
            let mut guild = load(tx, id, None)?;
            let mut issued = None;
            match action {
                GuildAction::Invite { peer, target, now, lifetime, capacity } => {
                    let invite = guild.invite(character, expected, target, now, lifetime, capacity)?;
                    ensure!(self.same_database(peer), "邀请对象不在当前实例");
                    require_role(tx, peer.account_id(), target)?;
                    ensure!(membership(tx, target)?.is_none(), "角色已有公会");
                    ensure!(social::read(tx, character, target)?.can_contact, "对方拒收邀请");
                    if guild.state().revision == expected {
                        return Ok((expected, Some(invite)));
                    }
                    tx.execute(
                        "DELETE FROM guild_invitations WHERE guild_id=? AND expires_at<=?",
                        (id, now),
                    )?;
                    tx.execute(
                        "INSERT INTO guild_invitations(guild_id,inviter,target,revision,issued_at,expires_at)
                         VALUES(?,?,?,?,?,?)",
                        params![id, character, target, invite.revision, now, invite.expires_at],
                    )?;
                    issued = Some(invite);
                }
                GuildAction::Accept { invite, now, capacity } => {
                    guild.accept(character, expected, invite, now, capacity)?;
                    ensure!(social::read(tx, invite.inviter, character)?.can_contact, "已屏蔽邀请人");
                    admit(tx, id, character)?;
                }
                GuildAction::Cancel { invite, now } => {
                    guild.cancel(character, expected, invite, now)?;
                    tx.execute(
                        "DELETE FROM guild_invitations WHERE guild_id=? AND target=?",
                        (id, invite.target),
                    )?;
                }
                GuildAction::Leave | GuildAction::Remove(_) => {
                    let target = if let GuildAction::Remove(target) = action {
                        guild.remove(character, expected, target)?;
                        target
                    } else {
                        guild.leave(character, expected)?;
                        character
                    };
                    gold::detach(tx, id, target)?;
                    tx.execute(
                        "DELETE FROM guild_members WHERE guild_id=? AND character_id=?",
                        (id, target),
                    )?;
                }
                GuildAction::Transfer(target) => {
                    guild.transfer(character, expected, target)?;
                    tx.execute("DELETE FROM guild_invitations WHERE guild_id=?", [id])?;
                }
                GuildAction::Disband => {
                    ensure!(
                        guild.state().master == character && guild.state().members.len() == 1,
                        "仅剩会长一人时才可解散"
                    );
                    gold::detach(tx, id, character)?;
                    gold::require_empty(tx, id)?;
                    ensure!(
                        tx.execute(
                            "DELETE FROM guilds WHERE id=? AND master=? AND revision=?",
                            (id, character, expected),
                        )? == 1,
                        "公会状态已变化"
                    );
                    return Ok((expected.checked_add(1).context("公会版本已耗尽")?, None));
                }
            }
            let state = guild.state();
            ensure!(
                tx.execute(
                    "UPDATE guilds SET master=?,revision=? WHERE id=? AND revision=?",
                    (state.master, state.revision, id, expected),
                )? == 1,
                "公会状态已变化"
            );
            ensure!(load(tx, id, None)? == guild, "公会写入结果不符");
            Ok((state.revision, issued))
        })
    }
}

//! 公会离线入口。发起者与受邀者取当前连接绑定，已入会成员可按本会角色号管理。
//! 准入、容量、期限和时间由服务端提供，不能直接采用客户端上报值。
pub mod gold;

use crate::parties::Peer;
use anyhow::Result;
pub use game::guilds::{Guild, Invitation};
use store::GuildAction;

pub fn roster(actor: Peer<'_>) -> Result<Option<Guild>> {
    actor.app.db.guild(actor.member()?.character)
}

/// 返回本人可答复的邀请、当前公会版本和名称。
pub fn invitations(actor: Peer<'_>, now: u64) -> Result<Vec<(Invitation, u64, String)>> {
    actor
        .app
        .db
        .guild_invitations(actor.member()?.character, now)
}

/// 准入仅作只读判断。涉及资产的条件必须扩展建会事务后再接入。
pub fn create(
    actor: Peer<'_>,
    name: &str,
    eligible: impl FnOnce(&game::Role, &str) -> Result<()>,
) -> Result<Guild> {
    actor
        .app
        .db
        .create_guild(actor.member()?.character, name, eligible)
}

pub enum Action<'a> {
    Invite {
        target: Peer<'a>,
        now: u64,
        lifetime: u64,
        capacity: usize,
    },
    Accept {
        invite: Invitation,
        now: u64,
        capacity: usize,
    },
    Cancel {
        invite: Invitation,
        now: u64,
    },
    Leave,
    Remove(u16),
    Transfer(u16),
    Disband,
}

/// 返回提交后的版本。发起邀请同时返回原件，答复时仍须按当前版本提交。
pub fn change(
    actor: Peer<'_>,
    guild: u32,
    expected: u64,
    action: Action<'_>,
) -> Result<(u64, Option<Invitation>)> {
    let member = actor.member()?;
    let action = match action {
        Action::Invite {
            target,
            now,
            lifetime,
            capacity,
        } => GuildAction::Invite {
            peer: &target.app.db,
            target: target.member()?.character,
            now,
            lifetime,
            capacity,
        },
        Action::Accept {
            invite,
            now,
            capacity,
        } => GuildAction::Accept {
            invite,
            now,
            capacity,
        },
        Action::Cancel { invite, now } => GuildAction::Cancel { invite, now },
        Action::Leave => GuildAction::Leave,
        Action::Remove(target) => GuildAction::Remove(target),
        Action::Transfer(target) => GuildAction::Transfer(target),
        Action::Disband => GuildAction::Disband,
    };
    actor
        .app
        .db
        .change_guild(member.character, guild, expected, action)
}

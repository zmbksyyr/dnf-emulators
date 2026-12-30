//! 公会成员以持久化角色号标识。调用方在同一事务中确认角色归属、跨会唯一、
//! 名称与费用等资格，按当前 revision 提交。时间与容量由服务端提供。

pub mod gold;

use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Invitation {
    pub guild: u32,
    pub inviter: u16,
    pub target: u16,
    pub revision: u64,
    pub issued_at: u64,
    pub expires_at: u64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct GuildState {
    pub id: u32,
    pub name: String,
    pub revision: u64,
    pub master: u16,
    pub members: BTreeSet<u16>,
    pub invitations: BTreeMap<u16, Invitation>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(try_from = "GuildState")]
pub struct Guild(GuildState);

impl TryFrom<GuildState> for Guild {
    type Error = anyhow::Error;

    fn try_from(state: GuildState) -> Result<Self> {
        ensure!(state.id != 0 && state.revision != 0, "公会标识或版本无效");
        ensure!(!state.name.trim().is_empty(), "公会名称为空");
        ensure!(
            !state.members.contains(&0) && state.members.contains(&state.master),
            "公会成员或会长无效"
        );
        let mut revisions = BTreeSet::new();
        for (&target, invite) in &state.invitations {
            ensure!(
                target != 0
                    && !state.members.contains(&target)
                    && invite.target == target
                    && invite.guild == state.id
                    && invite.inviter == state.master
                    && (2..=state.revision).contains(&invite.revision)
                    && revisions.insert(invite.revision)
                    && invite.issued_at < invite.expires_at,
                "公会邀请无效"
            );
        }
        Ok(Self(state))
    }
}

impl Guild {
    pub fn create(id: u32, name: String, master: u16) -> Result<Self> {
        Self::try_from(GuildState {
            id,
            name,
            revision: 1,
            master,
            members: BTreeSet::from([master]),
            invitations: BTreeMap::new(),
        })
    }

    pub fn state(&self) -> &GuildState {
        &self.0
    }

    fn next_revision(&self, expected: u64) -> Result<u64> {
        ensure!(expected == self.0.revision, "公会状态已变化");
        expected.checked_add(1).context("公会版本已耗尽")
    }

    pub fn invite(
        &mut self,
        actor: u16,
        expected: u64,
        target: u16,
        now: u64,
        lifetime: u64,
        capacity: usize,
    ) -> Result<Invitation> {
        let revision = self.next_revision(expected)?;
        ensure!(actor == self.0.master, "仅会长可邀请");
        ensure!(
            target != 0 && !self.0.members.contains(&target),
            "邀请对象无效"
        );
        ensure!(self.0.members.len() < capacity, "公会已满");
        ensure!(lifetime > 0, "邀请期限无效");
        if let Some(existing) = self.0.invitations.get(&target) {
            ensure!(now >= existing.issued_at, "邀请时间倒退");
            if now < existing.expires_at {
                return Ok(*existing);
            }
        }
        let invite = Invitation {
            guild: self.0.id,
            inviter: actor,
            target,
            revision,
            issued_at: now,
            expires_at: now.checked_add(lifetime).context("邀请截止时间溢出")?,
        };
        self.0.invitations.retain(|_, old| old.expires_at > now);
        self.0.invitations.insert(target, invite);
        self.0.revision = revision;
        Ok(invite)
    }

    // 其他成员变更后仍可答复原邀请，必须同时匹配当前公会版本与原签发记录。
    fn check_invite(&self, invite: Invitation, now: u64) -> Result<()> {
        ensure!(
            self.0.invitations.get(&invite.target) == Some(&invite)
                && (invite.issued_at..invite.expires_at).contains(&now),
            "邀请已失效"
        );
        Ok(())
    }

    pub fn accept(
        &mut self,
        actor: u16,
        expected: u64,
        invite: Invitation,
        now: u64,
        capacity: usize,
    ) -> Result<()> {
        let revision = self.next_revision(expected)?;
        self.check_invite(invite, now)?;
        ensure!(actor == invite.target, "只能接受本人的邀请");
        ensure!(self.0.members.len() < capacity, "公会已满");
        self.0.invitations.remove(&actor);
        self.0.members.insert(actor);
        self.0.revision = revision;
        Ok(())
    }

    /// 会长撤回或受邀角色拒绝。
    pub fn cancel(
        &mut self,
        actor: u16,
        expected: u64,
        invite: Invitation,
        now: u64,
    ) -> Result<()> {
        let revision = self.next_revision(expected)?;
        self.check_invite(invite, now)?;
        ensure!(
            actor == invite.inviter || actor == invite.target,
            "无权取消邀请"
        );
        self.0.invitations.remove(&invite.target);
        self.0.revision = revision;
        Ok(())
    }

    pub fn leave(&mut self, actor: u16, expected: u64) -> Result<()> {
        let revision = self.next_revision(expected)?;
        ensure!(actor != self.0.master, "会长需先交接");
        ensure!(self.0.members.remove(&actor), "角色未入会");
        self.0.revision = revision;
        Ok(())
    }

    pub fn remove(&mut self, actor: u16, expected: u64, target: u16) -> Result<()> {
        ensure!(actor == self.0.master, "仅会长可移除成员");
        self.leave(target, expected)
    }

    pub fn transfer(&mut self, actor: u16, expected: u64, target: u16) -> Result<()> {
        let revision = self.next_revision(expected)?;
        ensure!(actor == self.0.master, "仅会长可交接");
        ensure!(
            target != actor && self.0.members.contains(&target),
            "交接对象无效"
        );
        self.0.master = target;
        self.0.invitations.clear();
        self.0.revision = revision;
        Ok(())
    }
}

#[cfg(test)]
mod tests;

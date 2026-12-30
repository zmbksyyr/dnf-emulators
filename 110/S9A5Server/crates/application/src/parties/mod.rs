//! 普通队伍离线入口。宿主在同一轮业务处理中提供已认证连接及有效性复核，
//! 角色、位置和任务阶段只取已提交会话，不接收外部指定的角色号。
use crate::{App, ClientSession, TownPresence, session::Scene};
use anyhow::{Context, Result, ensure};
use game::parties::{Member, Parties};
pub use game::parties::{Invitation, RoomChoice, RoomLoad, RoomProgress, RoomTicket, Roster};
use std::time::{Duration, Instant};

mod rooms;

#[derive(Clone, Copy)]
pub struct Peer<'a> {
    pub app: &'a App,
    pub session: &'a ClientSession,
    pub connection: u64,
    pub active: &'a dyn Fn(u64, &ClientSession) -> bool,
}

#[derive(Clone, Copy)]
pub struct Binding {
    member: Member,
    presence: Option<TownPresence>,
}

impl Peer<'_> {
    pub fn binding(self) -> Option<Binding> {
        let s = &self.session.session;
        let account = s.account?;
        let character = s.selected?;
        if s.channel != 11 || self.app.check_account(s).is_err() || s.role.as_ref()?.id != character
            || !(self.active)(self.connection, self.session)
        {
            return None;
        }
        Some(Binding {
            member: Member { account, character, binding: s.binding },
            presence: self.session.town_presence(self.app),
        })
    }

    pub(crate) fn member(self) -> Result<Member> {
        ensure!(self.session.session.scene == Scene::Town, "当前不在城镇");
        Ok(self.binding().context("普通队伍角色绑定已失效")?.member)
    }

    pub(crate) fn together(self, other: Self) -> Result<(Member, Member)> {
        ensure!(std::sync::Arc::ptr_eq(&self.app.instance, &other.app.instance), "双方不属于同一服务实例");
        let a = self.binding().context("发起角色绑定已失效")?;
        let b = other.binding().context("对端角色绑定已失效")?;
        ensure!(a.presence.zip(b.presence).is_some_and(|(a, b)| a.same_area(b)), "双方不在同一公开区域");
        Ok((a.member, b.member))
    }
}

pub struct Directory(Parties);

impl Directory {
    pub fn new(capacity: usize, lifetime: Duration) -> Result<Self> {
        Ok(Self(Parties::new(capacity, lifetime)?))
    }

    /// 选角、换区等提交后比对前后绑定。接管、断线用退役前的绑定和 None。
    pub fn changed(&mut self, before: Binding, after: Option<Binding>) -> Result<()> {
        let member = before.member;
        if let Some(after) = after.filter(|b| b.member == member) {
            if before.presence.zip(after.presence).is_some_and(|(a, b)| a.same_area(b)) {
                return Ok(());
            }
        } else if let Some(roster) = self.0.roster(member) {
            return self.0.remove(member, roster.version, member);
        }
        self.0.cancel_for(member);
        Ok(())
    }

    pub fn roster(&self, actor: Peer<'_>) -> Result<Option<&Roster>> {
        Ok(self.0.roster(actor.member()?))
    }

    pub fn invite(&mut self, actor: Peer<'_>, target: Peer<'_>, version: Option<u64>, now: Instant) -> Result<Invitation> {
        let (from, to) = actor.together(target)?;
        ensure!(actor.session.contact(actor.app, target.app, to.character)?.can_contact, "对方不接收邀请");
        self.0.invite(from, to, version, now)
    }

    pub fn accept(&mut self, actor: Peer<'_>, inviter: Peer<'_>, id: u64, now: Instant) -> Result<u64> {
        let (to, from) = actor.together(inviter)?;
        ensure!(inviter.session.contact(inviter.app, actor.app, to.character)?.can_contact, "邀请人已被屏蔽");
        self.0.accept(to, from, id, now)
    }

    /// 邀请者撤回或受邀者拒绝，均只结束指定轮次。
    pub fn cancel(&mut self, actor: Peer<'_>, id: u64, now: Instant) -> Result<()> {
        self.0.cancel(actor.member()?, id, now)
    }

    pub fn transfer(&mut self, actor: Peer<'_>, target: Peer<'_>, version: u64) -> Result<u64> {
        self.0.transfer(actor.member()?, version, target.member()?)
    }

    pub fn leave(&mut self, actor: Peer<'_>, version: u64) -> Result<()> {
        let member = actor.member()?;
        self.0.remove(member, version, member)
    }

    pub fn kick(&mut self, actor: Peer<'_>, target: Peer<'_>, version: u64) -> Result<()> {
        let leader = actor.member()?;
        let target = target.member()?;
        ensure!(leader != target, "不能踢出自己");
        self.0.remove(leader, version, target)
    }
}

use crate::accounts::AccountId;
use anyhow::{Context, Result, ensure};
use std::time::{Duration, Instant};

/// 身份随选角绑定更新。旧连接或同连接重选前的结果不能代替当前成员。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Member {
    pub account: AccountId,
    pub character: u16,
    pub binding: u64,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Roster {
    pub version: u64,
    pub leader: Member,
    pub members: Vec<Member>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Invitation {
    pub id: u64,
    pub from: Member,
    pub to: Member,
    pub version: Option<u64>,
    pub expires: Instant,
}

/// 仅保存普通队伍与未决邀请。调用方串行提交，时间由同一单调时钟提供。
pub struct Parties {
    capacity: usize,
    lifetime: Duration,
    serial: u64,
    rosters: Vec<Roster>,
    pending: Vec<Invitation>,
}

impl Parties {
    pub fn new(capacity: usize, lifetime: Duration) -> Result<Self> {
        ensure!(capacity >= 2 && !lifetime.is_zero(), "队伍容量或邀请期限无效");
        Ok(Self { capacity, lifetime, serial: 0, rosters: Vec::new(), pending: Vec::new() })
    }

    fn next(&mut self) -> Result<u64> {
        self.serial = self.serial.checked_add(1).context("队伍版本耗尽")?;
        Ok(self.serial)
    }

    pub fn roster(&self, actor: Member) -> Option<&Roster> {
        self.rosters.iter().find(|r| r.members.contains(&actor))
    }

    fn check_invite(&self, from: Member, to: Member, version: Option<u64>) -> Result<()> {
        ensure!(from.account != to.account && from.character != to.character, "不能邀请自己");
        let roster = self.roster(from);
        ensure!(roster.map(|r| r.version) == version, "邀请所用名册已过期");
        if let Some(r) = roster {
            ensure!(r.leader == from && r.members.len() < self.capacity, "不是队长或队伍已满");
        }
        for member in self.rosters.iter().flat_map(|r| &r.members) {
            ensure!(member.account != to.account && member.character != to.character, "对方已有队伍");
            ensure!(*member == from || member.account != from.account && member.character != from.character,
                "邀请者尚有其他队伍绑定");
        }
        Ok(())
    }

    pub fn invite(&mut self, from: Member, to: Member, version: Option<u64>, now: Instant) -> Result<Invitation> {
        self.pending.retain(|i| now < i.expires);
        self.check_invite(from, to, version)?;
        if let Some(current) = self.pending.iter().find(|i| i.to == to || i.from == to && i.to == from) {
            ensure!(current.from == from && current.version == version, "存在其他待答复邀请");
            return Ok(*current);
        }
        let expires = now.checked_add(self.lifetime).context("邀请期限超出范围")?;
        let offer = Invitation { id: self.next()?, from, to, version, expires };
        self.pending.push(offer);
        Ok(offer)
    }

    pub fn cancel(&mut self, actor: Member, id: u64, now: Instant) -> Result<()> {
        self.pending.retain(|i| now < i.expires);
        let index = self.pending.iter().position(|i| i.id == id && (actor == i.from || actor == i.to))
            .context("无权撤回或拒绝该邀请")?;
        self.pending.swap_remove(index);
        Ok(())
    }

    pub fn accept(&mut self, actor: Member, from: Member, id: u64, now: Instant) -> Result<u64> {
        self.pending.retain(|i| now < i.expires);
        let offer = self.pending.iter().find(|i| i.id == id && i.to == actor && i.from == from)
            .copied().context("邀请已失效")?;
        self.check_invite(from, actor, offer.version)?;
        let version = self.next()?;
        if let Some(r) = self.rosters.iter_mut().find(|r| r.leader == from) {
            r.members.push(actor);
            r.version = version;
        } else {
            self.rosters.push(Roster { version, leader: from, members: vec![from, actor] });
        }
        self.cancel_for(from);
        self.cancel_for(actor);
        Ok(version)
    }

    pub fn cancel_for(&mut self, actor: Member) {
        self.pending.retain(|i| i.from != actor && i.to != actor);
    }

    pub fn transfer(&mut self, leader: Member, version: u64, to: Member) -> Result<u64> {
        let index = self.rosters.iter().position(|r| r.version == version && r.leader == leader
            && leader != to && r.members.contains(&to)).context("不能移交队长")?;
        let next = self.next()?;
        self.rosters[index].leader = to;
        self.rosters[index].version = next;
        self.cancel_for(leader);
        Ok(next)
    }

    /// 本人退队或队长移除成员。队长退出后由仍在队内的最早加入者接任。
    pub fn remove(&mut self, actor: Member, version: u64, target: Member) -> Result<()> {
        let index = self.rosters.iter().position(|r| r.version == version && r.members.contains(&target)
            && (actor == target || actor == r.leader)).context("无权退队或名册已变化")?;
        let next = self.next()?;
        let roster = &mut self.rosters[index];
        let leader = roster.leader;
        roster.members.retain(|m| *m != target);
        if roster.members.is_empty() {
            self.rosters.swap_remove(index);
        } else {
            roster.version = next;
            if leader == target {
                roster.leader = roster.members[0];
            }
        }
        self.cancel_for(leader);
        self.cancel_for(target);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn member(id: u16) -> Member {
        Member { account: AccountId(id), character: id, binding: u64::from(id) }
    }

    #[test]
    fn party_invitation_late_replies_and_cancellation() -> Result<()> {
        let [a, b, c] = [1, 2, 3].map(member);
        let now = Instant::now();
        let ttl = Duration::from_secs(7);
        assert!(Parties::new(1, ttl).is_err());
        assert!(Parties::new(3, Duration::ZERO).is_err());
        let mut p = Parties::new(3, ttl)?;
        assert!(p.invite(a, a, None, now).is_err());
        let i = p.invite(a, b, None, now)?;
        assert_eq!(p.invite(a, b, None, now + ttl / 2)?, i);
        assert!(p.invite(b, a, None, now).is_err());
        assert!(p.cancel(c, i.id, now).is_err());
        assert!(p.accept(a, b, i.id, now).is_err());
        assert!(p.accept(b, a, i.id, i.expires).is_err());
        let now = i.expires;
        let rejected = p.invite(a, b, None, now)?;
        assert!(p.cancel(a, i.id, now).is_err());
        p.cancel(b, rejected.id, now)?;
        assert!(p.accept(b, a, rejected.id, now).is_err());
        let withdrawn = p.invite(a, b, None, now)?;
        p.cancel(a, withdrawn.id, now)?;
        assert!(p.accept(b, a, withdrawn.id, now).is_err());
        assert!(p.roster(a).is_none());
        Ok(())
    }

    #[test]
    fn party_roster_rechecks_leadership_capacity_and_version() -> Result<()> {
        let [a, b, c, d] = [1, 2, 3, 4].map(member);
        let now = Instant::now();
        let mut p = Parties::new(3, Duration::from_secs(9))?;
        let first = p.invite(a, b, None, now)?;
        let v1 = p.accept(b, a, first.id, now)?;
        assert!(p.accept(b, a, first.id, now).is_err());
        assert!(p.invite(b, c, Some(v1), now).is_err());
        assert!(p.invite(d, b, None, now).is_err());
        let stale = p.invite(a, c, Some(v1), now)?;
        assert!(p.transfer(b, v1, a).is_err());
        assert!(p.transfer(a, v1, d).is_err());
        assert!(p.remove(b, v1, a).is_err());
        let v2 = p.transfer(a, v1, b)?;
        assert!(p.accept(c, a, stale.id, now).is_err());
        assert!(p.remove(a, v1, b).is_err());
        assert!(p.invite(a, c, Some(v2), now).is_err());
        let third = p.invite(b, c, Some(v2), now)?;
        let v3 = p.accept(c, b, third.id, now)?;
        assert!(p.invite(b, d, Some(v3), now).is_err());
        assert!(p.remove(b, v2, a).is_err());
        p.remove(b, v3, a)?;
        assert!(p.roster(a).is_none());
        let v4 = p.roster(b).unwrap().version;
        p.remove(b, v4, b)?;
        assert_eq!(p.roster(c).unwrap().leader, c);
        p.remove(c, p.roster(c).unwrap().version, c)?;
        assert!(p.roster(c).is_none());
        Ok(())
    }
}

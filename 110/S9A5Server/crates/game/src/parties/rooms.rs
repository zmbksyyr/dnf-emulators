use super::{Member, Parties};
use anyhow::{Context, Result, ensure};
use std::time::{Duration, Instant};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RoomChoice {
    pub dungeon: u32,
    pub maze: u8,
    pub difficulty: u8,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RoomLoad {
    pub id: u64,
    pub version: u64,
    pub choice: RoomChoice,
    pub map: u32,
    pub expires: Instant,
}

/// 只能由当前名册为本人生成。调用方在发出加载通知时保留，回复时原样交回。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RoomTicket {
    load: RoomLoad,
    member: Member,
}

impl RoomTicket {
    pub fn load(self) -> RoomLoad {
        self.load
    }
}

#[derive(Debug, PartialEq, Eq)]
pub enum RoomProgress {
    Waiting {
        loaded: usize,
        total: usize,
    },
    Duplicate,
    Ready {
        load: RoomLoad,
        members: Vec<Member>,
    },
}

/// 名册本身就是本轮参与者。任何名册变更均经 Roster::revise 撤销旧轮次。
#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct Loading {
    load: RoomLoad,
    confirmed: Vec<Member>,
}

impl Parties {
    pub fn begin_room(
        &mut self,
        leader: Member,
        version: u64,
        choice: RoomChoice,
        map: u32,
        now: Instant,
        lifetime: Duration,
    ) -> Result<RoomLoad> {
        let index = self
            .rosters
            .iter()
            .position(|r| r.leader == leader && r.version == version)
            .context("仅当前队长可发起房间加载")?;
        ensure!(!lifetime.is_zero(), "房间加载期限无效");
        if let Some(current) = &self.rosters[index].loading
            && now < current.load.expires
        {
            ensure!(
                current.load.choice == choice && current.load.map == map,
                "正在加载其他房间"
            );
            return Ok(current.load);
        }
        let expires = now.checked_add(lifetime).context("加载期限超出范围")?;
        let load = RoomLoad {
            id: self.next()?,
            version,
            choice,
            map,
            expires,
        };
        self.rosters[index].loading = Some(Loading {
            load,
            confirmed: Vec::new(),
        });
        Ok(load)
    }

    pub fn room_ticket(&self, member: Member, now: Instant) -> Result<RoomTicket> {
        let load = self
            .roster(member)
            .and_then(|r| r.loading.as_ref())
            .context("本轮加载已失效")?
            .load;
        ensure!(now < load.expires, "房间加载已超时");
        Ok(RoomTicket { load, member })
    }

    pub fn room_loaded(
        &mut self,
        actor: Member,
        ticket: RoomTicket,
        now: Instant,
    ) -> Result<RoomProgress> {
        let roster = self.pending_room(actor, ticket, now)?;
        let current = roster.loading.as_mut().context("本轮加载已失效")?;
        if current.confirmed.contains(&actor) {
            return Ok(RoomProgress::Duplicate);
        }
        current.confirmed.push(actor);
        let loaded = current.confirmed.len();
        let total = roster.members.len();
        if loaded < total {
            return Ok(RoomProgress::Waiting { loaded, total });
        }
        roster.loading = None;
        Ok(RoomProgress::Ready {
            load: ticket.load,
            members: roster.members.clone(),
        })
    }

    pub fn exit_room(&mut self, actor: Member, ticket: RoomTicket, now: Instant) -> Result<()> {
        self.pending_room(actor, ticket, now)?.loading = None;
        Ok(())
    }

    fn pending_room(
        &mut self,
        actor: Member,
        ticket: RoomTicket,
        now: Instant,
    ) -> Result<&mut super::Roster> {
        ensure!(
            actor == ticket.member && now < ticket.load.expires,
            "加载回执不属于本人或已超时"
        );
        self.rosters
            .iter_mut()
            .find(|r| {
                r.version == ticket.load.version
                    && r.members.contains(&actor)
                    && r.loading.as_ref().is_some_and(|p| p.load == ticket.load)
            })
            .context("队伍或房间加载轮次已变化")
    }
}

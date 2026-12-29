use super::{Directory, Member, Peer, RoomChoice, RoomLoad, RoomProgress, RoomTicket};
use anyhow::{Context, Result, ensure};
use std::time::{Duration, Instant};

impl Directory {
    /// 由宿主提供本人以外的所有队友。路线、难度和首房以装配目录为准。
    pub fn begin_room(
        &mut self,
        leader: Peer<'_>,
        others: &[Peer<'_>],
        version: u64,
        choice: RoomChoice,
        now: Instant,
        lifetime: Duration,
    ) -> Result<RoomLoad> {
        let (member, map) = self.check_room(leader, others, version, choice)?;
        self.0
            .begin_room(member, version, choice, map, now, lifetime)
    }

    pub fn room_ticket(&self, actor: Peer<'_>, now: Instant) -> Result<RoomTicket> {
        self.0.room_ticket(actor.member()?, now)
    }

    pub fn room_loaded(
        &mut self,
        actor: Peer<'_>,
        others: &[Peer<'_>],
        ticket: RoomTicket,
        now: Instant,
    ) -> Result<RoomProgress> {
        let load = ticket.load();
        let (member, map) = self.check_room(actor, others, load.version, load.choice)?;
        ensure!(map == load.map, "首房已变化");
        self.0.room_loaded(member, ticket, now)
    }

    /// 任一成员可中止自己的待加载轮次，保留原队伍。
    pub fn exit_room(&mut self, actor: Peer<'_>, ticket: RoomTicket, now: Instant) -> Result<()> {
        self.0.exit_room(actor.member()?, ticket, now)
    }

    fn check_room(
        &self,
        actor: Peer<'_>,
        others: &[Peer<'_>],
        version: u64,
        choice: RoomChoice,
    ) -> Result<(Member, u32)> {
        let member = actor
            .binding()
            .filter(|b| b.presence.is_some())
            .context("加载成员不在公开区域或绑定失效")?
            .member;
        let roster = self
            .0
            .roster(member)
            .filter(|r| r.version == version)
            .context("队伍名册已变化")?;
        ensure!(
            others.len() + 1 == roster.members.len(),
            "缺少队伍成员或有额外参与者"
        );
        // 同实例同区域共享路线目录。入口可见性按下方每个角色自己的等级与任务判定。
        let route = actor
            .app
            .solo_routes_here(&actor.session.session, None)
            .into_iter()
            .find(|r| r.id == choice.dungeon && r.maze == choice.maze)
            .context("当前区域没有该普通副本路线")?;
        ensure!(
            choice.difficulty <= route.maximum_difficulty(),
            "副本难度不可用"
        );
        let mut participants = vec![member];
        for &other in others {
            let (_, id) = actor.together(other)?;
            ensure!(
                roster.members.contains(&id) && !participants.contains(&id),
                "队伍成员重复或绑定已变化"
            );
            participants.push(id);
        }
        for peer in std::iter::once(actor).chain(others.iter().copied()) {
            let session = &peer.session.session;
            let (completed, active) = session.town_quests.as_deref().context("缺少队员任务状态")?;
            let level = session.level().context("缺少队员等级")?;
            ensure!(
                route.allows_entry(level, completed, active),
                "队员未满足副本条件"
            );
        }
        Ok((member, route.rooms.first().context("副本缺少首房")?.map))
    }
}

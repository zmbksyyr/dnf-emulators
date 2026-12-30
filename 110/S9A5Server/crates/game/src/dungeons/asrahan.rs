//! 雾神攻坚已授权入图后的成员加载记录。
mod costs;
pub use costs::{Recruitment,available_ticket,ticket_lifetime};
use crate::parties::Member;
use anyhow::{Context, Result, ensure};
use resources::dungeons::advanced::asrahan::{CHANNEL, Room, RoomIdentity, WORLD};

/// 由现有团业务的已提交状态提供，不接受客户端自行声明。
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct RaidAuthorization {
    pub raid: u64,
    pub run: u64,
    pub active: bool,
    pub channel: u8,
    pub world: u32,
    pub waiting: (u32, u32),
    pub room: RoomIdentity,
    pub members: Vec<Member>,
}

/// 当前在图角色及战局，须由服务器实际会话提供。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct PresentRoom {
    pub raid: u64,
    pub run: u64,
    pub channel: u8,
    pub member: Member,
    pub room: RoomIdentity,
}

impl RaidAuthorization {
    fn includes(&self, present: PresentRoom) -> bool {
        self.active
            && self.raid == present.raid
            && self.run == present.run
            && self.channel == present.channel
            && self.room == present.room
            && self.members.contains(&present.member)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Phase {
    Entered,
    Loaded,
    Confirmed,
    Exited,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Loading {
    raid: u64,
    run: u64,
    room: RoomIdentity,
    waiting: (u32, u32),
    return_to: (u32, u32),
    members: Vec<(Member, Phase)>,
}

impl Loading {
    /// 只绑定确有授权并已经入图的战局，不创建团、授予资格或选择图。
    pub fn bind(room: &Room, authority: &RaidAuthorization, present: PresentRoom) -> Result<Self> {
        let entrance = room.entrance();
        ensure!(
            authority.raid != 0
                && authority.run != 0
                && authority.channel == CHANNEL
                && authority.world == WORLD
                && authority.waiting == entrance.waiting
                && authority.room == room.identity()
                && authority.includes(present),
            "雾神当前战局缺少有效入图授权"
        );
        let count = u32::try_from(authority.members.len())?;
        ensure!(
            (entrance.minimum_members..=entrance.maximum_members).contains(&count),
            "雾神团成员数与原生限制不符"
        );
        for (index, member) in authority.members.iter().enumerate() {
            ensure!(
                member.account.0 != 0 && member.character != 0 && member.binding != 0,
                "雾神团成员身份缺失"
            );
            ensure!(
                !authority.members[..index]
                    .iter()
                    .any(|other| other.account == member.account
                        || other.character == member.character
                        || other.binding == member.binding),
                "雾神团名册成员重复"
            );
        }
        Ok(Self {
            raid: authority.raid,
            run: authority.run,
            room: authority.room,
            waiting: entrance.waiting,
            return_to: entrance.return_to,
            members: authority
                .members
                .iter()
                .map(|&member| (member, Phase::Entered))
                .collect(),
        })
    }

    pub fn phase(&self, member: Member) -> Option<Phase> {
        self.members
            .iter()
            .find(|(actor, _)| *actor == member)
            .map(|(_, phase)| *phase)
    }

    fn current(
        &mut self,
        authority: &RaidAuthorization,
        present: PresentRoom,
    ) -> Result<&mut Phase> {
        ensure!(
            authority.includes(present)
                && authority.raid == self.raid
                && authority.run == self.run
                && authority.room == self.room
                && authority.channel == CHANNEL
                && authority.world == WORLD
                && authority.waiting == self.waiting,
            "雾神入图授权、频道或原战局已变化"
        );
        // 原轮次的其他角色或者重选后的角色不能继承此前的成员加载记录。
        ensure!(
            authority.members.len()
                == self
                    .members
                    .iter()
                    .filter(|(_, phase)| *phase != Phase::Exited)
                    .count()
                && self
                    .members
                    .iter()
                    .all(|(member, phase)| authority.members.contains(member)
                        == (*phase != Phase::Exited)),
            "雾神原团成员已变化"
        );
        let (_, phase) = self
            .members
            .iter_mut()
            .find(|(member, _)| *member == present.member)
            .context("雾神当前角色不属于原战局成员")?;
        ensure!(*phase != Phase::Exited, "雾神角色已经离场");
        Ok(phase)
    }

    pub fn general_loaded(
        &mut self,
        authority: &RaidAuthorization,
        present: PresentRoom,
    ) -> Result<()> {
        let phase = self.current(authority, present)?;
        if *phase == Phase::Entered {
            *phase = Phase::Loaded;
        }
        Ok(())
    }

    pub fn special_loaded(
        &mut self,
        authority: &RaidAuthorization,
        present: PresentRoom,
    ) -> Result<()> {
        let phase = self.current(authority, present)?;
        ensure!(*phase != Phase::Entered, "雾神专用加载前缺少通用加载确认");
        *phase = Phase::Confirmed;
        Ok(())
    }

    pub fn exit(
        &mut self,
        authority: &mut RaidAuthorization,
        present: PresentRoom,
    ) -> Result<(u32, u32)> {
        *self.current(authority, present)? = Phase::Exited;
        authority.members.retain(|member| *member != present.member);
        if authority.members.is_empty() {
            authority.active = false;
        }
        Ok(self.return_to)
    }
}

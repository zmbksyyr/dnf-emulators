//! 同场两人换物。事件号、绝对期限、当前时钟与连接有效性均来自服务端。
//! 每笔交易由宿主串行持有，换角、离场或接管时丢弃未完成的交易。
use crate::{TownPresence, parties::Peer};
use anyhow::{Context, Result, ensure};
use game::{
    inventory::{StackOffer, exchange_stacks},
    parties::Member,
};
use wire::Packet;

/// 仅预览本人可转移的实物，实际扣出仍在事务中按持久化版本复核。
pub fn quote(actor: Peer<'_>, slot: u16, quantity: u32, now: u64) -> Result<StackOffer> {
    let character = actor.member()?.character;
    actor
        .app
        .assets(character)?
        .offer_stack(&actor.app.resources.items, slot, quantity, now)
}

pub struct Exchange {
    event: String,
    members: [Member; 2],
    area: TownPresence,
    expires: u64,
    version: u64,
    offers: [Option<StackOffer>; 2],
    confirmed: [bool; 2],
    closed: bool,
}

/// 两份背包始终按发起方、受邀方排序。宿主发送前按各自绑定复核连接。
pub struct Settlement {
    pub committed: bool,
    pub inventory: [Packet; 2],
}

impl Exchange {
    pub fn open(
        actor: Peer<'_>,
        other: Peer<'_>,
        event: String,
        now: u64,
        expires: u64,
    ) -> Result<Self> {
        let (a, b) = actor.together(other)?;
        ensure!(
            a.account != b.account && a.character != b.character,
            "换物双方重复"
        );
        ensure!(
            !event.trim().is_empty() && now < expires,
            "交易事件或期限无效"
        );
        ensure!(
            actor
                .session
                .contact(actor.app, other.app, b.character)?
                .can_contact,
            "对方拒收邀请"
        );
        Ok(Self {
            event,
            members: [a, b],
            area: actor
                .session
                .town_presence(actor.app)
                .context("不在公开区域")?,
            expires,
            version: 0,
            offers: [None; 2],
            confirmed: [false; 2],
            closed: false,
        })
    }

    pub fn version(&self) -> u64 {
        self.version
    }

    pub fn offers(&self) -> [Option<StackOffer>; 2] {
        self.offers
    }

    fn side(&self, actor: Peer<'_>, other: Peer<'_>, version: u64, now: u64) -> Result<usize> {
        ensure!(
            !self.closed && self.version == version && now < self.expires,
            "本轮交易已失效"
        );
        let (a, b) = actor.together(other)?;
        let side = usize::from(self.members[0] != a);
        ensure!(
            self.members[side] == a && self.members[1 - side] == b,
            "交易角色或选角绑定已变化"
        );
        ensure!(
            actor
                .session
                .town_presence(actor.app)
                .is_some_and(|p| p.same_area(self.area)),
            "交易区域或剧情阶段已变化"
        );
        Ok(side)
    }

    /// 按当前操作者的背包读出实物。任何一方变更报价均使之前的确认失效。
    pub fn offer(
        &mut self,
        actor: Peer<'_>,
        other: Peer<'_>,
        version: u64,
        slot: u16,
        quantity: u32,
        now: u64,
    ) -> Result<u64> {
        let side = self.side(actor, other, version, now)?;
        ensure!(self.confirmed != [true; 2], "交易已成交");
        let assets = actor.app.assets(self.members[side].character)?;
        let offer = assets.offer_stack(&actor.app.resources.items, slot, quantity, now)?;
        if self.offers[side] != Some(offer) {
            self.version = self.version.checked_add(1).context("交易版本已耗尽")?;
            self.offers[side] = Some(offer);
            self.confirmed = [false; 2];
        }
        Ok(self.version)
    }

    pub fn cancel(&mut self, actor: Peer<'_>) -> Result<()> {
        ensure!(self.members.contains(&actor.member()?), "不能撤销他人交易");
        ensure!(self.confirmed != [true; 2], "交易已成交");
        self.closed = true;
        Ok(())
    }

    /// 首次确认不扣物。另一方确认才进入事务，失败时原报价可重新核验。
    pub fn confirm(
        &mut self,
        actor: Peer<'_>,
        other: Peer<'_>,
        version: u64,
        now: u64,
    ) -> Result<Option<Settlement>> {
        let side = self.side(actor, other, version, now)?;
        let [Some(left), Some(right)] = self.offers else {
            anyhow::bail!("报价不完整")
        };
        if !self.confirmed[1 - side] {
            self.confirmed[side] = true;
            return Ok(None);
        }
        let [first, second] = if side == 0 {
            [actor, other]
        } else {
            [other, actor]
        };
        let apps = [first.app, second.app];
        let (committed, inventory) = apps[0].db.exchange_stacks(
            &apps[1].db,
            &self.event,
            [left, right],
            |sources, offers, at| {
                ensure!(at < self.expires, "交易确认已超时");
                exchange_stacks(&apps[0].resources.items, sources, offers, at)
            },
            |roles, assets| {
                let project = |i: usize| apps[i].main_bag_packet(roles[i], assets[i]);
                Ok([project(0)?, project(1)?])
            },
        )?;
        self.confirmed = [true; 2];
        Ok(Some(Settlement {
            committed,
            inventory,
        }))
    }
}

//! 普通攻坚只读费用核对，招募中的当前名册由团战持有。
use super::{CHANNEL, Member, WORLD};
use crate::inventory::{Assets, BAG_MATERIAL_SLOTS, Container, Item, TradeLockState};
use anyhow::{Result, ensure};
use resources::dungeons::advanced::asrahan::Entrance;

/// 未开始的普通攻坚名册。只有受信的团业务能提供，查询正文不携带身份。
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Recruitment {
    pub raid: u64,
    pub active: bool,
    pub channel: u8,
    pub world: u32,
    pub members: Vec<Member>,
}

impl Recruitment {
    pub fn require_member(&self, entrance: &Entrance, member: Member) -> Result<()> {
        ensure!(
            self.raid != 0 && self.active && self.channel == CHANNEL && self.world == WORLD,
            "雾神招募记录无效"
        );
        ensure!(
            member.account.0 != 0
                && member.binding != 0
                && member.character != 0
                && self.members.as_slice() == [member]
                && (entrance.minimum_members..=entrance.maximum_members).contains(&1),
            "雾神费用查询仅支持已核实的单成员名册"
        );
        Ok(())
    }
}

/// 仅按服务端保存的取得时间和固定截止秒判断。不得从客户端的显示时间重建期限。
pub fn ticket_lifetime(item: &Item) -> Option<(u64, u64)> {
    let fields = item.metadata.as_object()?;
    let issued = fields.get("asrahan_acquired_at")?.as_u64()?;
    let end = fields.get("asrahan_expires_at")?.as_u64()?;
    (fields.len() == 2 && issued > 0 && issued < end && end <= i64::MAX as u64)
        .then_some((issued, end))
}

/// 只选取已确认可用的普通材料栏实物，查询不改动锁或库存。
pub fn available_ticket(
    entrance: &Entrance,
    assets: &Assets,
    who: u16,
    now: u64,
) -> Result<Option<usize>> {
    ensure!(
        who != 0 && assets.character == who,
        "雾神费用角色与库存不符"
    );
    let (template, amount) = entrance.cost();
    let mut ticket = None;
    for (index, item) in assets.items.iter().enumerate() {
        if item.template != template
            || item.position.container != Container::Bag
            || !BAG_MATERIAL_SLOTS.contains(&item.position.slot)
            || item.id <= 0
            || item.origin_character == 0
            || item.durability.is_some()
            || item.trade_lock(now) != TradeLockState::Unlocked
            || item.sort_locked
            || !ticket_lifetime(item).is_some_and(|(start, end)| start <= now && now < end)
        {
            continue;
        }
        ensure!(
            item.quantity == amount && ticket.is_none(),
            "雾神入场票数量超出已验证范围"
        );
        ticket = Some(index);
    }
    Ok(ticket)
}

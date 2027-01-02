use crate::{Packet, a, gift_boxes::OPEN};
use anyhow::{Result, ensure};
use resources::items::gift_boxes::Reward;

pub fn accepted(template: u32, slot: u16, rewards: &[Reward]) -> Result<Packet> {
    ensure!(
        template != 0 && !rewards.is_empty(),
        "Missing gift box result"
    );
    let mut body = vec![1, 0, 0];
    body.extend(template.to_le_bytes());
    body.extend(slot.to_le_bytes());
    body.extend(1u32.to_le_bytes());
    body.extend([0; 4]);
    body.extend(u16::try_from(rewards.len())?.to_le_bytes());
    for reward in rewards {
        ensure!(
            reward.template != 0 && reward.count != 0,
            "Invalid gift reward"
        );
        body.extend(reward.template.to_le_bytes());
        body.extend(reward.count.to_le_bytes());
        // 已验证的这组普通产物都采用原生 [trade] 对应的展示值。
        body.extend([0, 1, 0]);
    }
    Ok(a(OPEN, body))
}

pub fn rejected(full: bool) -> Packet {
    a(OPEN, [0, if full { 4 } else { 0 }, 0])
}

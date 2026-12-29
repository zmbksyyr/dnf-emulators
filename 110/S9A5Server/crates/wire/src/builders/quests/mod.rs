use crate::{Packet, a, n, protocol::var};
use anyhow::{Result, ensure};

pub fn acknowledgment(op: u16, quest: u16, remaining: u32) -> Packet {
    let mut body = vec![1];
    body.extend(quest.to_le_bytes());
    match op {
        31 | 33 => {
            body.extend(remaining.to_le_bytes());
            if op == 31 {
                body.push(0);
            }
        }
        34 => body.extend([4, 0, 0, 0, 0, 0, 0]),
        _ => (),
    }
    a(op, body)
}

pub fn collection_claim(quest: u16, consumed: &[(u16, u32)]) -> Result<Packet> {
    item_claim(quest, 0, consumed)
}

pub fn delivery_claim(quest: u16, consumed: &[(u16, u32)]) -> Result<Packet> {
    item_claim(quest, 25, consumed)
}

pub fn delivery_remaining(missing: u32, met: bool) -> u32 {
    missing.min(0x1ff) | (u32::from(!met || missing != 0) << 9)
}

fn item_claim(quest: u16, condition: u8, consumed: &[(u16, u32)]) -> Result<Packet> {
    let mut body = vec![1];
    body.extend(quest.to_le_bytes());
    // A34 的 0 和 25 都读取 EXP、数量及每条 7 字节的消耗记录。
    body.push(condition);
    body.extend([0; 4]);
    body.push(u8::try_from(consumed.len())?);
    for &(slot, quantity) in consumed {
        ensure!(
            game::inventory::BAG_QUEST_SLOTS.contains(&slot) && quantity > 0,
            "任务道具扣除槽位或数量无效"
        );
        body.push(0);
        body.extend((slot + 1).to_le_bytes());
        body.extend(quantity.to_le_bytes());
    }
    body.extend([0, 0]);
    Ok(a(34, body))
}

pub fn ordinary_claim(quest: u16, experience: u32) -> Packet {
    let mut body = [0; 11];
    body[0] = 1;
    body[1..3].copy_from_slice(&quest.to_le_bytes());
    // 普通清图或城镇会面交付使用条件 0，没有消耗行或觉醒信息。
    body[4..8].copy_from_slice(&experience.to_le_bytes());
    a(34, body)
}

pub fn range_claim(quest: u16) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    a(34, [1, lo, hi, 64, 0, 0, 0, 0, 0, 0])
}

pub fn cinematic_claim(quest: u16) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    a(34, [1, lo, hi, 65, 0, 0, 0, 0, 0, 0])
}

pub fn use_item_claim(quest: u16) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    a(34, [1, lo, hi, 5, 0, 0, 0, 0, 0, 0])
}

pub fn question_claim(quest: u16) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    a(34, [1, lo, hi, 42, 0, 0, 0, 0, 0, 0])
}

pub fn hunt_claim(quest: u16, enemy: bool) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    let condition = if enemy { 6 } else { 2 };
    a(34, [1, lo, hi, condition, 0, 0, 0, 0, 0, 0])
}

pub fn awakened(quest: u16, role: &game::Role, experience: u32) -> Result<Packet> {
    let mut body = vec![1];
    body.extend(quest.to_le_bytes());
    // Mode 2 follows the condition-0 consumption count.
    body.push(0);
    body.extend(experience.to_le_bytes());
    body.extend([0, 2, role.stage]);
    let mut skills: Vec<_> = role
        .skills
        .iter()
        .filter(|skill| skill.level != 0)
        .collect();
    skills.sort_unstable_by_key(|skill| skill.id);
    for _ in 0..2 {
        body.push(u8::try_from(skills.len())?);
        for skill in &skills {
            body.push(u8::try_from(skill.slot)?);
            body.extend(skill.id.to_le_bytes());
            body.push(skill.level);
        }
    }
    Ok(a(34, body))
}

pub fn completed(completed: &[u32]) -> Result<Packet> {
    let mut done = u32::try_from(completed.len())?.to_le_bytes().to_vec();
    for quest in completed {
        done.extend(quest.to_le_bytes());
    }
    Ok(n(342, done))
}

pub fn available(level: u8, available: &[u16]) -> Result<Packet> {
    let mut payload = vec![16];
    var(&mut payload, level.into());
    if !available.is_empty() {
        let mut packed = Vec::new();
        for quest in available {
            var(&mut packed, (*quest).into());
        }
        payload.push(34);
        var(&mut payload, u32::try_from(packed.len())?);
        payload.extend(packed);
    }
    let mut list = u32::try_from(payload.len())?.to_le_bytes().to_vec();
    list.extend(payload);
    Ok(n(21, list))
}

pub fn active_progress(active: &[(u16, u32)]) -> Result<Packet> {
    let mut progress = u16::try_from(active.len())?.to_le_bytes().to_vec();
    for &(quest, remaining) in active {
        progress.extend(quest.to_le_bytes());
        progress.extend(remaining.to_le_bytes());
    }
    progress.extend([0; 8]);
    Ok(n(291, progress))
}

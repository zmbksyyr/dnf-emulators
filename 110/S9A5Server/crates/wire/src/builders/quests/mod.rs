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

pub fn equipment_bag_full() -> Packet {
    a(34, [0, 4, 0])
}

pub fn collection_claim(quest: u16, consumed: &[(u16, u32)]) -> Result<Packet> {
    item_claim(quest, 0, consumed, 0)
}

pub fn delivery_claim(quest: u16, consumed: &[(u16, u32)]) -> Result<Packet> {
    item_claim(quest, 25, consumed, 0)
}

pub fn town_delivery_claim(quest: u16, consumed: &[(u16, u32)], experience: u32) -> Result<Packet> {
    item_claim(quest, 0, consumed, experience)
}

pub fn delivery_remaining(missing: u32, met: bool) -> u32 {
    missing.min(0x1ff) | (u32::from(!met || missing != 0) << 9)
}

fn item_claim(
    quest: u16, condition: u8, consumed: &[(u16, u32)], experience: u32,
) -> Result<Packet> {
    let mut body = vec![1];
    body.extend(quest.to_le_bytes());
    // A34 的 0 和 25 都读取 EXP、数量及每条 7 字节的消耗记录。
    body.push(condition);
    body.extend(experience.to_le_bytes());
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

#[test]
fn town_delivery_reports_paid_slots_and_credit_separately_from_dungeon_delivery() -> Result<()> {
    let slot = game::inventory::BAG_QUEST_SLOTS.start;
    let costs = [(slot, 2), (slot + 1, 1)];
    let packet = town_delivery_claim(42, &costs, 0x12345)?;
    assert_eq!(&packet.body[..4], &[1, 42, 0, 0]);
    assert_eq!(crate::u32at(&packet.body, 4)?, 0x12345);
    assert_eq!((packet.body.len(), packet.body[8]), (25, 2));
    for (row, (slot, quantity)) in packet.body[9..23].chunks_exact(7).zip(costs) {
        assert_eq!(row[0], 0);
        assert_eq!(crate::u16at(row, 1)?, slot + 1);
        assert_eq!(crate::u32at(row, 3)?, quantity);
    }
    assert_eq!(&packet.body[23..], &[0, 0]);
    assert_eq!(town_delivery_claim(42, &[], 0)?, ordinary_claim(42, 0));
    assert_eq!(delivery_claim(42, &costs)?.body[3], 25);
    assert_eq!(crate::u32at(&collection_claim(42, &costs)?.body, 4)?, 0);
    Ok(())
}

fn claim_without_consumption(quest: u16, condition: u8, experience: u32) -> Packet {
    let [lo, hi] = quest.to_le_bytes();
    let mut body = vec![1, lo, hi, condition];
    body.extend(experience.to_le_bytes());
    if condition == 0 {
        body.push(0); // 普通交付的消耗数量，范围交付没有此字段。
    }
    body.extend([0, 0]);
    a(34, body)
}

pub fn ordinary_claim(quest: u16, experience: u32) -> Packet {
    claim_without_consumption(quest, 0, experience)
}

pub fn range_claim(quest: u16, experience: u32) -> Packet {
    claim_without_consumption(quest, 64, experience)
}

#[test]
fn range_claim_reports_credit_without_changing_ordinary_claims() {
    let credit = 0x12345u32;
    for (packet, condition) in [(ordinary_claim(42, credit), 0), (range_claim(42, credit), 64)] {
        assert_eq!((packet.kind, packet.id), (1, 34));
        assert_eq!(&packet.body[..4], &[1, 42, 0, condition]);
        assert_eq!(&packet.body[4..8], &credit.to_le_bytes());
    }
    assert_eq!(&ordinary_claim(42, credit).body[8..], &[0; 3]);
    assert_eq!(&range_claim(42, credit).body[8..], &[0; 2]);
    assert_eq!(&range_claim(42, 0).body[4..], &[0; 6]);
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

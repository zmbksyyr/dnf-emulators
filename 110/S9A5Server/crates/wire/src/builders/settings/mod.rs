use crate::{Packet, a, n, u32at};
use anyhow::{Result, ensure};

pub fn hotkey_options(hotkeys: &[u8]) -> Result<Packet> {
    game::settings::validate_hotkey_options(hotkeys)?;
    let mut body = Vec::with_capacity(5 + hotkeys.len());
    body.push(0);
    body.extend(u32::try_from(hotkeys.len())?.to_le_bytes());
    body.extend(hotkeys);
    Ok(n(crate::NotiPacketType::HOTKEY_OPTION as u16, body))
}

#[test]
fn hotkey_options_check_length_and_verified_compatibility_tail() -> Result<()> {
    use crate::settings::parse_hotkeys;
    assert_eq!(parse_hotkeys(&[3, 0, 0, 0, 88, 9, 10])?, &[88, 9, 10]);
    assert_eq!(parse_hotkeys(&[3, 0, 0, 0, 88, 9, 10, 1, 0])?, &[88, 9, 10]);
    assert_eq!(hotkey_options(&[88, 9, 10])?, n(440, [0, 3, 0, 0, 0, 88, 9, 10]));
    for body in [&[][..], &[0, 0, 0, 0], &[3, 0, 0, 0, 88, 9],
        &[1, 0, 0, 0, 88, 1], &[1, 0, 0, 0, 88, 0, 0],
        &[1, 0, 0, 0, 88, 1, 1], &[255; 4]] {
        assert!(parse_hotkeys(body).is_err());
    }
    let max = game::settings::HOTKEY_MAX_BYTES;
    let mut body = (max as u32).to_le_bytes().to_vec();
    body.extend(vec![0x6d; max]);
    assert_eq!(parse_hotkeys(&body)?.len(), max);
    assert_eq!(hotkey_options(&body[4..])?.body.len(), max + 5);
    body[0..4].copy_from_slice(&((max + 1) as u32).to_le_bytes());
    body.push(0);
    assert!(parse_hotkeys(&body).is_err());
    assert!(hotkey_options(&body[4..]).is_err());
    assert!(hotkey_options(&[]).is_err());
    Ok(())
}

/// 仅投影已确认的地下城与生活开场引导步骤。
pub fn dungeon_life_opening() -> Packet {
    use crate::parsers::settings::{DUNGEON_LIFE_OPENING, DUNGEON_LIFE_OPENING_STEP};
    let mut body = vec![1];
    body.extend(DUNGEON_LIFE_OPENING.to_le_bytes());
    body.resize(24, 0);
    body.push(DUNGEON_LIFE_OPENING_STEP);
    n(crate::NotiPacketType::DUNGEON_AND_LIFE_NPC as u16, body)
}

pub fn empty_collection_box(index: u8, selected: bool, seconds: u32) -> Packet {
    let mut body = [0; 8];
    body[0] = index;
    body[1] = u8::from(selected);
    body[2..6].copy_from_slice(&seconds.to_le_bytes());
    n(crate::NotiPacketType::COLLECT_BOX as u16, body)
}

pub fn collection_choice(index: u8) -> Packet {
    a(crate::CmdPacketType::SELECT_COLLECTBOX as u16, [1, index])
}

pub fn skipped_cinematics(role: &game::Role) -> Result<Packet> {
    const SIZE: usize = crate::parsers::settings::SKIP_BYTES;
    let mut body = (SIZE as u32).to_le_bytes().to_vec();
    body.resize(4 + SIZE, 0);
    for &scene in &role.skipped_cinematics {
        let index = usize::from(scene);
        ensure!(index < SIZE * 8, "已存过场编号超出记录范围");
        body[4 + index / 8] |= 1 << (index % 8);
    }
    Ok(n(1352, body))
}

pub fn read_synopses(ids: &std::collections::BTreeSet<u32>) -> Result<Packet> {
    let count = u16::try_from(ids.len())?;
    ensure!(!ids.contains(&0), "已读梗概编号无效");
    let mut body = Vec::with_capacity(3 + 4 * usize::from(count));
    body.push(0);
    body.extend(count.to_le_bytes());
    for id in ids {
        body.extend(id.to_le_bytes());
    }
    Ok(n(crate::NotiPacketType::SYNOPSIS_TABLE_INFO as u16, body))
}

#[test]
fn synopsis_read_checks_exact_request_and_sorted_reply() -> Result<()> {
    use crate::settings::parse_synopsis_read;
    use std::collections::BTreeSet;

    let mut body = [0; 17];
    body[..13].fill(0x85);
    body[13..].copy_from_slice(&756u32.to_le_bytes());
    assert_eq!(parse_synopsis_read(&body)?, 756);
    assert!(parse_synopsis_read(&body[..16]).is_err());
    assert!(parse_synopsis_read(&[0; 18]).is_err());
    assert!(parse_synopsis_read(&[0; 21]).is_err());
    assert!(parse_synopsis_read(&[0; 17]).is_err());
    assert_eq!(
        read_synopses(&BTreeSet::from([756, 42]))?,
        n(2318, [0, 2, 0, 42, 0, 0, 0, 244, 2, 0, 0])
    );
    assert!(read_synopses(&BTreeSet::from([0])).is_err());
    Ok(())
}

pub fn offer_skill_guides(ids: &std::collections::BTreeSet<u16>) -> Result<Packet> {
    let count = u8::try_from(ids.len())?;
    ensure!(!ids.contains(&0), "技能推荐引导记录无效");
    let mut body = Vec::with_capacity(1 + 3 * usize::from(count));
    body.push(count);
    for id in ids {
        body.extend(id.to_le_bytes());
        body.push(5);
    }
    Ok(n(crate::NotiPacketType::OFFER_SKILL_GUIDE as u16, body))
}

#[test]
fn offer_skill_guide_exact_request_and_independent_sorted_state() -> Result<()> {
    use crate::settings::{OFFER_SKILL_GUIDE_CHANGE, parse_offer_skill_guide};
    use std::collections::BTreeSet;

    assert_eq!(parse_offer_skill_guide(&[1, 0, 54, 0, 1])?, (54, 1));
    assert_eq!(parse_offer_skill_guide(&[1, 0, 45, 0, 2])?, (45, 2));
    for body in [
        &[1, 0, 54, 0][..], &[1, 0, 54, 0, 1, 0], &[0, 0, 54, 0, 1],
        &[1, 0, 0, 0, 1], &[1, 0, 54, 0, 0], &[1, 0, 54, 0, 3],
    ] {
        assert!(parse_offer_skill_guide(body).is_err());
        assert!(crate::rejected(OFFER_SKILL_GUIDE_CHANGE, body).is_empty());
    }
    assert_eq!(offer_skill_guides(&BTreeSet::new())?, n(1485, [0]));
    assert_eq!(offer_skill_guides(&BTreeSet::from([54]))?, n(1485, [1, 54, 0, 5]));
    assert_eq!(offer_skill_guides(&BTreeSet::from([54, 45]))?, n(1485, [2, 45, 0, 5, 54, 0, 5]));
    Ok(())
}

pub fn character_options(options: &[u8; 1024]) -> Packet {
    let mut body = Vec::with_capacity(1028);
    body.extend(1024u32.to_le_bytes());
    body.extend(options);
    n(376, body)
}

pub fn account_options(
    packet: &mut Packet,
    options: Option<&[u8; 510]>,
    quick_chat: &[Option<[u8; 300]>; 2],
) -> Result<()> {
    let previous = u32at(&packet.body, 0)? as usize;
    ensure!(
        matches!(previous, 500 | 510) && packet.body.len() == previous + 612,
        "账号设置基础包不完整"
    );
    let mut body = 510u32.to_le_bytes().to_vec();
    if let Some(options) = options {
        body.extend(options);
    } else {
        body.extend(&packet.body[4..4 + previous]);
        for _ in 0..(510 - previous) / 2 {
            body.extend(0x7fffu16.to_le_bytes());
        }
    }
    let tail = &packet.body[4 + previous..];
    for (original, chat) in tail.as_chunks::<304>().0.iter().zip(quick_chat) {
        ensure!(u32at(original, 0)? == 300, "快捷聊天基础块缺失");
        body.extend(300u32.to_le_bytes());
        match chat {
            Some(content) => body.extend(content),
            None => body.extend(&original[4..]),
        }
    }
    packet.body = body;
    Ok(())
}

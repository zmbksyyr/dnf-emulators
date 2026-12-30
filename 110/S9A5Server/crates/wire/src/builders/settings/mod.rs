use crate::{Packet, n, u32at};
use anyhow::{Result, ensure};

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

use crate::{Packet, a, n, u32at};
use anyhow::{Result, ensure};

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

pub mod result;

use crate::{
    Packet, inventory, n,
    town::{dungeon, map},
};
use anyhow::{Context, Result};
use game::dungeons::{Drop, Run};
use resources::{dungeons::SoloDungeon, items::ItemCatalog};

#[cfg(test)]
mod tests;

/// 组队失败后发送独立的服务端提示。文案由应用根据当前入口提供。
pub fn party_refused(message: &str) -> Result<Vec<Packet>> {
    let (text, _, invalid) = encoding_rs::GBK.encode(message);
    anyhow::ensure!(!invalid && !text.is_empty(), "建队提示编码无效");
    let mut body = vec![0];
    body.extend(u32::try_from(text.len())?.to_le_bytes());
    body.extend_from_slice(&text);
    Ok(vec![
        crate::a(crate::CmdPacketType::SET_PARTY_INFO as u16, [0, 19, 0]),
        n(crate::NotiPacketType::SERVER_NOTICE_MESSAGE as u16, body),
    ])
}

pub fn dungeon_start(definition: &SoloDungeon, difficulty: u8) -> Packet {
    let mut packet = dungeon(
        definition.id,
        definition.rooms.last().unwrap().cell,
        difficulty,
    );
    packet.body[7] = definition.maze;
    packet
}

pub fn tournament_start(run: &Run, d: &SoloDungeon, bracket: &[u32; 15]) -> Result<[Packet; 2]> {
    let room = &d.rooms[run.room];
    anyhow::ensure!(room.monsters.len() == 4 && run.keys().len() == 4, "武斗大会轮数不符");
    let mut body = d.id.to_le_bytes().to_vec();
    body.extend([run.difficulty, 1]);
    for round in 0..4 {
        let count = 16 >> round;
        body.extend([0, count as u8]);
        for i in 0..count {
            let template = if i == 0 { 0 } else { bracket[((i + 1) << round) - 2] };
            body.push(0);
            body.extend(template.to_le_bytes());
            body.extend([0, 0]);
        }
    }
    for (actor, key) in room.monsters.iter().zip(run.keys()) {
        body.push(0);
        body.extend(key.to_le_bytes());
        body.extend(actor.template.to_le_bytes());
        body.extend([d.monster_level(actor.level, run.difficulty), 0]);
    }
    let mut map = vec![0, 0];
    map.extend((run.id as u32).to_le_bytes());
    map.extend([0, 1]);
    map.extend(room.map.to_le_bytes());
    map.extend([0; 3]);
    Ok([n(372, body), n(373, map)])
}

pub fn tournament_result(rounds: u8, earned: u64) -> Packet {
    // 实收通关经验后依次为额外行、两组奖励牌的数量，主线暂不发牌。
    let mut body = [0; 8];
    body[0] = rounds;
    body[1..5].copy_from_slice(&u32::try_from(earned).unwrap_or(u32::MAX).to_le_bytes());
    n(374, body)
}

pub fn tournament_cards(success: bool) -> Packet {
    // 客户端在状态（失败时另有错误 WORD）之后始终读取两组四人选择状态。
    let mut body = if success { vec![1] } else { vec![0, 19, 0] };
    body.extend([0; 8]);
    crate::a(449, body)
}

pub fn add_permission(packet: &mut Packet, dungeon: u32, maximum_difficulty: u8) {
    packet.body[0] += 1;
    packet.body.extend(dungeon.to_le_bytes());
    packet.body.push(maximum_difficulty);
}

pub fn layer_packet(
    run: &Run,
    dungeon: &SoloDungeon,
    items: &ItemCatalog,
    rebuild_original: bool,
) -> Result<Packet> {
    let room = &dungeon.rooms[run.room];
    let returning = room.return_to_original && run.current_map() == room.map;
    // 切回原层和复用房间是两个独立字段。子层续局的客户端没有原房。
    // 回访演出要为奖励首领重新建立原图对象，不能仅发送复用标志。
    if returning && !rebuild_original && !room.monsters.iter().any(|m| room.is_return_boss(m)) {
        return Ok(reused_map_packet(run, dungeon, 2));
    }
    let mut packet = map_packet(run, dungeon, items)?;
    packet.body[2] = if returning { 2 } else { 1 };
    Ok(packet)
}

pub fn reused_map_packet(run: &Run, dungeon: &SoloDungeon, layer: u8) -> Packet {
    let room = &dungeon.rooms[run.room];
    let mut packet = map(run.current_map(), room.cell, run.id as u32, None);
    packet.body[2] = layer;
    packet.body.truncate(31);
    packet.body.extend([0, 0, 0xff]); // CreateRoom、往返组数、移动席位
    packet
}

pub fn map_packet(run: &Run, dungeon: &SoloDungeon, items: &ItemCatalog) -> Result<Packet> {
    let room = &dungeon.rooms[run.room];
    // 选图入场始终在基础槽创建当前地图，只有同格切层才递增客户端层索引。
    let mut packet = map(run.current_map(), room.cell, run.id as u32, None);
    let mut rows = Vec::with_capacity(22 * run.keys().len());
    for (monster, key) in run.current_monsters(room).iter().zip(run.keys()) {
        if monster.deferred_parent.is_some() && run.defeated_actor(*key) {
            continue;
        }
        let mut row = [0; 22];
        row[2..6].copy_from_slice(&monster.ordinal.to_le_bytes());
        row[6..8].copy_from_slice(&key.to_le_bytes());
        row[8..12].copy_from_slice(&monster.template.to_le_bytes());
        row[12] = dungeon.monster_level(monster.level, run.difficulty);
        row[13] = match (monster.ai_character, monster.boss) {
            (false, false) => u8::from(monster.champion),
            (false, true) => 3,
            (true, false) => 5,
            (true, true) => 8,
        };
        row[15] = u8::from(monster.deferred_parent.is_some());
        row[16] = monster.deferred_parent.unwrap_or(u8::MAX);
        row[21] = u8::from(monster.nonblocking || monster.cinematic_retirement && monster.boss);
        rows.extend(row);
    }
    packet.body[36] = (rows.len() / 22) as u8;
    let object_count = 37 + rows.len();
    packet.body.splice(37..37, rows);
    let mut object_rows = Vec::new();
    for (association, drop) in run.object_drops() {
        let client = items
            .get(drop.template)?
            .client_material
            .context("箱桶掉落缺少客户端模板")?;
        object_rows.push(association);
        object_rows.extend(drop.key.to_le_bytes());
        object_rows.extend(client.to_le_bytes());
        object_rows.extend(drop.quantity.to_le_bytes());
        object_rows.extend([0; 8]);
    }
    packet.body[object_count] = u8::try_from(object_rows.len() / 21)?;
    packet
        .body
        .splice(object_count + 1..object_count + 1, object_rows);
    Ok(packet)
}

pub fn monster_drops(
    actor: u16,
    monster: u16,
    drops: &[Drop],
    items: &ItemCatalog,
) -> Result<Packet> {
    let mut body = monster.to_le_bytes().to_vec();
    body.extend(u16::try_from(drops.len())?.to_le_bytes());
    for drop in drops {
        body.extend(drop.key.to_le_bytes());
        if let Some(durability) = drop.durability {
            let template = items
                .get(drop.template)?
                .client_equipment
                .context("掉落装备缺少映射")?
                .template;
            inventory::append_ordinary_gear(
                &mut body,
                0,
                template,
                durability,
                drop.fixed_growth,
                drop.growth_exp.unwrap_or_default(),
            );
        } else {
            let template = if drop.template == 0 {
                0
            } else {
                items
                    .get(drop.template)?
                    .client_material
                    .context("掉落缺少映射")?
            };
            inventory::append_item(&mut body, 0, template, drop.quantity);
        }
        // The client reads a DWORD and two context WORDs after an ordinary ground row.
        body.extend([0; 4]);
        body.extend(u16::MAX.to_le_bytes());
        body.extend(actor.to_le_bytes());
    }
    body.extend([0, 0, 255, 0, 0]);
    Ok(n(38, body))
}

pub fn boss_defeated(run: &Run, definition: &SoloDungeon, last_kill: Option<u16>) -> Packet {
    // 教程清场时使用实际触发通关的对象。重登回放时无首领的末房取最后一个清场目标。
    let key = definition.tutorial.and(last_kill).unwrap_or_else(|| {
        let room = &definition.rooms[run.room];
        let actors = run.current_monsters(room);
        let index = actors
            .iter()
            .position(|monster| {
                monster.boss && !monster.nonblocking
                    && (monster.ai_character || Some(monster.ordinal) != room.return_gate)
            })
            .or_else(|| {
                actors
                    .iter()
                    .rposition(|actor| !actor.nonblocking && actor.deferred_parent.is_none()
                        && (actor.ai_character || Some(actor.ordinal) != room.return_gate))
            })
            .expect("末房必须有清场目标");
        run.keys()[index]
    });
    boss_status(key, true)
}

pub fn boss_status(key: u16, cleared: bool) -> Packet {
    let [lo, hi] = key.to_le_bytes();
    n(115, [1, u8::from(cleared), lo, hi])
}

pub fn cleared() -> Packet {
    n(31, [0])
}

pub fn picked_up(key: u32, actor: u16, slot: Option<u16>) -> Packet {
    let mut body = [0; 19];
    body[..4].copy_from_slice(&key.to_le_bytes());
    body[4..6].copy_from_slice(&actor.to_le_bytes());
    body[14..16].copy_from_slice(&slot.map_or(u16::MAX, |_| actor).to_le_bytes());
    body[16..18].copy_from_slice(&slot.unwrap_or(u16::MAX).to_le_bytes());
    n(39, body)
}

pub fn gold_picked_up(key: u32, actor: u16, amount: u32) -> Packet {
    let mut body = [0; 55];
    body[..4].copy_from_slice(&key.to_le_bytes());
    body[4..6].copy_from_slice(&actor.to_le_bytes());
    // The local actor occupies slot zero. The one breakdown entry and guild amount are zero.
    body[6] = 1;
    body[7..11].copy_from_slice(&amount.to_le_bytes());
    body[11] = 1;
    n(39, body)
}

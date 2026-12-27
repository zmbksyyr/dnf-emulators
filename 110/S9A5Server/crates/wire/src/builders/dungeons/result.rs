use crate::{Packet, a, n};
use game::dungeons::experience::Experience;

pub fn elapsed(started: u64, cleared: u64, score: Option<u8>) -> Packet {
    let mut info = [0; 9];
    let elapsed = cleared.saturating_sub(started).saturating_mul(1000);
    info[1..5].copy_from_slice(&(elapsed.min(i32::MAX as u64) as u32).to_le_bytes());
    info[6] = score.unwrap_or_default();
    n(34, info)
}

pub fn accepted() -> Packet {
    a(46, [1])
}

pub fn rewards(x: &Experience) -> Packet {
    // 客户端用有符号整数汇总。先分配显示额度，所有合计只使用已分配值。
    let mut remaining = i32::MAX as u64;
    let mut take = |value: u64| {
        let shown = value.min(remaining);
        remaining -= shown;
        shown as u32
    };
    let kill = take(x.kill);
    let boss = kill.min(x.boss.min(u32::MAX as u64) as u32);
    let growth = take(x.growth_contract);
    let burn = take(x.fatigue_burn);
    let pc_room = take(x.pc_room);
    let equipment = take(x.equipment);
    let fatigue = take(x.fatigue_buff);
    let guild_kill = take(x.guild_kill);
    let lucky_kill = take(x.lucky_kill);
    let event_kill = take(x.event_kill);
    let clear = take(x.clear);
    let potion = take(x.potion);
    let adventure = take(x.adventure);
    let rating = take(x.rating);
    let diamond = take(x.black_diamond);
    let avatar = take(x.avatar);
    let creature = take(x.creature);
    let guild = take(x.guild);
    let returning = take(x.returning);
    let lucky_clear = take(x.lucky_clear);
    let lucky_party = take(x.lucky_party);
    let event_clear = take(x.event_clear);

    // V50 的两张明细表按显示类别分组。网吧列在通关侧，回归和幸运组队列在击杀侧。
    // 没有独立可用行的增量保留在对应合计，不能借用其他权益名称。
    let monster_total = kill
        + growth
        + burn
        + equipment
        + fatigue
        + guild_kill
        + lucky_kill
        + event_kill
        + returning
        + lucky_party;
    let mut body = vec![0; 257];
    for (at, amount) in [
        (0, clear + lucky_clear + event_clear),
        (4, rating),
        (12, avatar),
        (21, potion),
        (25, diamond),
        (29, pc_room),
        (37, creature),
        (41, adventure),
        (61, guild),
        (69, lucky_party),
        (73, returning),
        (77, burn),
        (81, fatigue),
        (85, growth),
        (93, equipment),
        (97, guild_kill),
        (119, kill - boss),
        (131, boss),
        (177, monster_total),
        // 后段会覆盖前段的冒险团明细，两个位置必须一致。
        (189, adventure),
    ] {
        body[at..at + 4].copy_from_slice(&amount.to_le_bytes());
    }
    // 第一张动态列表中类型 196 对应“额外奖励”。插入时连同后续空奖单一起后移。
    if event_kill != 0 {
        body[105] = 1;
        body.splice(
            106..106,
            196u32
                .to_le_bytes()
                .into_iter()
                .chain(event_kill.to_le_bytes()),
        );
    }
    n(35, body)
}

pub fn card_ack(op: u16, success: bool) -> Packet {
    let mut body = if success { vec![1] } else { vec![0, 19, 0] };
    // Both ACK handlers consume their result rows on failure too.
    match op {
        70 => body.extend([u8::MAX; 16]),
        71 => {
            for _ in 0..8 {
                body.extend([u8::MAX, u8::MAX, 0, 0]);
            }
        }
        _ => unreachable!(),
    }
    a(op, body)
}

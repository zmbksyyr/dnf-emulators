//! 雾神普通攻坚单成员已证费用库存投影。
use crate::{
    Packet, a,
    asrahan::{COST_INFO, COST_QUERY},
    n,
};
use anyhow::{Result, ensure};

/// 只格式化调用方提供的真实名册成员及合法原局状态，不决定准入或支付。
pub fn cost_info(character: u16, status: u8, count: u16) -> Result<Packet> {
    ensure!(
        character != 0 && matches!((status, count), (0, 0) | (1, 1) | (1, 0)),
        "雾神费用库存未匹配已证成员状态"
    );
    let mut body = Vec::with_capacity(9);
    body.extend(1u32.to_le_bytes());
    body.extend(character.to_le_bytes());
    body.push(status);
    body.extend(count.to_le_bytes());
    Ok(n(COST_INFO, body))
}

/// 查询成功只确认请求有效，不表示可开始团战。
pub fn cost_ack() -> Packet {
    a(COST_QUERY, [1])
}

#[test]
fn asrahan_cost_info_uses_native_single_member_row_and_conservatively_checks_states() -> Result<()>
{
    let character = 0x1234;
    for (status, count) in [(0, 0), (1, 1), (1, 0)] {
        assert_eq!(
            cost_info(character, status, count)?,
            n(585, [1, 0, 0, 0, 0x34, 0x12, status, count as u8, 0])
        );
    }
    for (character, status, count) in [
        (0, 0, 0),
        (0, 1, 1),
        (0, 1, 0),
        (character, 0, 1),
        (character, 1, 2),
        (character, 2, 0),
        (character, 1, u16::MAX),
    ] {
        assert!(cost_info(character, status, count).is_err());
    }
    assert_eq!(cost_ack(), a(650, [1]));
    Ok(())
}

use crate::{inventory::{FIRST_SLOT, LAST_SLOT}, u16at, u32at};
use anyhow::{Result, ensure};
use std::collections::BTreeSet;

/// 仅涵盖 NPC 处的主背包装备分解。请求顺序也用于确认移除的装备槽。
pub struct NpcDisassembly {
    pub npc: u32,
    slots: Vec<u16>,
}

impl NpcDisassembly {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() >= 8 && body[0] == 0 && u16at(body, 1)? == u16::MAX,
            "不是 NPC 装备分解请求");
        let npc = u32at(body, 3)?;
        let count = usize::from(body[7]);
        ensure!(npc != 0 && count != 0 && body.len() == 8 + 2 * count, "分解请求长度或数量错误");
        let mut slots = Vec::with_capacity(count);
        let mut seen = BTreeSet::new();
        for &row in body[8..].as_chunks::<2>().0 {
            let slot = u16::from_le_bytes(row);
            ensure!((FIRST_SLOT..=LAST_SLOT).contains(&slot) && seen.insert(slot),
                "分解装备槽无效或重复");
            slots.push(slot);
        }
        Ok(Self { npc, slots })
    }

    pub fn slots(&self) -> &[u16] {
        &self.slots
    }
}

#[test]
fn npc_batch_requires_distinct_equipment_slots_and_exact_length() {
    let mut body = [0, 255, 255, 7, 0, 0, 0, 2, 64, 0, 9, 0];
    let parsed = NpcDisassembly::parse(&body).unwrap();
    assert_eq!(parsed.npc, 7);
    assert_eq!(parsed.slots(), &[64, 9]);
    for size in 0..body.len() {
        assert!(NpcDisassembly::parse(&body[..size]).is_err());
    }
    for (at, value) in [(0, 1), (1, 0), (3, 0), (7, 1), (8, 9), (8, 65), (10, 8)] {
        let mut bad = body;
        bad[at] = value;
        assert!(NpcDisassembly::parse(&bad).is_err());
    }
    body[7] = 0;
    assert!(NpcDisassembly::parse(&body[..8]).is_err());
}

use crate::protocol::trade_locks::{REQUEST_UNLOCK, Request};
use crate::{Packet, a, inventory, n};
use game::inventory::{Assets, Container, TradeLockState};
use std::collections::BTreeMap;

impl Request {
    pub fn accepted(self, state: TradeLockState) -> Packet {
        let mut body = vec![1, self.list];
        body.extend(self.slot.to_le_bytes());
        if let TradeLockState::Waiting(seconds) = state {
            body.extend(seconds.to_le_bytes());
        }
        a(self.op, body)
    }

    pub fn refresh(self, assets: &Assets, now: u64) -> Packet {
        let state = assets
            .items
            .iter()
            .find(|item| item.position == self.position)
            .map_or(TradeLockState::Unlocked, |item| item.trade_lock(now));
        if state == TradeLockState::Unlocked {
            cleared(self.list, self.slot)
        } else {
            snapshot([((self.list, self.slot), state)]).expect("one trade lock")
        }
    }
}

pub type LockRows = BTreeMap<(u8, u16), TradeLockState>;

pub fn rejected(op: u16) -> Packet {
    let mut body = vec![0, 19, 0];
    if op == REQUEST_UNLOCK {
        body.extend([0; 4]);
    }
    a(op, body)
}

pub fn rows(assets: &Assets, now: u64) -> LockRows {
    assets
        .items
        .iter()
        .filter_map(|item| {
            let state = item.trade_lock(now);
            if state == TradeLockState::Unlocked {
                return None;
            }
            let slot = item.position.slot;
            let key = match item.position.container {
                Container::Bag => (0, inventory::client_bag_slot(item)?),
                Container::Avatar => (1, slot),
                Container::Warehouse => (2, slot),
                Container::Worn if slot < 14 => (3, slot + 12),
                Container::Worn if (16..28).contains(&slot) => (3, slot - 16),
                Container::AccountWarehouse => (12, slot),
                _ => return None,
            };
            Some((key, state))
        })
        .collect()
}

pub fn snapshot(rows: impl IntoIterator<Item = ((u8, u16), TradeLockState)>) -> Option<Packet> {
    let mut body = vec![0, 0];
    let mut count = 0u16;
    for ((list, slot), state) in rows {
        let flag = match state {
            TradeLockState::Unlocked => continue,
            TradeLockState::Locked => 1,
            TradeLockState::Waiting(_) => 2,
        };
        body.push(list);
        body.extend(slot.to_le_bytes());
        body.push(flag);
        if let TradeLockState::Waiting(seconds) = state {
            body.extend(seconds.to_le_bytes());
        }
        count += 1;
    }
    body[..2].copy_from_slice(&count.to_le_bytes());
    (count > 0).then(|| n(251, body))
}

pub fn cleared(list: u8, slot: u16) -> Packet {
    let [lo, hi] = slot.to_le_bytes();
    n(252, [list, lo, hi])
}

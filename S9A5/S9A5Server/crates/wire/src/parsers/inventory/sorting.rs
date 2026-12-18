use crate::{checked, inventory, u16at};
use anyhow::{Result, ensure};
use game::inventory::{BAG_EMBLEM_SLOTS, Container, Position};
use resources::items::MAX_WAREHOUSE_CAPACITY;

pub struct SortLock {
    pub(crate) list: u8,
    pub(crate) slot: u16,
    pub position: Position,
}

impl SortLock {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 3, "整理锁请求长度无效");
        let list = body[0];
        let slot = u16at(body, 1)?;
        let position = inventory::position(list, slot)?;
        ensure!(
            matches!(
                position.container,
                Container::Bag
                    | Container::Warehouse
                    | Container::AccountWarehouse
                    | Container::Avatar
            ),
            "此位置不支持整理锁"
        );
        Ok(Self {
            list,
            slot,
            position,
        })
    }
}

pub struct InventorySort {
    pub list: u8,
    pub first: usize,
    pub end: usize,
    pub destinations: Vec<u16>,
}

impl InventorySort {
    pub fn parse(body: &[u8]) -> Result<Self> {
        let count = usize::from(u16at(body, 2)?);
        let body = checked(body, 4 + count * 2)?;
        let list = body[0];
        let (first, end) = match (list, body[1]) {
            (0, 1) if (65..=1024).contains(&count) => (9, 65),
            (0, 2) if (121..=1024).contains(&count) => (65, 121),
            (0, 3) if (177..=1024).contains(&count) => (121, 177),
            (0, 4) if (233..=1024).contains(&count) => (177, 233),
            (0, 9) if (usize::from(BAG_EMBLEM_SLOTS.end + 1)..=1024).contains(&count) => (
                usize::from(BAG_EMBLEM_SLOTS.start + 1),
                usize::from(BAG_EMBLEM_SLOTS.end + 1),
            ),
            (2, 22) if count == usize::from(MAX_WAREHOUSE_CAPACITY) => (0, count),
            (12, 24) if count == usize::from(resources::items::account_warehouse::MAX_SLOTS) => {
                (0, count)
            }
            _ => anyhow::bail!("背包或仓库整理范围不符"),
        };
        let mut used = vec![false; count];
        let mut destinations = Vec::with_capacity(count);
        for (source, bytes) in body[4..].as_chunks::<2>().0.iter().enumerate() {
            let target = u16::from_le_bytes(*bytes);
            let dest = usize::from(target);
            ensure!(dest < count && !used[dest], "整理请求不是槽位排列");
            if (first..end).contains(&source) {
                ensure!((first..end).contains(&dest), "整理目标超出已开放格子");
            } else {
                ensure!(dest == source, "整理请求修改了其他区域");
            }
            used[dest] = true;
            destinations.push(target);
        }
        Ok(Self {
            list,
            first,
            end,
            destinations,
        })
    }

    pub fn uses_account_warehouse(&self) -> bool {
        self.list == 12
    }
}

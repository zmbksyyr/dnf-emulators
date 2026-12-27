use super::{Assets, Container, Item, Position};
use anyhow::{Context, Result, ensure};
use resources::items::ItemCatalog;

const WAIT_SECONDS: u64 = 72 * 3600;

#[derive(Clone, Copy)]
pub enum TradeLockAction {
    Lock,
    RequestUnlock,
    CancelUnlock,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TradeLockState {
    Unlocked,
    Locked,
    Waiting(u32),
}

impl Item {
    pub fn trade_lock(&self, now: u64) -> TradeLockState {
        match self.trade_lock_until {
            None => TradeLockState::Unlocked,
            Some(0) => TradeLockState::Locked,
            Some(at) if at > now => {
                TradeLockState::Waiting(u32::try_from(at - now).unwrap_or(u32::MAX))
            }
            Some(_) => TradeLockState::Unlocked,
        }
    }
}

impl Assets {
    pub fn next_trade_unlock(&self, now: u64) -> Option<u64> {
        self.items
            .iter()
            .filter_map(|item| item.trade_lock_until)
            .filter(|&at| at > now)
            .min()
    }

    pub fn expire_trade_locks(&mut self, now: u64) {
        for item in &mut self.items {
            if matches!(item.trade_lock_until, Some(at) if at > 0 && at <= now) {
                item.trade_lock_until = None;
            }
        }
    }

    pub fn change_trade_lock(
        &mut self,
        catalog: &ItemCatalog,
        position: Position,
        action: TradeLockAction,
        now: u64,
    ) -> Result<TradeLockState> {
        let index = self.index(position).context("交易保护目标槽为空")?;
        let item = &mut self.items[index];
        let definition = catalog.get(item.template)?;
        let eligible = match position.container {
            Container::Bag => definition.ordinary_shop_equipment(),
            Container::Warehouse => {
                position.slot < self.warehouse_capacity && definition.ordinary_shop_equipment()
            }
            Container::AccountWarehouse => {
                position.slot < self.account_warehouse.capacity
                    && definition.ordinary_shop_equipment()
            }
            Container::Avatar => definition.is_avatar(),
            Container::Worn => {
                (definition.ordinary_shop_equipment() || definition.is_avatar())
                    && u8::try_from(position.slot).is_ok_and(|slot| definition.fits_worn_slot(slot))
            }
            _ => false,
        };
        ensure!(item.quantity == 1 && eligible, "此物品或槽位不支持交易保护");
        item.trade_lock_until = match (action, item.trade_lock(now)) {
            (TradeLockAction::Lock, TradeLockState::Unlocked | TradeLockState::Locked)
            | (
                TradeLockAction::CancelUnlock,
                TradeLockState::Waiting(_) | TradeLockState::Locked,
            ) => Some(0),
            (TradeLockAction::RequestUnlock, TradeLockState::Locked) => Some(
                now.checked_add(WAIT_SECONDS)
                    .filter(|at| i64::try_from(*at).is_ok())
                    .context("解锁时间超出范围")?,
            ),
            (TradeLockAction::RequestUnlock, TradeLockState::Waiting(_)) => item.trade_lock_until,
            _ => anyhow::bail!("物品交易保护状态与请求不符"),
        };
        Ok(item.trade_lock(now))
    }
}

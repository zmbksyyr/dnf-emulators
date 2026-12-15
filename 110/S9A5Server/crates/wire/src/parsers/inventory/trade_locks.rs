use crate::protocol::trade_locks::{CANCEL_UNLOCK, LOCK, REQUEST_UNLOCK};
use crate::{inventory, u16at};
use anyhow::{Result, ensure};
use game::inventory::{Position, TradeLockAction};

#[derive(Clone, Copy)]
pub struct Request {
    pub position: Position,
    pub action: TradeLockAction,
    pub(crate) op: u16,
    pub(crate) list: u8,
    pub(crate) slot: u16,
}

impl Request {
    pub fn parse(op: u16, body: &[u8]) -> Result<Self> {
        ensure!(
            body.len() == 3 && matches!(body[0], 0 | 1 | 2 | 3 | 12),
            "物品锁位置格式无效"
        );
        let list = body[0];
        let slot = u16at(body, 1)?;
        let action = match op {
            LOCK => TradeLockAction::Lock,
            REQUEST_UNLOCK => TradeLockAction::RequestUnlock,
            CANCEL_UNLOCK => TradeLockAction::CancelUnlock,
            _ => anyhow::bail!("无效物品锁命令"),
        };
        Ok(Self {
            position: inventory::position(list, slot)?,
            action,
            op,
            list,
            slot,
        })
    }
}

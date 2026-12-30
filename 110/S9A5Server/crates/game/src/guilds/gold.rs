//! 成员随身金币原额暂存。原角色可以分次退回，公会不获得支出或分配权。
use super::Guild;
use crate::inventory::Assets;
use anyhow::{Result, ensure};

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Action<'a> {
    Hold {
        roster_revision: u64,
    },
    /// 已离会转为个人待退的原单不再使用公会权限，此时版本必须为空。
    Refund {
        original: &'a str,
        roster_revision: Option<u64>,
    },
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Order<'a> {
    pub source: &'a str,
    pub guild: u32,
    pub asset_revision: i64,
    pub amount: u32,
    pub action: Action<'a>,
}

/// 只向原角色展示尚未退清的原单，包含已解散公会的个人待退款。
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Holding {
    pub source: String,
    pub guild: u32,
    pub remaining: u32,
    pub detached: bool,
}

/// 公会内可见的收支不包含个人余额、资产版本、来源号及离会后的退回操作。
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Ledger {
    pub guild: u32,
    pub roster_revision: u64,
    pub balance: u64,
    pub entries: Vec<Entry>,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Entry {
    Hold {
        character: u16,
        amount: u32,
        detached: u32,
    },
    Refund {
        character: u16,
        amount: u32,
    },
}

impl Guild {
    pub fn check_gold_member(&self, character: u16, expected: u64) -> Result<()> {
        ensure!(self.state().revision == expected, "公会成员版本已变化");
        ensure!(
            self.state().members.contains(&character),
            "当前角色不是本会成员"
        );
        Ok(())
    }
}

impl<'a> Order<'a> {
    pub fn original(self) -> Option<&'a str> {
        match self.action {
            Action::Hold { .. } => None,
            Action::Refund { original, .. } => Some(original),
        }
    }

    pub fn roster_revision(self) -> Option<u64> {
        match self.action {
            Action::Hold { roster_revision } => Some(roster_revision),
            Action::Refund {
                roster_revision, ..
            } => roster_revision,
        }
    }

    pub fn validate(self) -> Result<()> {
        ensure!(self.amount > 0 && self.guild > 0, "公会或暂存退回金额无效");
        ensure!(
            !self.source.trim().is_empty()
                && !self.source.chars().any(char::is_control)
                && self.original() != Some(self.source),
            "暂存和每次退回须使用独立有效来源"
        );
        Ok(())
    }

    pub fn apply(self, assets: &mut Assets, carry_limit: Option<u32>) -> Result<()> {
        self.validate()?;
        ensure!(self.asset_revision == assets.revision, "资产版本已变化");
        match self.action {
            Action::Hold { .. } => {
                ensure!(assets.gold >= i64::from(self.amount), "随身金币不足");
                assets.gold -= i64::from(self.amount);
                Ok(())
            }
            Action::Refund { .. } => assets.credit_pickup(self.amount, carry_limit),
        }
    }
}

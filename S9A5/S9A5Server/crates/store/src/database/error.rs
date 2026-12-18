use std::fmt;

/// 应用诊断需要区分的仓储错误。其余错误保留原始来源。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum StoreError {
    CharacterNameTaken,
    RosterFull,
    AssetRevisionConflict,
    CharacterAssetsChanged,
    AccountWarehouseChanged,
    SoloRunChanged,
    AssetWriteMismatch,
    DatabaseMutexPoisoned,
}

impl fmt::Display for StoreError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::CharacterNameTaken => "角色名已使用",
            Self::RosterFull => "角色名册已满",
            Self::AssetRevisionConflict => "资产已更新，请重新读取",
            Self::CharacterAssetsChanged => "角色资产已更新，请重新读取",
            Self::AccountWarehouseChanged => "账号金库已更新，请重新读取",
            Self::SoloRunChanged => "单人副本存档已变化",
            Self::AssetWriteMismatch => "资产写入结果不一致",
            Self::DatabaseMutexPoisoned => "database mutex poisoned",
        })
    }
}

impl std::error::Error for StoreError {}

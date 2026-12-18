//! Management uses the same account-scoped store and transactions as game requests.
mod inventory;
mod roles;

pub use inventory::{AssetEdit, Container, InventoryAction, ProgressAction, Trade};
pub use roles::{RoleEdit, RoleView};

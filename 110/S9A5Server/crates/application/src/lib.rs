//! 服务端用例入口。宿主只持有应用、配置和每条连接的会话句柄。
mod bootstrap;
mod config;
pub mod diagnostics;
mod dispatch;
pub mod exchange;
pub mod guilds;
mod handlers;
pub mod management;
pub mod parties;
mod projection;
mod replay;
mod session;
#[cfg(test)]
mod tests;

pub use bootstrap::prepare;
pub use config::{Config, Features, PvfConfig, SecondaryAccount, SoloConfig};
pub use game::accounts::AccountId;
pub use game::dungeons::experience::Benefits as DungeonBenefits;
pub use projection::towns::TownPresence;
pub use session::ClientSession;
pub use store::{Contact, ContactAction, MailAttachment};

pub struct App {
    dungeon_benefits: Option<Box<dyn Fn(AccountId, u16, u64) -> DungeonBenefits + Send + Sync>>,
    db: store::Store,
    resources: bootstrap::Shared<bootstrap::Resources>,
    wire: bootstrap::Shared<wire::Templates>,
    shared_materials: bool,
    debug_epic_level_top_up: bool,
    debug_epic_fame_top_up: bool,
}

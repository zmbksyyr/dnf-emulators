//! 服务端用例入口。宿主只持有应用、配置和每条连接的会话句柄。
pub mod auction;
mod bootstrap;
mod config;
pub mod diagnostics;
mod dispatch;
pub mod exchange;
pub mod guilds;
mod handlers;
pub mod management;
pub mod parties;
pub mod player_mail;
mod projection;
mod replay;
mod session;
#[cfg(test)]
mod tests;

pub use bootstrap::prepare;
pub use config::{Config, Features, MailPolicy, PvfConfig, SecondaryAccount, SoloConfig};
pub use game::accounts::AccountId;
pub use game::dungeons::experience::Benefits as DungeonBenefits;
pub use handlers::dungeons::asrahan;
pub use handlers::social::{ChatInbox, ChatMessage, ChatScope};
pub use projection::towns::TownPresence;
pub use session::ClientSession;
pub use store::{Contact, ContactAction, MailAttachment, mailbox::{Draft as MailDraft, Gift as MailGift}};

pub struct App {
    // 同次装配的本地账号共享身份标记。独立启动可有相同账号和角色编号。
    instance: std::sync::Arc<()>,
    dungeon_benefits: Option<Box<dyn Fn(AccountId, u16, u64) -> DungeonBenefits + Send + Sync>>,
    asrahan_recruitment: Option<asrahan::CostSource>,
    db: store::Store,
    resources: bootstrap::Shared<bootstrap::Resources>,
    wire: bootstrap::Shared<wire::Templates>,
    shared_materials: bool,
    mail_policy: Option<MailPolicy>,
    mail_notices: std::sync::Arc<std::sync::Mutex<handlers::mail::notify::MailNotices>>,
    debug_epic_level_top_up: bool,
    debug_epic_fame_top_up: bool,
}

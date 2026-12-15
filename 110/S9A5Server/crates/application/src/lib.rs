//! 服务端用例入口。宿主只持有应用、配置和每条连接的会话句柄。
mod bootstrap;
mod config;
pub mod diagnostics;
mod dispatch;
mod handlers;
pub mod management;
mod projection;
mod replay;
mod session;
#[cfg(test)]
mod tests;

pub use bootstrap::prepare;
pub use config::{Config, PvfConfig, SoloConfig};
pub use game::accounts::AccountId;
pub use session::ClientSession;

pub struct App {
    db: store::Store,
    resources: bootstrap::Resources,
    wire: wire::Templates,
    shared_materials: bool,
}

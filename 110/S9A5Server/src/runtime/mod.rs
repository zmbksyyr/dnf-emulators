mod connections;
mod lifecycle;

use crate::diagnostics::Log;
use application::App;
use connections::Connections;
pub(crate) use lifecycle::{run, stop};
use std::time::{SystemTime, UNIX_EPOCH};

pub(crate) fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}

pub(crate) struct Runtime {
    pub app: App,
    pub secondary: Option<App>,
    pub connections: Connections,
    #[cfg(debug_assertions)]
    pub lab: Option<crate::diagnostics::lab::Lab>,
    pub log: std::sync::Arc<Log>,
}

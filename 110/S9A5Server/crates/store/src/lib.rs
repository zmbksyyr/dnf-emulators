//! 同一数据库上的账号仓储共用连接，每个仓储的账号绑定不可更改。
mod accounts;
mod auctions;
mod characters;
mod collection_box;
mod database;
mod dungeons;
mod economy;
mod exchange;
mod guilds;
mod inventory;
mod legions;
mod mail;
mod migrations;
mod quests;
mod settings;
mod shops;
mod social;

pub use auctions::{Auction, AuctionClaim, AuctionSale, AuctionState};
pub use characters::RosterEntry;
pub use dungeons::BattleQuests;
pub use guilds::GuildAction;
pub use mail::{mailbox, MailAttachment, MailState, PlayerMail, PlayerMailState, SystemMail};
pub use social::{Contact, ContactAction};
pub use database::{
    Database, Store, StoreError,
    diagnostics::{database_failure, observe_writes},
};

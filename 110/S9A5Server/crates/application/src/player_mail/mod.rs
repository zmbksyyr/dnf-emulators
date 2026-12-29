//! 玩家单附件信件。收件人使用同库存档角色号，来源和期限取服务端发放事实。
pub use crate::exchange::quote;
use crate::{App, parties::Peer};
use anyhow::{Result, ensure};
pub use game::inventory::StackOffer;
pub use store::{PlayerMail, PlayerMailState};

pub fn send(
    actor: Peer<'_>,
    recipient: u16,
    source: &str,
    offer: StackOffer,
    expires_at: u64,
    now: u64,
) -> Result<bool> {
    let sender = actor.member()?.character;
    ensure!(sender == offer.character, "寄件人与报价角色不符");
    let app = actor.app;
    app.db.send_player_mail(
        sender,
        recipient,
        source,
        offer,
        expires_at,
        now,
        |bag, role, offered| {
            let item = bag.escrow_stack(&app.resources.items, offered, now)?;
            app.main_bag_packet(role, bag)?;
            Ok(item)
        },
    )
}

pub fn mine(actor: Peer<'_>, now: u64) -> Result<Vec<PlayerMail>> {
    actor.app.db.my_player_mail(actor.member()?.character, now)
}

pub fn read(actor: Peer<'_>, source: &str, now: u64) -> Result<PlayerMail> {
    actor
        .app
        .db
        .player_mail(actor.member()?.character, source, now)
}

/// 正常收取和到期取回共用一个入口。仓储按原件和当前状态选定唯一可领角色。
pub fn claim(actor: Peer<'_>, source: &str, now: u64) -> Result<bool> {
    let app = actor.app;
    app.db
        .claim_player_mail(actor.member()?.character, source, now, |bag, role, item| {
            bag.receive_escrow(&app.resources.items, item, now)?;
            app.main_bag_packet(role, bag)?;
            Ok(())
        })
}

impl App {
    /// 按当前收件账号标记到期。领取之前实物仍由原单保管。
    pub fn expire_player_mail(&self, now: u64) -> Result<usize> {
        self.db.expire_player_mail(now)
    }
}

//! 公会金币的个人原额暂存和退回。单据来源由服务端生成，当前角色只取有效连接。
use crate::parties::Peer;
use anyhow::Result;
pub use game::guilds::gold::{Action, Entry, Holding, Ledger, Order};

pub fn ledger(actor: Peer<'_>) -> Result<Ledger> {
    actor.app.db.guild_gold_ledger(actor.member()?.character)
}

pub fn holdings(actor: Peer<'_>) -> Result<Vec<Holding>> {
    actor.app.db.personal_guild_gold(actor.member()?.character)
}

/// true 表示本次新提交，false 表示本人的同笔结果重放。
pub fn escrow(actor: Peer<'_>, order: Order<'_>) -> Result<bool> {
    let app = actor.app;
    app.db.escrow_guild_gold(
        actor.member()?.character,
        order,
        |role| {
            app.resources
                .account_warehouse_rules
                .as_ref()
                .map(|rules| rules.carry_limit(role.level))
                .transpose()
        },
        |bag, role| {
            wire::inventory::main_inventory(
                app.main_bag_template_for(role)?,
                bag,
                &app.resources.items,
            )?;
            Ok(())
        },
    )
}

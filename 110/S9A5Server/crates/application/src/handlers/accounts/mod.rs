use crate::{AccountId, App, session::Session};
use anyhow::{Context, Result, ensure};
use wire::{Packet, builders::accounts, parsers::accounts::login_account};

// 既有存档使用的本地主账号。禁止按来包建号或选择其他仓储。
pub(crate) const LOCAL_ACCOUNT: AccountId = AccountId(10_001);

pub(crate) fn validate_secondary(id: u16) -> Result<()> {
    ensure!(
        id != 0 && id != LOCAL_ACCOUNT.0,
        "第二个本地账号必须非零且不同于主账号"
    );
    Ok(())
}

impl App {
    pub(crate) fn login(&self, session: &mut Session, b: &[u8], now: u64) -> Result<Vec<Packet>> {
        crate::diagnostics::route("login");
        let account = self.db.account_id();
        ensure!(
            crate::diagnostics::parsed(login_account(b))? == account.0.to_string().as_bytes(),
            "未知账号"
        );
        let channel = self
            .wire
            .channels
            .get(&session.channel)
            .context("缺少频道登录模板")?;
        let mut v = vec![accounts::event(), accounts::login(channel, session.port)?];
        for p in &self.wire.login_aux {
            if p.id == accounts::SERVER_TIME {
                v.push(accounts::server_time(now, p.kind))
            } else {
                v.push(p.clone())
            }
        }
        session.account = Some(account);
        session.instance = Some(self.instance.clone());
        Ok(v)
    }
}

impl Session {
    pub(crate) fn leave_character(&mut self, op: u16) -> Vec<Packet> {
        let account = self.account;
        let instance = self.instance.take();
        *self = Self::new(self.channel, self.port);
        if op == 7 {
            self.account = account;
            self.instance = instance;
        }
        vec![accounts::leave_character(op)]
    }
}

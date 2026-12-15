use crate::{AccountId, session::Session};
use anyhow::{Context, Result, ensure};
use wire::{Packet, Templates, builders::accounts, parsers::accounts::login_account};

// 单账号适配。既有存档与登录校验共用这一身份，禁止按来包自动建号。
pub(crate) const LOCAL_ACCOUNT: AccountId = AccountId(10_001);

impl Session {
    pub(crate) fn login(&mut self, b: &[u8], t: &Templates, now: u64) -> Result<Vec<Packet>> {
        let account = LOCAL_ACCOUNT.0.to_string();
        ensure!(login_account(b)? == account.as_bytes(), "未知账号");
        let channel = t.channels.get(&self.channel).context("缺少频道登录模板")?;
        let mut v = vec![accounts::event(), accounts::login(channel, self.port)?];
        for p in &t.login_aux {
            if p.id == 1959 {
                v.push(accounts::server_time(now, p.kind))
            } else {
                v.push(p.clone())
            }
        }
        self.account = Some(LOCAL_ACCOUNT);
        Ok(v)
    }

    pub(crate) fn leave_character(&mut self, op: u16) -> Vec<Packet> {
        let account = self.account;
        *self = Self::new(self.channel, self.port);
        if op == 7 {
            self.account = account;
        }
        vec![accounts::leave_character(op)]
    }
}

use crate::{App, ClientSession, Contact, ContactAction};
use anyhow::{Context, Result, ensure};

impl ClientSession {
    fn contact_owner(&self, app: &App) -> Result<u16> {
        let owner = self.session.selected.context("尚未选择角色")?;
        ensure!(
            self.account_id() == Some(app.db.account_id())
                && self
                    .session
                    .role
                    .as_ref()
                    .is_some_and(|role| role.id == owner),
            "当前角色与账号不符"
        );
        Ok(owner)
    }

    /// 调用者先确认连接仍然有效。目标由同一实例的账号和持久角色号共同确定。
    pub fn contact(&self, app: &App, peer: &App, target: u16) -> Result<Contact> {
        app.db.contact(self.contact_owner(app)?, &peer.db, target)
    }

    pub fn change_contact(
        &self,
        app: &App,
        peer: &App,
        target: u16,
        action: ContactAction,
    ) -> Result<Contact> {
        app.db
            .change_contact(self.contact_owner(app)?, &peer.db, target, action)
    }
}

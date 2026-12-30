mod inbox;
pub(crate) mod notify;
mod send;

use crate::{App, MailAttachment};
use anyhow::{Result, ensure};
use game::inventory::Assets;
use resources::items::{BagPage, ItemDefinition};
use serde_json::Value;

impl App {
    fn mail_item(&self, template: u32) -> Result<&ItemDefinition> {
        let item = self.resources.items.get(template)?;
        ensure!(
            item.max_stack > 1
                && item.equipment_slot.is_none()
                && item.client_equipment.is_none()
                && item.client_material.is_some()
                && item.epic_period_days.is_none()
                && matches!(
                    item.bag_page,
                    Some(BagPage::Consumables | BagPage::Materials)
                ),
            "系统信件需要可入包的普通堆叠物"
        );
        Ok(item)
    }

    /// 由服务端投递。来源、收件人和绝对期限由发放业务确定，重试须沿用原值。
    pub fn deliver_system_mail(
        &self,
        character: u16,
        source: &str,
        attachment: MailAttachment,
        now: u64,
    ) -> Result<bool> {
        self.mail_item(attachment.template)?;
        self.db.deliver_mail(character, source, attachment, now)
    }

    pub fn pending_system_mail(
        &self,
        character: u16,
        now: u64,
    ) -> Result<Vec<(String, MailAttachment)>> {
        self.db.pending_mail(character, now)
    }

    /// 由正式服务生命周期显式调用。普通装配、配置检查和技能导入不触发批量维护。
    pub fn expire_system_mail(&self, now: u64) -> Result<usize> {
        self.db.expire_due_mail(now)
    }

    /// 扫描带展示信封的整封到期，原有单件接口保留各自的统计口径。
    pub fn expire_mailbox(&self, now: u64) -> Result<usize> {
        self.db.expire_mailbox(now)
    }

    /// 只接受持久来源键。模板和数量取事务内的原始附件，按当前资源重新验证。
    pub fn claim_system_mail(&self, character: u16, source: &str, now: u64) -> Result<Assets> {
        self.db
            .claim_mail(character, source, now, |assets, role, attachment| {
                let item = self.mail_item(attachment.template)?;
                assets.grant(item, attachment.quantity, Value::Null)?;
                wire::inventory::main_inventory(
                    self.main_bag_template_for(role)?,
                    assets,
                    &self.resources.items,
                )?;
                Ok(())
            })
    }
}

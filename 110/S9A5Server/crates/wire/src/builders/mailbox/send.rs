//! 寄件及收件人查询的参考兼容回执，由已提交的上层结果调用。
use crate::{
    Packet, a,
    mailbox::{COMPAT_MAX_NAME, MULTI_SEND, QUERY_RECIPIENT, SEND, decode_text},
    parsers::characters::name_bytes,
};
use anyhow::{Result, ensure};

pub fn compat_send_ack(op: u16) -> Result<Packet> {
    ensure!(matches!(op, SEND | MULTI_SEND), "邮箱寄件应答命令不符");
    Ok(a(op, [1]))
}

pub fn compat_recipient_ack(
    name: &str,
    group: u8,
    level: u16,
    job: u8,
    grow_type: u8,
) -> Result<Packet> {
    let encoded = name_bytes(name)?;
    ensure!(
        encoded.len() <= COMPAT_MAX_NAME && decode_text(&encoded)? == name,
        "邮箱收件角色名称超出参考长度或无法无损编码"
    );
    let name = encoded;
    let mut body = Vec::with_capacity(14 + name.len());
    body.push(1);
    body.extend((name.len() as u32).to_le_bytes());
    body.extend(name);
    body.push(group);
    body.extend(level.to_le_bytes());
    body.extend([job, grow_type, 0, 0, 0, 0]);
    Ok(a(QUERY_RECIPIENT, body))
}

/// 只格式化参考合同已登记的拒绝码。具体业务判断与调用资格由上层提供。
pub fn compat_rejected(op: u16, code: u16) -> Result<Packet> {
    ensure!(
        match op {
            QUERY_RECIPIENT => matches!(code, 2 | 7 | 21),
            SEND | MULTI_SEND => matches!(
                code,
                3 | 7 | 10 | 14 | 17 | 22 | 23 | 95 | 214 | 217 | 219 | 227 | 235
            ),
            _ => false,
        },
        "邮箱参考拒绝码与命令不符"
    );
    let [lo, hi] = code.to_le_bytes();
    Ok(a(op, [0, lo, hi]))
}

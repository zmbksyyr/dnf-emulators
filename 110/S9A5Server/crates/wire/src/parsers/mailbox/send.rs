//! 寄件及收件人查询的参考兼容正文，尚无本版收发样本。
use crate::{
    mailbox::{MAX_LIST_BODY, MULTI_SEND, SEND},
    parsers::characters::name_bytes,
    u16at, u32at,
};
use anyhow::{Context, Result, ensure};
use encoding_rs::GBK;
use std::collections::BTreeSet;

pub const COMPAT_MAX_NAME: usize = 19;
pub const COMPAT_MAX_MESSAGE: usize = 510;
pub const COMPAT_MAX_SEND_ATTACHMENTS: usize = 10;

#[derive(Debug, PartialEq, Eq)]
pub struct RecipientRequest {
    pub name: String,
    pub recipient_server: u8,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SendAttachment {
    pub space: u8,
    pub slot: u16,
    pub template: u32,
    pub quantity: u32,
}

#[derive(Debug, PartialEq, Eq)]
pub struct SendRequest {
    pub recipient: String,
    pub gold: u32,
    pub attachments: Vec<SendAttachment>,
    pub message: String,
    /// 未确定的特殊收件人字段由上层按资格处理。
    pub special_recipient: u32,
    pub recipient_server: u8,
}

/// 与现有角色名编码一致，不能以替换字符、NUL 或截断后的文字冒充原文本。
pub fn encode_text(text: &str) -> Result<Vec<u8>> {
    ensure!(
        text.len() <= MAX_LIST_BODY && !text.contains('\0'),
        "邮箱文本长度或 NUL 无效"
    );
    let (encoded, _, invalid) = GBK.encode(text);
    ensure!(
        !invalid
            && encoded.len() <= MAX_LIST_BODY
            && GBK
                .decode_without_bom_handling_and_without_replacement(&encoded)
                .is_some_and(|decoded| decoded == text),
        "邮箱文本无法无损编码"
    );
    Ok(encoded.into_owned())
}

pub fn decode_text(bytes: &[u8]) -> Result<String> {
    ensure!(
        bytes.len() <= MAX_LIST_BODY && !bytes.contains(&0),
        "邮箱文本长度或 NUL 无效"
    );
    let decoded = GBK
        .decode_without_bom_handling_and_without_replacement(bytes)
        .context("邮箱文本编码无效")?;
    let (encoded, _, invalid) = GBK.encode(&decoded);
    ensure!(
        !invalid && encoded.as_ref() == bytes,
        "邮箱文本无法无损解码"
    );
    Ok(decoded.into_owned())
}

fn take<'a>(body: &mut &'a [u8], length: usize) -> Result<&'a [u8]> {
    let (field, tail) = body
        .split_at_checked(length)
        .context("邮箱请求字段不完整")?;
    *body = tail;
    Ok(field)
}

fn block<'a>(body: &mut &'a [u8], maximum: usize) -> Result<&'a [u8]> {
    let length = usize::try_from(u32at(take(body, 4)?, 0)?)?;
    ensure!(length <= maximum, "邮箱参考正文文本长度超限");
    take(body, length)
}

fn recipient(body: &mut &[u8]) -> Result<String> {
    let encoded = block(body, COMPAT_MAX_NAME)?;
    let name = decode_text(encoded)?;
    ensure!(name_bytes(&name)? == encoded, "邮箱收件角色名称无效");
    Ok(name)
}

fn signed(value: u32) -> Result<u32> {
    ensure!(value <= i32::MAX as u32, "邮箱参考正文数值超出范围");
    Ok(value)
}

pub fn compat_recipient_request(mut body: &[u8]) -> Result<RecipientRequest> {
    let name = recipient(&mut body)?;
    let [recipient_server] = body else {
        anyhow::bail!("邮箱查询请求字段错误")
    };
    Ok(RecipientRequest {
        name,
        recipient_server: *recipient_server,
    })
}

pub fn compat_send_request(op: u16, mut body: &[u8]) -> Result<SendRequest> {
    ensure!(matches!(op, SEND | MULTI_SEND), "邮箱寄件命令不符");
    let recipient = recipient(&mut body)?;
    let gold = signed(u32at(take(&mut body, 4)?, 0)?)?;
    let count = if op == MULTI_SEND {
        usize::from(take(&mut body, 1)?[0])
    } else {
        1
    };
    ensure!(
        (1..=COMPAT_MAX_SEND_ATTACHMENTS).contains(&count),
        "邮箱寄件附件数超出参考范围"
    );
    let mut attachments = Vec::with_capacity(count);
    let mut seen = BTreeSet::new();
    for _ in 0..count {
        let row = take(&mut body, 11)?;
        if op == SEND && row.iter().all(|&value| value == 0) {
            continue;
        }
        let attachment = SendAttachment {
            space: row[0],
            slot: u16at(row, 1)?,
            template: signed(u32at(row, 3)?)?,
            quantity: signed(u32at(row, 7)?)?,
        };
        ensure!(
            attachment.template != 0
                && attachment.quantity != 0
                && seen.insert((attachment.space, attachment.slot)),
            "邮箱寄件附件无效或槽位重复"
        );
        attachments.push(attachment);
    }
    let message = decode_text(block(&mut body, COMPAT_MAX_MESSAGE)?)?;
    ensure!(body.len() == 5, "邮箱寄件末字段长度不符");
    let special_recipient = u32at(body, 0)?;
    let recipient_server = body[4];
    Ok(SendRequest {
        recipient,
        gold,
        attachments,
        message,
        special_recipient,
        recipient_server,
    })
}

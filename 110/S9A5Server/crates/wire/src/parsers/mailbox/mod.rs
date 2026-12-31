//! 邮箱打开、附件提取及已提取信件移除的已证请求。
mod send;
pub use send::*;

use crate::{
    mailbox::{MAX_ATTACHMENTS, MAX_LETTERS},
    u32at,
};
use anyhow::{Result, ensure};
use std::collections::BTreeSet;

pub fn open_request(body: &[u8]) -> Result<()> {
    ensure!(body == [0], "邮箱打开请求格式错误");
    Ok(())
}

pub fn extract_request(body: &[u8]) -> Result<Vec<u64>> {
    ensure!(body.first() == Some(&0), "邮箱附件提取标志错误");
    let count = usize::try_from(u32at(body, 1)?)?;
    keys(body, count, 5, 0, MAX_ATTACHMENTS)
}

pub fn remove_request(body: &[u8]) -> Result<Vec<u64>> {
    let request = compat_change_request(body)?;
    ensure!(
        request.state == LetterChange::Remove,
        "邮箱信件移除状态标志错误"
    );
    Ok(request.mail_keys)
}

/// 仅供显式参考兼容的信件状态操作。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u16)]
pub enum LetterChange {
    Remove = 0,
    Read = 2,
    Save = 3,
}

#[derive(Debug, PartialEq, Eq)]
pub struct ChangeRequest {
    pub mail_keys: Vec<u64>,
    pub state: LetterChange,
}

pub fn compat_change_request(body: &[u8]) -> Result<ChangeRequest> {
    let count = usize::try_from(u32at(body, 0)?)?;
    let mail_keys = keys(body, count, 4, 2, MAX_LETTERS)?;
    let state = match &body[body.len() - 2..] {
        [0, 0] => LetterChange::Remove,
        [2, 0] => LetterChange::Read,
        [3, 0] => LetterChange::Save,
        _ => anyhow::bail!("邮箱信件状态标志错误"),
    };
    Ok(ChangeRequest { mail_keys, state })
}

fn keys(body: &[u8], count: usize, start: usize, end: usize, maximum: usize) -> Result<Vec<u64>> {
    ensure!(
        (1..=maximum).contains(&count) && body.len() == start + 8 * count + end,
        "邮箱请求数量或长度不符"
    );
    let mut output = Vec::with_capacity(count);
    let mut seen = BTreeSet::new();
    for &row in body[start..start + 8 * count].as_chunks::<8>().0 {
        let key = u64::from_le_bytes(row);
        ensure!(key != 0 && seen.insert(key), "邮箱请求键无效或重复");
        output.push(key);
    }
    Ok(output)
}

#[cfg(test)]
mod tests;

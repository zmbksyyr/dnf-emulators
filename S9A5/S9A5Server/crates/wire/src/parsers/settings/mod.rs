use crate::u32at;
use anyhow::{Result, ensure};

pub fn parse_character(body: &[u8]) -> Result<&[u8; 1024]> {
    ensure!(
        body.len() == 1028 && u32at(body, 0)? == 1024,
        "角色设置长度不符"
    );
    Ok(body[4..].try_into()?)
}

pub fn parse_account(body: &[u8]) -> Result<&[u8; 510]> {
    ensure!(
        body.len() == 514 && u32at(body, 0)? == 510,
        "账号设置长度不符"
    );
    Ok(body[4..].try_into()?)
}

pub fn parse_quick_chat(body: &[u8]) -> Result<(u8, bool, &[u8; 300])> {
    ensure!(
        body.len() == 306 && body[0] <= 1 && u32at(body, 1)? == 300 && body[305] <= 1,
        "快捷聊天请求无效"
    );
    Ok((body[0], body[305] == 1, body[5..305].try_into()?))
}

use crate::{checked, u16at, u32at};
use anyhow::{Result, ensure};

pub(crate) const SKIP_BYTES: usize = 5000;

pub fn parse_cinematic_skip(body: &[u8]) -> Result<u16> {
    let scene = u16at(checked(body, 2)?, 0)?;
    ensure!(usize::from(scene) < SKIP_BYTES * 8, "过场编号超出记录范围");
    Ok(scene)
}

pub fn parse_offer_skill_guide(body: &[u8]) -> Result<(u16, u8)> {
    ensure!(body.len() == 5 && u16at(body, 0)? == 1 && matches!(body[4], 1 | 2),
        "技能推荐引导请求无效");
    let skill = u16at(body, 2)?;
    ensure!(skill != 0, "技能推荐编号无效");
    Ok((skill, body[4]))
}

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

use crate::{checked, u16at, u32at};
use anyhow::{Result, ensure};

pub fn parse_collection_choice(body: &[u8]) -> Result<u8> {
    ensure!(body.len() == 1 && body[0] != 0, "收集箱选择请求无效");
    Ok(body[0])
}

pub(crate) const SKIP_BYTES: usize = 5000;
pub(crate) const DUNGEON_LIFE_OPENING: u32 = 400001302;
pub(crate) const DUNGEON_LIFE_OPENING_STEP: u8 = 1;

pub fn parse_dungeon_life_opening(body: &[u8]) -> Result<()> {
    let body = checked(body, 5)?;
    ensure!(
        u32at(body, 0)? == DUNGEON_LIFE_OPENING && body[4] == DUNGEON_LIFE_OPENING_STEP,
        "未确认的地下城与生活引导步骤"
    );
    Ok(())
}

pub fn parse_cinematic_skip(body: &[u8]) -> Result<u16> {
    let scene = u16at(checked(body, 2)?, 0)?;
    ensure!(usize::from(scene) < SKIP_BYTES * 8, "过场编号超出记录范围");
    Ok(scene)
}

pub fn parse_story_digest_update(body: &[u8]) -> Result<()> {
    ensure!(body.is_empty(), "剧情摘要请求正文不为空");
    Ok(())
}

pub fn parse_synopsis_read(body: &[u8]) -> Result<u32> {
    ensure!(body.len() == 17, "梗概阅读请求长度不符");
    let id = u32at(body, 13)?;
    ensure!(id != 0, "梗概编号无效");
    Ok(id)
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

/// 兼容仅长度与正文的请求，以及本版确认的两个尾字节。
pub fn parse_hotkeys(body: &[u8]) -> Result<&[u8]> {
    let length = usize::try_from(u32at(body, 0)?)?;
    ensure!((1..=game::settings::HOTKEY_MAX_BYTES).contains(&length), "热键设置长度不符");
    let end = 4 + length;
    ensure!(
        body.len() == end || (body.len() == end + 2 && body[end..] == [1, 0]),
        "热键设置长度或兼容尾字段不符"
    );
    Ok(&body[4..end])
}

pub fn parse_quick_chat(body: &[u8]) -> Result<(u8, bool, &[u8; 300])> {
    ensure!(
        body.len() == 306 && body[0] <= 1 && u32at(body, 1)? == 300 && body[305] <= 1,
        "快捷聊天请求无效"
    );
    Ok((body[0], body[305] == 1, body[5..305].try_into()?))
}

use crate::{u16at, u32at};
use anyhow::{Result, ensure};

pub struct EntryRequest {
    pub dungeon: u32,
    pub difficulty: u8,
    pub quest: u32,
}

impl EntryRequest {
    pub fn parse(body: &[u8]) -> Result<Self> {
        ensure!(body.len() == 25 && body[7] == 0, "入场请求与选图不匹配");
        Ok(Self {
            dungeon: u32at(body, 0)?,
            difficulty: body[4],
            quest: u32at(body, 16)?,
        })
    }
}

pub fn room_destination(body: &[u8]) -> Result<([u8; 2], bool)> {
    ensure!(body.len() >= 11 && body[10] <= 1, "房间坐标或分层标记无效");
    Ok(([body[0], body[1]], body[10] == 1))
}

pub fn pickup_key(body: &[u8]) -> Result<u32> {
    ensure!(body.len() == 20 && body[4] == 0, "普通掉落拾取请求无效");
    u32at(body, 0)
}

pub fn death_identity(body: &[u8], actor: u16) -> Result<(u32, bool)> {
    let reporter = u16at(body, 4)?;
    ensure!(
        reporter == actor || reporter == u16::MAX,
        "击杀报告角色不匹配"
    );
    if body.len() == 6 {
        return Ok((u32at(body, 0)?, true));
    }
    ensure!(body.len() >= 70 && body[30] != 255, "死亡报告长度有误");
    let length = 70 + 14 * usize::from(body[30]);
    ensure!(
        body.len() == length || body.len() == length + 4,
        "死亡报告长度有误"
    );
    Ok((u32at(body, 0)?, body[length - 2] != 7))
}

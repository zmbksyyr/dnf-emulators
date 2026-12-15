use crate::{u16at, u32at};
use anyhow::{Result, ensure};

pub fn request_id(op: u16, body: &[u8]) -> Result<u16> {
    let size = match op {
        31 | 32 => 4,
        33 if matches!(u32at(body, 4)?, 16 | 32 | 64) => 10,
        33 => 9,
        34 => 10,
        _ => anyhow::bail!("无效任务命令"),
    };
    ensure!(
        body.len() == size && u16at(body, 0)? == op,
        "任务请求长度或命令不符"
    );
    u16at(body, 2)
}

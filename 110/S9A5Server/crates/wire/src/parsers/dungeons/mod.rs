use crate::{checked, u16at, u32at};
use anyhow::{Result, ensure};

pub struct EntryRequest {
    pub dungeon: u32,
    pub difficulty: u8,
    pub quest: u32,
}

impl EntryRequest {
    pub fn is_training(body: &[u8]) -> bool {
        body.len() == 25 && body[..4] == 5000u32.to_le_bytes() && body[4] == 0
    }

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

pub fn boss_report_key(body: &[u8], actor: u16) -> Option<u16> {
    if body.len() != 39 || u16at(body, 0).ok()? != actor
        || u32at(body, 4).ok()? != 0 || body[12] != 0
    {
        return None;
    }
    u16at(body, 2).ok()
}

pub fn pickup_key(body: &[u8]) -> Result<u32> {
    ensure!(body.len() == 20 && body[4] == 0, "普通掉落拾取请求无效");
    u32at(body, 0)
}

pub struct DeathReport {
    pub object: u32,
    pub reporter: u16,
    pub grants_drops: bool,
    pub credits_experience: bool,
    /// 无归属、无附加行的完整报告。是否为任务物件须另查当前房间。
    pub quest_object_candidate: bool,
}

impl DeathReport {
    pub fn parse(body: &[u8], actor: u16) -> Result<Self> {
        let reporter = u16at(body, 4)?;
        ensure!(
            reporter == actor || reporter == u16::MAX,
            "击杀报告角色不匹配"
        );
        let grants_drops = if body.len() == 6 {
            true
        } else {
            ensure!(body.len() >= 70 && body[30] != 255, "死亡报告长度有误");
            let length = 70 + 14 * usize::from(body[30]);
            ensure!(
                body.len() == length || body.len() == length + 4,
                "死亡报告长度有误"
            );
            body[length - 2] != 7
        };
        Ok(Self {
            object: u32at(body, 0)?,
            reporter,
            grants_drops,
            // 六字节兼容报告沿用原有归属。完整报告允许掉落时仍可能没有个人击杀者。
            credits_experience: grants_drops && (body.len() == 6 || reporter == actor),
            quest_object_candidate: reporter == u16::MAX && body.len() == 74 && body[30] == 0 && body[68] == 0,
        })
    }
}

pub fn death_identity(body: &[u8], actor: u16) -> Result<(u32, bool)> {
    let report = DeathReport::parse(body, actor)?;
    Ok((report.object, report.grants_drops))
}

pub fn revival_target(body: &[u8]) -> Result<u16> {
    u16at(checked(body, 2)?, 0)
}

pub fn result_choice(body: &[u8]) -> Result<[u8; 2]> {
    ensure!(matches!(body, [1 | 2, 0..=3, 1]), "结果请求无效");
    Ok([body[0], body[1]])
}

#[test]
fn solo_reports_distinguish_actor_and_cinematic_and_validate_result_choices() {
    let mut body = vec![1, 0, 0, 0, 2, 0];
    let ordinary = DeathReport::parse(&body, 2).unwrap();
    assert!(ordinary.grants_drops);
    assert_eq!((ordinary.object, ordinary.reporter), (1, 2));
    assert!(DeathReport::parse(&body, 3).is_err());
    body[4..].fill(255);
    assert!(DeathReport::parse(&body, 2).unwrap().credits_experience);
    body.resize(70, 0);
    let unowned = DeathReport::parse(&body, 2).unwrap();
    assert!(unowned.grants_drops && !unowned.credits_experience);
    body[68] = 7;
    let cinematic = DeathReport::parse(&body, 2).unwrap();
    assert_eq!(cinematic.reporter, u16::MAX);
    assert!(!cinematic.grants_drops && !cinematic.credits_experience);
    assert_eq!(death_identity(&body, 2).unwrap(), (1, false));
    assert_eq!(result_choice(&[1, 3, 1]).unwrap(), [1, 3]);
    assert!(result_choice(&[2, 4, 1]).is_err());
    assert!(result_choice(&[0, 1, 1]).is_err());
    assert!(result_choice(&[1, 0, 0]).is_err());
    assert!(result_choice(&[1, 0]).is_err());
}

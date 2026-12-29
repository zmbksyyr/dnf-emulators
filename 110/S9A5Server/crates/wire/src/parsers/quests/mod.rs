use crate::{u16at, u32at};
use anyhow::{Result, ensure};

pub fn check_batch_request(op: u16, body: &[u8]) -> Result<()> {
    ensure!(
        matches!((op, body), (1422, [0, 0, 0, 0]) | (1449, [])),
        "不支持的任务批量完成请求"
    );
    Ok(())
}

/// 分派前只读编号，未接管的命令仍可交给后续处理器。
pub fn peek_id(body: &[u8]) -> Result<u16> {
    u16at(body, 2)
}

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
    peek_id(body)
}

pub fn clear_confirmation(body: &[u8]) -> Result<()> {
    request_id(33, body)?;
    ensure!(
        body.len() == 9 && body[4..8] == [0; 4],
        "清图任务确认字段无效"
    );
    Ok(())
}

pub fn is_range_confirmation(body: &[u8]) -> bool {
    body.get(4..) == Some(&[0; 5])
}

pub fn question_answer(body: &[u8]) -> Result<u8> {
    request_id(33, body)?;
    ensure!(body.len() == 9 && u32at(body, 4)? == 0, "无效的问答选择");
    Ok(body[8])
}

#[derive(Clone, Copy, PartialEq)]
pub enum DeliveryTrigger {
    Inventory,
    Meet,
    Reset,
}

pub fn delivery_trigger(body: &[u8]) -> Result<DeliveryTrigger> {
    request_id(33, body)?;
    match &body[4..] {
        [16, 0, 0, 0, 0 | 1, 0] => Ok(DeliveryTrigger::Inventory),
        [32, 0, 0, 0, 0, 0] => Ok(DeliveryTrigger::Meet),
        [32, 0, 0, 0, 1, 0] => Ok(DeliveryTrigger::Reset),
        _ => anyhow::bail!("无效的携带道具会面确认"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn range_and_clear_confirmations_have_different_last_byte_rules() {
        let mut body = [33, 0, 5, 0, 0, 0, 0, 0, 0];
        assert!(is_range_confirmation(&body));
        assert_eq!(question_answer(&body).unwrap(), 0);
        assert!(clear_confirmation(&body).is_ok());
        body[8] = 1;
        assert_eq!(question_answer(&body).unwrap(), 1);
        assert!(!is_range_confirmation(&body));
        assert!(clear_confirmation(&body).is_ok());
        body[4] = 1;
        assert!(question_answer(&body).is_err());
        assert!(clear_confirmation(&body).is_err());
        assert!(clear_confirmation(&body[..4]).is_err());
        assert!(!is_range_confirmation(&body[..4]));
    }
}

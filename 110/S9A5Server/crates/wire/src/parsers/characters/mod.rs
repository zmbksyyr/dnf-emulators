use crate::{u16at, u32at};
use anyhow::{Context, Result, ensure};
use encoding_rs::GBK;

pub fn request_name(bytes: &[u8]) -> Result<(String, &[u8])> {
    let length = u32at(bytes, 0)? as usize;
    ensure!((1..=30).contains(&length), "角色名字长度无效");
    let (encoded, remainder) = bytes[4..]
        .split_at_checked(length)
        .context("角色名字不完整")?;
    let name = GBK
        .decode_without_bom_handling_and_without_replacement(encoded)
        .context("角色名字编码无效")?;
    name_bytes(&name)?;
    Ok((name.into_owned(), remainder))
}

pub(crate) fn name_bytes(name: &str) -> Result<Vec<u8>> {
    let (encoded, _, invalid) = GBK.encode(name);
    ensure!(
        !invalid && (1..=30).contains(&encoded.len()) && name.chars().all(char::is_alphanumeric),
        "角色名字无效"
    );
    Ok(encoded.into_owned())
}

pub fn create_request(body: &[u8]) -> Result<(String, u8, u8)> {
    let (&job, body) = body.split_first().context("缺少创建职业")?;
    let (name, tail) = request_name(body)?;
    let grow = match tail {
        [first, second, 0 | 1, 0, 255, 0, 0, 0, 0] | [first, second, 0 | 1, 0, 0, 255, 0, 0, 0]
            if first == second =>
        {
            *first
        }
        // The standard confirmation writes the selected branch after the UI flag.
        [0, 0, 0 | 1, 0, 255, _, grow, 0, 0, 0, 0] => *grow,
        [0, 0, 0 | 1, 0, 0, 0, 255, 0, grow, 0, 0, 0] => *grow,
        _ => anyhow::bail!("角色创建字段无效"),
    };
    Ok((name, job, grow))
}

pub fn first_job_request(body: &[u8]) -> Result<u8> {
    // 两个确认窗口都只在最后一个字节写选择值，前 13 字节不作为业务参数。
    Ok(crate::checked(body, 14)?[13])
}

pub fn unique_avatar_action(body: &[u8]) -> Result<u8> {
    ensure!(body.len() == 20, "神器装扮形态请求长度无效");
    let action = u32at(body, 16)?;
    ensure!(matches!(action, 2 | 3), "神器装扮形态未支持");
    Ok(action as u8)
}

#[test]
fn unique_avatar_action_reads_only_supported_exact_tail() -> Result<()> {
    let mut body = [0x72; 20];
    for value in [0u32, 1, 2, 3, 4, 258] {
        body[16..].copy_from_slice(&value.to_le_bytes());
        assert_eq!(unique_avatar_action(&body).ok(), matches!(value, 2 | 3).then_some(value as u8));
    }
    assert!(unique_avatar_action(&body[..19]).is_err());
    assert!(unique_avatar_action(&[0; 21]).is_err());
    Ok(())
}

pub fn delete_request(body: &[u8]) -> Result<(u16, String)> {
    let slot = u16at(body, 0)?;
    let (name, tail) = request_name(&body[2..])?;
    ensure!(tail.is_empty(), "角色删除字段无效");
    Ok((slot, name))
}

pub fn roster_drag(body: &[u8]) -> Result<game::characters::roster::Drag> {
    let (mode, direction, fields) = match body {
        [0, direction @ (0 | 1), fields @ ..] if fields.len() == 10 => (0, *direction, fields),
        [1, fields @ ..] if fields.len() == 10 => (1, 0, fields),
        _ => anyhow::bail!("角色排序请求格式无效"),
    };
    Ok(game::characters::roster::Drag {
        mode, direction, source_area: fields[0], source_index: u32at(fields, 1)?,
        destination_area: fields[5], destination_index: u32at(fields, 6)?,
    })
}

#[test]
fn create_request_reads_the_branch_for_each_layout() {
    let parse = |tail: &[u8]| {
        let mut body = vec![16, 4, 0, 0, 0];
        body.extend(name_bytes("云杉").unwrap());
        body.extend(tail);
        create_request(&body)
    };
    for tail in [
        &[3, 3, 0, 0, 255, 0, 0, 0, 0][..],
        &[3, 3, 0, 0, 0, 255, 0, 0, 0],
        &[0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0],
        &[0, 0, 1, 0, 0, 0, 255, 0, 3, 0, 0, 0],
    ] {
        assert_eq!(parse(tail).unwrap(), ("云杉".into(), 16, 3));
    }
    assert!(parse(&[3, 2, 0, 0, 255, 0, 0, 0, 0]).is_err());
    assert!(parse(&[0, 0, 2, 0, 255, 0, 3, 0, 0, 0, 0]).is_err());
    assert!(parse(&[0, 0, 0, 0, 255, 0, 3, 0, 0, 0, 1]).is_err());
}

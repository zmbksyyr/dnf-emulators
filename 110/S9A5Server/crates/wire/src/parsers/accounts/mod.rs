use crate::u32at;
use anyhow::{Context, Result};

/// C1 只提取长度限定的账号字节，保留后续字段的兼容性。
pub fn login_account(body: &[u8]) -> Result<&[u8]> {
    let len = u32at(body, 0)? as usize;
    body[4..].get(..len).context("未知账号")
}

#[test]
fn login_prefix_is_bounded_and_allows_trailing_fields() {
    assert_eq!(login_account(&[2, 0, 0, 0, 49, 50, 99]).unwrap(), b"12");
    assert!(login_account(&[2, 0, 0, 0, 49]).is_err());
    assert!(login_account(&[255; 4]).is_err());
    assert!(login_account(&[0; 3]).is_err());
}

//! 雾神普通攻坚已证费用库存查询请求。
use anyhow::{Result, ensure};

pub fn cost_request(body: &[u8]) -> Result<u8> {
    ensure!(matches!(body, [0 | 1]), "雾神费用查询请求长度或种类不符");
    Ok(body[0])
}

#[test]
fn asrahan_cost_request_accepts_only_the_two_native_single_byte_kinds() -> Result<()> {
    assert_eq!(cost_request(&[0])?, 0);
    assert_eq!(cost_request(&[1])?, 1);
    for invalid in [&[][..], &[2], &[255], &[0, 0], &[1, 0, 0, 0, 0]] {
        assert!(cost_request(invalid).is_err());
    }
    Ok(())
}

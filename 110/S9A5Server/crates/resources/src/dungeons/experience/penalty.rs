use super::*;

// 世界地图表只给出有符号索引和倍率，不能据此选择角色、怪物、地图或通关基数。
#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_solo_experience_level_penalty() -> Result<()> {
    let input = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&input)?;
    let tokens = archive.read_tokens("etc/worldmapexppenaltytable.etc")?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    let [
        ("[penalty table info]", values),
        ("[/penalty table info]", []),
    ] = fields.as_slice()
    else {
        anyhow::bail!("世界地图经验表结构已变化")
    };
    let (rows, rest) = values.as_chunks::<2>();
    assert!(rest.is_empty());
    assert_eq!(rows.len(), 37);
    for (index, [delta, rate]) in (-16..=20).zip(rows) {
        assert_eq!((delta.kind, delta.value), (0, index));
        let bp = match index {
            -16 | 18..=20 => 3000,
            -15..=-13 | 15..=17 => 5000,
            -12..=-10 | 12..=14 => 7000,
            -9..=-7 | 9..=11 => 8000,
            -6..=-4 | 6..=8 => 9000,
            -3..=5 => 10000,
            _ => unreachable!(),
        };
        assert_eq!(
            crate::dungeons::basis_points(rate, 10000),
            Some(bp),
            "索引 {index}"
        );
    }
    Ok(())
}

use super::*;

fn number(value: i32) -> Token {
    Token {
        kind: 0,
        value,
        text: None,
    }
}

fn text(kind: u8, value: &str) -> Token {
    Token {
        kind,
        value: 0,
        text: Some(value.into()),
    }
}

fn product(id: i32, alternate: i32, price: i32) -> [Token; 9] {
    [
        number(id),
        number(id + 100),
        number(2),
        number(alternate),
        number(0),
        number(price),
        text(6, "2 个"),
        number(0),
        number(9),
    ]
}

#[test]
fn cash_shop_catalog_keeps_only_native_ordinary_cera_rows_and_raw_limits() -> Result<()> {
    let mut tokens = vec![text(3, "[item]")];
    tokens.extend(product(10, 0, 120));
    tokens.extend(product(11, 500, 0));
    tokens.extend(product(12, -1, 100));
    let mut malformed = product(13, 0, 100);
    malformed[3] = text(6, "未知费用");
    tokens.extend(malformed);
    tokens.extend([text(3, "[premium]")]);
    tokens.extend(product(14, 0, 100));
    tokens.extend([text(3, "[gift disallowance]"), number(10)]);
    tokens.extend([text(3, "[not stackable buy]"), number(11)]);
    tokens.extend([text(3, "[buy restrict item]")]);
    tokens.extend([8, 10, 101, 1, 0].map(number));
    let catalog = Catalog::parse(&tokens)?;
    let p = catalog.get(10).context("缺少原生商品")?;
    assert_eq!((p.template, p.units, p.price), (110, 2, 120));
    assert_eq!(p.label, "2 个");
    assert_eq!(p.tail, [0, 9]);
    assert_eq!(
        (p.in_gift_disallowance, p.in_not_stackable_buy),
        (Some(true), Some(false))
    );
    assert_eq!(
        p.restriction,
        Some(Restriction {
            first: 8,
            period: 101,
            count: 1,
            owner: 0
        })
    );
    for id in [11, 12, 13, 14, 15] {
        assert!(catalog.get(id).is_none());
    }

    let mut duplicate = tokens.clone();
    duplicate.extend([text(3, "[item second]")]);
    duplicate.extend(product(10, 0, 900));
    assert!(Catalog::parse(&duplicate).is_err());
    let mut conflict = tokens.clone();
    conflict.extend([8, 10, 101, 88, 0].map(number));
    assert!(Catalog::parse(&conflict).is_err());
    let mut truncated = tokens;
    truncated.pop();
    assert!(Catalog::parse(&truncated).is_err());
    Ok(())
}

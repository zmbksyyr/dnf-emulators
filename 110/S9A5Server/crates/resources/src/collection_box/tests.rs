use super::*;

fn text(kind: u8, value: &str) -> Token {
    Token { kind, value: 0, text: Some(value.into()) }
}

fn number(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

fn box_fields(index: i32) -> Vec<Token> {
    vec![text(3, "[Collect Box Info]"), text(3, "[Index]"), number(index),
        text(3, "[UI Back Image]"), text(8, "interface2/CollectBox/test.img"), number(0),
        text(3, "[Item Position Info]"), number(1), number(1), number(0), number(0),
        text(3, "[/Item Position Info]"), text(3, "[/Collect Box Info]")]
}

#[test]
fn collection_box_catalog_requires_unique_indexes_and_complete_ui_records() -> Result<()> {
    let first = box_fields(2);
    let last = box_fields(17);
    let catalog = Catalog::parse(&[last.clone(), first.clone()].concat())?;
    assert_eq!(catalog.indexes(), &BTreeSet::from([2, 17]));
    assert_eq!(catalog.latest(), 17);
    assert!(!catalog.contains(1) && catalog.contains(2));
    assert!(Catalog::parse(&[first.clone(), first.clone()].concat()).is_err());
    for invalid in [box_fields(0), box_fields(256), first[..first.len() - 1].to_vec()] {
        assert!(Catalog::parse(&invalid).is_err());
    }
    let mut invalid = first.clone();
    invalid[4] = text(8, "invalid.img");
    assert!(Catalog::parse(&invalid).is_err());
    let mut invalid = first.clone();
    invalid[7] = number(2);
    assert!(Catalog::parse(&invalid).is_err());
    let mut invalid = first.clone();
    invalid.splice(3..3, [text(3, "[Index]"), number(4)]);
    assert!(Catalog::parse(&invalid).is_err());
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_collection_box_catalog_loads_seventeen_native_indexes() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let catalog = Catalog::load(&mut archive)?.context("缺少本版收集箱目录")?;
    assert_eq!(catalog.indexes().iter().copied().collect::<Vec<_>>(), (1..=17).collect::<Vec<_>>());
    assert_eq!(catalog.latest(), 17);
    Ok(())
}

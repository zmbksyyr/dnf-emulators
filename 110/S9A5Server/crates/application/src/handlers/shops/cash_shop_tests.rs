use crate::{App, Config, SoloConfig, tests::login};
use anyhow::{Context, Result};
use game::{Repository, inventory::AssetRepository};
use resources::dungeons::PvfDungeon;

#[test]
#[ignore = "需要本版 S9A5_PVF_INPUT"]
fn cash_shop_native_catalog_reads_six_observed_products_without_asset_changes() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        solo_dungeon: Some(SoloConfig::Pvf(PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        })),
        ..Config::default()
    })?;
    let known = [
        (101098, 2660296, 500),
        (102046, 2660297, 990),
        (102531, 2683675, 1590),
        (100064, 57, 120),
        (100065, 58, 240),
        (100066, 59, 480),
    ];
    let check = || -> Result<()> {
        for (id, template, price) in known {
            let product = app.cash_shop_product(id).context("缺少已核原生商品")?;
            assert_eq!(
                (
                    product.goods_id,
                    product.template,
                    product.units,
                    product.price
                ),
                (id, template, 1, price)
            );
            assert_eq!(product.section, "[extend]");
            assert_eq!(product.tail, [0, 0]);
            assert_eq!(
                (product.in_gift_disallowance, product.in_not_stackable_buy),
                (Some(true), Some(true))
            );
            assert!(product.restriction.is_none());
        }
        assert!(app.cash_shop_product(106800).is_none());
        Ok(())
    };
    check()?;
    let (character, _) = login(&app, 11, 1);
    let first = character.selected.unwrap();
    let (other, _) = login(&app, 11, 2);
    let second = other.selected.unwrap();
    let assets = [app.db.assets(first)?, app.db.assets(second)?];
    let roles = [
        serde_json::to_value(app.db.get(first)?)?,
        serde_json::to_value(app.db.get(second)?)?,
    ];
    let (checked, writes) = store::observe_writes(|| -> Result<()> {
        check()?;
        check()
    });
    checked?;
    assert_eq!(
        (writes.commits, writes.rollbacks, writes.failures),
        (0, 0, 0)
    );
    assert_eq!([app.db.assets(first)?, app.db.assets(second)?], assets);
    assert_eq!(
        [
            serde_json::to_value(app.db.get(first)?)?,
            serde_json::to_value(app.db.get(second)?)?
        ],
        roles
    );

    let without_pvf = App::fixture(std::path::Path::new(":memory:"), None)?;
    assert!(without_pvf.cash_shop_product(101098).is_none());
    Ok(())
}

use crate::App;
use game::{Repository, inventory::AssetRepository, quests::ProgressRepository};
use serde_json::{Value, json};
use std::path::Path;
use std::sync::atomic::{AtomicUsize, Ordering};

fn native_asset_app(vendor: Option<game::shops::Vendor>) -> App {
    static FIXTURE_NUMBER: AtomicUsize = AtomicUsize::new(0);
    let items = std::env::temp_dir().join(format!(
        "s9a5-material-{}-{}.json",
        std::process::id(),
        FIXTURE_NUMBER.fetch_add(1, Ordering::Relaxed)
    ));
    std::fs::write(
        &items,
        br#"[{"template":10,"name":"Test material","max_stack":20,"client_material":810010,"buy_price":8,"sell_price":2}]"#,
    )
    .unwrap();
    let app = App::fixture_from_config(&crate::Config {
        directory: 33101,
        ordinary: 33102,
        island: 33104,
        gm: 33103,
        database: ":memory:".into(),
        run_directory: std::env::temp_dir(),
        catalog: None,
        pvf: None,
        items: Some(items.clone()),
        milestones: None,
        vendor,
        solo_dungeon: None,
        debug_mixed: false,
        shared_materials: false,
        logging: Default::default(),
    })
    .unwrap();
    std::fs::remove_file(items).unwrap();
    app
}

fn charm_move(from: u8, source: u32, list: u8, to: u8, target: u32) -> [u8; 28] {
    let mut body = [0; 28];
    body[1] = from;
    body[3..7].copy_from_slice(&source.to_le_bytes());
    body[11] = list;
    body[12] = to;
    body[14..18].copy_from_slice(&target.to_le_bytes());
    body[22..26].fill(255);
    body
}

fn request(app: &App, id: u16, revision: i64, operation: Value) -> anyhow::Result<Value> {
    let input = serde_json::from_value(json!({"revision":revision,"operation":operation}))?;
    Ok(serde_json::to_value(app.edit_assets(
        id,
        input,
        1_800_000_000,
    )?)?)
}

fn trade(app: &App, revision: i64, operation: Value) -> anyhow::Result<Value> {
    let input = serde_json::from_value(json!({"revision":revision,"operation":operation}))?;
    Ok(serde_json::to_value(app.trade(2, input, 1_800_000_000)?)?)
}

mod bag;

mod shops;

mod wear;

mod avatars;

mod pets;

mod runes;

mod emblems;

mod crafting;

mod equipment;

mod discard;

mod warehouse;

mod materials;

mod repair;

mod native;

mod management;

mod progression;

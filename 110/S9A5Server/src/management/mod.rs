mod http;
mod inventory;
mod roles;

use crate::runtime::now;
use anyhow::{Context, Result, ensure};
use application::App;
pub(crate) use http::handle;

fn route(
    app: &App,
    method: &str,
    path: &str,
    content: &str,
    origin: Option<&str>,
    port: u16,
    body: &[u8],
) -> Result<(&'static str, Vec<u8>)> {
    let html = "text/html; charset=utf-8";
    let json = "application/json";
    if method == "POST" {
        ensure!(
            origin == Some(format!("http://127.0.0.1:{port}").as_str())
                || origin == Some(format!("http://localhost:{port}").as_str()),
            "无效页面来源"
        );
    }
    if let Some(character) = path.strip_prefix("/manage/") {
        let form = inventory::form_body(method, content, body)?;
        return Ok((html, inventory::manage(app, character.parse()?, form)?));
    }
    if let Some(path) = path.strip_prefix("/progress/") {
        let (character, id) = path.split_once('/').context("需要角色和进度编号")?;
        let character = character.parse()?;
        let id = id.parse()?;
        let response = match method {
            "GET" => serde_json::to_vec(&app.progress(character, id)?)?,
            "POST" => {
                ensure!(content == json, "需要 JSON");
                serde_json::to_vec(&app.update_progress(
                    character,
                    id,
                    serde_json::from_slice(body)?,
                )?)?
            }
            _ => anyhow::bail!("未知管理路径"),
        };
        return Ok((json, response));
    }
    if let Some(character) = path.strip_prefix("/shop/") {
        ensure!(method == "POST" && content == json, "需要 JSON 商店请求");
        let assets = app.trade(character.parse()?, serde_json::from_slice(body)?, now())?;
        return Ok((json, serde_json::to_vec(&assets)?));
    }
    if let Some(character) = path.strip_prefix("/assets/") {
        let character = character.parse()?;
        let assets = match method {
            "GET" => app.assets(character)?,
            "POST" => {
                ensure!(content == json, "需要 JSON");
                app.edit_assets(character, serde_json::from_slice(body)?, now())?
            }
            _ => anyhow::bail!("未知管理路径"),
        };
        return Ok((json, serde_json::to_vec(&assets)?));
    }
    match (method, path) {
        ("GET", "/") => Ok((html, roles::page(&app.roles()?, false).into_bytes())),
        ("GET", "/roles") => Ok((json, serde_json::to_vec(&app.roles()?)?)),
        ("GET", "/item-definitions") => Ok((
            json,
            serde_json::to_vec(&app.item_definitions().collect::<Vec<_>>())?,
        )),
        ("GET", "/milestones") => Ok((
            json,
            serde_json::to_vec(&app.milestones().collect::<Vec<_>>())?,
        )),
        ("POST", "/roles") => {
            ensure!(content == json, "需要 JSON");
            app.edit_role(serde_json::from_slice(body)?)?;
            Ok((json, serde_json::to_vec(&app.roles()?)?))
        }
        ("POST", "/settings") => {
            ensure!(content == "application/x-www-form-urlencoded", "需要表单");
            app.edit_role(roles::form(body)?)?;
            Ok((html, roles::page(&app.roles()?, true).into_bytes()))
        }
        _ => anyhow::bail!("未知管理路径"),
    }
}

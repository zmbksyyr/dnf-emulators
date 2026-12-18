use crate::runtime::now;
use anyhow::{Context, Result, ensure};
use application::{
    App,
    management::{AssetEdit, Container, InventoryAction, ProgressAction, Trade},
};
use std::{collections::BTreeMap, fmt::Write};

pub(super) fn manage(app: &App, character: u16, form: Option<&[u8]>) -> Result<Vec<u8>> {
    let message = form.map(|body| apply(app, character, body));
    if matches!(message, Some(Err(_))) {
        application::diagnostics::reject("validate", "management_edit_rejected");
    }
    let assets = app.assets(character)?;
    let revision = assets.revision;
    let mut html = format!(
        "<!doctype html><html lang='zh-CN'><meta charset='utf-8'>\
         <meta name='viewport' content='width=device-width,initial-scale=1'>\
         <title>角色资产 · 雾神版本</title>\
         <style>body{{background:#14202a;color:#edf3f5;font:16px Inter,'Microsoft YaHei',sans-serif}}\
         main{{max-width:900px;margin:4vh auto;padding:20px}}\
         section{{background:#20303d;margin:18px 0;padding:18px;border-radius:8px}}\
         table{{width:100%;text-align:left;border-collapse:collapse}}td,th{{padding:8px;border-bottom:1px solid #3d515e}}\
         form{{display:flex;flex-wrap:wrap;align-items:center;gap:10px;margin:10px 0}}\
         input,select,button{{font:inherit;padding:5px}}input[type=number]{{width:95px}}\
         a{{color:#96deca}}button{{background:#96deca;color:#14202a;border:0;padding:7px 12px}}</style>\
         <main><a href='/'>返回角色列表</a><h1>角色 {character} 的资产</h1><p>金币 {}</p>",
        assets.gold
    );
    match message {
        Some(Ok(())) => html.push_str("<p role='status'>操作已保存。</p>"),
        Some(Err(error)) => write!(html, "<p role='alert'>{}</p>", escape(&error.to_string()))?,
        None => {}
    }
    html.push_str("<section><h2>背包与穿戴</h2><table><thead><tr><th>位置</th><th>槽</th><th>物品</th><th>数量</th><th>实例</th></tr></thead><tbody>");
    for item in &assets.items {
        let container = match item.position.container {
            Container::Bag => "背包",
            Container::Worn => "穿戴",
            Container::Warehouse => "仓库",
            Container::AccountWarehouse => "账号金库",
            Container::SharedMaterial => "共享材料",
            Container::Avatar => "装扮背包",
            Container::Pet => "宠物背包",
            Container::Talisman => "护石背包",
            Container::Rune => "符文背包",
            Container::MountedRune => "镶嵌符文",
            Container::Jade if item.position.slot >= 200 => "穿戴玉石",
            Container::Jade => "玉石背包",
            Container::Medal => "勋章与守护珠背包",
            Container::Shortcut => "道具快捷栏",
        };
        let name = app
            .item_name(item.template)
            .map(escape)
            .unwrap_or_else(|| item.template.to_string());
        write!(
            html,
            "<tr><td>{container}</td><td>{}</td><td>{name}</td><td>{}</td><td>{}</td></tr>",
            item.position.slot, item.quantity, item.id
        )?;
    }
    if assets.items.is_empty() {
        html.push_str("<tr><td colspan='5'>背包和穿戴均为空</td></tr>");
    }
    html.push_str("</tbody></table>");
    let start = |action: &str| {
        format!(
            "<form method='post'><input type='hidden' name='action' value='{action}'><input type='hidden' name='revision' value='{revision}'>"
        )
    };
    let numeric = |name: &str, label: &str, minimum: u32| {
        format!(
            "<label>{label} <input type='number' name='{name}' min='{minimum}' required></label>"
        )
    };
    let from = numeric("from", "来源槽", 0);
    let to = numeric("to", "目标槽", 0);
    let quantity = numeric("quantity", "数量", 1);
    for (action, title, inputs) in [
        ("move", "移动或合堆", format!("{from}{to}")),
        ("equip", "穿戴", from.clone()),
        ("unequip", "脱下", format!("{from}{to}")),
        ("consume", "消耗", format!("{from}{quantity}")),
    ] {
        write!(
            html,
            "{}{inputs}<button>{title}</button></form>",
            start(action)
        )?;
    }
    html.push_str("</section><section><h2>商店与金币</h2>");
    write!(
        html,
        "{}<label>物品 <select name='template' required>",
        start("buy")
    )?;
    for item in app.item_definitions() {
        if let Some(price) = item.buy_price {
            write!(
                html,
                "<option value='{}'>{} · {price} 金币</option>",
                item.template,
                escape(&item.name)
            )?;
        }
    }
    write!(
        html,
        "</select></label>{quantity}<button>购买</button></form>\
         {}{}{quantity}<button>发放物品</button></form>",
        start("grant"),
        numeric("template", "物品编号", 1)
    )?;
    write!(
        html,
        "{}{from}{quantity}<button>出售</button></form>{}{}<button>发放金币</button></form></section>",
        start("sell"),
        start("deposit"),
        numeric("amount", "金币", 1)
    )?;
    html.push_str("<section><h2>进度与奖励</h2>");
    for definition in app.milestones() {
        let saved = app.progress(character, definition.id)?;
        write!(
            html,
            "<p>{} · {}/{}</p>",
            escape(&definition.name),
            saved.completed,
            definition.target
        )?;
        if saved.claimed {
            html.push_str("<p>奖励已领取</p>");
        } else if saved.completed >= definition.target {
            write!(
                html,
                "{}<input type='hidden' name='milestone' value='{}'><button>领取奖励</button></form>",
                start("claim"),
                definition.id
            )?;
        }
    }
    html.push_str("</section></main></html>");
    Ok(html.into_bytes())
}

fn escape(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
}

fn apply(app: &App, character: u16, body: &[u8]) -> Result<()> {
    let fields: BTreeMap<_, _> = std::str::from_utf8(body)?
        .split('&')
        .filter_map(|field| field.split_once('='))
        .collect();
    let field = |name| fields.get(name).copied().context("表单字段缺失");
    let action = field("action")?;
    let revision = field("revision")?.parse()?;
    let from = || field("from")?.parse().context("来源槽无效");
    let to = || field("to")?.parse().context("目标槽无效");
    let template = || field("template")?.parse().context("物品编号无效");
    let quantity = || field("quantity")?.parse().context("数量无效");
    if action == "claim" {
        let milestone = field("milestone")?.parse()?;
        app.update_progress(character, milestone, ProgressAction::Claim { revision })?;
    } else if matches!(action, "deposit" | "buy" | "sell") {
        let trade = match action {
            "buy" => Trade::Buy {
                template: template()?,
                quantity: quantity()?,
            },
            "sell" => Trade::Sell {
                from: from()?,
                quantity: quantity()?,
            },
            _ => Trade::Deposit {
                amount: field("amount")?.parse()?,
            },
        };
        app.trade(
            character,
            AssetEdit {
                revision,
                operation: trade,
            },
            now(),
        )?;
    } else {
        let operation = match action {
            "grant" => InventoryAction::Grant {
                template: template()?,
                quantity: quantity()?,
                metadata: serde_json::Value::Null,
            },
            "move" => InventoryAction::Move {
                from: from()?,
                to: to()?,
            },
            "equip" => InventoryAction::Equip { from: from()? },
            "unequip" => InventoryAction::Unequip {
                from: from()?,
                to: to()?,
            },
            "consume" => InventoryAction::Consume {
                from: from()?,
                quantity: quantity()?,
            },
            _ => anyhow::bail!("未知资产操作"),
        };
        app.edit_assets(
            character,
            AssetEdit {
                revision,
                operation,
            },
            now(),
        )?;
    }
    Ok(())
}

pub(super) fn form_body<'a>(
    method: &str,
    content: &str,
    body: &'a [u8],
) -> Result<Option<&'a [u8]>> {
    match method {
        "GET" => Ok(None),
        "POST" => {
            ensure!(content == "application/x-www-form-urlencoded", "需要表单");
            Ok(Some(body))
        }
        _ => anyhow::bail!("未知管理路径"),
    }
}

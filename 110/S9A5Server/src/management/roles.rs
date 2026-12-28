use anyhow::{Context, Result};
use application::management::{RoleEdit, RoleView};
use std::collections::BTreeMap;

pub(super) fn form(body: &[u8]) -> Result<RoleEdit> {
    let fields: BTreeMap<_, _> = std::str::from_utf8(body)?
        .split('&')
        .filter_map(|field| field.split_once('='))
        .collect();
    let field = |name| fields.get(name).copied().context("缺少设置字段");
    Ok(RoleEdit {
        id: field("id")?.parse()?,
        stage: field("stage")?.parse()?,
        sp: field("sp")?.parse()?,
        tp: field("tp")?.parse()?,
    })
}

pub(super) fn page(rows: &[RoleView], saved: bool) -> String {
    let mut out = String::from(
        r#"<!DOCTYPE html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>雾神版本 · 角色管理</title><style>*{box-sizing:border-box}body{margin:0;background:#14202a;color:#edf3f5;font:16px Inter,'Microsoft YaHei',sans-serif}main{max-width:880px;margin:5vh auto;padding:20px}form{padding:20px;margin:12px 0;background:#20303d;border-radius:8px;display:flex;align-items:end;flex-wrap:wrap;gap:14px}h2{font-size:18px;margin:auto auto auto 0}label{display:grid;gap:6px}input,select,button{font:inherit;padding:7px;border-radius:4px}input{width:88px}button{background:#96deca;border:0;padding:9px 18px}</style><main><h1>角色管理</h1><p>设置在重新选角后载入。</p>"#,
    );
    if saved {
        out.push_str("<p role='status'>已保存角色设置。</p>")
    }
    if rows.is_empty() {
        out.push_str("<p role='status'>暂无角色，请先在游戏中创建角色。</p>");
    }
    for r in rows {
        let name = r
            .name
            .replace('&', "&amp;")
            .replace('<', "&lt;")
            .replace('>', "&gt;");
        out.push_str(&format!("<form method='post' action='/settings'><h2>{name} · Lv.{}</h2><input type='hidden' name='id' value='{}'><label>觉醒阶段<select name='stage' required>",r.level,r.id));
        if !r.stages.contains(&r.stage) {
            out.push_str("<option value='' selected disabled>当前阶段不可用，请选择</option>");
        }
        for (i, name) in (0u8..)
            .zip(["未觉醒", "一觉", "二觉", "三觉"])
            .filter(|(i, _)| r.stages.contains(i))
        {
            out.push_str(&format!(
                "<option value='{i}' {}>{name}</option>",
                if i == r.stage { "selected" } else { "" }
            ))
        }
        out.push_str(&format!("</select></label><label>剩余 SP<input name='sp' type='number' required min='0' max='65535' value='{}'></label><label>剩余 TP<input name='tp' type='number' required min='0' max='65535' value='{}'></label><button>保存</button><a style='color:#96deca' href='/manage/{}'>角色资产</a></form>",r.sp,r.tp,r.id));
    }
    out.push_str("</main></html>");
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn management_awakening_form_selects_only_available_stages() {
        let mut row = RoleView {
            id: 1,
            name: "Test".into(),
            level: 100,
            stage: 2,
            sp: 100,
            tp: 10,
            max_stage: 2,
            stages: vec![0, 2],
        };
        let html = page(std::slice::from_ref(&row), false);
        assert_eq!(html.matches("<option ").count(), 2);
        assert!(html.contains("<option value='0'"));
        assert!(html.contains("<option value='2' selected>二觉</option>"));

        row.stage = 1;
        let html = page(&[row], false);
        assert!(html.contains("<select name='stage' required>"));
        assert!(html.contains("<option value='' selected disabled>"));
    }
}

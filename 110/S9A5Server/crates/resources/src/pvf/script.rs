use super::Archive;
use anyhow::{Context, Result, ensure};
use std::{collections::BTreeMap, fs, path::Path};

// Textual PVF exports preserve ordered sections, including repeated tags in CHR and ETC.
pub(crate) fn sections(s: &str) -> Vec<(String, String)> {
    let mut rows: Vec<(String, String)> = vec![];
    for line in s.lines().map(str::trim) {
        if line.starts_with('[') && line.ends_with(']') {
            rows.push((line.to_ascii_lowercase(), String::new()));
        } else if let Some((_, v)) = rows.last_mut() {
            v.push_str(line);
            v.push(' ');
        }
    }
    rows
}
pub(crate) fn vals(v: &str) -> Vec<i32> {
    v.split_whitespace()
        .filter_map(|n| n.parse().ok())
        .collect()
}
pub(crate) fn tag<'a>(rows: &'a [(String, String)], key: &str) -> &'a str {
    rows.iter().find(|r| r.0 == key).map_or("", |r| r.1.trim())
}
pub(crate) fn number(rows: &[(String, String)], key: &str, def: i32) -> i32 {
    vals(tag(rows, key)).first().copied().unwrap_or(def)
}
pub(crate) trait ScriptSource {
    fn text(&mut self, path: &str) -> Result<String>;
    fn command_symbol(&self, value: i32) -> Option<String>;
    fn skill_paths(&mut self, path: &str) -> Result<Vec<(u16, String)>> {
        crate::skills::skill_paths(&self.text(path)?)
    }
}

/// 文本列表可能将多对编号和路径放在同一行。规范化路径前检查原始拼写。
pub(crate) fn exported_list(
    text: &str,
    directory: &str,
    extension: &str,
) -> Result<BTreeMap<u16, String>> {
    let text = text.trim_start_matches('\u{feff}').trim();
    let text = text.strip_prefix("#PVF_File").unwrap_or(text);
    let parts: Vec<_> = text.split('`').collect();
    let (rows, tail) = parts.as_chunks::<2>();
    ensure!(!rows.is_empty() && matches!(tail, [end] if end.trim().is_empty()), "清单为空或路径未闭合");
    let mut paths = BTreeMap::new();
    for [code, path] in rows {
        let id = code.trim().parse::<u16>().context("清单编号无效")?;
        ensure!(
            !path.contains([':', '*', '?', '"', '<', '>', '|'])
                && !path.chars().any(char::is_control)
                && path.split(['/', '\\']).all(|part| {
                    !part.is_empty() && !part.ends_with(['.', ' '])
                })
                && path.rsplit_once('.').is_some_and(|(_, ext)| ext.eq_ignore_ascii_case(extension)),
            "清单编号 {id} 的路径无效"
        );
        let path = super::tokens::resource_path(directory, path);
        ensure!(paths.insert(id, path).is_none(), "清单编号 {id} 重复");
    }
    Ok(paths)
}

impl ScriptSource for &Path {
    fn text(&mut self, path: &str) -> Result<String> {
        let member = self.join(format!("{}.txt", path.to_lowercase()))
            .canonicalize().with_context(|| path.to_owned())?;
        ensure!(member.starts_with(*self) && member.is_file(), "导出文件不在目录内或不是文件 {path}");
        fs::read_to_string(member).with_context(|| path.to_owned())
    }

    fn skill_paths(&mut self, path: &str) -> Result<Vec<(u16, String)>> {
        Ok(exported_list(&self.text(path)?, "skill", "skl")
            .with_context(|| path.to_owned())?
            .into_iter().collect())
    }

    fn command_symbol(&self, value: i32) -> Option<String> {
        // The legacy text exporter writes raw string references for types 5 and 7.
        Some(
            match value {
                1 => "(UP)",
                11 => "(DOWN)",
                25 => "(LEFT)",
                39 => "(RIGHT)",
                55 => "(SKILL)",
                71 => "(ATTACK)",
                89 => "(JUMP)",
                125 => "(BUFF)",
                35057741 => ",",
                211747553 => "&",
                _ => return None,
            }
            .into(),
        )
    }
}

impl ScriptSource for Archive {
    fn text(&mut self, path: &str) -> Result<String> {
        self.read_text(path)
    }

    fn command_symbol(&self, value: i32) -> Option<String> {
        self.resolve_string(value).ok()
    }
}

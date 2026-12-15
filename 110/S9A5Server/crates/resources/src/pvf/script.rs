use super::Archive;
use anyhow::{Context, Result};
use std::{fs, path::Path};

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
}

impl ScriptSource for &Path {
    fn text(&mut self, path: &str) -> Result<String> {
        fs::read_to_string(self.join(format!("{}.txt", path.to_lowercase())))
            .with_context(|| path.to_owned())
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

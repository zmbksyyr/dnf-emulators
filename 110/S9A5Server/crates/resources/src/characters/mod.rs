pub(crate) mod experience;

use crate::{Skill, skills, pvf::{Archive, script::{ScriptSource, number, sections, tag, vals}, tokens::{self, resource_path}}};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Career {
    pub skills: BTreeMap<u16, Skill>,
    pub grants: Vec<(u8, u8, u16, u8, u8)>,
    pub speeds: [i32; 4],
    pub weapons: Vec<u32>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub branches: Vec<u8>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub fame_profiles: BTreeMap<u8, u8>,
}

impl Career {
    fn creation_branches(&self) -> impl Iterator<Item = u8> + '_ {
        // 旧目录缺少分支表时才从授予记录推导，255 是通用授予。
        let legacy = if self.branches.is_empty() { self.grants.as_slice() } else { &[] };
        std::iter::once(0)
            .chain(self.branches.iter().copied())
            .chain(legacy.iter().map(|row| row.0).filter(|&branch| branch != 255))
    }

    pub fn supports_creation(&self, grow: u8) -> bool {
        self.creation_branches().any(|branch| branch == grow)
    }

    pub(crate) fn validate_creation(&self) -> Result<()> {
        ensure!(!self.skills.is_empty(), "职业技能清单为空");
        for grow in self.creation_branches() {
            let weapon = self.weapons.get(usize::from(grow)).copied().unwrap_or_default();
            ensure!(
                weapon <= i32::MAX as u32 && (grow == 0 || weapon > 1),
                "分支 {grow} 缺少有效的初始武器"
            );
        }
        for &(grow, stage, id, _, level) in &self.grants {
            if stage == 0 && level <= 1 && (grow == 255 || self.supports_creation(grow)) {
                ensure!(
                    self.skills.get(&id).is_some_and(|skill| skill.id == id),
                    "缺少建角授予技能 {id}"
                );
            }
        }
        Ok(())
    }
}

pub(crate) fn career(source: &mut impl ScriptSource, chr_path: &str, skill_list: &str) -> Result<Career> {
    let chr = sections(&source.text(chr_path)?);
    let mut grants = vec![];
    let mut branches = Vec::new();
    let max_grow = number(&chr, "[max grow count]", 255);
    let (mut grow, mut stage) = (255, 0);
    for (k, v) in &chr {
        if let Some(g) = k
            .strip_prefix("[growtype ")
            .and_then(|s| s.trim_end_matches(']').parse().ok())
        {
            grow = u8::saturating_sub(g, 1);
            if i32::from(grow) <= max_grow && !branches.contains(&grow) {
                branches.push(grow);
            }
            stage = 0
        }
        if let Some(s) = k
            .strip_prefix("[awakening ")
            .and_then(|s| s.trim_end_matches(']').parse().ok())
        {
            stage = s
        }
        let width = match k.as_str() {
            "[skill]" => 3,
            "[awakening skill]" => 2,
            _ => continue,
        };
        for g in vals(v).chunks_exact(width) {
            grants.push((
                grow,
                if width == 2 { stage } else { 0 },
                g[0] as u16,
                g[1] as u8,
                *g.get(2).unwrap_or(&1) as u8,
            ));
        }
    }
    let weapons = tag(&chr, "[create equipment list]")
        .split('`')
        .collect::<Vec<_>>()
        .windows(2)
        .find(|w| w[0] == "[weapon]")
        .map(|w| vals(w[1]).into_iter().map(|v| v as u32).collect())
        .unwrap_or_default();
    let speeds = [
        "[move speed]",
        "[attack speed]",
        "[cast speed]",
        "[jump power]",
    ]
    .map(|k| number(&chr, k, 0) * 10);
    let skills = skills::load(source, skill_list)?;
    Ok(Career {
        skills,
        grants,
        speeds,
        weapons,
        branches,
        fame_profiles: BTreeMap::new(),
    })
}

pub(crate) fn load_fame_profiles(archive: &mut Archive, character_paths: BTreeMap<i32,String>, jobs: &mut BTreeMap<u8, Career>) -> Result<()> {
    const FAME_PROFILES: &str = "etc/character/jobtypeinfo.etc";
    if archive.contains(FAME_PROFILES)? {
        let table = archive.read_tokens(FAME_PROFILES)?;
        let mut profiles = BTreeMap::<String, BTreeMap<u8, u8>>::new();
        let rows = tokens::sections(&table).find_map(|(tag, rows)| (tag == "[type info]").then_some(rows))
            .context("名望职业目录缺少类型表")?;
        let (entries, tail) = rows.as_chunks::<3>();
        ensure!(tail.is_empty(), "名望职业目录字段无效");
        for [label, grow, profile] in entries {
            let label = label.text.as_deref().filter(|_| label.kind == 6).context("名望职业标签无效")?;
            ensure!(grow.kind == 0 && profile.kind == 0, "名望职业类型必须为整数");
            profiles.entry(label.to_ascii_lowercase()).or_default().insert(u8::try_from(grow.value)?, u8::try_from(profile.value)?);
        }
        for (id, path) in character_paths {
            let tokens = archive.read_tokens(&resource_path("character", &path))?;
            let label = tokens::sections(&tokens).find_map(|(tag, tokens)| {
                match (tag, tokens) {
                    ("[job]", [token]) if token.kind == 6 => token.text.as_deref(),
                    _ => None,
                }
            });
            if let Some(label) = label
                && let Some(rows) = profiles.get(&label.to_ascii_lowercase())
            {
                jobs.get_mut(&(id as u8)).context("名望职业不在当前资源目录")?
                    .fame_profiles.clone_from(rows);
            }
        }
    }
    Ok(())
}

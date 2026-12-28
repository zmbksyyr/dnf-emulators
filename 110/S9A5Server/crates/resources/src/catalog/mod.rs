use crate::{
    Card, Career, Dungeon, IslandEntrance, TownSpawn,
    characters::{career, experience, load_fame_profiles},
    equipment::forging, legions::{ISLAND, entrance}, skills::skill_paths, towns,
    pvf::{self, script::{ScriptSource, exported_list, sections, tag, vals}, tokens::resource_path},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{collections::BTreeMap, fs, path::Path};

#[cfg(test)]
mod tests;

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Catalog {
    pub jobs: BTreeMap<u8, Career>,
    pub sp: Vec<i32>,
    pub tp: Vec<i32>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub experience: Vec<u64>,
    pub dungeons: Vec<Dungeon>,
    pub cards: Vec<Card>,
    pub fame: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub island_fame: Option<[u32; 4]>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub starting_town: Option<TownSpawn>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    pub forging_fame_ranks: BTreeMap<u8, u8>,
    pub select_seconds: u32,
    #[serde(default)]
    pub island_entrance: IslandEntrance,
}
impl Catalog {
    pub fn validate(&self) -> Result<()> {
        if !self.experience.is_empty() {
            experience::validate(&self.experience)?;
        }
        ensure!(!self.jobs.is_empty(), "职业目录为空");
        for (&job, career) in &self.jobs {
            career.validate_creation().with_context(|| format!("职业 {job} 建角资源无效"))?;
        }
        ensure!(
            self.dungeons.len() == 3 && self.sp.len() > 110 && self.tp.len() > 110,
            "资源目录不完整"
        );
        ensure!(self.select_seconds > 0 && self.fame > 0, "缺少选择时间或名望参数");
        self.validate_island()
    }
}

fn exported_careers(mut root: &Path) -> Result<BTreeMap<u8, Career>> {
    const CHARACTERS: &str = "list/character.lst";
    const SKILLS: &str = "skill/skilllist.lst";
    let present = |name: &str| match fs::symlink_metadata(root.join(format!("{name}.txt"))) {
        Ok(_) => Ok(true),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(false),
        Err(e) => Err(e),
    };
    let (characters, skills) = match (present(CHARACTERS)?, present(SKILLS)?) {
        (false, false) => (
            BTreeMap::from([(0, "character/swordman/swordman.chr".into()), (16, "character/archer/archer.chr".into())]),
            BTreeMap::from([(0, "skill/swordmanskill.lst".into()), (16, "skill/archerskill.lst".into())]),
        ),
        (true, true) => (
            exported_list(&root.text(CHARACTERS)?, "character", "chr").context(CHARACTERS)?,
            exported_list(&root.text(SKILLS)?, "skill", "lst").context(SKILLS)?,
        ),
        _ => anyhow::bail!("文本导出必须同时提供 {CHARACTERS}.txt 和 {SKILLS}.txt"),
    };
    characters.into_iter().map(|(id, chr)| {
        let job = u8::try_from(id).with_context(|| format!("职业编号 {id} 超出范围"))?;
        let list = skills.get(&id).with_context(|| format!("职业 {job} 缺少技能清单"))?;
        let definition = career(&mut root, &chr, list)
            .with_context(|| format!("加载职业 {job} 的文本资源"))?;
        Ok((job, definition))
    }).collect()
}

pub fn prepare(root: &Path) -> Result<Catalog> {
    let directory = root.canonicalize().context("无法定位文本导出目录")?;
    let mut root = directory.as_path();
    let jobs = exported_careers(root)?;
    let mut catalog = prepare_catalog(&mut root, jobs)?;
    catalog.install_island(&mut root, entrance::text_export_stages(), IslandEntrance::default())?;
    Ok(catalog)
}

pub fn prepare_pvf(archive: &mut pvf::Archive) -> Result<Catalog> {
    let character_paths = archive.read_list("list/character.lst")?;
    let skill_paths_by_job = archive.read_list("skill/skilllist.lst")?;
    let careers = character_paths
        .iter()
        .map(|(&job, chr)| {
            let list = skill_paths_by_job
                .get(&job)
                .with_context(|| format!("职业 {job} 缺少技能清单"))?;
            Ok((
                u8::try_from(job)?,
                resource_path("character", chr),
                resource_path("skill", list),
            ))
        })
        .collect::<Result<Vec<_>>>()?;
    let mut roots = vec![
        "etc/sptable.etc".into(),
        format!("{ISLAND}/etc/duskyisland.etc"),
    ];
    for (_, chr, list) in &careers {
        roots.extend([chr.clone(), list.clone()]);
    }
    archive.index(&roots)?;
    let mut members = Vec::new();
    for (_, _, list) in &careers {
        let list = archive.read_text(list)?;
        members.extend(skill_paths(&list)?.into_iter().map(|(_, path)| path));
    }
    archive.index(&members)?;
    let jobs = careers
        .into_iter()
        .map(|(job, chr, list)| {
            Ok((
                job,
                career(archive, &chr, &list).with_context(|| format!("加载职业 {job} 的资源"))?,
            ))
        })
        .collect::<Result<_>>()?;
    let mut catalog = prepare_catalog(archive, jobs)?;
    catalog.load_pvf_island(archive)?;
    load_fame_profiles(archive, character_paths, &mut catalog.jobs)?;
    if archive.contains("character/exptable.tbl")? {
        catalog.experience =
            experience::boundaries(&archive.read_tokens("character/exptable.tbl")?)?;
    }
    catalog.starting_town = towns::starting_town(archive)?;
    const FAME: &str = "etc/famevalueinfo.etc";
    if archive.contains(FAME)? {
        catalog.forging_fame_ranks = forging::fame_ranks(&archive.read_tokens(FAME)?)?;
    }
    Ok(catalog)
}

fn prepare_catalog(source: &mut impl ScriptSource, jobs: BTreeMap<u8, Career>) -> Result<Catalog> {
    let table = sections(&source.text("etc/sptable.etc")?);
    let points = |key| {
        let mut out = vec![0; 256];
        for r in vals(tag(&table, key)).as_chunks::<2>().0 {
            if (1..256).contains(&r[0]) {
                out[r[0] as usize] = r[1]
            }
        }
        for i in 1..256 {
            out[i] += out[i - 1]
        }
        out
    };
    Ok(Catalog {
        jobs,
        experience: Vec::new(),
        sp: points("[sp table]"),
        tp: points("[tp table]"),
        dungeons: Vec::new(),
        cards: Vec::new(),
        fame: 0,
        island_fame: None,
        starting_town: None,
        forging_fame_ranks: BTreeMap::new(),
        select_seconds: 0,
        island_entrance: IslandEntrance::default(),
    })
}

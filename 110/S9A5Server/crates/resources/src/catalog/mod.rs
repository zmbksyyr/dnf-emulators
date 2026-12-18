use crate::{
    Card, Career, Dungeon, IslandEntrance, TownSpawn,
    characters::{career, experience, load_fame_profiles},
    equipment::forging, legions::{ISLAND, entrance}, skills::skill_paths, towns,
    pvf::{self, script::{ScriptSource, sections, tag, vals}, tokens::resource_path},
};
use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{collections::BTreeMap, path::Path};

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
        ensure!(
            self.jobs.contains_key(&0)
                && self.jobs.contains_key(&16)
                && self.dungeons.len() == 3
                && self.sp.len() > 110
                && self.tp.len() > 110,
            "资源目录不完整"
        );
        ensure!(
            self.jobs[&16].weapons.len() > 4 && self.select_seconds > 0 && self.fame > 0,
            "missing archer weapons or operation parameters"
        );
        self.validate_island()
    }
}

pub fn prepare(mut root: &Path) -> Result<Catalog> {
    let jobs = ["swordman", "archer"]
        .into_iter()
        .zip([0, 16])
        .map(|(name, job)| {
            let chr = format!("character/{name}/{name}.chr");
            let list = format!("skill/{name}skill.lst");
            Ok((job, career(&mut root, &chr, &list)?))
        })
        .collect::<Result<_>>()?;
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

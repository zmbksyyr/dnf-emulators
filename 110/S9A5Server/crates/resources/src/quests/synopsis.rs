use crate::pvf::Archive;
use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

const SERVER: &str = "n_quest/chronology/dnfsynopsis.cos";
const CLIENT: &str = "n_quest/chronology/dnfsynopsisclient.cos";

/// 梗概编号关联的原生后继任务。仅据目录登记判断可记录的编号。
pub fn load_synopses(archive: &mut Archive) -> Result<BTreeMap<u32, u32>> {
    if !archive.contains(SERVER)? || !archive.contains(CLIENT)? {
        return Ok(BTreeMap::new());
    }
    parse(&archive.read_text(SERVER)?, &archive.read_text(CLIENT)?)
}

fn fields(text: &str) -> Result<Vec<(&str, &str)>> {
    text.trim_matches(|ch: char| ch == '\0' || ch.is_whitespace() || ch == '\u{feff}')
        .lines()
        .map(|line| line.split("//").next().unwrap().trim())
        .filter(|line| !line.is_empty() && *line != "#PVF_File")
        .map(|line| {
            let (tag, value) = line
                .strip_prefix('[')
                .and_then(|row| row.split_once(']'))
                .context("梗概目录字段无效")?;
            Ok((tag, value.trim()))
        })
        .collect()
}

fn positive(value: &str) -> Result<u32> {
    let value = value.parse::<u32>()?;
    ensure!(value != 0, "梗概或任务编号无效");
    Ok(value)
}

fn parse(server: &str, client: &str) -> Result<BTreeMap<u32, u32>> {
    let server = fields(server)?;
    let [
        ("first check time", time),
        ("synopsis info", ""),
        lists @ ..,
        ("/synopsis info", ""),
    ] = server.as_slice()
    else {
        anyhow::bail!("梗概服务端目录边界无效");
    };
    let (rows, tail) = lists.as_chunks::<4>();
    ensure!(
        !time.is_empty() && tail.is_empty() && !rows.is_empty(),
        "梗概服务端目录不完整"
    );
    let mut catalog = BTreeMap::new();
    for row in rows {
        let [
            ("list", ""),
            ("index", id),
            ("quest index", quest),
            ("/list", ""),
        ] = row
        else {
            anyhow::bail!("梗概服务端条目无效");
        };
        ensure!(
            catalog.insert(positive(id)?, positive(quest)?).is_none(),
            "梗概编号重复"
        );
    }

    let client = fields(client)?;
    let mut ids = BTreeSet::new();
    for record in client.split_inclusive(|(tag, _)| *tag == "/info") {
        let [
            ("info", ""),
            ("index", id),
            ("hud title", title),
            ("quest book text", book),
            text @ ..,
            ("/info", ""),
        ] = record
        else {
            anyhow::bail!("梗概客户端条目无效");
        };
        ensure!(
            !title.is_empty()
                && !book.is_empty()
                && !text.is_empty()
                && text
                    .iter()
                    .all(|(tag, value)| *tag == "text" && !value.is_empty()),
            "梗概客户端条目不完整"
        );
        ensure!(ids.insert(positive(id)?), "客户端梗概编号重复");
    }
    ensure!(
        ids.len() <= u16::MAX as usize && catalog.keys().copied().eq(ids),
        "梗概客户端与服务端目录不符"
    );
    Ok(catalog)
}

#[test]
fn synopsis_catalog_requires_matching_complete_directories() -> Result<()> {
    let server = "[first check time] `unused`\n[synopsis info]\n[list]\n[index] 42\n[quest index] 700\n[/list]\n[/synopsis info]\0";
    let client = "[info]\n[index] 42\n[hud title] title\n[quest book text] book\n[text] page\n[text] next\n[/info]\0";
    assert_eq!(parse(server, client)?, BTreeMap::from([(42, 700)]));
    assert!(parse(server, &client.replace("42", "43")).is_err());
    assert!(parse(server, &client.replace("42", "0")).is_err());
    assert!(parse(server, &client.replace("[/info]", "")).is_err());
    assert!(parse(server, &format!("{}{}", client.trim_matches('\0'), client)).is_err());
    assert!(parse(&server.replace("[quest index] 700", ""), client).is_err());
    assert!(
        parse(
            &server.replace("[quest index] 700", "[quest index] 0"),
            client
        )
        .is_err()
    );
    assert!(
        parse(
            &server.replace("[index] 42", "[index] 42\n[index] 43"),
            client
        )
        .is_err()
    );
    assert!(
        parse(
            &server.replace(
                "[/list]",
                "[/list]\n[list]\n[index] 42\n[quest index] 701\n[/list]"
            ),
            client
        )
        .is_err()
    );
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn v50_synopsis_catalog_matches_server_and_client_entries() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let catalog = load_synopses(&mut archive)?;
    assert_eq!(catalog.len(), 15);
    assert_eq!(catalog.get(&2), Some(&3226));
    assert_eq!(catalog.get(&3), Some(&3330));
    assert_eq!(catalog.get(&10003), Some(&22262));
    assert!(!catalog.contains_key(&0) && !catalog.contains_key(&1));
    Ok(())
}

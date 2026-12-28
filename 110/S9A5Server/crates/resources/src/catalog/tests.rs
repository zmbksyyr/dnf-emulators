use super::*;
use std::path::PathBuf;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

struct Export(PathBuf);

impl Export {
    fn new() -> Result<Self> {
        static NEXT: AtomicUsize = AtomicUsize::new(0);
        let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
        let seq = NEXT.fetch_add(1, Ordering::Relaxed);
        let path = std::env::temp_dir().join(format!("s9-export-{nonce}-{}-{seq}", std::process::id()));
        fs::create_dir(&path)?;
        Ok(Self(path))
    }

    fn write(&self, member: &str, script: &str) -> Result<()> {
        let path = self.0.join(format!("{member}.txt"));
        fs::create_dir_all(path.parent().unwrap())?;
        fs::write(path, script)?;
        Ok(())
    }

    fn career(&self, name: &str, id: u16) -> Result<()> {
        self.write(
            &format!("character/{name}/{name}.chr"),
            &format!("[max grow count]\n0\n[growtype 1]\n[skill]\n{id} 1 1"),
        )?;
        self.write(&format!("skill/{name}skill.lst"), &format!("{id} `{name}/base.skl`"))?;
        self.write(&format!("skill/{name}/base.skl"), &format!("[purchase cost]\n{id}"))
    }

    // 让 prepare 经过正式的 SP、幽暗岛及整份目录校验。
    fn tables(&self) -> Result<()> {
        self.write("etc/sptable.etc", "[sp table]\n1 30\n[tp table]\n1 7")?;
        let mut etc = String::from(
            "[dungeon info data]\n1 50 0 0 0 2 50 0 0 0 3 50 0 0 0\n\
             [operation select limit time]\n10\n[operation]\n[type]\nnormal\n\
             [index]\n1 2 3 4 5 6\n[/operation]\n",
        );
        for (index, pool) in [0, 1, 2, 4, 5, 6].into_iter().enumerate() {
            etc.push_str(&format!(
                "[operation data set]\n[index]\n{}\n[select pool]\n{pool}\n\
                 [is unshackled]\n{}\n[recommend fame]\n1\n",
                index + 1, u8::from(pool >= 4),
            ));
        }
        self.write(&format!("{ISLAND}/etc/duskyisland.etc"), &etc)?;
        for stage in entrance::text_export_stages() {
            self.write(&stage.path, "[basis level]\n1\n[size]\n1 1\n[greed]\nAA\n\
                [map specification]\n0 0 1\n[boss map]\n0 0\n[start map]\n0 0")?;
            self.write(&stage.map_path(1)?, "[monster]\n50 0 0 0 0 0 0 0 `[boss]`")?;
        }
        Ok(())
    }
}

impl Drop for Export {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[test]
fn exported_careers_join_by_id_without_sample_jobs() -> Result<()> {
    let export = Export::new()?;
    export.tables()?;
    export.career("alpha", 7)?;
    export.career("beta", 8)?;
    export.write("list/character.lst",
        "\u{feff}#PVF_File\r\n9\t`Alpha\\Alpha.CHR`\t10\t`character/beta/beta.chr`\r\n")?;
    export.write("skill/skilllist.lst", "10 `betaskill.lst`\n9 `Skill/AlphaSkill.LST`")?;
    let catalog = prepare(&export.0)?;
    assert_eq!((catalog.sp[1], catalog.tp[1]), (30, 7));
    assert_eq!(catalog.jobs.keys().copied().collect::<Vec<_>>(), [9, 10]);
    for (job, skill) in [(9, 7), (10, 8)] {
        let career = &catalog.jobs[&job];
        assert_eq!(career.branches, [0]);
        assert_eq!(career.grants, [(0, 0, skill, 1, 1)]);
        assert_eq!(career.skills[&skill].prices, [i32::from(skill)]);
    }
    Ok(())
}

#[test]
fn exported_careers_use_legacy_pair_only_when_both_indexes_are_absent() -> Result<()> {
    let export = Export::new()?;
    export.tables()?;
    export.career("swordman", 7)?;
    export.career("archer", 8)?;
    let legacy = prepare(&export.0)?;
    assert_eq!(legacy.jobs.keys().copied().collect::<Vec<_>>(), [0, 16]);
    let chr = "9 `swordman/swordman.chr`";
    let skill = "9 `swordmanskill.lst`";
    export.write("list/character.lst", chr)?;
    assert!(prepare(&export.0).is_err());
    fs::remove_file(export.0.join("list/character.lst.txt"))?;
    export.write("skill/skilllist.lst", skill)?;
    assert!(prepare(&export.0).is_err());
    export.write("list/character.lst", chr)?;
    export.write("skill/skilllist.lst", "9 `swordmanskill.lst` 10 `unused.lst`")?;
    assert_eq!(prepare(&export.0)?.jobs.keys().copied().collect::<Vec<_>>(), [9]);
    for (a, b) in [
        ("", ""),
        ("9 `swordman/swordman.chr` 9 `archer/archer.chr`", skill),
        (chr, "9 `swordmanskill.lst` 9 `archerskill.lst`"),
        ("256 `swordman/swordman.chr`", "256 `swordmanskill.lst`"),
        (chr, "10 `swordmanskill.lst`"),
        ("9 `missing.chr`", skill),
        (chr, "9 `missing.lst`"),
        ("9 `swordman/swordman.chr", skill),
        ("9 `swordman/swordman.chr` 10", skill),
        ("9 `../character/swordman/swordman.chr`", skill),
        ("9 `/character/swordman/swordman.chr`", skill),
        (chr, "9 `swordman:skill.lst`"),
    ] {
        export.write("list/character.lst", a)?;
        export.write("skill/skilllist.lst", b)?;
        assert!(prepare(&export.0).is_err(), "{a} / {b}");
    }
    export.write("list/character.lst", chr)?;
    export.write("skill/skilllist.lst", skill)?;
    for list in [
        "7 `../skill/swordman/base.skl`",
        "7 `swordman/base.skl` 7 `archer/base.skl`",
        "65536 `swordman/base.skl`",
        "7 `missing.skl`",
    ] {
        export.write("skill/swordmanskill.lst", list)?;
        assert!(prepare(&export.0).is_err(), "{list}");
    }
    Ok(())
}

#[test]
fn exported_careers_reject_resolved_files_outside_the_export_root() -> Result<()> {
    let export = Export::new()?;
    export.write("other/base.skl", "[purchase cost]\n9")?;
    export.write("root/skill/base.skl", "[purchase cost]\n7")?;
    let path = export.0.join("root").canonicalize()?;
    let mut root = path.as_path();
    assert_eq!(root.text("skill/base.skl")?, "[purchase cost]\n7");
    assert!(root.text("../other/base.skl").is_err());
    #[cfg(unix)]
    {
        std::os::unix::fs::symlink(export.0.join("other"), path.join("linked"))?;
        assert!(root.text("linked/base.skl").is_err());
    }
    Ok(())
}

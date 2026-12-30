//! 缥渺殿书库的单人离线资格、指定首领和原局恢复。费用及物品交付由正式接入方另行处理。
use super::{Run, admission::{FatigueCheck, check_fatigue}};
use crate::accounts::AccountId;
use anyhow::{Context, Result, ensure};
use resources::dungeons::library::Library;
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy)]
pub struct Entry<'a> {
    pub account: AccountId,
    pub character: u16,
    pub town: u32,
    pub area: u32,
    pub selection: u32,
    pub level: u8,
    pub fame: u32,
    pub fatigue: Option<u16>,
    pub completed: &'a [u32],
    pub active: &'a [u32],
}

/// 由离线调用方从当前战局提供身份与对象键。未定义客户端报文字段。
#[derive(Clone, Copy)]
pub struct Death {
    pub run_id: u64,
    pub map: u32,
    pub key: u16,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Defeat {
    Enemy,
    Target,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct Visit {
    account: u16,
    character: u16,
    origin: (u32, u32, u32),
    target: u16,
    closed: bool,
    run: Run,
}

impl Visit {
    /// 只预检已确认的入口和最低疲劳，未执行疲劳或材料扣款。
    pub fn prepare(library: &Library, entry: Entry<'_>, id: u64, now: u64) -> Result<Self> {
        let dungeon = library.route();
        ensure!(entry.account.0 != 0 && entry.character != 0 && id != 0
            && (entry.town, entry.area) == (dungeon.town, dungeon.area)
            && dungeon.matches_selection(entry.selection)
            && entry.completed.contains(&library.quest())
            && dungeon.allows_entry_with_fame(entry.level, entry.completed, entry.active, entry.fame),
            "书库入口、角色、任务或名望不足");
        ensure!(check_fatigue(dungeon, None, entry.fatigue, None)? == FatigueCheck::Sufficient,
            "书库入场疲劳不足或未确认");
        let run = Run::start(id, now, dungeon, 0)?;
        let target = *run.keys().get(library.target_index()).context("书库缺少原局首领")?;
        Ok(Self {
            account: entry.account.0,
            character: entry.character,
            origin: (dungeon.town, dungeon.area, library.gate()),
            target,
            closed: false,
            run,
        })
    }

    /// 只读现场用于独立读回和定位原局对象。战果只能经专用方法提交。
    pub fn run(&self) -> &Run {
        &self.run
    }

    fn check(&self, library: &Library, account: AccountId, character: u16, now: u64) -> Result<()> {
        let dungeon = library.route();
        let run = &self.run;
        ensure!(!self.closed && account.0 != 0 && character != 0 && run.id != 0
            && (self.account, self.character) == (account.0, character)
            && self.origin == (dungeon.town, dungeon.area, library.gate())
            && run.maze() == Some(dungeon.maze) && run.room == 0 && run.difficulty == 0
            && run.weekly_owner.is_none() && !run.dead && !run.settled && run.visited.is_empty() && run.suspended.is_none()
            && !run.restored && !run.layer_requested && run.display_retirement.is_none()
            && run.ground.is_empty() && run.experience == Default::default()
            && run.keys().get(library.target_index()).copied() == Some(self.target)
            && run.cleared.is_some() == run.defeated_actor(self.target)
            && run.started <= run.checkpoint_at && now >= run.checkpoint_at
            && run.cleared.is_none_or(|time| (run.started..=run.checkpoint_at).contains(&time)),
            "书库原局身份、现场或指定首领状态不符");
        run.validate_route(dungeon)
    }

    pub fn resume(&mut self, library: &Library, account: AccountId, character: u16, now: u64) -> Result<()> {
        self.check(library, account, character, now)?;
        self.run.resume(library.route(), now)
    }

    pub fn load(&mut self, library: &Library, account: AccountId, character: u16, now: u64) -> Result<bool> {
        self.check(library, account, character, now)?;
        self.run.mark_checkpoint(now);
        Ok(self.run.confirm_loaded())
    }

    /// 记录一次已确认的战斗对象死亡。普通对象不决定终局，指定首领只触发一次。
    pub fn defeat(&mut self, library: &Library, account: AccountId, character: u16, report: Death, now: u64) -> Result<Option<Defeat>> {
        self.check(library, account, character, now)?;
        let run = &mut self.run;
        ensure!(run.loaded && report.run_id == run.id && report.map == run.current_map()
            && run.keys().contains(&report.key), "书库死亡回执不属于已加载的原局对象");
        if run.defeated_actor(report.key) {
            return Ok(None);
        }
        ensure!(run.cleared.is_none(), "书库战局已完成");
        run.killed.insert(report.key);
        run.mark_checkpoint(now);
        if report.key == self.target {
            run.cleared = Some(now);
            Ok(Some(Defeat::Target))
        } else {
            Ok(Some(Defeat::Enemy))
        }
    }

    /// 已确认首领死亡后结束离线原局。原生禁用普通结果牌，不增加结算或奖励回执。
    pub fn leave(&mut self, library: &Library, account: AccountId, character: u16, now: u64) -> Result<()> {
        self.check(library, account, character, now)?;
        ensure!(self.run.loaded && self.run.cleared.is_some(), "书库尚未确认指定首领死亡");
        self.run.mark_checkpoint(now);
        self.closed = true;
        Ok(())
    }
}

#[cfg(test)]
#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
fn v50_library_visit_requires_qualification_and_clears_only_target() -> Result<()> {
    use resources::{dungeons::{DungeonLoader, PvfDungeon}, pvf::Archive};
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = Archive::open(&path)?;
    let library = DungeonLoader::new(&mut archive, None, None).library(&PvfDungeon {
        id: 100004006, town: 184, area: 2, selection: 0, maze: 0,
        drops: Default::default(), clear_experience: None,
    })?;
    let account = AccountId(1);
    let character = 19;
    let entry = Entry {
        account, character, town: 184, area: 2, selection: 374, level: 110,
        fame: 46203, fatigue: Some(1), completed: &[22581], active: &[],
    };
    for invalid in [
        Entry { account: AccountId(0), ..entry }, Entry { character: 0, ..entry },
        Entry { town: 185, ..entry }, Entry { area: 1, ..entry }, Entry { selection: 373, ..entry },
        Entry { level: 109, ..entry }, Entry { fame: 46202, ..entry },
        Entry { completed: &[], active: &[22581], ..entry },
        Entry { fatigue: Some(0), ..entry }, Entry { fatigue: None, ..entry },
    ] {
        assert!(Visit::prepare(&library, invalid, 42, 100).is_err());
    }
    assert!(Visit::prepare(&library, entry, 0, 100).is_err());
    let mut visit = Visit::prepare(&library, entry, 42, 100)?;
    let normal = visit.run().keys().iter().copied().find(|&key| key != visit.target).unwrap();
    let normal_report = Death { run_id: 42, map: 100012185, key: normal };
    let target_report = Death { key: visit.target, ..normal_report };
    let saved = visit.clone();
    assert!(visit.defeat(&library, account, character, target_report, 100).is_err());
    assert!(visit.load(&library, AccountId(2), character, 100).is_err());
    assert_eq!(visit, saved);
    assert!(visit.load(&library, account, character, 101)?);
    assert!(!visit.load(&library, account, character, 101)?);
    let saved = visit.clone();
    assert!(visit.leave(&library, account, character, 101).is_err());
    assert!(visit.defeat(&library, account, character, target_report, 100).is_err());
    for invalid in [Death { run_id: 41, ..target_report }, Death { map: 100012186, ..target_report }, Death { key: 0, ..target_report }] {
        assert!(visit.defeat(&library, account, character, invalid, 101).is_err());
    }
    assert_eq!(visit, saved);
    assert_eq!(visit.defeat(&library, account, character, normal_report, 102)?, Some(Defeat::Enemy));
    assert_eq!(visit.defeat(&library, account, character, normal_report, 103)?, None);
    assert!(visit.run().cleared.is_none());

    let mut restored: Visit = serde_json::from_str(&serde_json::to_string(&visit)?)?;
    assert_eq!(restored, visit);
    assert!(restored.resume(&library, account, character + 1, 104).is_err());
    restored.resume(&library, account, character, 104)?;
    assert!(restored.defeat(&library, account, character, target_report, 104).is_err());
    assert!(restored.load(&library, account, character, 105)?);
    assert_eq!(restored.defeat(&library, account, character, normal_report, 105)?, None);
    assert_eq!(restored.defeat(&library, account, character, target_report, 106)?, Some(Defeat::Target));
    assert_eq!(restored.run().cleared, Some(106));
    assert!(restored.run().keys().iter().any(|&key| !restored.run().defeated_actor(key)));
    assert_eq!(restored.defeat(&library, account, character, target_report, 107)?, None);
    let mut invalid = restored.clone();
    invalid.run.cleared = None;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 108).is_err());
    assert_eq!(invalid, saved);
    let mut invalid = restored.clone();
    invalid.target = normal;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 108).is_err());
    assert_eq!(invalid, saved);
    let remaining = restored.run().keys().iter().copied().find(|&key| !restored.run().defeated_actor(key)).unwrap();
    assert!(restored.defeat(&library, account, character, Death { key: remaining, ..target_report }, 108).is_err());
    let mut restored: Visit = serde_json::from_str(&serde_json::to_string(&restored)?)?;
    restored.resume(&library, account, character, 109)?;
    restored.load(&library, account, character, 110)?;
    assert_eq!(restored.run().cleared, Some(106));
    assert!(!restored.run().settled && restored.run().ground.is_empty());
    restored.leave(&library, account, character, 111)?;
    assert!(restored.resume(&library, account, character, 112).is_err());
    assert!(restored.leave(&library, account, character, 112).is_err());

    let mut all_normal = Visit::prepare(&library, entry, 43, 200)?;
    all_normal.load(&library, account, character, 201)?;
    for key in all_normal.run().keys().to_vec() {
        if key != all_normal.target {
            assert_eq!(all_normal.defeat(&library, account, character, Death { run_id: 43, map: 100012185, key }, 202)?, Some(Defeat::Enemy));
        }
    }
    assert!(all_normal.run().cleared.is_none());
    let target = all_normal.target;
    assert_eq!(all_normal.defeat(&library, account, character, Death { run_id: 43, map: 100012185, key: target }, 203)?, Some(Defeat::Target));
    Ok(())
}

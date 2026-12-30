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

    fn check(&self, library: &Library, account: AccountId, character: u16, run_id: u64, now: u64) -> Result<()> {
        let dungeon = library.route();
        let run = &self.run;
        ensure!(!self.closed && account.0 != 0 && character != 0 && run_id != 0 && run.id == run_id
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

    /// 当前局号由调用方的权威战局记录提供，不能从待恢复副本对象自行取值。
    pub fn resume(&mut self, library: &Library, account: AccountId, character: u16, run_id: u64, now: u64) -> Result<()> {
        self.check(library, account, character, run_id, now)?;
        self.run.resume(library.route(), now)
    }

    /// 仅确认服务器当前授权的原局加载。
    pub fn load(&mut self, library: &Library, account: AccountId, character: u16, run_id: u64, now: u64) -> Result<bool> {
        self.check(library, account, character, run_id, now)?;
        let loaded = self.run.confirm_loaded();
        if loaded {
            self.run.mark_checkpoint(now);
        }
        Ok(loaded)
    }

    /// 记录一次已确认的战斗对象死亡。当前授权局号须由调用方的权威战局记录独立提供。
    /// 普通对象不决定终局，指定首领只触发一次。
    pub fn defeat(&mut self, library: &Library, account: AccountId, character: u16, current_run_id: u64, report: Death, now: u64) -> Result<Option<Defeat>> {
        self.check(library, account, character, current_run_id, now)?;
        ensure!(report.run_id == current_run_id, "书库死亡回执局号与当前授权局不符");
        let run = &mut self.run;
        ensure!(run.loaded && report.map == run.current_map()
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

    /// 已确认首领死亡后结束当前授权的离线原局。原生禁用普通结果牌，不增加结算或奖励回执。
    pub fn leave(&mut self, library: &Library, account: AccountId, character: u16, run_id: u64, now: u64) -> Result<()> {
        self.check(library, account, character, run_id, now)?;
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
    let mut other = Visit::prepare(&library, entry, 43, 100)?;
    let current_run = other.run().id;
    let other_saved = other.clone();
    let normal = visit.run().keys().iter().copied().find(|&key| key != visit.target).unwrap();
    let normal_report = Death { run_id: 42, map: 100012185, key: normal };
    let target_report = Death { key: visit.target, ..normal_report };
    let saved = visit.clone();
    assert!(visit.defeat(&library, account, character, 42, target_report, 100).is_err());
    assert!(visit.load(&library, AccountId(2), character, 42, 100).is_err());
    assert!(visit.load(&library, account, character, current_run, 101).is_err());
    assert!(other.load(&library, account, character, 42, 101).is_err());
    assert!(other.resume(&library, account, character, 42, 101).is_err());
    assert_eq!(other, other_saved);
    assert_eq!(visit, saved);
    assert!(visit.load(&library, account, character, 42, 101)?);
    let saved = visit.clone();
    assert_eq!(visit.run().checkpoint_at, 101);
    assert!(!visit.load(&library, account, character, 42, 101)?);
    assert!(!visit.load(&library, account, character, 42, 102)?);
    assert!(visit.load(&library, account, character, current_run, 103).is_err());
    assert_eq!(visit, saved);
    let mut without_retry = saved.clone();
    let mut with_retry = visit.clone();
    without_retry.resume(&library, account, character, 42, 105)?;
    with_retry.resume(&library, account, character, 42, 105)?;
    assert_eq!(with_retry, without_retry);
    assert_eq!(with_retry.run().started, 104);
    assert!(!with_retry.run().loaded);
    assert!(with_retry.load(&library, account, character, 42, 106)?);
    assert_eq!(with_retry.run().checkpoint_at, 106);
    let reloaded = with_retry.clone();
    assert!(!with_retry.load(&library, account, character, 42, 107)?);
    assert_eq!(with_retry, reloaded);
    assert!(visit.leave(&library, account, character, 42, 101).is_err());
    assert!(visit.defeat(&library, account, character, 42, target_report, 100).is_err());
    assert!(visit.defeat(&library, account, character, current_run, target_report, 102).is_err());
    assert_eq!(visit, saved);
    for invalid in [Death { run_id: 41, ..target_report }, Death { map: 100012186, ..target_report }, Death { key: 0, ..target_report }] {
        assert!(visit.defeat(&library, account, character, 42, invalid, 101).is_err());
    }
    assert_eq!(visit, saved);
    assert_eq!(visit.defeat(&library, account, character, 42, normal_report, 102)?, Some(Defeat::Enemy));
    assert_eq!(visit.defeat(&library, account, character, 42, normal_report, 103)?, None);
    assert!(visit.run().cleared.is_none());

    let mut restored: Visit = serde_json::from_str(&serde_json::to_string(&visit)?)?;
    assert_eq!(restored, visit);
    assert!(restored.resume(&library, account, character + 1, 42, 104).is_err());
    assert!(restored.resume(&library, account, character, current_run, 104).is_err());
    assert_eq!(restored, visit);
    restored.resume(&library, account, character, 42, 104)?;
    let saved = restored.clone();
    assert!(restored.load(&library, account, character, current_run, 105).is_err());
    assert_eq!(restored, saved);
    assert!(restored.defeat(&library, account, character, 42, target_report, 104).is_err());
    assert!(restored.load(&library, account, character, 42, 105)?);
    assert_eq!(restored.defeat(&library, account, character, 42, normal_report, 105)?, None);
    assert_eq!(restored.defeat(&library, account, character, 42, target_report, 106)?, Some(Defeat::Target));
    assert_eq!(restored.run().cleared, Some(106));
    assert!(restored.run().keys().iter().any(|&key| !restored.run().defeated_actor(key)));
    assert_eq!(restored.defeat(&library, account, character, 42, target_report, 107)?, None);
    let mut invalid = restored.clone();
    invalid.run.cleared = None;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 42, 108).is_err());
    assert_eq!(invalid, saved);
    let mut invalid = restored.clone();
    invalid.target = normal;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 42, 108).is_err());
    assert_eq!(invalid, saved);
    let remaining = restored.run().keys().iter().copied().find(|&key| !restored.run().defeated_actor(key)).unwrap();
    assert!(restored.defeat(&library, account, character, 42, Death { key: remaining, ..target_report }, 108).is_err());
    let mut restored: Visit = serde_json::from_str(&serde_json::to_string(&restored)?)?;
    restored.resume(&library, account, character, 42, 109)?;
    restored.load(&library, account, character, 42, 110)?;
    assert_eq!(restored.run().cleared, Some(106));
    assert!(!restored.run().settled && restored.run().ground.is_empty());
    let saved = restored.clone();
    assert!(restored.leave(&library, account, character, current_run, 111).is_err());
    assert_eq!(restored, saved);
    restored.leave(&library, account, character, 42, 111)?;
    assert!(restored.resume(&library, account, character, 42, 112).is_err());
    assert!(restored.leave(&library, account, character, 42, 112).is_err());

    let mut all_normal = other;
    all_normal.load(&library, account, character, 43, 201)?;
    let saved = all_normal.clone();
    assert!(all_normal.defeat(&library, account, character, current_run, target_report, 202).is_err());
    assert_eq!(all_normal, saved);
    assert!(all_normal.defeat(&library, account, character, current_run, Death { key: saved.target, ..target_report }, 202).is_err());
    assert_eq!(all_normal, saved);
    for key in all_normal.run().keys().to_vec() {
        if key != all_normal.target {
            assert_eq!(all_normal.defeat(&library, account, character, 43, Death { run_id: 43, map: 100012185, key }, 202)?, Some(Defeat::Enemy));
        }
    }
    assert!(all_normal.run().cleared.is_none());
    let target = all_normal.target;
    let current_report = Death { run_id: 43, map: 100012185, key: target };
    assert_eq!(all_normal.defeat(&library, account, character, current_run, current_report, 203)?, Some(Defeat::Target));
    let saved = all_normal.clone();
    assert_eq!(all_normal.defeat(&library, account, character, current_run, current_report, 204)?, None);
    assert_eq!(all_normal, saved);
    Ok(())
}

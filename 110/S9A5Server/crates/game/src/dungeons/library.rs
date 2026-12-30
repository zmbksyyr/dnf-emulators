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

/// 可信场景已确认的分区及原对象键全集（包含已登记死亡）。不创建对象或发送回包。
#[derive(Clone, Copy)]
pub struct AreaCreation<'a> {
    pub run_id: u64,
    pub map: u32,
    pub area: u8,
    pub keys: &'a [u16],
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
    #[serde(default, skip_serializing_if = "Option::is_none")]
    confirmed_area: Option<u8>,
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
            confirmed_area: None,
            run,
        })
    }

    /// 只读现场用于独立读回和定位原局对象。战果只能经专用方法提交。
    pub fn run(&self) -> &Run {
        &self.run
    }

    pub fn confirmed_area(&self) -> Option<u8> {
        self.confirmed_area
    }

    fn area_progress_matches(&self, library: &Library, area: u8) -> bool {
        usize::from(area) < library.areas().len()
            && self.run.keys().iter().zip(library.creation_triggers()).all(|(&key, &group)| {
                let killed = self.run.defeated_actor(key);
                if group < area { killed } else { group == area || !killed }
            })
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
            && self.confirmed_area.is_none_or(|area| self.area_progress_matches(library, area))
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

    /// 只登记当前原局的实际分区创建事实。原生滑屏按无敌人条件依次通过分区。
    pub fn confirm_area(&mut self, library: &Library, account: AccountId, character: u16,
        current_run_id: u64, report: AreaCreation<'_>, now: u64) -> Result<bool> {
        self.check(library, account, character, current_run_id, now)?;
        let expected = self.run.keys().iter().zip(library.creation_triggers())
            .filter(|(_, group)| **group == report.area).map(|(&key, _)| key).collect::<std::collections::BTreeSet<_>>();
        let actual = report.keys.iter().copied().collect::<std::collections::BTreeSet<_>>();
        ensure!(report.run_id == current_run_id && self.run.loaded && report.map == self.run.current_map()
            && self.area_progress_matches(library, report.area)
            && actual.len() == report.keys.len() && actual == expected,
            "书库分区创建身份、原局对象或先前清场不符");
        if self.confirmed_area == Some(report.area) {
            return Ok(false);
        }
        ensure!(self.run.cleared.is_none()
            && self.confirmed_area.is_none_or(|area| area.checked_add(1) == Some(report.area)),
            "书库分区须按原序确认");
        self.confirmed_area = Some(report.area);
        self.run.mark_checkpoint(now);
        Ok(true)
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
        let group = run.keys().iter().position(|&key| key == report.key)
            .and_then(|index| library.creation_triggers().get(index)).copied();
        ensure!(group.is_some() && group == self.confirmed_area, "书库对象所在分区尚未确认创建");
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
    let keys_for = |visit: &Visit, area| visit.run().keys().iter().zip(library.creation_triggers())
        .filter(|(_, group)| **group == area).map(|(&key, _)| key).collect::<Vec<_>>();
    let first_keys = keys_for(&visit, 1);
    let first_area = AreaCreation { run_id: 42, map: 100012185, area: 1, keys: &first_keys };
    let saved = visit.clone();
    assert!(visit.defeat(&library, account, character, 42, target_report, 100).is_err());
    assert!(visit.confirm_area(&library, account, character, 42, first_area, 100).is_err());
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
    assert!(visit.defeat(&library, account, character, 42, normal_report, 101).is_err());
    let second_keys = keys_for(&visit, 2);
    let last_keys = keys_for(&visit, 3);
    let second_area = AreaCreation { area: 2, keys: &second_keys, ..first_area };
    let last_area = AreaCreation { area: 3, keys: &last_keys, ..first_area };
    for invalid in [
        AreaCreation { run_id: 43, ..first_area }, AreaCreation { map: 100012186, ..first_area },
        AreaCreation { keys: &first_keys[..7], ..first_area }, AreaCreation { keys: &second_keys, ..first_area },
        second_area, last_area,
    ] {
        assert!(visit.confirm_area(&library, account, character, 42, invalid, 101).is_err());
    }
    assert!(visit.confirm_area(&library, account, character, current_run, first_area, 101).is_err());
    assert!(visit.confirm_area(&library, AccountId(2), character, 42, first_area, 101).is_err());
    assert_eq!(visit, saved);
    assert!(visit.confirm_area(&library, account, character, 42,
        AreaCreation { area: 0, keys: &[], ..first_area }, 101)?);
    assert!(visit.confirm_area(&library, account, character, 42, first_area, 101)?);
    let saved = visit.clone();
    assert!(!visit.confirm_area(&library, account, character, 42, first_area, 102)?);
    assert!(visit.confirm_area(&library, account, character, 42, second_area, 102).is_err());
    assert!(visit.defeat(&library, account, character, 42, target_report, 102).is_err());
    assert!(visit.defeat(&library, account, character, 42, Death { key: second_keys[0], ..normal_report }, 102).is_err());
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
    assert_eq!(restored.confirmed_area(), Some(1));
    let saved = restored.clone();
    assert!(!restored.confirm_area(&library, account, character, 42, first_area, 106)?);
    assert_eq!(restored, saved);
    assert_eq!(restored.defeat(&library, account, character, 42, normal_report, 105)?, None);
    for &key in &first_keys {
        if key != normal {
            assert_eq!(restored.defeat(&library, account, character, 42, Death { key, ..normal_report }, 106)?, Some(Defeat::Enemy));
        }
    }
    let saved = restored.clone();
    assert!(restored.confirm_area(&library, account, character, 42, last_area, 107).is_err());
    assert_eq!(restored, saved);
    assert!(restored.confirm_area(&library, account, character, 42, second_area, 107)?);
    for &key in &second_keys {
        assert_eq!(restored.defeat(&library, account, character, 42, Death { key, ..normal_report }, 108)?, Some(Defeat::Enemy));
    }
    assert!(restored.run().cleared.is_none());
    assert!(restored.confirm_area(&library, account, character, 42, last_area, 109)?);
    assert_eq!(restored.defeat(&library, account, character, 42, target_report, 110)?, Some(Defeat::Target));
    assert_eq!(restored.run().cleared, Some(110));
    let saved = restored.clone();
    assert_eq!(restored.defeat(&library, account, character, 42, target_report, 111)?, None);
    assert!(!restored.confirm_area(&library, account, character, 42, last_area, 111)?);
    assert_eq!(restored, saved);
    let mut invalid = restored.clone();
    invalid.run.cleared = None;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 42, 111).is_err());
    assert_eq!(invalid, saved);
    let mut invalid = restored.clone();
    invalid.target = normal;
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 42, 111).is_err());
    assert_eq!(invalid, saved);
    let mut invalid = restored.clone();
    invalid.confirmed_area = Some(1);
    let saved = invalid.clone();
    assert!(invalid.resume(&library, account, character, 42, 111).is_err());
    assert_eq!(invalid, saved);
    let mut restored: Visit = serde_json::from_str(&serde_json::to_string(&restored)?)?;
    restored.resume(&library, account, character, 42, 112)?;
    restored.load(&library, account, character, 42, 113)?;
    assert_eq!(restored.run().cleared, Some(110));
    assert_eq!(restored.confirmed_area(), Some(3));
    assert!(!restored.run().settled && restored.run().ground.is_empty());
    let saved = restored.clone();
    assert!(restored.leave(&library, account, character, current_run, 114).is_err());
    assert_eq!(restored, saved);
    restored.leave(&library, account, character, 42, 114)?;
    assert!(restored.resume(&library, account, character, 42, 115).is_err());
    assert!(restored.leave(&library, account, character, 42, 115).is_err());

    other.load(&library, account, character, 43, 201)?;
    let other_keys = keys_for(&other, 1);
    let saved = other.clone();
    assert!(other.confirm_area(&library, account, character, current_run,
        AreaCreation { keys: &other_keys, ..first_area }, 202).is_err());
    assert!(other.defeat(&library, account, character, current_run, target_report, 202).is_err());
    assert!(other.defeat(&library, account, character, current_run, Death { key: saved.target, ..target_report }, 202).is_err());
    assert_eq!(other, saved);
    assert!(other.confirm_area(&library, account, character, current_run,
        AreaCreation { run_id: 43, keys: &other_keys, ..first_area }, 202)?);
    assert_eq!(other.defeat(&library, account, character, current_run,
        Death { run_id: 43, key: other_keys[0], ..normal_report }, 203)?, Some(Defeat::Enemy));

    // 旧离线存档无分区字段：原已死亡对象仍在，未确认的后继分区不能新增死亡。
    let mut legacy = visit.clone();
    legacy.confirmed_area = None;
    let encoded = serde_json::to_value(&legacy)?;
    assert!(encoded.get("confirmed_area").is_none());
    let mut legacy: Visit = serde_json::from_value(encoded)?;
    legacy.resume(&library, account, character, 42, 104)?;
    legacy.load(&library, account, character, 42, 105)?;
    assert_eq!(legacy.defeat(&library, account, character, 42, normal_report, 105)?, None);
    assert!(legacy.defeat(&library, account, character, 42, target_report, 105).is_err());
    assert!(legacy.confirm_area(&library, account, character, 42, first_area, 105)?);
    assert!(legacy.run().defeated_actor(normal));

    // 旧首领已确认死亡的检查点不虚构分区事实，也不取消已完成结果。
    let mut old_clear = visit;
    old_clear.confirmed_area = None;
    old_clear.run.killed.insert(old_clear.target);
    old_clear.run.cleared = Some(103);
    old_clear.run.mark_checkpoint(103);
    let mut old_clear: Visit = serde_json::from_str(&serde_json::to_string(&old_clear)?)?;
    old_clear.resume(&library, account, character, 42, 104)?;
    old_clear.load(&library, account, character, 42, 105)?;
    assert_eq!(old_clear.confirmed_area(), None);
    assert_eq!(old_clear.run().cleared, Some(103));
    assert_eq!(old_clear.defeat(&library, account, character, 42, target_report, 105)?, None);
    old_clear.leave(&library, account, character, 42, 106)?;
    Ok(())
}

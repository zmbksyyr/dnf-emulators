use super::Run;
use crate::{Role, inventory::Assets};
use anyhow::{Context, Result, ensure};
use resources::dungeons::SoloDungeon;

// 客户端倒计时十秒，服务端以整秒计时，保留完整操作窗口。
const DEATH_RETURN_SECONDS: u64 = 11;

impl Run {
    /// 只在分配新战局号时检查同一张原图。旧战局仍按原号恢复真实战斗键。
    pub fn conflicts_with_quest_object(id: u64, dungeon: &SoloDungeon) -> bool {
        dungeon.rooms.iter().enumerate().any(|(index, room)| {
            room.quest_scene_dummy.is_some_and(|template| {
                Self::room_keys(id, index, room.monsters.len(), 0).any(|key| key == template)
            })
        })
    }

    pub fn start(id: u64, now: u64, dungeon: &SoloDungeon, difficulty: u8) -> Result<Self> {
        ensure!(dungeon.allows_difficulty(difficulty), "副本难度不可用");
        let mut run = Self::new(id, now, dungeon);
        run.difficulty = difficulty;
        Ok(run)
    }

    pub fn confirm_loaded(&mut self) -> bool {
        !std::mem::replace(&mut self.loaded, true)
    }

    pub fn die(&mut self) -> Result<bool> {
        ensure!(self.loaded && self.cleared.is_none(), "当前不在战斗");
        Ok(!std::mem::replace(&mut self.dead, true))
    }

    pub fn revival_deadline(&self, dungeon: &SoloDungeon, now: u64) -> Option<u64> {
        (self.loaded && self.dead && self.cleared.is_none() && dungeon.tutorial.is_none())
            .then(|| now.saturating_add(DEATH_RETURN_SECONDS))
    }

    pub fn revive(&mut self, dungeon: &SoloDungeon, now: u64, deadline: Option<u64>) -> Result<()> {
        if dungeon.borderline().is_some() {
            self.validate_route(dungeon)?;
        } else {
            self.check_borderline_route(dungeon)?;
        }
        ensure!(self.loaded && self.cleared.is_none(), "当前不在战斗");
        ensure!(self.dead, "角色尚未死亡");
        if dungeon.tutorial.is_none() {
            ensure!(deadline.is_some_and(|end| now < end), "复活倒计时已结束");
        }
        self.dead = false;
        Ok(())
    }

    pub fn charge_revival(&self, next: &Self, wallet: &mut Assets) -> Result<()> {
        ensure!(
            self.loaded
                && self.dead
                && self.cleared.is_none()
                && next.loaded
                && !next.dead
                && next.cleared.is_none()
                && self.id == next.id
                && self.dungeon == next.dungeon
                && self.maze == next.maze
                && self.borderline_route == next.borderline_route
                && (self.borderline_route.is_none() || self.difficulty == next.difficulty)
                && self.room == next.room
                && self.map == next.map,
            "单人副本复活状态无效"
        );
        if self.borderline_route.is_some() {
            let mut expected = self.clone();
            expected.dead = false;
            expected.mark_checkpoint(next.checkpoint_at);
            ensure!(&expected == next, "异面边界复活前后原局不符");
        }
        wallet.revival_coins = wallet
            .revival_coins
            .checked_sub(1)
            .context("复活币余额不足")?;
        Ok(())
    }

    fn validate_settlement_route(&self, dungeon: &SoloDungeon) -> Result<()> {
        if dungeon.borderline().is_some() || dungeon.adjacent_hunt().is_some() {
            self.validate_route(dungeon)
        } else {
            self.check_borderline_route(dungeon)
        }
    }

    pub fn settle(&mut self, dungeon: &SoloDungeon) -> Result<u64> {
        self.validate_settlement_route(dungeon)?;
        ensure!(dungeon.tutorial.is_none(), "职业教程清场后直接返回城镇");
        ensure!(dungeon.adjacent_hunt().is_none() || self.adjacent_hunt_complete(dungeon)
            || self.settled && self.legacy_adjacent_hunt_goal(dungeon), "尚未回访并击败指定首领");
        let end = self.cleared.filter(|_| self.loaded).context("尚未通关")?;
        self.settled = true;
        Ok(end)
    }

    pub fn can_confirm_result(&self) -> bool {
        self.loaded && self.settled && self.cleared.is_some()
    }

    /// 重登后可能在 C37 前再次断开，加载确认只属于本次连接。
    pub fn settled_in_last_room(&self, dungeon: &SoloDungeon) -> bool {
        self.settled && self.validate_settlement_route(dungeon).is_ok()
            && self.cleared.is_some()
            && !self.dead
            && self.dungeon == dungeon.id
            && self.maze == Some(dungeon.maze)
            && if dungeon.adjacent_hunt().is_some() {
                self.adjacent_hunt_complete(dungeon) || self.legacy_adjacent_hunt_goal(dungeon)
            } else {
                dungeon.rooms.len().checked_sub(1) == Some(self.room)
                    && dungeon.rooms.last().is_some_and(|room| {
                        self.map == room.final_map()
                            && (!room.return_to_original || self.restored)
                            && self.room_cleared(self.current_monsters(room))
                    })
            }
    }

    pub fn require_new_settlement(&self, next: &Self) -> Result<()> {
        ensure!(
            self.loaded
                && !self.settled
                && self.cleared.is_some()
                && next.can_confirm_result()
                && self.cleared == next.cleared
                && self.experience.clear_potion_bp == next.experience.clear_potion_bp
                && self.borderline_route == next.borderline_route
                && (self.borderline_route.is_none() || self.difficulty == next.difficulty)
                && self.id == next.id
                && self.dungeon == next.dungeon
                && self.maze == next.maze,
            "单人副本结算状态无效"
        );
        if self.borderline_route.is_some() {
            let mut expected = self.clone();
            expected.settled = true;
            expected.mark_checkpoint(next.checkpoint_at);
            ensure!(&expected == next, "异面边界结算前后原局不符");
        }
        Ok(())
    }

    pub fn finish_tutorial(&self, role: &mut Role) -> Result<()> {
        ensure!(self.loaded && self.cleared.is_some(), "职业教程尚未清场");
        role.complete_tutorial(self.dungeon)
    }
}

#[test]
fn new_run_checks_quest_objects_per_room_and_keeps_legacy_combat_keys() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":3,"town":38,"area":2,"rooms":[
        {"map":100,"cell":[0,0],"monsters":[{"ordinal":0,"template":1122,"level":3}]},
        {"map":101,"cell":[1,0],"monsters":[{"ordinal":0,"template":1123,"level":3,"boss":true}]}]}"#,
        &resources::items::ItemCatalog::default(),
    )?;
    let mut old = Run::new(13098, 1, &dungeon);
    assert_eq!(old.keys(), &[13099]);
    std::sync::Arc::make_mut(&mut dungeon.rooms[1]).quest_scene_dummy = Some(13099);
    assert!(!Run::conflicts_with_quest_object(old.id, &dungeon));
    assert!(Run::conflicts_with_quest_object(13098 - 32, &dungeon));
    std::sync::Arc::make_mut(&mut dungeon.rooms[0]).quest_scene_dummy = Some(13099);
    assert!(Run::conflicts_with_quest_object(old.id, &dungeon));
    assert!(!Run::conflicts_with_quest_object(old.id + 1, &dungeon));
    old.resume(&dungeon, 2)?;
    old.confirm_loaded();
    assert_eq!(old.keys(), &[13099]);
    assert!(!old.can_acknowledge_quest_object(&dungeon.rooms[0], 13099));
    assert!(old.kill(&dungeon, 13099, 3, true, false)?.is_some());
    Ok(())
}

#[test]
fn solo_revival_deadline_and_repeat_settlement_follow_run_state() -> Result<()> {
    let mut dungeon = SoloDungeon::parse(
        br#"{"id":3,"town":38,"area":2,"rooms":[{"map":76126,"cell":[0,0],
        "monsters":[{"ordinal":1,"template":1122,"level":3,"boss":true}]}]}"#,
        &resources::items::ItemCatalog::parse(b"[]")?,
    )?;
    let mut run = Run::start(12, 1, &dungeon, 0)?;
    assert!(run.die().is_err());
    assert!(run.confirm_loaded());
    assert!(!run.confirm_loaded());
    assert!(run.die()?);
    assert!(!run.die()?);
    let end = run.revival_deadline(&dungeon, 2);
    assert_eq!(end, Some(13));
    assert!(run.revive(&dungeon, 13, end).is_err());
    assert!(run.dead);
    run.revive(&dungeon, 12, end)?;
    assert!(run.revive(&dungeon, 12, end).is_err());
    assert!(run.settle(&dungeon).is_err());
    let key = run.keys()[0];
    run.kill(&dungeon, key, 15, true, false)?;
    let cleared = run.clone();
    assert!(!run.settled_in_last_room(&dungeon));
    assert_eq!(run.settle(&dungeon)?, 15);
    assert!(run.settled_in_last_room(&dungeon));
    let mut resumed = run.clone();
    resumed.resume(&dungeon, 17)?;
    assert!(!resumed.loaded && resumed.settled_in_last_room(&dungeon));
    resumed.dead = true;
    assert!(!resumed.settled_in_last_room(&dungeon));
    resumed.dead = false;
    resumed.killed.clear();
    assert!(!resumed.settled_in_last_room(&dungeon));
    cleared.require_new_settlement(&run)?;
    assert_eq!(run.settle(&dungeon)?, 15);
    assert!(run.require_new_settlement(&run).is_err());
    assert!(run.die().is_err());
    dungeon.tutorial = Some(resources::TownSpawn {
        town: 38,
        area: 2,
        x: 0,
        y: 0,
    });
    let mut tutorial = Run::start(13, 1, &dungeon, 0)?;
    tutorial.confirm_loaded();
    assert!(tutorial.die()?);
    assert_eq!(tutorial.revival_deadline(&dungeon, 2), None);
    tutorial.revive(&dungeon, 20, None)?;
    let key = tutorial.keys()[0];
    tutorial.kill(&dungeon, key, 21, true, false)?;
    assert!(tutorial.settle(&dungeon).is_err());
    Ok(())
}

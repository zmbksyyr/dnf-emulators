use super::*;

#[test]
fn free_fixed_awakening_rank_respects_branch_and_price() -> Result<()> {
    let mut catalog: Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json"))?;
    let mut role = Role::new_character(&catalog, "Hunter".into(), 16, 3)?;
    role.level = 100;
    let balance = role.points(&catalog)?;
    let rank = |r: &Role, id| r.skills.iter().find(|s| s.id == id).map(|s| (s.floor, s.level));
    role.refresh(&catalog, false)?;
    assert_eq!(rank(&role, 95), None);
    role.set_awakening(&catalog, 1)?;
    assert_eq!(rank(&role, 95), Some((11, 11)));
    assert_eq!(rank(&role, 94), Some((1, 1)));
    assert_eq!(rank(&role, 57), None);
    assert_eq!(role.points(&catalog)?, balance);
    let mut missing = role.clone();
    missing.skills.retain(|row| row.id != 95);
    assert!(missing.learn(&catalog, &[(95, 2)]).is_err());
    assert_eq!(rank(&missing, 95), None);

    role.set_awakening(&catalog, 0)?;
    assert_eq!(rank(&role, 95), None);
    catalog.jobs.get_mut(&16).unwrap().skills.get_mut(&95).unwrap().max = 3;
    role.set_awakening(&catalog, 1)?;
    assert_eq!(rank(&role, 95), Some((3, 3)));
    role.set_awakening(&catalog, 0)?;
    catalog.jobs.get_mut(&16).unwrap().skills.get_mut(&95).unwrap().prices = vec![0, 10];
    role.set_awakening(&catalog, 1)?;
    assert_eq!(rank(&role, 95), Some((1, 1)));
    assert_eq!(role.points(&catalog)?, balance);
    Ok(())
}

#[test]
fn first_job_grants_replace_paid_ranks() -> Result<()> {
    let catalog: Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json"))?;
    // 技能 25 已学到当前等级上限，技能 65 还有提升余量，两者都只覆盖首级。
    for (level, id, rank) in [(5, 25, 1u8), (8, 25, 2), (14, 65, 2)] {
        let mut role = Role::new_character(&catalog, "Sword".into(), 0, 0)?;
        role.level = level;
        let (sp, tp) = role.points(&catalog)?;
        role.learn(&catalog, &[(id, i16::from(rank))])?;
        let slot = role.skills.iter().find(|r| r.id == id).unwrap().slot;
        role.bind(&catalog, slot.try_into()?, 13)?;
        assert_eq!(role.points(&catalog)?, (sp - 15 * u16::from(rank), tp));

        role.choose_first_job(&catalog, 1)?;
        let skill = role.skills.iter().find(|r| r.id == id).unwrap();
        assert_eq!((skill.floor, skill.level, skill.slot), (1, rank, 13));
        assert_eq!(role.points(&catalog)?, (sp - 15 * u16::from(rank - 1), tp));
        if rank == 2 {
            role.learn(&catalog, &[(id, -1)])?;
        } else {
            assert!(role.clone().learn(&catalog, &[(id, 1)]).is_err());
        }
        assert_eq!(role.points(&catalog)?, (sp, tp));
        assert!(role.learn(&catalog, &[(id, -1)]).is_err());
    }
    Ok(())
}

#[test]
fn second_awakening_grant_preserves_passive_slot() -> Result<()> {
    let catalog: Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json"))?;
    for (level, rank) in [(75, 1u8), (78, 2)] {
        let mut role = Role::new_character(&catalog, "Muse".into(), 16, 1)?;
        role.level = level;
        role.set_awakening(&catalog, 1)?;
        let (sp, tp) = role.points(&catalog)?;
        role.learn(&catalog, &[(61, i16::from(rank)), (210, 1)])?;
        let slot = role.skills.iter().find(|r| r.id == 61).unwrap().slot;
        role.bind(&catalog, slot.try_into()?, 130)?;
        assert_eq!(role.points(&catalog)?, (sp - 80 * u16::from(rank), tp - 1));

        role.set_awakening(&catalog, 2)?;
        let skill = role.skills.iter().find(|r| r.id == 61).unwrap();
        assert_eq!((skill.floor, skill.level, skill.slot), (1, rank, 130));
        assert!(role.clone().bind(&catalog, 130, 0).is_err());
        let balance = (sp - 80 * u16::from(rank - 1), tp - 1);
        assert_eq!(role.points(&catalog)?, balance);

        // 回退只撤销赠予，超出赠予的已购等级仍占原槽，不重复扣点。
        role.set_awakening(&catalog, 1)?;
        let skill = role.skills.iter().find(|r| r.id == 61);
        assert_eq!(
            skill.map(|r| (r.floor, r.level, r.slot)),
            (rank == 2).then_some((0, 1, 130))
        );
        assert_eq!(role.points(&catalog)?, balance);
        role.learn(&catalog, &[(210, -1)])?;
        assert_eq!(role.points(&catalog)?, (balance.0, tp));
    }
    Ok(())
}

fn hunter() -> Result<(Catalog, Role)> {
    let mut catalog: Catalog =
        serde_json::from_slice(include_bytes!("../../../../resources/catalog.json"))?;
    let skills = &mut catalog.jobs.get_mut(&16).unwrap().skills;
    for id in [94, 98, 101] {
        skills.get_mut(&id).unwrap().discount_quest = Some(22619);
    }
    let mut role = Role::new_character(&catalog, "Hunter".into(), 16, 3)?;
    role.level = 100;
    role.edit(&catalog, 2, 1000, 20)?;
    Ok((catalog, role))
}

#[test]
fn reset_skills_refunds_purchases_and_preserves_granted_slots() -> Result<()> {
    let (catalog, mut role) = hunter()?;
    role.claimed_milestones.push(quest_progress_id(22619));
    role.set_awakening(&catalog, 3)?;
    let slot = role.skills.iter().find(|s| s.id == 101).unwrap().slot;
    role.bind(&catalog, slot.try_into()?, 25)?;
    let grants = role.skills.clone();
    let bonus = (role.bonus_sp, role.bonus_tp);
    role.learn(&catalog, &[(98, 1), (82, 1), (210, 1)])?;
    assert_eq!(role.points(&catalog)?, (905, 19));

    for _ in 0..2 {
        role.reset_skills(&catalog)?;
        assert_eq!(role.skills, grants);
        assert_eq!((role.bonus_sp, role.bonus_tp), bonus);
        assert_eq!(role.points(&catalog)?, (1000, 20));
    }
    role.learn(&catalog, &[(98, 1)])?;
    assert_eq!(role.points(&catalog)?, (955, 20));
    Ok(())
}

#[test]
fn reset_skills_keeps_legacy_free_ranks_without_extending_them() -> Result<()> {
    let (catalog, mut role) = hunter()?;
    role.claimed_milestones.push(quest_progress_id(22619));
    role.set_awakening(&catalog, 3)?;
    let granted = role.skills.iter().find(|s| s.id == 101).unwrap().clone();
    assert_eq!((granted.floor, granted.level), (4, 4));
    role.claimed_milestones.clear();
    role.level = 110;
    role.learn(&catalog, &[(101, 1)])?;
    role.reset_skills(&catalog)?;
    assert!(role.skills.contains(&granted));
    assert!(role.claimed_milestones.is_empty());
    Ok(())
}

#[test]
fn free_ranks_replace_overlapping_purchases_and_refund_only_the_paid_remainder() -> Result<()> {
    let (mut catalog, mut role) = hunter()?;
    // 合成首级全免、后续每级仍付 60 SP，检查已买级数与赠予下限部分重合。
    let skills = &mut catalog.jobs.get_mut(&16).unwrap().skills;
    skills.get_mut(&101).unwrap().discounts = vec![200, 40];
    role.learn(&catalog, &[(101, 2)])?;
    let slot = role.skills.iter().find(|row| row.id == 101).unwrap().slot;
    assert_eq!(role.points(&catalog)?, (700, 20));
    role.claimed_milestones = vec![quest_progress_id(22619)];
    role.set_awakening(&catalog, 3)?;
    let skill = role.skills.iter().find(|row| row.id == 101).unwrap();
    assert_eq!((skill.floor, skill.level, skill.slot), (1, 2, slot));
    assert_eq!(role.points(&catalog)?, (940, 20));
    role.learn(&catalog, &[(101, -1)])?;
    assert_eq!(role.points(&catalog)?, (1000, 20));
    assert!(role.learn(&catalog, &[(101, -1)]).is_err());
    Ok(())
}

#[test]
fn old_grants_without_history_survive_refresh_but_do_not_extend_to_new_ranks() -> Result<()> {
    let (catalog, mut role) = hunter()?;
    role.claimed_milestones = vec![quest_progress_id(22619)];
    role.set_awakening(&catalog, 3)?;
    let skill = role.skills.iter().find(|row| row.id == 101).unwrap().clone();
    assert_eq!((skill.floor, skill.level), (4, 4));
    let state = serde_json::to_value(&role)?;
    assert!(state.get("claimed_milestones").is_none());
    let mut restored: Role = serde_json::from_value(state)?;
    restored.level = 110;
    restored.refresh(&catalog, false)?;
    assert!(restored.skills.contains(&skill));
    restored.edit(&catalog, 3, 1000, 20)?;
    assert!(restored.skills.contains(&skill));
    restored.learn(&catalog, &[(101, 1), (98, 1)])?;
    assert_eq!(restored.points(&catalog)?, (820, 20));
    restored.learn(&catalog, &[(101, -1), (98, -1)])?;
    assert_eq!(restored.points(&catalog)?, (1000, 20));
    restored.set_awakening(&catalog, 2)?;
    assert!(!restored.skills.iter().any(|row| row.id == 101));
    Ok(())
}

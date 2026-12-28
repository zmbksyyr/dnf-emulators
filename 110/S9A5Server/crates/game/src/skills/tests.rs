use super::*;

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

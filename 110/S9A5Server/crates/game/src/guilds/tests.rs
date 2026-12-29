use super::*;

fn create() -> Result<Guild> {
    Guild::create(37, "星河".into(), 11)
}

#[test]
fn membership_and_authority_follow_master_transfers() -> Result<()> {
    let mut guild = create()?;
    let first = guild.invite(11, 1, 22, 100, 30, 3)?;
    let second = guild.invite(11, 2, 33, 100, 30, 3)?;
    guild.accept(22, 3, first, 101, 3)?;
    let before = guild.clone();
    assert!(guild.transfer(22, 4, 11).is_err());
    assert!(guild.transfer(11, 4, 11).is_err());
    assert!(guild.transfer(11, 4, 33).is_err());
    assert!(guild.leave(11, 4).is_err());
    assert!(guild.remove(11, 4, 11).is_err());
    assert!(guild.remove(22, 4, 11).is_err());
    assert!(guild.invite(22, 4, 44, 102, 30, 3).is_err());
    assert_eq!(guild, before);

    guild.transfer(11, 4, 22)?;
    assert_eq!(guild.state().members, BTreeSet::from([11, 22]));
    assert_eq!(guild.state().master, 22);
    assert!(guild.state().invitations.is_empty());
    assert!(guild.invite(11, 5, 33, 102, 30, 3).is_err());
    assert!(guild.remove(11, 5, 22).is_err());
    guild.transfer(22, 5, 11)?;
    // 同一会长再次上任，旧授权和旧版本仍然失效。
    assert!(guild.remove(11, 4, 22).is_err());
    let fresh = guild.invite(11, 6, 33, 100, 30, 3)?;
    assert!(guild.accept(33, 7, second, 103, 3).is_err());
    guild.accept(33, 7, fresh, 103, 3)?;
    assert!(guild.remove(22, 8, 33).is_err());
    guild.remove(11, 8, 33)?;
    assert!(guild.remove(11, 9, 33).is_err());
    assert!(guild.accept(33, 9, fresh, 104, 3).is_err());
    guild.leave(22, 9)?;
    assert!(guild.leave(22, 10).is_err());
    assert_eq!(guild.state().members, BTreeSet::from([11]));
    Ok(())
}

#[test]
fn invitations_recheck_identity_time_and_capacity() -> Result<()> {
    let mut guild = create()?;
    assert!(guild.invite(11, 1, 0, 100, 10, 2).is_err());
    assert!(guild.invite(11, 1, 11, 100, 10, 2).is_err());
    assert!(guild.invite(11, 1, 22, 100, 10, 1).is_err());
    let first = guild.invite(11, 1, 22, 100, 10, 2)?;
    assert_eq!(first, guild.invite(11, 2, 22, 101, 20, 2)?);
    let next = guild.invite(11, 2, 33, 101, 30, 2)?;
    let mut guild: Guild = serde_json::from_slice(&serde_json::to_vec(&guild)?)?;
    let before = guild.clone();
    assert!(guild.accept(33, 3, first, 101, 2).is_err());
    assert!(guild.accept(22, 3, first, 99, 2).is_err());
    assert!(guild.accept(22, 3, first, 110, 2).is_err());
    assert!(guild.accept(22, 2, first, 102, 2).is_err());
    let foreign = Invitation { guild: 38, ..first };
    assert!(guild.accept(22, 3, foreign, 102, 2).is_err());
    assert_eq!(guild, before);
    guild.accept(22, 3, first, 109, 2)?;
    assert!(guild.accept(22, 4, first, 109, 2).is_err());
    assert!(guild.accept(33, 4, next, 110, 2).is_err());
    guild.leave(22, 4)?;
    guild.accept(33, 5, next, 111, 2)?;
    assert_eq!(guild.state().members, BTreeSet::from([11, 33]));
    Ok(())
}

#[test]
fn declined_withdrawn_and_reissued_invitations_do_not_replay() -> Result<()> {
    let mut guild = create()?;
    let old = guild.invite(11, 1, 22, 100, 10, 2)?;
    let current = guild.invite(11, 2, 22, 110, 10, 2)?;
    assert!(guild.cancel(11, 3, old, 110).is_err());
    assert!(guild.cancel(33, 3, current, 110).is_err());
    guild.cancel(22, 3, current, 110)?;
    let new = guild.invite(11, 4, 22, 110, 10, 2)?;
    assert!(guild.accept(22, 5, current, 111, 2).is_err());
    guild.cancel(11, 5, new, 111)?;
    assert!(guild.accept(22, 6, new, 112, 2).is_err());
    assert!(guild.cancel(11, 6, new, 112).is_err());
    assert_eq!(guild.state().revision, 6);
    Ok(())
}

#[test]
fn invalid_state_and_overflow_never_partially_apply() -> Result<()> {
    assert!(Guild::create(0, "星河".into(), 11).is_err());
    assert!(Guild::create(37, " ".into(), 11).is_err());
    assert!(Guild::create(37, "星河".into(), 0).is_err());
    let mut guild = create()?;
    let invite = guild.invite(11, 1, 22, 100, 10, 3)?;
    let before = guild.clone();
    assert!(guild.invite(11, 2, 22, 110, 0, 3).is_err());
    assert!(guild.invite(11, 2, 22, u64::MAX, 1, 3).is_err());
    assert_eq!(guild, before);

    let mut invalid = guild.state().clone();
    invalid.members.insert(22);
    assert!(serde_json::from_slice::<Guild>(&serde_json::to_vec(&invalid)?).is_err());
    let mut invalid = guild.state().clone();
    invalid.master = 33;
    assert!(Guild::try_from(invalid).is_err());
    let mut invalid = guild.state().clone();
    invalid.invitations.get_mut(&22).unwrap().expires_at = 100;
    assert!(Guild::try_from(invalid).is_err());

    let mut exhausted = guild.state().clone();
    exhausted.revision = u64::MAX;
    let mut guild = Guild::try_from(exhausted)?;
    let before = guild.clone();
    assert!(guild.accept(22, u64::MAX, invite, 101, 3).is_err());
    assert!(guild.cancel(11, u64::MAX, invite, 101).is_err());
    assert_eq!(guild, before);
    Ok(())
}

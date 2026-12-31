use super::*;

fn skill(script: &str) -> Result<Skill> {
    struct Source<'a>(&'a str);
    impl ScriptSource for Source<'_> {
        fn text(&mut self, path: &str) -> Result<String> {
            Ok(match path {
                "test.lst" => "7 `test.skl`",
                "skill/test.skl" => self.0,
                _ => anyhow::bail!("未知测试路径 {path}"),
            }
            .into())
        }

        fn command_symbol(&self, _: i32) -> Option<String> {
            None
        }
    }
    load(&mut Source(script), "test.lst")?
        .remove(&7)
        .context("缺少测试技能")
}

#[test]
fn skill_command_customizing_preserves_native_permission_without_default_keys() -> Result<()> {
    let enabled = skill("[type]\n`[active]`\n[command customizing]\n1")?;
    assert!(enabled.command.is_empty() && enabled.can_customize_command());
    let restored: Skill = rmp_serde::from_slice(&rmp_serde::to_vec_named(&enabled)?)?;
    assert!(restored.can_customize_command());
    for script in ["[command customizing]\n0", "[type]\n`[passive]`", "[feature skill type]\n1"] {
        assert!(!skill(script)?.can_customize_command());
    }
    let mut legacy = serde_json::to_value(enabled)?;
    legacy.as_object_mut().unwrap().remove("command_customizing");
    let old: Skill = serde_json::from_value(legacy)?;
    assert!(!old.can_customize_command());
    for keys in [&[][..], &[4], &[8], &[0, 9, 3, 12, 6]] {
        assert!(valid_command_keys(keys));
    }
    for keys in [&[5][..], &[6], &[1, 1], &[4, 4], &[7, 8], &[0, 0, 0, 0, 0, 4]] {
        assert!(!valid_command_keys(keys));
    }
    Ok(())
}

#[test]
fn sp_discount_separates_quest_from_rank_amounts() -> Result<()> {
    let definition = skill(
        "[pvp]\n[sp discount quest]\n19 50\n[/pvp]\n\
         [purchase cost]\n80 40\n[sp discount quest]\n42 80 15",
    )?;
    assert_eq!(definition.discount_quest, Some(42));
    assert_eq!(definition.discounts, [80, 15]);
    assert_eq!(definition.price(1, false)?, 80);
    assert_eq!(definition.price(1, true)?, 0);
    assert_eq!(definition.price(2, true)?, 25);
    assert_eq!(definition.price(3, true)?, 25);
    assert!(definition.price(0, true).is_err());

    let cache = rmp_serde::to_vec_named(&definition)?;
    let restored: Skill = rmp_serde::from_slice(&cache)?;
    assert_eq!(restored.discount_quest, Some(42));
    assert_eq!(restored.discounts, [80, 15]);
    Ok(())
}

#[test]
fn sp_discount_preserves_legacy_amounts_and_never_reduces_tp() -> Result<()> {
    let plain = skill("[purchase cost]\n30")?;
    assert_eq!(plain.discount_quest, None);
    assert!(plain.discounts.is_empty());
    assert_eq!(plain.price(1, true)?, 30);
    let mut old = serde_json::to_value(&plain)?;
    assert!(old.get("discount_quest").is_none());
    old["discounts"] = serde_json::json!([5]);
    let restored: Skill = serde_json::from_value(old)?;
    assert_eq!(restored.discount_quest, None);
    assert_eq!(restored.discounts, [5]);

    let tp =
        skill("[feature skill type]\n1\n[special purchase cost]\n2\n[sp discount quest]\n42 2")?;
    assert_eq!(tp.price(1, true)?, 2);
    Ok(())
}

#[test]
fn sp_discount_counts_identical_repeated_sections_once() -> Result<()> {
    let definition = skill(
        "[purchase cost]\n80\n[sp discount quest]\n42 35\n[sp discount quest]\n42\t35",
    )?;
    assert_eq!(definition.discount_quest, Some(42));
    assert_eq!(definition.price(1, true)?, 45);
    Ok(())
}

#[test]
fn sp_discount_rejects_invalid_or_ambiguous_fields() {
    for fields in [
        "",
        "42",
        "0 15",
        "40000 15",
        "invalid 42 15",
        "42 -1",
        "42 broken 5",
        "42 15\n[sp discount quest]\n43 15",
    ] {
        assert!(
            skill(&format!("[sp discount quest]\n{fields}")).is_err(),
            "{fields}"
        );
    }
}

#[test]
fn offer_skill_guide_requires_one_empty_ordinary_marker() -> Result<()> {
    let plain = skill("[type]\n`[active]`\n[offer skill guide]\n[required level]\n20")?;
    assert!(plain.offer_skill_guide);
    let restored: Skill = rmp_serde::from_slice(&rmp_serde::to_vec_named(&plain)?)?;
    assert!(restored.offer_skill_guide);
    let mut old = serde_json::to_value(&plain)?;
    old.as_object_mut().unwrap().remove("offer_skill_guide");
    let restored: Skill = rmp_serde::from_slice(&rmp_serde::to_vec_named(&old)?)?;
    assert!(!restored.offer_skill_guide);
    for script in [
        "[type]\n`[active]`",
        "[offer skill guide]\n1",
        "[offer skill guide]\n[offer skill guide]",
        "[pvp]\n[offer skill guide]\n[/pvp]",
    ] {
        assert!(!skill(script)?.offer_skill_guide);
    }
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本版原始 PVF"]
fn v50_offer_skill_guide_matches_native_muse_skills() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = crate::pvf::Archive::open(&path)?;
    let list = archive.read_list("skill/skilllist.lst")?;
    let skills = load(&mut archive, &resource_path("skill", &list[&16]))?;
    assert_eq!(skills.values().filter(|skill| skill.offer_skill_guide)
        .map(|skill| skill.id).collect::<Vec<_>>(), [45, 54, 77]);
    for (id, level) in [(45, 20), (54, 45)] {
        let skill = &skills[&id];
        assert!(skill.offer_skill_guide && !skill.passive && !skill.tp);
        assert_eq!(skill.required, level);
        assert!(skill.limit(1, 0) > 0 && skill.limit(2, 0) == 0);
    }
    assert_eq!(skills[&77].limit(1, 0), 0);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn native_archer_sp_discounts_follow_each_branch() -> Result<()> {
    let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
    let mut archive = crate::pvf::Archive::open(&path)?;
    archive.prepare_index();
    let list = archive.read_list("skill/skilllist.lst")?;
    let skills = load(&mut archive, &resource_path("skill", &list[&16]))?;
    for (quest, first, second, active) in [
        (22468, 56, 61, 65),
        (22472, 23, 27, 30),
        (22619, 94, 98, 101),
        (22623, 126, 130, 133),
    ] {
        for (id, amounts) in [
            (first, &[15][..]),
            (second, &[35][..]),
            (active, &[200, 100][..]),
        ] {
            assert_eq!(skills[&id].discount_quest, Some(quest));
            assert_eq!(skills[&id].discounts, amounts);
        }
    }
    assert_eq!(skills[&82].discount_quest, None);
    Ok(())
}

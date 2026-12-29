use super::Run;
use anyhow::Result;
use resources::dungeons::{FatigueRule, SoloDungeon};

/// 仅表示疲劳这一项的判断结果，不代表副本已获准进入，也不改动余额。
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum FatigueCheck {
    Unknown,
    NotRequired,
    Insufficient,
    Sufficient,
}

/// first_paid 必须来自玩法对应的首入记录。未核实为 None，确认尚未支付才是 Some(false)。
pub fn check_fatigue(
    dungeon: &SoloDungeon,
    saved: Option<&Run>,
    remaining: Option<u16>,
    first_paid: Option<bool>,
) -> Result<FatigueCheck> {
    use FatigueCheck::*;
    if let Some(run) = saved {
        run.validate_route(dungeon)?;
        return Ok(NotRequired);
    }
    let threshold = match dungeon.fatigue {
        FatigueRule::Unknown | FatigueRule::PerRoom(0) => return Ok(Unknown),
        FatigueRule::Exempt => return Ok(NotRequired),
        FatigueRule::Minimum(minimum)
        | FatigueRule::Start {
            minimum: Some(minimum),
            ..
        } => minimum,
        FatigueRule::FirstEntry(_) if first_paid.is_none() => return Ok(Unknown),
        FatigueRule::FirstEntry(_) if first_paid == Some(true) => return Ok(NotRequired),
        FatigueRule::PerRoom(cost)
        | FatigueRule::FirstEntry(cost)
        | FatigueRule::Start {
            minimum: None,
            cost,
        } => {
            // 只有费用，没有最低值时，尚不能确定余额不足全额能否入场。
            return Ok(match remaining {
                Some(0) => Insufficient,
                Some(value) if value >= cost => Sufficient,
                _ => Unknown,
            });
        }
    };
    Ok(match remaining {
        Some(value) if value >= threshold => Sufficient,
        Some(_) => Insufficient,
        None => Unknown,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use FatigueCheck::*;
    use resources::items::ItemCatalog;

    fn route() -> Result<SoloDungeon> {
        SoloDungeon::parse(
            br#"{"id":9,"town":38,"area":2,"rooms":[{"map":992,"cell":[0,0],
            "monsters":[{"ordinal":1,"template":995,"level":12,"boss":true}]}]}"#,
            &ItemCatalog::parse(b"[]")?,
        )
    }

    #[test]
    fn solo_fatigue_minimum_is_separate_from_start_cost() -> Result<()> {
        let mut dungeon = route()?;
        assert_eq!(check_fatigue(&dungeon, None, Some(0), None)?, Unknown);
        dungeon.fatigue = FatigueRule::Exempt;
        assert_eq!(check_fatigue(&dungeon, None, None, None)?, NotRequired);
        dungeon.fatigue = FatigueRule::Start {
            minimum: Some(1),
            cost: 6,
        };
        assert_eq!(check_fatigue(&dungeon, None, None, None)?, Unknown);
        assert_eq!(
            check_fatigue(&dungeon, None, Some(0), Some(true))?,
            Insufficient
        );
        assert_eq!(check_fatigue(&dungeon, None, Some(1), None)?, Sufficient);
        dungeon.fatigue = FatigueRule::Minimum(5);
        assert_eq!(check_fatigue(&dungeon, None, Some(4), None)?, Insufficient);
        assert_eq!(check_fatigue(&dungeon, None, Some(5), None)?, Sufficient);
        Ok(())
    }

    #[test]
    fn solo_fatigue_per_room_checks_entry_once() -> Result<()> {
        let mut dungeon = route()?;
        dungeon.fatigue = FatigueRule::PerRoom(1);
        assert_eq!(check_fatigue(&dungeon, None, None, None)?, Unknown);
        assert_eq!(
            check_fatigue(&dungeon, None, Some(0), Some(true))?,
            Insufficient
        );
        assert_eq!(check_fatigue(&dungeon, None, Some(1), None)?, Sufficient);
        let run = Run::start(1, 10, &dungeon, 0)?;
        assert_eq!(
            check_fatigue(&dungeon, Some(&run), Some(0), None)?,
            NotRequired
        );
        Ok(())
    }

    #[test]
    fn solo_fatigue_first_charge_needs_evidence_and_resume_needs_matching_run() -> Result<()> {
        let mut dungeon = route()?;
        dungeon.fatigue = FatigueRule::FirstEntry(30);
        assert_eq!(check_fatigue(&dungeon, None, Some(30), None)?, Unknown);
        assert_eq!(check_fatigue(&dungeon, None, Some(0), None)?, Unknown);
        assert_eq!(check_fatigue(&dungeon, None, None, Some(false))?, Unknown);
        assert_eq!(
            check_fatigue(&dungeon, None, None, Some(true))?,
            NotRequired
        );
        assert_eq!(
            check_fatigue(&dungeon, None, Some(0), Some(false))?,
            Insufficient
        );
        assert_eq!(
            check_fatigue(&dungeon, None, Some(29), Some(false))?,
            Unknown
        );
        assert_eq!(
            check_fatigue(&dungeon, None, Some(30), Some(false))?,
            Sufficient
        );
        assert_eq!(
            check_fatigue(&dungeon, None, Some(0), Some(true))?,
            NotRequired
        );
        let saved = Run::start(1, 10, &dungeon, 0)?;
        assert_eq!(
            check_fatigue(&dungeon, Some(&saved), Some(0), None)?,
            NotRequired
        );
        dungeon.maze += 1;
        assert!(check_fatigue(&dungeon, Some(&saved), Some(30), Some(true)).is_err());
        Ok(())
    }
}

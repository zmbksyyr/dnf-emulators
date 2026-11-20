// Enhancement (reinforcement, 凯丽强化) + amplification (增幅)
// rules, S4 only.
//
// *** ALL RATES AND COSTS HERE ARE PLACEHOLDERS. ***
// No PVF reinforce/amplify data is read yet (no reinforce table
// reader exists in this codebase), so the success rates, gold costs
// and failure rules below are first-principles stand-ins in the
// shape of the real system: rate falls as the target level rises,
// the fee rises with the target level, a failed attempt below +7
// keeps its level, a failed attempt at +7 or above drops one level,
// and a failed attempt targeting +11 or above shatters the item.
// Amplification is a parallel track to reinforcement (same item
// cannot be both reinforced and amplified), with lower success
// rates; its material cost (Contradiction Crystals, 矛盾的结晶体)
// is NOT charged yet -- there is no material-consumption path in
// this step, only gold. The numbers must be calibrated from the PVF
// reinforce/amplify tables before a real S4 client test is treated
// as authoritative -- do NOT present them as measured fact.
//
// Scope (this step): reinforcement +1..+15 (failure at target
// +11..+15 breaks the item) + amplification +1..+10. Amplification
// failure drops a level at +7 or above and never breaks in this
// range (amplify caps at +10 here); the real amplify break rules
// above +10 and the red-letter (红字) attribute granted by
// amplification are later steps, as is cmd 562 instant reinforce
// (no body layout is defined for it anywhere -- see
// EnhancementPackets).
//
// The success roll is deterministic (same precedent as DropTable:
// a Knuth-style hash of character + item + target level + attempt
// number), so tests are stable. A real random roll belongs here once
// the rates are calibrated from PVF data.

namespace DnfServer.Game.Items;

public static class Enhancement
{
    // Highest reinforcement level this step supports (+1..+15).
    public const int MaxLevel = 15;

    // A failed attempt whose TARGET level is at least this high
    // shatters the item (the item is removed from the character).
    public const int BreaksAt = 11;

    // A failed attempt drops one level only when the current level is
    // at least this high; below it the level is kept on failure.
    public const int DropLevelAt = 7;

    // Placeholder success rates by TARGET level (percent), +1..+15.
    // +1 is always 100% (a new player must never fail the first try);
    // +10 is 50% (the step-1 brief's example); +11..+15 keep falling
    // 5 points per level. Calibrate from PVF.
    public static int SuccessRate(int targetLevel) => targetLevel switch
    {
        1 => 100,
        2 => 95,
        3 => 90,
        4 => 85,
        5 => 80,
        6 => 75,
        7 => 70,
        8 => 65,
        9 => 60,
        10 => 50,
        11 => 45,
        12 => 40,
        13 => 35,
        14 => 30,
        15 => 25,
        _ => 0,
    };

    // Placeholder gold fee per attempt by TARGET level: 100 * target.
    // (+1 costs 100, +15 costs 1500.) Calibrate from PVF.
    public static uint GoldCost(int targetLevel) =>
        targetLevel < 1 || targetLevel > MaxLevel ? 0 : 100u * (uint)targetLevel;

    // True when a failed attempt at this CURRENT level drops one
    // level (current >= +7); below +7 the level is kept on failure.
    public static bool FailDropsLevel(int currentLevel) => currentLevel >= DropLevelAt;

    // True when a failed attempt targeting this level shatters the
    // item instead of dropping a level (target >= +11). The fee is
    // still charged on the breaking attempt.
    public static bool FailBreaksItem(int targetLevel) => targetLevel >= BreaksAt;

    // Deterministic success roll for one attempt. `attempt` is the
    // 1-based attempt number for this (character, item, target
    // level) -- every attempt, success or failure, consumes a new
    // attempt number, so retrying re-rolls. Returns true when the
    // attempt succeeds. The hash mirrors DropTable's approach so the
    // outcome can be predicted by a test client that replays it.
    // NOTE: the attempt term MUST spread across all 32 bits (Knuth
    // multiplier): the first version used `attempt * 97`, which only
    // touches the low 16 bits, so the top byte -- the byte the roll
    // actually reads -- never changed with the attempt number and a
    // failed target could never succeed on retry. That was fixed
    // when +11..+15 landed (step 2).
    public static bool RollSuccess(int characterId, uint itemId, int targetLevel, int attempt)
    {
        int rate = SuccessRate(targetLevel);
        if (rate >= 100)
            return true;
        if (rate <= 0)
            return false;
        uint hash = (uint)characterId * 2654435761u
            ^ itemId * 40503u
            ^ (uint)targetLevel * 65599u
            ^ (uint)attempt * 2654435761u;
        int roll = (int)((hash >> 24) & 0xFF); // 0..255
        return roll < rate * 256 / 100;
    }

    // ---- Amplification (增幅) ----
    // A parallel track to reinforcement: an item is either
    // reinforced or amplified, never both (enforced by the service).
    // Same failure shape as reinforcement (drop a level at +7 or
    // above, keep below), but lower success rates and a higher gold
    // fee. No breaking in this range: amplification caps at +10
    // here, and the real amplify break rules above +10 are a later
    // step. The material cost (Contradiction Crystals) is NOT
    // charged yet -- no material-consumption path exists in this
    // step. The red-letter (红字) attribute amplification grants is
    // NOT applied yet -- later step.

    // Highest amplification level this step supports (+1..+10).
    public const int AmplifyMaxLevel = 10;

    // Placeholder amplification success rates by TARGET level
    // (percent), +1..+10 -- lower than reinforcement at every level.
    // Calibrate from PVF.
    public static int AmplifySuccessRate(int targetLevel) => targetLevel switch
    {
        1 => 90,
        2 => 85,
        3 => 80,
        4 => 75,
        5 => 70,
        6 => 60,
        7 => 50,
        8 => 40,
        9 => 30,
        10 => 20,
        _ => 0,
    };

    // Placeholder amplification gold fee per attempt by TARGET level:
    // 200 * target (double the reinforcement fee). Calibrate from
    // PVF. The Contradiction Crystal material cost is NOT included.
    public static uint AmplifyGoldCost(int targetLevel) =>
        targetLevel < 1 || targetLevel > AmplifyMaxLevel ? 0 : 200u * (uint)targetLevel;

    // Deterministic amplification roll. Same Knuth-hash shape as the
    // reinforcement roll but with a fixed salt mixed in, so an
    // amplify attempt on the same (character, item, target, attempt)
    // rolls differently from a reinforce attempt.
    public static bool RollAmplifySuccess(int characterId, uint itemId, int targetLevel, int attempt)
    {
        int rate = AmplifySuccessRate(targetLevel);
        if (rate >= 100)
            return true;
        if (rate <= 0)
            return false;
        uint hash = (uint)characterId * 2654435761u
            ^ itemId * 40503u
            ^ (uint)targetLevel * 65599u
            ^ (uint)attempt * 2654435761u
            ^ 0xA5A55A5Au;
        int roll = (int)((hash >> 24) & 0xFF); // 0..255
        return roll < rate * 256 / 100;
    }
}

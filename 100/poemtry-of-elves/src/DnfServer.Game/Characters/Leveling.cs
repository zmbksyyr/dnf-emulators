// Experience and leveling (S4 only).
//
// Placeholder curve, 待PVF校准 -- the numbers below are NOT the real
// DNF curve, they are the simplest working stand-ins so the gates
// that depend on level (quest 3150 at Lv.13, raid at Lv.80, abyss
// at Lv.100) can actually open in a test:
//   * ExpForLevel(n) = n * 100 (task brief's suggested formula).
//     CONSEQUENCE, stated plainly: the quest catalog carries real
//     observed rewards (quest 3150 gives 84656 exp), so under this
//     flat curve a single Lv.13+ quest turn-in jumps many levels
//     (84656 exp = ~28 levels at n*100). That is wrong for real
//     play and MUST be replaced by the PVF exp curve before any
//     real-client use; it only exists so leveling works at all now.
//   * MaxHp/MaxMp scale linearly from the verified Lv.1 base
//     (HP 1800 / MP 1400, game-24 subtype-1). Also placeholder.
//   * Kill exp: 88 / 22 are the only two real samples -- game-19-10
//     room 2, S2C noti 37 96B, exp u32 at [1:5] (send-0094: 88,
//     send-0101: 22), each following a DIE_MONSTER. Which monster
//     template paid which value cannot be told from the capture
//     (both sessions killed in the same room with the same 3
//     monsters), so the template mapping below is a GUESS and the
//     default 20 is arbitrary. Calibrate from PVF monster exp.
// Level never decreases: AddExp keeps max(stored level,
// exp-derived level), so a level set directly in the DB (tests
// bump characters to Lv.40 with exp 0) is kept until earned exp
// passes it. Level caps at 100 (S4 cap).

namespace DnfServer.Game.Characters;

public static class Leveling
{
    public const int MaxLevel = 100;

    // Verified Lv.1 base (game-24 subtype-1 stat89).
    public const uint BaseMaxHp = 1800;
    public const uint BaseMaxMp = 1400;

    // Exp needed to advance from `level` to `level + 1`.
    public static long ExpForLevel(int level) => (long)level * 100;

    // Total cumulative exp needed to REACH `level` (Lv.1 needs 0).
    // Sum_{n=1}^{level-1} n*100 = 50 * level * (level - 1).
    public static long TotalExpForLevel(int level)
    {
        if (level <= 1)
            return 0;
        long l = Math.Min(level, MaxLevel);
        return 50L * l * (l - 1);
    }

    // Level implied by a total exp, capped at MaxLevel, never below 1.
    // Inverts 50*L*(L-1) <= total: L = floor((1 + sqrt(1 + total/12.5)) / 2).
    public static int LevelForTotalExp(long totalExp)
    {
        if (totalExp <= 0)
            return 1;
        double l = (1.0 + Math.Sqrt(1.0 + totalExp / 12.5)) / 2.0;
        return Math.Clamp((int)Math.Floor(l), 1, MaxLevel);
    }

    // Max HP / MP at a level. Placeholder linear growth, 待PVF校准.
    public static uint MaxHp(int level) => BaseMaxHp + (uint)(Math.Max(level, 1) - 1) * 200;
    public static uint MaxMp(int level) => BaseMaxMp + (uint)(Math.Max(level, 1) - 1) * 100;

    // Raid Boss kill exp. Placeholder (the Boss template is 75025,
    // which would otherwise pay the 88 of ExpForKill); raid tuning
    // belongs to the raid line. 待PVF校准.
    public const long ExpForRaidBoss = 1000;

    // Exp for killing one monster of a template. Placeholder -- see
    // the header note: 88 / 22 are real capture samples, the
    // template mapping is a guess, the default is arbitrary.
    public static long ExpForKill(uint templateId) => templateId switch
    {
        75025 => 88,
        16700 => 22,
        16702 => 22,
        _ => 20,
    };
}

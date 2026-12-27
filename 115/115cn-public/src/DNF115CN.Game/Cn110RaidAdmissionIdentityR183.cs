using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Game.SpecialDungeons;

// R183 is deliberately independent of wall-clock calculation.  The PVF admission
// code remains the sole authority for week/day limits; this only freezes the
// calendar key and paid roster that were accepted by that transaction.
public static class Cn110RaidAdmissionIdentityR183
{
    public static string Modern(ModernRaidRun.Checkpoint state, string period)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Hash("modern", state.Id, state.RaidId, state.RulesHash,
            state.Difficulty, period, state.Members.Select(m => (m.Account, m.Character)));
    }

    public static string Legacy(RaidRun.Checkpoint state, string week, string day)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Hash("legacy", state.Id, state.RaidType, state.RulesHash,
            ((int)state.Mode).ToString(CultureInfo.InvariantCulture), week + "\n" + day,
            state.Members.Select(m => (m.Account, m.Character)));
    }

    public static void Verify(string? saved, string expected)
    {
        // Empty means a pre-R183 checkpoint.  It is accepted once and upgraded by
        // the next successful transaction; newly written checkpoints are strict.
        if (!string.IsNullOrEmpty(saved) && !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(saved), Encoding.ASCII.GetBytes(expected)))
            throw new InvalidOperationException("Raid admission calendar or paid roster changed");
    }

    private static string Hash(string kind, Guid run, int raid, string rules,
        string mode, string calendar, IEnumerable<(long Account, long Character)> members)
    {
        if (string.IsNullOrWhiteSpace(calendar) || string.IsNullOrWhiteSpace(rules))
            throw new InvalidOperationException("Raid admission identity is missing calendar or rules");
        var roster = string.Join("\n", members.OrderBy(m => m.Character).ThenBy(m => m.Account)
            .Select(m => $"{m.Account.ToString(CultureInfo.InvariantCulture)}:{m.Character.ToString(CultureInfo.InvariantCulture)}"));
        var canonical = string.Join("\n", kind, run.ToString("N"),
            raid.ToString(CultureInfo.InvariantCulture), rules, mode, calendar, roster);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

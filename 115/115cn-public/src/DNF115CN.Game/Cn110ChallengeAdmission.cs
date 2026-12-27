using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

// Shared admission boundary for Oculus and Black Purgatory. Numeric states are
// identical in these two run types only: Ready=0, Countdown=1, Fighting=2.
internal static class Cn110ChallengeAdmission
{
    // Native Oculus 39ae60 uses ReadyAt (39ad20), not the start command time.
    internal static DateTimeOffset? OculusDeadline(DateTimeOffset? readyAt, int duration, int boardBonus, int itemBonus) =>
        readyAt?.AddSeconds(checked(duration + boardBonus + itemBonus));

    internal static bool WasPaid(bool? committed, int state) =>
        committed ?? (state >= 2 && state <= 6);

    internal static bool RequiresPayment(bool? committed, int before, int after)
    {
        if (before == 0 && after == 1)
        {
            if (committed == true) throw new InvalidDataException("Ready challenge already paid");
            return true;
        }
        // A pre-upgrade countdown has not been charged yet. It must pass the
        // same economy transaction once before it may enter Fighting.
        return before == 1 && after == 2 && !WasPaid(committed, before);
    }

    internal static void ValidateSaved(bool? committed, int state)
    {
        if ((committed == true && state == 0) ||
            (committed == false && state >= 2 && state <= 6))
            throw new InvalidDataException("Challenge admission checkpoint contradicts run state");
    }

    internal static void ValidateUnchanged(bool? before, bool? after)
    {
        if (before != after)
            throw new InvalidDataException("Admission marker changed outside the economy commit");
    }
}

public sealed partial class OculusRun
{
    public bool? AdmissionCommitted { get; private set; }
    public bool HasCommittedAdmission => Cn110ChallengeAdmission.WasPaid(AdmissionCommitted, (int)State);
    internal void CommitAdmission() => AdmissionCommitted = true;

    // 1.1.0 RVA 39c300: exhausted online parties automatically leave combat.
    // A missing connection still waits for the existing reconnection/expiry path.
    private void SuspendExhaustedParty()
    {
        if (State == RunState.Fighting && CoinsUsed >= CoinLimit && AllOnline() &&
            members.Values.Where(m => !m.Expired).All(m => m.Dead))
        {
            State = RunState.Suspended;
            Attempt++;
        }
    }
}

public sealed partial class BlackPurgatoryRun
{
    public bool? AdmissionCommitted { get; private set; }
    public bool HasCommittedAdmission => Cn110ChallengeAdmission.WasPaid(AdmissionCommitted, (int)State);
    internal void CommitAdmission() => AdmissionCommitted = true;
}

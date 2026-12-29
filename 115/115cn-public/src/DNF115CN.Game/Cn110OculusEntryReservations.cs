using System.IO;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class OculusRun
{
    // False on legacy saves: they have never reserved entry counters. They retain
    // the old settlement charge, and cannot receive a fabricated entry refund.
    public bool EntryUsageReserved { get; private set; }

    internal void CommitEntryReservation() => EntryUsageReserved = true;

    private void RestoreEntryReservation(bool reserved)
    {
        if (reserved && (AdmissionCommitted != true || State == RunState.Ready))
            throw new InvalidDataException("Oculus reservation without admission");
        EntryUsageReserved = reserved;
    }
}

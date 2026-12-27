#nullable enable
using System;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    // The source identity mirrors the existing modern-raid/legion convention:
    // authored content identity + actual stage/difficulty + qualified party size.
    // Only members frozen at the shared admission stage qualify; helpers already
    // ahead keep their own progress and do not receive this clear source.
    internal void RecordSubjugationMist(
        SqliteConnection db,
        SqliteTransaction tx,
        long account,
        long character,
        SubjugationProgress progress)
    {
        progress.Validate();
        SubjugationSeat[] qualified = progress.EntryRoster is { } roster
            ? roster.Where(seat => seat.Stage == progress.Stage).ToArray()
            : [new SubjugationSeat(account, character, progress.Stage)];
        string source = FormattableString.Invariant(
            $"{progress.Content}:{progress.Stage}:{qualified.Length}");
        foreach (SubjugationSeat seat in qualified)
            RecordMist(db, tx, seat.Account, seat.Character, source);
    }
}

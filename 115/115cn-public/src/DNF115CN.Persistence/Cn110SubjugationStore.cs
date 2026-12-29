using System;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Reuses schema73's character-scoped usage table; no incompatible schema migration.
public sealed record SubjugationSeat(long Account, long Character, int Stage);

public sealed record SubjugationProgress(string Content, string Day, int Stage, int StageCount)
{
    public SubjugationSeat[]? EntryRoster { get; init; }

    public void Validate()
    {
        if (Content is not ("subjugation:anton" or "subjugation:luke") ||
            !DateOnly.TryParseExact(Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            Stage < 0 || Stage >= StageCount || StageCount != (Content == "subjugation:anton" ? 6 : 7))
            throw new ArgumentException("Invalid subjugation progress");
        if (EntryRoster is { } seats && (seats.Length is < 2 or > 8 ||
            seats.Any(s => s.Account < 0 || s.Character <= 0 || s.Stage < Stage || s.Stage > StageCount) ||
            seats.Min(s => s.Stage) != Stage || seats.Select(s => s.Account).Distinct().Count() != seats.Length ||
            seats.Select(s => s.Character).Distinct().Count() != seats.Length))
            throw new ArgumentException("Invalid subjugation party progress");
    }
}

public sealed class Cn110SubjugationStore(SqliteConnectionFactory factory)
{
    public int Progress(long account, long character, string content, string day)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: true);
        return Read(db, tx, account, character, content, day);
    }

    private static int Read(SqliteConnection db, SqliteTransaction tx, long account, long character, string content, string day)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE((SELECT count FROM special_dungeon_usage u WHERE u.character_id=c.character_id
                AND content=$k AND period=$d AND counter='clear' AND stage=-1),0)
            FROM character c WHERE c.character_id=$c AND c.account_id=$a
            """;
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$k", content); cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() is long value ? checked((int)value) : -1;
    }

    internal static bool Matches(SqliteConnection db, SqliteTransaction tx, long account, long character, SubjugationProgress progress)
    {
        progress.Validate();
        if (progress.EntryRoster is { } seats)
            return seats.Any(s => s.Account == account && s.Character == character) &&
                seats.All(s => Read(db, tx, s.Account, s.Character, progress.Content, progress.Day) == s.Stage);
        return Read(db, tx, account, character, progress.Content, progress.Day) == progress.Stage;
    }

    internal static bool Advance(SqliteConnection db, SqliteTransaction tx, long account, long character, SubjugationProgress progress)
    {
        progress.Validate();
        if (progress.EntryRoster is { } roster)
        {
            // A subjugation stage belongs to the admission roster, not only to
            // the client that happened to submit the clear packet.  Verify the
            // whole frozen roster first, then advance every member that was at
            // the shared (slowest) stage.  Helpers already ahead are preserved.
            // This remains in the caller's dungeon-settlement transaction, so
            // experience, the run receipt and all roster progress commit or
            // roll back together.
            if (!roster.Any(s => s.Account == account && s.Character == character) ||
                roster.Any(s => Read(db, tx, s.Account, s.Character, progress.Content, progress.Day) != s.Stage))
                return false;
            foreach (var seat in roster.Where(s => s.Stage == progress.Stage))
                Write(db, tx, seat.Character, progress.Content, progress.Day, progress.Stage + 1);
            return true;
        }

        if (Read(db, tx, account, character, progress.Content, progress.Day) != progress.Stage) return false;
        Write(db, tx, character, progress.Content, progress.Day, progress.Stage + 1);
        return true;
    }

    private static void Write(SqliteConnection db, SqliteTransaction tx, long character, string content, string day, int next)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count)
            VALUES($c,$k,$d,'clear',-1,$n)
            ON CONFLICT(character_id,content,period,counter,stage) DO UPDATE SET count=excluded.count
            """;
        cmd.Parameters.AddWithValue("$c", character); cmd.Parameters.AddWithValue("$k", content);
        cmd.Parameters.AddWithValue("$d", day); cmd.Parameters.AddWithValue("$n", next);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Subjugation progress write failed");
    }
}

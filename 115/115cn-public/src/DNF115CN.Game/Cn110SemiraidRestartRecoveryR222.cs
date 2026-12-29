using DNF115CN.Game.Protocol;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game;

/// <summary>
/// Conservative restart policy for the two legacy semi-raid families whose
/// checkpoints already contain an exact PVF-bound encounter snapshot.
///
/// This does not manufacture a client command.  It only prevents the store
/// decoder from discarding a validated active encounter after a process-id
/// change.  SemiraidRun.Restore remains responsible for validating the
/// roster, rules hash, board, encounter, deaths and ground drops.
/// </summary>
public static class Cn110SemiraidRestartRecoveryR222
{
    public static bool PreserveActiveEncounter(
        PvfSemiraidCatalog catalog,
        SemiraidRun.Checkpoint saved)
    {
        if (catalog.Kind is not (PvfSemiraidCatalog.Family.Exile or
            PvfSemiraidCatalog.Family.EvildomWar))
        {
            return false;
        }

        if (saved.RulesHash != catalog.Fingerprint ||
            saved.State != SemiraidRun.RunState.Running ||
            saved.Board.RulesHash != catalog.Fingerprint ||
            saved.Board.Family != catalog.Kind ||
            saved.Board.Mode != saved.Mode ||
            saved.Board.Attempt <= 0 ||
            !saved.Board.ActiveDungeon.HasValue ||
            saved.Encounter is null)
        {
            return false;
        }

        // Restore performs the authoritative scene/death/ground validation.
        // Requiring the exact resolved dungeon here avoids opting a malformed
        // or stale encounter into the preserve path before that validation.
        SemiraidBoard board = SemiraidBoard.Restore(catalog, saved.Board);
        return checked((int)saved.Encounter.Scene.Profile.Id) ==
            board.Resolve(saved.Board.ActiveDungeon.Value);
    }
}

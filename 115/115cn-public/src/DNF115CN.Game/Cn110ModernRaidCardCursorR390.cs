#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the exact per-member cursor for the already-authored modern raid
/// card packet sequence.  A new process or socket generation deliberately
/// starts from packet zero; an interrupted send on the same generation resumes
/// only after its durable cursor.  Reward ownership remains in the existing
/// settlement transaction.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private sealed record CardPublishR390(ModernRaidRun Run, int Cursor, bool Complete);

    private async Task<CardPublishR390> PublishResultCardsR390Async(
        ModernRaidRun run,
        string id,
        long account,
        long character,
        long connection,
        byte[][] cards,
        int memoryCursor,
        Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(publish);
        if (cards.Length == 0)
            return new CardPublishR390(run, 0, true);

        string digest = CardDigestR390(cards);
        // The in-memory cursor has no packet-set identity.  Only the durable
        // cursor may suppress packets after a reward-plan change.
        int cursor = run.ResultCardCursorR390(
            account, character, run.PhaseIndex, process, connection, digest, cards.Length);
        if (cursor < 0 || cursor > cards.Length)
            throw new InvalidDataException("Modern raid card cursor exceeds authored packet set");

        while (cursor < cards.Length)
        {
            if (!await publish(cards[cursor]))
                return new CardPublishR390(run, cursor, false);

            int nextCursor = cursor + 1;
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{process}|{connection}|{digest}|{cards.Length}|{nextCursor}");
            string operation = Cn110RaidReceiptKey.Key("mcc390", identity);
            var owner = new SpecialDungeonOwner(account, character);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmResultCardCursorR390(
                            account, character, run.PhaseIndex, process, connection,
                            digest, cards.Length, nextCursor))
                        throw new InvalidDataException("Modern raid card delivery generation changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException)
            {
                committed = null;
            }
            if (committed is null)
                return new CardPublishR390(run, cursor, false);

            run = runs.Find(owner, id, Clock.GetUtcNow())
                ?? throw new InvalidDataException("Committed modern raid card member disappeared");
            cursor = nextCursor;
        }

        return new CardPublishR390(run, cursor, true);
    }

    private static string CardDigestR390(byte[][] cards)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[] card in cards)
        {
            hash.AppendData(BitConverter.GetBytes(card.Length));
            hash.AppendData(card);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

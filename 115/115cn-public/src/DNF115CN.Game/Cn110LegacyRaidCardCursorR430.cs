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
/// Persists the packet cursor for the existing legacy raid card sequence.
/// No reward transaction, packet layout or raid-family rule is changed.
/// </summary>
public sealed partial class Cn115LegacyRaidPreparation
{
    private sealed record LegacyCardPublishR430(RaidRun Run, int Cursor, bool Complete);

    private async Task<LegacyCardPublishR430> PublishResultCardsR430Async(
        RaidRun run,
        GameConnectionState connection,
        byte[][] cards,
        Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(publish);
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue || !run.ResultStartedAt.HasValue)
            return new LegacyCardPublishR430(run, 0, false);
        if (cards.Length == 0)
            return new LegacyCardPublishR430(run, 0, true);

        string id = run.Id.ToString("N");
        DateTimeOffset started = run.ResultStartedAt.Value;
        string digest = LegacyCardDigestR430(cards);
        int cursor = run.ResultCardCursorR430(
            account.Value, character.Value, run.PhaseIndex, started,
            process, connection.ConnectionId, digest, cards.Length);
        if (cursor < 0 || cursor > cards.Length)
            throw new InvalidDataException("Legacy raid card cursor exceeds authored packet set");

        while (cursor < cards.Length)
        {
            if (!await publish(cards[cursor]))
                return new LegacyCardPublishR430(run, cursor, false);

            int nextCursor = cursor + 1;
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{account}|{character}|{run.RaidType}|{run.PhaseIndex}|{started.ToUnixTimeMilliseconds()}|{process}|{connection.ConnectionId}|{digest}|{cards.Length}|{nextCursor}");
            string operation = Cn110RaidReceiptKey.Key("lcc430", identity);
            var owner = new SpecialDungeonOwner(account.Value, character.Value);
            SpecialDungeonCommitResult? committed;
            try
            {
                committed = runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), candidate =>
                {
                    if (!candidate.ConfirmResultCardCursorR430(
                            account.Value, character.Value, run.PhaseIndex, started,
                            process, connection.ConnectionId, digest, cards.Length, nextCursor))
                        throw new InvalidDataException("Legacy raid card delivery generation changed");
                    return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
            }
            catch (InvalidDataException)
            {
                committed = null;
            }
            if (committed is null)
                return new LegacyCardPublishR430(run, cursor, false);

            run = runs.Find(owner, id, Clock.GetUtcNow())
                ?? throw new InvalidDataException("Committed legacy raid card member disappeared");
            cursor = nextCursor;
        }
        return new LegacyCardPublishR430(run, cursor, true);
    }

    private static string LegacyCardDigestR430(byte[][] cards)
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

using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>One host projection for C365, selection recovery and committed creation.
/// The N2 display entry precedes N70, which only updates existing native cache keys.</summary>
public sealed class Cn115GuildMemberProjection(Cn115GuildStore store, byte realm,
    ICharacterStore characters, Cn115Inventory inventory)
{
    public Task RefreshAsync(GameConnectionState connection, long expectedGuild, CancellationToken ct)
        => RefreshCoreAsync(connection, expectedGuild, ct);

    public Task RefreshAsync(GameConnectionState connection, CancellationToken ct)
        => RefreshCoreAsync(connection, null, ct);

    private async Task RefreshCoreAsync(GameConnectionState connection, long? expectedGuild, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || connection.Cn115KeyMaterial is not { Length: 334 } key || connection.Session.Token is not string token
            || connection.Cn115ServerNo != realm) return;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        linked.CancelAfter(TimeSpan.FromSeconds(3));
        ct = linked.Token;
        var snapshot = store.ReadMemberSnapshot(character);
        if (expectedGuild is long required && snapshot?.GuildId != required) return;
        var currentCharacter = characters.Find(account, character);
        if (currentCharacter is null) return;
        byte[] body = Cn115GuildMemberSnapshotWire.Encode(snapshot, realm);
        var display = Cn115GuildMemberSnapshotWire.Display(snapshot);
        bool Current()
        {
            if (ct.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected
                || connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character
                || !ReferenceEquals(connection.Session.Token, token) || !ReferenceEquals(connection.Cn115KeyMaterial, key)
                || connection.Cn115ServerNo != realm || !Cn115TitleSync.IsCurrentSelection(connection, account, character, selection))
                return false;
            // A queued reply may outlive a membership/profile transaction.
            // A failed database read drops this projection without poisoning the writer.
            try { return body.AsSpan().SequenceEqual(Cn115GuildMemberSnapshotWire.Encode(store.ReadMemberSnapshot(character), realm)); }
            catch { return false; }
        }
        async Task<bool> Send(byte[] packet, string label)
        {
            if (connection.Sink is IGuardedPacketSink guarded)
                return await guarded.SendGuardedAsync(packet, label, Current, ct).ConfigureAwait(false);
            if (!Current()) return false;
            await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false);
            return true;
        }
        if (!await Send(inventory.BuildAppearance(connection, currentCharacter, display),
            "CN115 C365 current guild N2 display").ConfigureAwait(false)) return;
        await Send(GamePacketCn115.Seal(0, Cn115GuildMemberSnapshotWire.UpdateOpCode,
            Cn115PacketCipher.Transform(key, Cn115GuildMemberSnapshotWire.UpdateOpCode, body, encrypt: true)),
            "CN115 C365 current guild N70 snapshot").ConfigureAwait(false);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115FatigueUseReward(SqliteFatigueRewardStore store, Cn115Fatigue fatigue,
    Cn115FatigueOptions policy, Func<PvfFatigueUseRewardCatalog> catalog,
    Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<string, string> expand,
    TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    private sealed class Snapshot { public string? Value; }
    private readonly ConditionalWeakTable<GameConnectionState, Snapshot> snapshots = new();

    public FatigueRewardState Read(long account) => store.Read(account, fatigue.Day(time.GetUtcNow()));

    public FatigueRewardClaim Claim(CharacterRecord character, ReadOnlySpan<byte> request)
    {
        FatigueUseRewardCn115.Parse(request);
        var now = time.GetUtcNow();
        string day = fatigue.Day(now);
        if (!policy.DailyRewardEnabled) return new(false, "event-disabled", store.Read(character.AccountId, day));
        if (policy.DailyRewardMailDays is < 1 or > 365) throw new InvalidDataException("Invalid fatigue reward mail lifetime");
        if (!TryPrepare(out var rule, out var attachments, out var sender, out var message))
            return new(false, "reward-unavailable", store.Read(character.AccountId, day));
        return store.Claim(character.AccountId, character.Id, day, checked((uint)rule.RequiredFatigue),
            attachments, sender, message, now.ToUnixTimeSeconds(), now.AddDays(policy.DailyRewardMailDays).ToUnixTimeSeconds());
    }

    // A rule may reference removed baseline items or untranslated placeholder strings.
    // Do not advertise a claim that the current content cannot deliver.
    private bool TryPrepare(out PvfFatigueUseRewardCatalog rule, out IReadOnlyList<MailAttachment> attachments,
        out string sender, out string message)
    {
        rule = catalog();
        attachments = Array.Empty<MailAttachment>();
        sender = message = string.Empty;
        var delivery = plan(checked((uint)rule.RewardItemId), checked((uint)rule.RewardCount));
        if (delivery is null || delivery.Count == 0) return false;
        string title = expand(rule.PostalTitle);
        message = expand(rule.PostalMessage);
        if (!Resolved(rule.PostalTitle, title) || !Resolved(rule.PostalMessage, message)) return false;
        attachments = delivery;
        sender = Cn115ActivityEvents.Sender(title, 26);
        return true;
    }

    private static bool Resolved(string reference, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains("::", StringComparison.Ordinal) || value == reference) return false;
        int separator = reference.IndexOf("::", StringComparison.Ordinal);
        string key = separator >= 0 ? reference[(separator + 2)..].TrimEnd('>') : reference;
        return value != key;
    }

    public async Task NotifyAsync(GameConnectionState connection, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account
            || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var state = Read(account);
        bool ready = policy.DailyRewardEnabled && policy.DailyRewardMailDays is >= 1 and <= 365
            && TryPrepare(out _, out _, out _, out _);
        bool available = ready && !state.Claimed && state.Used >= catalog().RequiredFatigue;
        var body = FatigueUseRewardCn115.State(state.Used, available);
        // Use the existing connection snapshot map to send only changed account/day state.
        string signature = connection.Session.SelectedCharacterId + ":" + fatigue.Day(time.GetUtcNow()) + ":" + Convert.ToHexString(body);
        var snapshot = snapshots.GetValue(connection, _ => new Snapshot());
        if (snapshot.Value == signature) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, FatigueUseRewardCn115.StateOpCode,
            Cn115PacketCipher.Transform(keys, FatigueUseRewardCn115.StateOpCode, body, encrypt: true)),
            "CN115 account fatigue reward state", ct);
        snapshot.Value = signature;
    }
}

